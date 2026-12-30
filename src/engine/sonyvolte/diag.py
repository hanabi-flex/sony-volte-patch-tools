"""
Qualcomm 진단 포트를 찾고, 열고, 설정을 되돌린다(docs/gui-planning.md의 efs 명령과 '업로드 직전의 기기 확인').

포트는 열지 않고 Windows의 장치 목록만 본다. 한 기기가 진단 포트를 여러 개(MSM, MDM, CNSS) 만들기도 하므로 포트가
아니라 포트를 만든 기기의 수를 센다.
"""

from __future__ import annotations

import re
import time
from collections.abc import Callable
from dataclasses import dataclass

from . import connection, jobs, models, plans, winapi
from .context import Context
from .contract import EngineError
from .control import Cancelled, Control, TimedOut
from .device_work import DeviceTool, NotSent, Task
from .devices import Device, DeviceScanner
from .process import ToolTimeout
from .su import Root

OPEN = "open"
CLOSED = "closed"
UNKNOWN = "unknown"

UNCHANGED = "unchanged"
RESET = "reset"
FAILED = "failed"

WAIT_LIMIT = 180.0
RECONNECT_LIMIT = 30.0
SETTING_LIMIT = 10.0

_STEP_OPEN = "common.step.diag.open"
_STEP_CLOSE = "common.step.diag.close"

_COMMAND_LIMIT = 30.0
# 전용 명령어로 넘어가기 전에 표준 명령어의 포트를 기다리는 시간.
_FALLBACK_LIMIT = 30.0
# 마지막 명령어를 보내고 이만큼 지나도 포트가 없으면 USB 연결 모드를 직접 바꾸라고 안내한다. 기기가 스스로 바꾸는
# 때(plans.SWITCH_AFTER)와 겹치지 않게 그 뒤로 둔다.
_GUIDE_AFTER = 30.0
# 설정을 되돌린 뒤 USB 연결이 끊기는지 보는 시간.
_DEPARTURE_LIMIT = 5.0
_INTERVAL = 1.0
# 처음 연결한 PC에서는 Windows가 포트의 드라이버를 하나씩 설치해 모뎀의 포트가 다른 칩의 포트보다 늦게 나온다.
# 다른 칩의 포트만 보이면 이만큼 더 기다린다.
_MODEM_LIMIT = 10.0
_MODEM_INTERVAL = 0.5
# 잠깐 끊긴 것이면 다시 연결된 뒤에 한 번 더 한다.
_ATTEMPTS = 2

# "Qualcomm HS-USB Diagnostics 9091", "Qualcomm HS-USB MSM Diagnostics 90F7", "Qualcomm HS-USB Android DIAG 901D".
# EDL 모드의 QDLoader는 진단 포트가 아니다.
_LABEL = re.compile(r"^Qualcomm HS-USB (?:\S+ )?(?:Diagnostics|DIAG)\b", re.IGNORECASE)
_CHIP = re.compile(r"\b(?:MSM|MDM|CNSS)\b", re.IGNORECASE)
# 이름에 칩이 없는 포트는 1이다. 2부터는 모뎀이 아닌 칩의 포트다.
_RANKS = {"MSM": 0, "MDM": 2, "CNSS": 3}


@dataclass(frozen=True)
class Ports:
    state: str
    name: str | None = None
    has_many: bool = False
    # 모뎀이 아닌 칩의 포트만 보인다.
    is_other_chip: bool = False


def find_ports() -> Ports:
    try:
        found = [port for port in winapi.serial_ports() if _LABEL.search(port.label)]
    except OSError:
        return Ports(UNKNOWN)
    if not found:
        return Ports(CLOSED)
    if len({port.parent for port in found}) > 1:
        return Ports(UNKNOWN, has_many=True)
    chosen = min(found, key=lambda port: (_rank(port), port.name or "~"))
    return Ports(OPEN, chosen.name, is_other_chip=_is_other_chip(chosen))


def _rank(port: winapi.SerialPort) -> int:
    """작을수록 먼저 쓴다. CNSS는 무선랜 칩이라 모뎀이 따로 있는 기종의 MDM보다 뒤에 둔다."""
    chip = _CHIP.search(port.label)
    return _RANKS[chip[0].upper()] if chip else 1


def _is_other_chip(port: winapi.SerialPort) -> bool:
    return _rank(port) > 1


class ModemPortFinder:
    """
    업로드에 쓸 포트를 찾는다. 다른 칩의 포트로 올리지 않도록 모뎀의 포트가 나왔는지 먼저 본다. 끝까지
    나오지 않으면 다른 칩의 포트만 만드는 기종으로 보고 있는 것을 쓰며, 그 뒤로는 다시 기다리지 않는다.
    """

    def __init__(self) -> None:
        self._has_given_up = False

    def find(self, control: Control) -> Ports:
        ports = find_ports()
        if self._has_given_up or not ports.is_other_chip:
            return ports
        until = time.monotonic() + _MODEM_LIMIT
        # 모뎀의 포트를 설치하는 동안 Windows가 먼저 나온 포트를 다시 시작하므로 모두 사라져 보일 수도 있다.
        while (ports.is_other_chip or ports.state == CLOSED) and time.monotonic() < until:
            control.wait(_MODEM_INTERVAL)
            ports = find_ports()
        self._has_given_up = ports.is_other_chip
        return ports


def read_setting(scanner: DeviceScanner, device: Device) -> str | None:
    """persist.usb.eng의 값. 읽지 못하면 None이고 정해지지 않았으면 빈 문자열이다."""
    try:
        completed = scanner.shell(device, ("getprop", plans.DIAG_SETTING), SETTING_LIMIT)
    except (EngineError, TimedOut, ToolTimeout):
        return None
    return completed.stdout.strip() if completed.exit_code == 0 else None


class DiagPort:
    """대상 기기의 진단 포트."""

    def __init__(self, job: jobs.Job, tool: DeviceTool, root: Root):
        self._job = job
        self._tool = tool
        self._root = root
        # 마지막으로 실행한 명령어의 종류.
        self.variant: str | None = None
        # 되돌리기의 결과. 실행하지 않았으면 None이다.
        self.reset: str | None = None
        self.close_problem: EngineError | None = None
        self.is_lost = False
        self.finder = ModemPortFinder()

    def open(self, variant: str, seconds: float | None, reconnects: bool = False) -> str | None:
        """
        포트의 이름을 돌려준다. seconds는 포트를 기다리는 시간이고 0이면 제한이 없다. None이면 기다리지 않는다.
        reconnects이면 ADB로 다시 연결되기까지 기다린다.
        """
        kinds = plans.open_variants(variant, models.is_mark4(self._tool.device.model_code))
        with self._job.step("open", _STEP_OPEN) as step:
            try:
                return self._open(kinds, seconds, reconnects)
            except Cancelled:
                if self.variant is None:
                    raise
                # 명령은 이미 보냈으므로 건너뛴 것이 아니다.
                step.status = jobs.FAILED
        raise Cancelled

    def _open(self, kinds: list[str], seconds: float | None, reconnects: bool) -> str | None:
        for kind in kinds:
            is_last = kind == kinds[-1]
            if kind != kinds[0]:
                is_back = self._is_back()
                # 그사이에 열렸으면 재부팅해도 남는 설정을 켜지 않는다.
                if ports := self._look():
                    return self._accept(ports, reconnects)
                if not is_back:
                    # 전용 명령어를 보낼 수 없다. 할 일은 아래와 같이 USB 연결 모드 바꾸기다.
                    self._note_loss()
                    raise EngineError("diag-not-found")
                self._job.check("efs.diag.log.fallback", jobs.WARNING)
            self.variant = kind
            try:
                self._set(plans.OPEN_DIAG[kind], self._reconnect)
            except (EngineError, ToolTimeout) as error:
                if is_last or getattr(error, "reason", None) in ("root-denied", "device-lost"):
                    raise
                continue
            if kind == plans.STANDARD:
                self._job.check("efs.diag.log.switch", seconds=plans.SWITCH_AFTER)
            if seconds is None:
                return None
            self._job.check("efs.diag.log.waiting")
            ports = self._wait(seconds if is_last else _FALLBACK_LIMIT, guides=is_last)
            if ports:
                return self._accept(ports, reconnects)
        # USB 연결 모드가 바뀌면 ADB와 포트가 함께 돌아오므로 ADB를 기다린 뒤에 한 번 더 본다.
        is_back = self._is_back()
        if ports := self._look():
            return self._accept(ports, reconnects)
        if not is_back:
            # 할 일은 케이블 확인이 아니라 USB 연결 모드 바꾸기이므로 끊긴 것은 기록에만 남긴다.
            self._note_loss()
        raise EngineError("diag-not-found")

    def _accept(self, ports: Ports, reconnects: bool) -> str | None:
        self._job.check("efs.diag.log.found", jobs.OK, port=ports.name or "COM")
        if reconnects:
            self._reconnect()
        return ports.name

    def _is_back(self) -> bool:
        return self._tool.reconnect(self._job.context, RECONNECT_LIMIT)

    def _reconnect(self) -> None:
        """USB 설정이 바뀌면 ADB도 잠깐 끊긴다. 같은 기기가 돌아오지 않으면 연결이 끊긴 것이다."""
        self._require_return(self._is_back())

    def close(self, seconds: float | None = None) -> dict:
        """
        재부팅해도 남는 설정이 켜져 있으면 끈다. 취소를 받은 뒤에도 끝까지 한다. 결과의 항목을 돌려주고 실패는 reset과
        close_problem으로 알린다. seconds는 다시 연결되기를 기다리는 시간이고 0이면 제한이 없다. 취소를 받으면
        RECONNECT_LIMIT까지만 더 기다린다.
        """
        with self._job.step("close", _STEP_CLOSE) as step:
            try:
                self.reset = self._close(
                    self._job.context.uncancelled(), RECONNECT_LIMIT if seconds is None else seconds
                )
            except ToolTimeout:
                self.reset, self.close_problem = FAILED, EngineError("timeout")
            except EngineError as error:
                self.reset, self.close_problem = self.reset or FAILED, error
                self.is_lost = self.is_lost or error.reason == "device-lost"
            if self.close_problem:
                self._job.check("efs.diag.log.resetfailed", jobs.ERROR)
                is_unknown = self.close_problem.reason in jobs.UNKNOWN_REASONS
                step.status = jobs.UNKNOWN if is_unknown else jobs.FAILED
            elif self.reset == RESET:
                self._job.check("efs.diag.log.reset", jobs.OK)
            status = step.status
        return jobs.item("close", _STEP_CLOSE, status, self.close_problem and self.close_problem.reason)

    def _close(self, context: Context, seconds: float) -> str:
        # 값을 읽기 전에 실패하면 unknown이다.
        self.reset = UNKNOWN
        self._return(seconds)
        if self._read(context, seconds) != "1":
            return UNCHANGED
        self.reset = FAILED
        self._root.require(context, reconnect=lambda: self._return(seconds))
        self._set(plans.CLOSE_DIAG, lambda: self._return(seconds))
        until = context.with_control(context.control.limited(_DEPARTURE_LIMIT))
        try:
            while self._tool.is_connected():
                until.control.wait(_INTERVAL)
            self._return(seconds)
        except TimedOut:
            # 끊기지 않았다.
            pass
        if self._read(context, seconds) == "1":
            raise EngineError("not-applied")
        return RESET

    def _return(self, seconds: float) -> None:
        """되돌리는 동안의 재연결. 취소를 받아도 그만두지 않고 기다리는 시간만 줄인다."""
        context = self._job.context
        try:
            is_back = self._tool.reconnect(context, seconds)
        except Cancelled:
            is_back = self._tool.reconnect(context.uncancelled(), RECONNECT_LIMIT)
        self._require_return(is_back)

    def _require_return(self, is_back: bool) -> None:
        if not is_back:
            self._note_loss()
            raise EngineError("device-lost")

    def _note_loss(self) -> None:
        self.is_lost = True
        self._job.lost_verdict()

    def _read(self, context: Context, seconds: float) -> str:
        """잠깐 끊겨 읽지 못했으면 다시 연결된 뒤에 한 번 더 읽는다."""
        for _ in range(_ATTEMPTS):
            self._job.command(f"adb shell getprop {plans.DIAG_SETTING}")
            setting = read_setting(DeviceScanner(context), self._tool.device)
            if setting is not None:
                self._job.output(setting)
                return setting
            self._return(seconds)
        raise EngineError("command-failed", {"command": "adb shell getprop"})

    def _set(self, arguments: tuple[str, ...], reconnect: Callable[[], None]) -> None:
        """연결이 끊겨 보내지 못했으면 다시 연결된 뒤에 한 번 더 보낸다."""
        task = Task(
            "",
            "",
            ("shell", *arguments),
            plans.shell(arguments),
            limit=_COMMAND_LIMIT,
            has_fixed_limit=True,
            may_disconnect=True,
            needs_root=True,
        )
        for attempt in range(1, _ATTEMPTS + 1):
            try:
                self._tool.call(task)
                return
            except NotSent:
                reconnect()
                if attempt == _ATTEMPTS:
                    raise

    def _look(self) -> Ports | None:
        """열린 포트. 어느 기기의 것인지 알 수 없으면 실패다."""
        ports = self.finder.find(self._job.context.control)
        if ports.has_many:
            raise EngineError("diag-multiple")
        return ports if ports.state == OPEN else None

    def _wait(self, seconds: float, *, guides: bool) -> Ports | None:
        """guides이면 오래 걸릴 때 한 번 안내하고 계속 기다린다."""
        control = connection.patient(self._job.context.control, seconds)
        since = time.monotonic()
        while True:
            if ports := self._look():
                return ports
            if guides and time.monotonic() - since >= _GUIDE_AFTER:
                guides = False
                self._job.check("efs.diag.log.guide", jobs.WARNING)
                self._job.action("usb-mode")
            try:
                control.wait(_INTERVAL)
            except TimedOut:
                return None
