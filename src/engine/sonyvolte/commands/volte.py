from __future__ import annotations

import dataclasses

from .. import device_work, jobs, plans
from ..context import Context
from ..contract import Exit, Outcome
from ..device_work import DeviceTool, Task, recheck, run_steps
from ..devices import ADB, MODE_LABELS, Device
from ..diag import DiagPort
from ..su import Root
from . import plan
from .device import SYSTEM, reboot_task, wait_restarted

_STEP = "common.step.volte"
_LIMIT = 30.0
_RECONNECT_LIMIT = 180.0

_CLOSE = Task("close", "common.step.diag.close", (), "")
_WAIT = Task("wait", "common.step.wait", (), "", {"mode": MODE_LABELS[ADB]}, jobs.READ)


def enable(context: Context) -> Outcome:
    """설정만 적용한다."""

    def work(tool: DeviceTool, job: jobs.Job, items: list[dict]) -> Outcome:
        Root(job, tool).wait()
        return _apply(tool, job, items)

    return device_work.run(
        context,
        lambda tool, job: run_steps(job, [_task()], lambda items: work(tool, job, items)),
        lambda _, device: plans.volte(device, closes_diag=False, reboot_after=False),
        plan.show,
        inputs={"reboot": False},
    )


def run_volte(context: Context) -> Outcome:
    """진단 포트 설정을 되돌리고, VoLTE 설정을 적용하고, 재부팅해 다시 연결되기를 기다린다."""
    options = context.options
    closes, reboots = "--close-diag" in options, "--reboot-after" in options

    def body(job: jobs.Job, device: Device) -> Outcome:
        planned = [*([_CLOSE] if closes else []), _task(), *([reboot_task(device, SYSTEM), _WAIT] if reboots else [])]
        reset: list[str | None] = [None]

        def work(items: list[dict]) -> Outcome:
            tool = recheck(job, device.serial, ADB)
            root = Root(job, tool)
            if "--wait-root" in options:
                root.wait(options["--wait-root"])
            else:
                root.require()
            if closes:
                diag = DiagPort(job, tool, root)
                items.append(diag.close())
                reset[0] = diag.reset
            if job.stop_requested:
                return Outcome(Exit.CANCELLED)
            outcome = _apply(tool, job, items)
            if outcome.exit_code != Exit.DONE or not reboots:
                return outcome
            return _reboot(tool, job, items, options.get("--reconnect-timeout", _RECONNECT_LIMIT))

        outcome = run_steps(job, planned, work)
        outcome.data["diagReset"] = reset[0]
        if reset[0]:
            job.add_values(diagReset=reset[0])
        return outcome

    return device_work.run_batch(
        context,
        body,
        lambda device: plans.volte(device, closes, reboots),
        plan.show,
        inputs={"reboot": reboots},
    )


def _task() -> Task:
    first, *others = (
        Task(
            "volte",
            _STEP,
            ("shell", *arguments),
            plans.shell(arguments),
            limit=_LIMIT,
            needs_root=True,
        )
        for arguments in plans.VOLTE
    )
    return dataclasses.replace(first, then=tuple(others))


def _apply(tool: DeviceTool, job: jobs.Job, items: list[dict]) -> Outcome:
    if job.stop_requested:
        return Outcome(Exit.CANCELLED)
    item, problem = tool.send(_task())
    items.append(item)
    if problem:
        return Outcome(Exit.FAILED, problem.reason, problem.details)
    # 설정 네 개를 모두 적용하기 전에 중지했다.
    return Outcome(Exit.DONE if item["status"] == jobs.DONE else Exit.CANCELLED)


def _reboot(tool: DeviceTool, job: jobs.Job, items: list[dict], seconds: float) -> Outcome:
    if job.stop_requested:
        return Outcome(Exit.CANCELLED)
    for run in (
        lambda: tool.send(reboot_task(tool.device, SYSTEM)),
        lambda: wait_restarted(job, tool.device, ADB, seconds),
    ):
        item, problem = run()
        items.append(item)
        if problem:
            return Outcome(Exit.PARTIAL, problem.reason, problem.details)
        if item["status"] == jobs.SKIPPED:
            return Outcome(Exit.CANCELLED)
    return Outcome()
