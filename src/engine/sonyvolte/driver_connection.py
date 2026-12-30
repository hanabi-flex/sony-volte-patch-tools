"""
기기를 기다리는 동안 드라이버가 없는 대상 기기에 Windows에 들어 있는 드라이버를 연결한다(docs/gui-planning.md
'드라이버 자동 연결'). 조회와 계획은 연결하지도 묻지도 않는다.
"""

from __future__ import annotations

from contextlib import ExitStack

from . import locks, winapi
from .commandline import JSON
from .context import Context
from .contract import EngineError, Exit
from .control import Cancelled, Control
from .devices import FASTBOOTD, MODE_LABELS, Device
from .elevation import CONSENT, Helper, HelperError, Refused
from .jobs import ERROR, OK, Job
from .plans import FLASHING
from .process import ToolTimeout
from .records import CLI

_COMMANDS = ("run unlock", "run lock", "run flash", "device reboot")

# 처음 꽂은 직후에는 Windows가 드라이버를 찾는 중일 수 있어 이만큼 이어서 보일 때만 묻는다.
_SCANS = 3
_CONSENT_LIMIT = 120.0
_CONNECT_LIMIT = 30.0
# 연결한 뒤 fastboot에 보이기까지 남겨 둘 시간.
_LEFT_AFTER = 15.0

_ERROR_REBOOT_REQUIRED = 3010


class DriverProblem(EngineError):
    """대상 기기에 드라이버를 연결하지 못했다."""


def connectable_modes(context: Context, modes: tuple[str, ...]) -> tuple[str, ...]:
    """이 명령과 그 계획이 드라이버가 없어도 쓸 수 있는 기기로 보는 모드. 연결하지 않는 명령이면 비어 있다."""
    if context.command.removeprefix("plan ") not in _COMMANDS:
        return ()
    # Bootloader에서 Fastboot의 USB 번호를 쓰는 다른 제조사의 기기가 있다.
    return (*modes, FASTBOOTD) if context.options.get("--method") == FLASHING else modes


class DriverConnector:
    """기기를 기다리는 일 하나에 하나씩 만든다. 관리자 권한은 한 번만 묻는다."""

    def __init__(self, context: Context, job: Job | None, *, can_hold: bool = False):
        """job은 아직 작업을 시작하지 않았으면 None이다. can_hold이면 앱이 이동을 묻는 동안 권한을 묻지 않는다."""
        self._context = context
        self._job = job
        self._can_hold = can_hold
        self._scans = 0
        self._is_locked = False
        self._has_connected = False
        self._has_extended = False

    @property
    def problem(self) -> DriverProblem | None:
        """드라이버가 없는 채로 제한 시간이 지났을 때의 이유. 마지막 조회에서 그런 기기가 없었으면 None이다."""
        if self._is_locked:
            return DriverProblem("locked")
        return DriverProblem("driver-missing") if self._scans else None

    def lose(self) -> None:
        """이번 조회에서는 드라이버가 없는 대상 기기가 보이지 않았다."""
        self._scans, self._is_locked = 0, False

    def see(self, device: Device, control: Control) -> None:
        """
        이번 조회에서 대상 기기에 드라이버가 없었다. 연결할 때가 됐으면 연결하고 돌아온다. control은 기기를 기다리는
        제한 시간이고, 승인을 받아 연결하는 동안에는 세지 않는다.
        """
        self._scans += 1
        can_connect = self._job is not None and bool(self._context.options.get("--serial"))
        if can_connect and not self._has_extended:
            # 제한 시간이 끝날 무렵에 나타났어도 조회를 마저 하고 물을 수 있게 한다.
            self._has_extended = True
            with control.paused(at_least=_LEFT_AFTER):
                pass
        if self._scans < _SCANS:
            return
        if not can_connect:
            raise DriverProblem("driver-missing")
        if self._has_connected:
            # 연결했는데 드라이버가 다시 없어졌다. 되풀이해서 묻지 않는다.
            raise DriverProblem("driver-failed")
        if self._context.output.mode == JSON and not winapi.is_admin():
            if self._job.has_written:
                raise DriverProblem("driver-missing")
            raise DriverProblem("user-action", {"action": CONSENT}, Exit.ACTION_NEEDED)
        if self._can_hold and self._context.inbox.is_held:
            with control.paused(at_least=_LEFT_AFTER):
                self._context.inbox.wait_until_released()
            return
        self._stop_if_abandoned()
        with ExitStack() as held:
            try:
                task = self._context.options.get("--task") or self._context.command
                held.enter_context(locks.hold(self._context.folder, locks.DEPENDENCIES, task))
            except EngineError as error:
                if error.reason != "locked":
                    raise
                # 필수 프로그램을 설치하는 중이다. 다음 조회에서 다시 본다.
                self._is_locked = True
                return
            self._is_locked = False
            with control.paused(at_least=_LEFT_AFTER):
                try:
                    self._connect(device)
                except DriverProblem:
                    # 연결하는 동안 받은 취소는 연결하지 못했어도 적용한다.
                    self._stop_if_abandoned()
                    raise
        self._has_connected = True
        self._scans = 0
        self._stop_if_abandoned()

    @property
    def _is_abandoned(self) -> bool:
        """실행한 앱이 사라졌는지. CLI는 처음부터 표준 입력을 닫고 부르기도 하므로 보지 않는다."""
        return self._context.options.get("--source", CLI) != CLI and self._context.inbox.is_closed

    def _stop_if_abandoned(self) -> None:
        if self._is_abandoned:
            self._context.control.cancel()
        self._context.control.check()

    def _connect(self, device: Device) -> None:
        job = self._job
        with Helper(
            job, guide="common.driver.uac", consent_limit=_CONSENT_LIMIT, is_abandoned=lambda: self._is_abandoned
        ) as helper:
            try:
                helper.start()
            except Refused as error:
                job.verdict("common.driver.log.denied", ERROR)
                raise DriverProblem("uac") from error
            except HelperError as error:
                raise self._failed(error.code) from error
            except Cancelled:
                self._context.control.cancel()
                raise
            job.check("common.driver.log.found", mode=MODE_LABELS[device.mode])
            try:
                result = helper.connect_driver(device.serial, device.mode, _CONNECT_LIMIT)
            except HelperError as error:
                raise self._failed(error.code) from error
            except ToolTimeout as error:
                raise self._failed(None) from error
        if not result.is_connected:
            raise self._failed(result.problem or (_ERROR_REBOOT_REQUIRED if result.needs_reboot else None))
        job.verdict("common.driver.log.ok", OK)

    def _failed(self, code: int | None) -> DriverProblem:
        if not code:
            self._job.verdict("common.driver.log.failed", ERROR)
            return DriverProblem("driver-failed")
        # SetupAPI의 오류는 16진수로 찾아볼 수 있다.
        shown = code if 0 < code < 0x10000 else f"0x{code & 0xFFFFFFFF:08X}"
        self._job.verdict("common.driver.log.failed.code", ERROR, code=shown)
        return DriverProblem("driver-failed", {"code": shown})
