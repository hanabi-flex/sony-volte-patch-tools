from __future__ import annotations

from .. import jobs, shizuku
from ..context import Context
from ..contract import EngineError, Outcome
from ..control import TimedOut
from ..device_work import DeviceTool, Task, find, run
from ..devices import Device, DeviceScanner
from ..plans import Plan, device_target
from ..process import ToolTimeout
from ..table import write_table
from . import plan

# 시작 명령은 서비스가 준비되기 전에 끝난다.
_START_CHECKS = 20
_CHECK_INTERVAL = 0.5


def status(context: Context) -> Outcome:
    return Outcome(data=shizuku.query(*find(context)).fields())


def show_status(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    app = text(f"tools.shizuku.app.{'installed' if data['installed'] else 'missing'}")
    service = text(f"tools.shizuku.service.{'running' if data['running'] else 'stopped'}")
    rows = [
        (text("tools.shizuku.app.label"), app, data["version"] or ""),
        (text("tools.shizuku.service.label"), service),
    ]
    write_table(context.output, rows)


def start(context: Context) -> Outcome:
    return run(context, _start, _plan, plan.show)


def plan_start(context: Context) -> Outcome:
    # 앱은 기기 없이도 명령어 상자를 채운다.
    try:
        return _plan(*find(context)).to_outcome()
    except (EngineError, ToolTimeout):
        return Plan(commands=[shizuku.command(shizuku.SCRIPT_START)]).to_outcome()


def _plan(scanner: DeviceScanner, device: Device) -> Plan:
    command = shizuku.command(shizuku.query(scanner, device).start)
    return Plan(commands=[command], targets=[device_target(device)])


def _start(tool: DeviceTool, job: jobs.Job) -> Outcome:
    with job.step("shizuku", "common.step.shizuku", jobs.READ):
        start_service(tool, job.context, find_service(tool, job.context), can_cancel=True)
    return Outcome(items=[jobs.item("shizuku", "common.step.shizuku", jobs.DONE)])


def find_service(tool: DeviceTool, context: Context) -> shizuku.State:
    """시작하기 전의 상태."""
    return _query(DeviceScanner(context), tool)


def start_service(
    tool: DeviceTool, context: Context, state: shizuku.State, *, limit: float = 0, can_cancel: bool = False
) -> None:
    """
    서비스를 시작하고 실행 중인지 확인한다. 기다리는 동안에는 context의 취소와 제한 시간을 따르고, limit은 시작 명령의
    제한 시간이다.
    """
    if not state.is_installed:
        raise EngineError("not-applied", {"cause": "missing"})
    task = Task(
        "shizuku", "common.step.shizuku", shizuku.arguments(state.start), shizuku.command(state.start), limit=limit
    )
    checks = _START_CHECKS
    try:
        tool.call(task, can_cancel=can_cancel)
    except EngineError as error:
        if error.reason != "command-failed":
            raise
        # 루트로 실행 중인 서비스는 끝낼 수 없어 명령이 실패하지만 서비스는 쓸 수 있다.
        checks = 1
    if not _is_started(context, tool, checks):
        raise EngineError("not-applied")


def _is_started(context: Context, tool: DeviceTool, checks: int) -> bool:
    scanner = DeviceScanner(context)
    try:
        for number in range(checks):
            if number:
                context.control.wait(_CHECK_INTERVAL)
            if _query(scanner, tool).is_running:
                return True
    except (TimedOut, ToolTimeout):
        # 시작 명령은 끝났으므로 서비스가 뜨지 않은 것이다.
        pass
    return False


def _query(scanner: DeviceScanner, tool: DeviceTool) -> shizuku.State:
    try:
        return shizuku.query(scanner, tool.device)
    except EngineError:
        tool.require_connection()
        raise


def show_started(context: Context, outcome: Outcome) -> None:
    context.output.line(context.strings("tools.shizuku.result.ok"))
