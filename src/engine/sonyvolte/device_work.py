"""
기기를 바꾸는 명령이 함께 쓰는 순서와 실패 판정(docs/gui-planning.md '기록 명령의 제한 시간').

제한 시간을 넘기거나 기기 연결이 끊기면 적용됐는지 알 수 없으므로 항목을 unknown으로 두고 남은 항목을 실행하지 않는다.
"""

from __future__ import annotations

import re
from collections.abc import Callable, Mapping, Sequence
from dataclasses import dataclass, field, replace
from pathlib import Path

from . import connection, jobs, locks
from .context import Context
from .contract import EngineError, Exit, Outcome
from .control import TimedOut
from .devices import ADB, NO_DRIVER, OFFLINE, UNAUTHORIZED, Device, DeviceScanner, choose
from .driver_connection import connectable_modes
from .plans import Plan
from .process import Completed, ToolTimeout

TRANSFER_LIMIT = 120.0

_INTERVAL = 1.0

# su가 없거나 루트 권한을 허용하지 않았다.
ROOT_REFUSED = re.compile(r"\bsu: |permission denied", re.IGNORECASE)

# adb가 기기에 연결하지 못해 명령을 보내지 않았다.
_NOT_SENT = re.compile(
    r"\bdevice (?:'[^']*' )?not found|no devices/emulators found|\bdevice (?:offline|unauthorized)"
    r"|\bdevice still (?:connecting|authorizing)|cannot connect to daemon|failed to check server version",
    re.IGNORECASE,
)
# 명령을 보낸 뒤에 연결이 끊겼을 때 adb가 내는 말. 기기 목록에는 아직 남아 있을 수 있다.
_DROPPED = re.compile(r"\berror: closed\b", re.IGNORECASE)


# 결과의 항목에도 넣는 이유의 인자.
_ITEM_DETAILS = {
    "command-failed": ("code",),
    "app-archived": ("package", "name"),
    "app-unreadable": ("package", "name"),
}


class NotSent(EngineError):
    """may_disconnect 명령을 보내기 전에 연결이 끊겼다. 잠깐 끊긴 것일 수 있어 연결 끊김으로 남기지 않는다."""


def _succeeded(completed: Completed) -> bool:
    return completed.exit_code == 0


@dataclass(frozen=True)
class Task:
    """단계 하나로 실행하는 명령. arguments에는 -s와 시리얼을 넣지 않는다."""

    step_id: str
    name_key: str
    arguments: tuple[str, ...]
    # 화면과 로그에 보이는 명령어. 실행에는 쓰지 않는다.
    shown: str
    args: dict = field(default_factory=dict)
    kind: str = jobs.WRITE
    # 출력과 전송이 없는 채로 기다리는 시간.
    limit: float = TRANSFER_LIMIT
    # adb는 파일을 보내는 동안 출력하지 않으므로 읽고 쓴 양도 진행으로 본다.
    counts_io: bool = False
    # 얼마나 진행했는지 알 수 없다고 알린다.
    has_progress: bool = False
    # 실행하기 직전의 검사. 실행할 수 없으면 그 이유다.
    find_problem: Callable[[], EngineError | None] = lambda: None
    is_done: Callable[[Completed], bool] = _succeeded
    # 도구가 실패하거나 끝나지 않았어도 기기가 명령을 받았는지를 그때까지의 출력으로 정한다.
    is_accepted: Callable[[str], bool] = lambda output: False
    # 종료 코드보다 자세한 실패 코드를 출력에서 찾는다.
    find_code: Callable[[str], str | None] = lambda output: None
    # 실패한 이유를 출력에서 더 자세히 알아낸다. 모르면 None이다.
    explain: Callable[[DeviceTool, str], EngineError | None] = lambda tool, output: None
    # 로그에 오류로 보일 출력 줄인지.
    is_error: Callable[[str], bool] = lambda line: False
    # --timeout이 다른 대기의 제한 시간인 명령에서는 limit을 그대로 쓴다.
    has_fixed_limit: bool = False
    # USB 설정을 바꿔 연결이 잠깐 끊길 수 있는 명령. 끊기면 기기가 받은 것으로 보고, 보내지 못했으면 NotSent다.
    may_disconnect: bool = False
    # su로 실행하는 명령.
    needs_root: bool = False
    # 같은 단계에서 이어서 실행하는 명령. 하나가 실패하면 나머지를 실행하지 않는다.
    then: tuple[Task, ...] = ()
    # 명령이 끝난 뒤 적용됐는지 확인한다. 적용됐으면 None, 아니면 이유 코드(not-applied, unverified)다.
    verify: Callable[[], str | None] = lambda: None
    # 단계가 끝난 상태마다 알릴 판정 줄.
    verdicts: Mapping[str, str] = field(default_factory=dict)


class DeviceTool:
    """대상 기기에 명령을 보내고 실패를 이유 코드로 바꾼다."""

    def __init__(self, job: jobs.Job, scanner: DeviceScanner, device: Device):
        self.device = device
        self._job = job
        self._scanner = scanner

    @property
    def executable(self) -> Path:
        return self._scanner.tool_for(self.device)

    def call(self, task: Task, can_cancel: bool = False) -> Completed:
        """기록하는 명령은 can_cancel을 주지 않는다."""
        job = self._job
        limit = task.limit if task.has_fixed_limit else job.idle_limit(task.limit)
        try:
            completed = job.run_tool(
                self._scanner.tool_for(self.device),
                ("-s", self.device.serial, *task.arguments),
                task.shown,
                limit,
                can_cancel=can_cancel,
                counts_io=task.counts_io,
                is_error=task.is_error,
            )
        except ToolTimeout as error:
            if task.is_accepted(error.output) or (task.may_disconnect and not self.is_connected()):
                return Completed(0, error.output, "")
            job.timeout_verdict(limit or 0)
            raise
        if task.is_done(completed) or task.is_accepted(completed.stdout):
            return completed
        if task.may_disconnect:
            answer = f"{completed.stdout}\n{completed.stderr}"
            if _DROPPED.search(answer):
                return completed
            # 연결은 한 번만 본다. 그 뒤에 끊긴 것은 다시 연결되기를 기다리는 쪽이 판정한다.
            if not self.is_connected():
                if _NOT_SENT.search(answer):
                    raise NotSent("command-failed", {"command": "adb shell", "code": completed.exit_code})
                return completed
        else:
            self.require_connection()
        if completed.exit_code:
            job.verdict("common.log.verdict.exitcode", jobs.ERROR, code=completed.exit_code)
        if task.needs_root and ROOT_REFUSED.search(completed.stdout):
            raise EngineError("root-denied")
        if problem := task.explain(self, completed.stdout):
            raise problem
        command = " ".join(task.shown.split()[:2])
        code = task.find_code(completed.stdout) or completed.exit_code
        if code == 0:
            raise EngineError("output-error", {"command": command})
        raise EngineError("command-failed", {"command": command, "code": code})

    def read_variable(self, name: str, timeout: float) -> str:
        """fastboot getvar의 답. 값이 표준 오류로 나오므로 두 출력을 함께 돌려준다."""
        self._job.command(f"fastboot getvar {name}")
        executable = self._scanner.tool_for(self.device)
        completed = self._job.context.uncancelled().runner.run(
            executable, ("-s", self.device.serial, "getvar", name), timeout
        )
        answer = "\n".join((completed.stdout, completed.stderr))
        self._job.output(answer)
        return answer

    def query(self, arguments: tuple[str, ...], timeout: float) -> str | None:
        """기기를 바꾸지 않는 셸 명령의 출력. 취소를 받았어도 읽고, 읽지 못했으면 None이다."""
        try:
            completed = DeviceScanner(self._job.context.uncancelled()).shell(self.device, arguments, timeout)
        except (EngineError, ToolTimeout):
            return None
        return completed.stdout if completed.exit_code == 0 else None

    def skip(self, task: Task, key: str) -> dict:
        """할 필요가 없는 단계. 이유를 로그에 남기고 건너뛴 항목을 돌려준다."""
        self._job.check(key)
        self._job.skip(task.step_id, task.name_key, task.kind, **task.args)
        return jobs.item(task.step_id, task.name_key, jobs.SKIPPED, **task.args)

    def fail_check(self, key: str, **args: object) -> None:
        """기록하기 전의 검사에서 찾은 문제."""
        self._job.check(key, jobs.ERROR, **args)

    def is_connected(self) -> bool:
        """명령을 보낼 때의 연결이 그대로인지. 취소를 받았어도 확인한다."""
        try:
            found = DeviceScanner(self._job.context.uncancelled()).scan(strict=False)
        except (EngineError, ToolTimeout):
            return False
        return any(device.is_same_connection(self.device) for device in found)

    def reconnect(self, context: Context, seconds: float) -> bool:
        """같은 기기가 ADB로 보일 때까지 기다린다. 다시 연결되면 그 연결을 쓴다. seconds가 0이면 제한이 없다."""
        limited = context.with_control(connection.patient(context.control, seconds))
        try:
            while True:
                try:
                    found = DeviceScanner(limited).find_adb(self.device.serial).target
                except (EngineError, ToolTimeout):
                    found = None
                if found:
                    self.device = replace(self.device, state=found.state, transport=found.transport)
                    return True
                limited.control.wait(_INTERVAL)
        except TimedOut:
            return False

    def require_connection(self) -> None:
        """명령이 실패했을 때 부른다. 연결이 끊겼으면 device-lost다."""
        if not self.is_connected():
            self._job.lost_verdict()
            raise EngineError("device-lost")

    def send(self, task: Task) -> tuple[dict, EngineError | None]:
        """
        단계 하나를 실행한다. 결과의 항목과 실패한 이유를 돌려준다. 이어서 할 명령이 남은 채로 중지하면 항목은
        failed이고 실패한 이유는 없다.
        """
        problem = unverified = None
        with self._job.step(task.step_id, task.name_key, **task.args) as step:
            try:
                problem = task.find_problem()
                if problem:
                    self._job.check("common.file.missing", jobs.ERROR)
                else:
                    if task.has_progress:
                        self._job.progress(task.step_id, None)
                    self.call(task)
                    for following in task.then:
                        if self._job.stop_requested:
                            step.status = jobs.FAILED
                            break
                        self.call(following)
                    else:
                        unverified = task.verify()
                    if unverified == "not-applied":
                        raise EngineError(unverified)
                    if unverified:
                        step.status = jobs.UNKNOWN
            except ToolTimeout:
                problem = EngineError("timeout")
            except EngineError as error:
                problem = error
            if problem:
                step.status = jobs.UNKNOWN if problem.reason in jobs.UNKNOWN_REASONS else jobs.FAILED
            if step.status in task.verdicts:
                level = jobs.OK if step.status == jobs.DONE else jobs.ERROR
                self._job.verdict(task.verdicts[step.status], level, **task.args)
        args = dict(task.args)
        if problem:
            args |= {name: problem.details[name] for name in _ITEM_DETAILS.get(problem.reason, ())}
        reason = problem.reason if problem else unverified
        return jobs.item(task.step_id, task.name_key, step.status, reason, **args), problem

    def send_all(self, tasks: Sequence[Task], counts: bool = False, stops_on_failure: bool = False) -> Outcome:
        """
        같은 종류의 항목을 차례로 실행한다. 하나가 실패해도 stops_on_failure가 아니면 다음 항목을 이어서 하고,
        적용됐는지 알 수 없으면 남은 항목을 하지 않는다. counts이면 끝난 항목의 수를 진행률로 알린다.
        """
        items: list[dict] = []
        problems: list[EngineError] = []
        is_stopped = is_over = False
        for number, task in enumerate(tasks, 1):
            is_stopped = is_stopped or (not is_over and self._job.stop_requested)
            if is_stopped or is_over:
                self._job.skip(task.step_id, task.name_key, **task.args)
                items.append(jobs.item(task.step_id, task.name_key, jobs.SKIPPED, **task.args))
                continue
            item, problem = self.send(task)
            items.append(item)
            if problem:
                problems.append(problem)
            is_over = item["status"] == jobs.UNKNOWN or (stops_on_failure and problem is not None)
            if counts and not is_over:
                self._job.progress(task.step_id, number / len(tasks), number, len(tasks))
        return conclude(jobs.exit_code(items, is_stopped), items, problems)


def conclude(code: Exit, items: list[dict], problems: Sequence[EngineError]) -> Outcome:
    """이유는 적용됐는지 알 수 없게 된 것을 먼저 알리고, 없으면 처음 실패한 것이다."""
    outcome = Outcome(code, items=items)
    if problems and code in (Exit.FAILED, Exit.PARTIAL):
        problem = next((found for found in problems if found.reason in jobs.UNKNOWN_REASONS), problems[0])
        outcome.reason, outcome.args = problem.reason, problem.details
    return outcome


def run_steps(job: jobs.Job, planned: Sequence[Task], work: Callable[[list[dict]], Outcome]) -> Outcome:
    """
    종류가 다른 단계를 차례로 실행하는 work의 결과. work는 끝낸 항목을 받은 목록에 더한다. 어떻게 끝나든 planned
    가운데 실행하지 않은 단계는 건너뜀으로 넣는다.
    """
    items: list[dict] = []
    outcome = job.context.attempt(lambda: work(items))
    outcome.items = items
    finished = {item["id"] for item in items}
    for task in planned:
        if task.step_id not in finished:
            job.skip(task.step_id, task.name_key, task.kind, **task.args)
            items.append(jobs.item(task.step_id, task.name_key, jobs.SKIPPED, **task.args))
    return outcome


def find(
    context: Context, modes: tuple[str, ...] = (ADB,), serial: str | None = None
) -> tuple[DeviceScanner, Device]:
    """serial이 없으면 --serial의 기기를 찾는다."""
    scanner = DeviceScanner(context)
    if modes != (ADB,):
        scanner.require_fastboot()
    wanted = serial or context.options.get("--serial")
    found = choose(scanner.scan(strict=False), modes, wanted, connectable_modes(context, modes))
    return scanner, scanner.describe(found.require())


def _find_to_change(
    context: Context, modes: tuple[str, ...], serial: str | None = None
) -> tuple[DeviceScanner, Device]:
    try:
        return find(context, modes, serial)
    except ToolTimeout:
        # 아직 아무 명령도 보내지 않았으므로 적용 여부를 모른다는 timeout을 쓰지 않는다.
        raise EngineError("command-failed", {"command": "adb devices"}) from None


def run(
    context: Context,
    body: Callable[[DeviceTool, jobs.Job], Outcome],
    make_plan: Callable[[DeviceScanner, Device], Plan],
    show_plan: Callable[[Context, Outcome], None],
    *,
    modes: tuple[str, ...] = (ADB,),
    inputs: dict | None = None,
    lock: tuple[str, ...] = (locks.DEVICE,),
) -> Outcome:
    """대상 기기를 정하고 실행 확인, 잠금, 작업 기록을 거쳐 body를 실행한다."""
    scanner, device = _find_to_change(context, modes)

    def start(job: jobs.Job) -> Outcome:
        if "--yes" in context.options:
            return body(DeviceTool(job, scanner, device), job)
        # 답을 기다리는 동안 연결이 바뀌었을 수 있다. 승인한 기기와 모드가 아니면 실행하지 않는다.
        return body(DeviceTool(job, *_find_to_change(context, (device.mode,), device.serial)), job)

    return jobs.run(
        context,
        start,
        plan=lambda _: make_plan(scanner, device).to_outcome(),
        show_plan=show_plan,
        lock=lock,
        device=device,
        inputs=inputs,
    )


def run_batch(
    context: Context,
    body: Callable[[jobs.Job, Device], Outcome],
    make_plan: Callable[[Device], Plan],
    show_plan: Callable[[Context, Outcome], None],
    *,
    inputs: dict,
    lock: tuple[str, ...] = (locks.DEVICE,),
) -> Outcome:
    """
    ADB 기기에 실행하는 묶음 명령. body는 recheck로 시작해야 한다. 시리얼을 받았으면 기기가 바뀐 것도 재확인의
    실패로 알리므로 보이지 않아도 시작한다.
    """
    serial = context.options.get("--serial")
    try:
        device = _find_to_change(context, (ADB,))[1]
    except EngineError as error:
        if not serial or "--yes" not in context.options or error.reason == "tool-missing":
            raise
        device = Device(serial, ADB, OFFLINE)
    return jobs.run(
        context,
        lambda job: body(job, device),
        plan=lambda _: make_plan(device).to_outcome(),
        show_plan=show_plan,
        lock=lock,
        device=device,
        inputs=inputs,
    )


def recheck(
    job: jobs.Job, serial: str, mode: str, check: Callable[[DeviceTool], None] = lambda tool: None
) -> DeviceTool:
    """기록하기 직전에 시리얼과 모드를 다시 본다. check는 같은 단계에서 이어서 할 검사다."""
    with job.step("recheck", "common.step.recheck", jobs.READ):
        # 앞서 읽은 모드를 쓰지 않는다.
        scanner = DeviceScanner(job.context)
        try:
            found = scanner.scan(strict=mode != ADB)
        except ToolTimeout:
            command = "adb devices" if mode == ADB else "fastboot devices"
            raise EngineError("command-failed", {"command": command}) from None
        device = next((item for item in found if item.serial == serial), None)
        if device is None and found:
            raise EngineError("recheck", data={"mismatch": "serial"})
        if device is None or device.state == OFFLINE:
            raise EngineError("device-not-found")
        if device.mode != mode or not device.is_mode_known:
            raise EngineError("recheck", data={"mismatch": "mode"})
        if device.state == UNAUTHORIZED:
            raise EngineError("unauthorized")
        if device.state == NO_DRIVER:
            raise EngineError("driver-missing")
        tool = DeviceTool(job, scanner, scanner.describe(device))
        check(tool)
        return tool
