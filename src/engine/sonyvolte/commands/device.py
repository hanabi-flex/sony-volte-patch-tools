from __future__ import annotations

import re
from collections.abc import Callable
from dataclasses import replace

from .. import jobs
from ..connection import Restart, Waiter
from ..context import Context
from ..contract import EngineError, Exit, Outcome, invalid_args
from ..control import Cancelled
from ..device_work import DeviceTool, Task, conclude, find, run
from ..devices import ADB, BOOTLOADER, FASTBOOTD, MODE_LABELS, NO_DRIVER, RECOVERY, Device, DeviceScanner
from ..driver_connection import DriverConnector, DriverProblem
from ..plans import Plan, device_target
from ..process import ToolTimeout
from . import plan

SYSTEM = "system"
FASTBOOT = "fastboot"

# --to의 값과 재부팅한 뒤의 연결 모드. 그 밖의 값은 어떤 모드로 연결될지 알 수 없다.
_MODES = {SYSTEM: ADB, "bootloader": BOOTLOADER, FASTBOOT: FASTBOOTD, "recovery": RECOVERY}
_ANY_MODE = (ADB, RECOVERY, BOOTLOADER, FASTBOOTD)
_FASTBOOT_MODES = (BOOTLOADER, FASTBOOTD)

_LIMIT = 30.0
# 드라이버가 없는 기기에 재부팅 명령을 보내기 전에 기다리는 시간. 시험이 짧게 바꾼다.
_driver_limit = 60.0

_ACCEPTED = re.compile(r"\bOKAY\b")


def reboot(context: Context) -> Outcome:
    target = _target(context)
    return run(
        context,
        lambda tool, job: _reboot(tool, job, target),
        lambda _, device: _plan(device, target),
        plan.show,
        modes=_ANY_MODE,
        inputs={"target": target},
    )


def plan_reboot(context: Context) -> Outcome:
    target = _target(context)
    return _plan(find(context, _ANY_MODE)[1], target).to_outcome()


def _target(context: Context) -> str:
    target = context.options["--to"]
    if "--wait" in context.options and target not in _MODES:
        raise invalid_args("--wait")
    return target


def _plan(device: Device, target: str) -> Plan:
    return Plan(commands=[reboot_task(device, target).shown], targets=[device_target(device)], needs_reboot=True)


def reboot_task(device: Device, target: str) -> Task:
    """그 기기를 target으로 재부팅하는 명령. target은 형식을 검사한 값이다."""
    uses_fastboot = device.mode in _FASTBOOT_MODES
    arguments = ("reboot",) if target == SYSTEM else ("reboot", target)
    is_known = target in _MODES
    return Task(
        "reboot",
        f"common.step.reboot.{target if is_known else 'custom'}",
        arguments,
        " ".join(("fastboot" if uses_fastboot else "adb", *arguments)),
        args={} if is_known else {"target": target},
        limit=_LIMIT,
        # 이 명령은 보낸 뒤에 다시 연결될 때까지 기다린다. 그 대기의 실패는 재부팅의 실패가 아니다.
        is_accepted=lambda output: uses_fastboot and target == FASTBOOT and bool(_ACCEPTED.search(output)),
    )


def _reboot(tool: DeviceTool, job: jobs.Job, target: str) -> Outcome:
    options = job.context.options
    if tool.device.state == NO_DRIVER:
        connected = []

        def connect() -> Outcome:
            connected.append(_connect_driver(tool.device, job))
            return Outcome()

        failed = job.context.attempt(connect)
        if not connected:
            task = reboot_task(tool.device, target)
            job.skip(task.step_id, task.name_key, **task.args)
            failed.items = [jobs.item(task.step_id, task.name_key, jobs.SKIPPED, **task.args)]
            if "--wait" in options:
                failed.items.append(_skip_wait(job, _MODES[target]))
            return failed
        tool = connected[0]
    outcome = tool.send_all([reboot_task(tool.device, target)])
    if "--wait" not in options:
        return outcome
    if outcome.exit_code != Exit.DONE:
        outcome.items.append(_skip_wait(job, _MODES[target]))
        return outcome
    # fastboot는 이미 Fastboot 모드인 기기를 재부팅하지 않고 끝낸다.
    stays = target == FASTBOOT and tool.device.mode == FASTBOOTD
    item, problem = wait_restarted(job, tool.device, _MODES[target], options["--wait"], stays)
    items = [*outcome.items, item]
    code = {jobs.DONE: Exit.DONE, jobs.SKIPPED: Exit.CANCELLED}.get(item["status"], Exit.PARTIAL)
    return conclude(code, items, [problem] if problem else [])


def _connect_driver(device: Device, job: jobs.Job) -> DeviceTool:
    """드라이버가 없으면 재부팅 명령을 보낼 수 없으므로 먼저 연결하고 fastboot에서 다시 찾는다."""
    context = job.context
    limited = context.with_control(context.control.limited(_driver_limit))
    with job.step("wait", "common.step.wait", jobs.READ, mode=MODE_LABELS[device.mode]):
        outcome = Waiter(
            limited,
            DeviceScanner(limited),
            # USB 번호로 정한 모드는 fastboot의 답과 다를 수 있다.
            _FASTBOOT_MODES,
            device.serial,
            retries=True,
            driverless=_FASTBOOT_MODES,
            driver=DriverConnector(context, job),
            log=_log_to(job),
        ).run()
        if outcome.exit_code != Exit.DONE:
            raise EngineError(outcome.reason or "device-not-found")
    found = outcome.data["device"]
    connected = replace(device, mode=found["mode"], state=found["state"], model_code=found["modelCode"])
    return DeviceTool(job, DeviceScanner(context), connected)


def _log_to(job: jobs.Job) -> Callable[[str, str], None]:
    return lambda line, text: job.command(text) if line == jobs.COMMAND else job.output(text)


def wait_restarted(
    job: jobs.Job, device: Device, mode: str, seconds: float, stays: bool = False
) -> tuple[dict, EngineError | None]:
    """
    device가 재부팅해 mode로 다시 연결되기를 기다린다. seconds가 0이면 제한이 없다. stays이면 앞의 연결이 끝나기를
    기다리지 않는다. 결과의 항목과 실패한 이유를 돌려준다.
    """
    if job.stop_requested:
        return _skip_wait(job, mode), None
    context = job.context.with_control(job.context.control.limited(seconds or None))
    problem, details = None, {}
    uses_fastboot = mode in _FASTBOOT_MODES
    try:
        with job.step("wait", "common.step.wait", jobs.READ, mode=MODE_LABELS[mode]) as step:
            waiter = Waiter(
                context,
                # 재부팅 전에 읽어 둔 모드를 쓰지 않는다.
                DeviceScanner(context),
                (mode,),
                device.serial,
                departure=None if stays else Restart(device),
                retries=True,
                driverless=(mode,) if uses_fastboot else (),
                driver=DriverConnector(job.context, job) if uses_fastboot else None,
                log=_log_to(job),
            )
            try:
                outcome = waiter.run()
            except DriverProblem as error:
                outcome, details = error.to_outcome(), error.details
            except (EngineError, ToolTimeout):
                outcome = Outcome(Exit.FAILED, "device-not-found")
            if outcome.exit_code != Exit.DONE:
                # 기록을 시작한 뒤이므로 --json에서 승인이 필요해도 실패로 둔다.
                reason = "unauthorized" if outcome.exit_code == Exit.ACTION_NEEDED else outcome.reason
                step.status, problem = jobs.FAILED, EngineError(reason or "device-not-found", details)
        status = step.status
    except Cancelled:
        status = jobs.SKIPPED
    item = jobs.item("wait", "common.step.wait", status, problem and problem.reason, mode=MODE_LABELS[mode])
    return item, problem


def _skip_wait(job: jobs.Job, mode: str) -> dict:
    job.skip("wait", "common.step.wait", jobs.READ, mode=MODE_LABELS[mode])
    return jobs.item("wait", "common.step.wait", jobs.SKIPPED, mode=MODE_LABELS[mode])
