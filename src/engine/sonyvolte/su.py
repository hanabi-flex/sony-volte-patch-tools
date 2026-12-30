"""루트 권한 확인과 승인 대기(docs/gui-planning.md '대기 제한 시간')."""

from __future__ import annotations

import re
import threading
from collections.abc import Callable

from . import connection, jobs
from .commandline import JSON
from .context import Context
from .contract import EngineError, Exit, Outcome
from .control import TimedOut
from .device_work import DeviceTool
from .devices import DEVICE, Device, DeviceScanner
from .process import Completed, ToolTimeout
from .steps import read_step

NO_SU = "no-su"
DENIED = "denied"
TIMEOUT = "timeout"

CONSENT = "root-consent"
WAIT_LIMIT = 60.0

# 이미 허용한 기기는 이 안에 답하므로 그때는 승인을 요청하지 않는다.
_GRACE = 2.0
# 제한 시간은 Control이 재므로 도구에는 사실상 제한을 두지 않는다.
_NO_LIMIT = 24 * 60 * 60.0

_ROOT_ID = ("su", "-c", "id")

_IS_ROOT = re.compile(r"\buid=0\b")
_NOT_FOUND = re.compile(r"\bsu: (?:inaccessible or )?not found\b")
_NOT_FOUND_CODE = 127

# 잠깐 끊긴 것이면 다시 연결된 뒤에 한 번 더 묻는다.
_ATTEMPTS = 2


def request(context: Context, scanner: DeviceScanner, device: Device) -> Completed:
    """su로 id를 실행한다. --json은 할 일을 알릴 수 없으므로 승인을 기다리지 않고 ToolTimeout을 낸다."""
    if context.output.mode == JSON:
        return scanner.shell(device, _ROOT_ID, _GRACE)

    def ask() -> None:
        context.output.event("action", action=CONSENT, args={})
        if context.output.is_human:
            context.output.notice(context.strings("adv.run.root"))

    timer = threading.Timer(_GRACE, ask)
    timer.daemon = True
    timer.start()
    try:
        return scanner.shell(device, _ROOT_ID, _NO_LIMIT)
    finally:
        timer.cancel()
        # 결과를 낸 뒤에 승인을 요청하지 않게 보내던 이벤트를 마친다.
        timer.join()


def find_denial(completed: Completed) -> str | None:
    if completed.exit_code == 0 and _IS_ROOT.search(completed.stdout):
        return None
    is_missing = completed.exit_code == _NOT_FOUND_CODE or _NOT_FOUND.search(f"{completed.stdout}\n{completed.stderr}")
    return NO_SU if is_missing else DENIED


def confirm(context: Context, scanner: DeviceScanner, device: Device) -> Outcome:
    """기록하지 않는 명령의 루트 승인 단계. 승인받았으면 종료 코드가 0이고, data에 승인받지 못한 이유(denial)가 있다."""
    with read_step(context, "root", "common.step.root") as step:
        try:
            completed = request(context, scanner, device)
        except ToolTimeout:
            # --json은 할 일을 알릴 수 없으므로 승인을 기다리지 않는다.
            step.status = "skipped"
            return Outcome(Exit.ACTION_NEEDED, "user-action", {"action": CONSENT}, {"denial": None})
        except TimedOut:
            denial = TIMEOUT
        else:
            denial = find_denial(completed)
        if denial is None:
            return Outcome(data={"denial": None})
        step.status = "failed"
        if denial == DENIED and not _is_connected(scanner, device):
            raise EngineError("device-lost")
        context.log_detail["denial"] = denial
        return Outcome(Exit.FAILED, "root-denied", data={"denial": denial})


def _is_connected(scanner: DeviceScanner, device: Device) -> bool:
    found = scanner.find_adb(device.serial).target
    return found is not None and found.state == DEVICE


class Root:
    """기록하는 명령의 루트 승인. 한 번 확인하면 다시 묻지 않는다."""

    def __init__(self, job: jobs.Job, tool: DeviceTool):
        self._job = job
        self._tool = tool
        self._is_granted = False

    def wait(self, seconds: float | None = None) -> None:
        """승인을 기다리는 단계를 따로 둔다."""
        with self._job.step("root", "common.step.root", jobs.READ):
            self.require(self._job.context, seconds)

    def require(
        self,
        context: Context | None = None,
        seconds: float | None = None,
        reconnect: Callable[[], None] | None = None,
    ) -> None:
        """
        su를 부르기 전에 부른다. seconds가 0이면 제한이 없다. reconnect를 주면 연결이 끊겨 답을 받지 못했을 때 부르고
        다시 묻는다.
        """
        if self._is_granted:
            return
        context = context or self._job.context
        for _ in range(_ATTEMPTS):
            denial = self._ask(context, seconds)
            if denial != DENIED or self._tool.is_connected():
                break
            if reconnect is None:
                self._tool.require_connection()
                break
            reconnect()
        else:
            raise EngineError("command-failed", {"command": "adb shell su"})
        if denial:
            context.log_detail["denial"] = denial
            raise EngineError("root-denied")
        self._is_granted = True

    def _ask(self, context: Context, seconds: float | None) -> str | None:
        """승인받지 못한 이유. 승인받았으면 None이다."""
        limit = WAIT_LIMIT if seconds is None else seconds
        limited = context.with_control(connection.patient(context.control, limit))
        self._job.command(" ".join(("adb shell", *_ROOT_ID)))
        try:
            completed = request(limited, DeviceScanner(limited), self._tool.device)
            self._job.output(completed.stdout or completed.stderr)
            return find_denial(completed)
        except ToolTimeout:
            if not self._job.has_written:
                raise EngineError("user-action", {"action": CONSENT}, Exit.ACTION_NEEDED) from None
            return TIMEOUT
        except TimedOut:
            return TIMEOUT
