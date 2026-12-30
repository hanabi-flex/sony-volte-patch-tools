from __future__ import annotations

import re
from collections.abc import Callable

from .. import device_work, fastboot_work, images, jobs, plans, stock, tools
from ..context import Context
from ..contract import EngineError, Exit, Outcome
from ..device_work import DeviceTool, Task, run_steps
from ..devices import FASTBOOTD, Device
from ..history import STEP_FLASH, UNROOT
from ..process import Completed, ToolTimeout
from . import plan
from .device import SYSTEM, reboot_task

_VERDICTS = {
    jobs.DONE: "common.flash.log.ok",
    jobs.FAILED: "common.flash.log.failed",
    jobs.UNKNOWN: "common.flash.log.unknown",
}

_LIMIT = 300.0
_QUERY_LIMIT = 5.0

_FAILED = re.compile(r"^\s*(?:FAILED\b|error:|fastboot: error)|\bFAILED \(", re.IGNORECASE)
_SLOTTED = re.compile(r"_[ab]$")


def run_flash(context: Context) -> Outcome:
    """기기가 Fastboot 모드로 연결되기를 기다렸다가 파일과 파티션을 확인하고 기록한다."""
    options = context.options
    path, names = options["--file"], _partitions(context)
    expected = options["--expect-sha256"]

    def tasks(device: Device) -> list[Task]:
        reboots = [reboot_task(device, SYSTEM)] if "--reboot-after" in options else []
        return [*(_task(name, path.name, "") for name in names), *reboots]

    def work(session: fastboot_work.Session, items: list[dict]) -> Outcome:
        try:
            with images.hold(path, context.control) as (image, target):
                if image.sha256 != expected:
                    raise _changed()
                tool = session.connect(items, lambda tool: _check_partitions(tool, names, image.size))
                outcome = _send(context, tool, names, path.name, target, items)
                if outcome.exit_code != Exit.DONE:
                    return outcome
                if options.get("--task") == UNROOT and set(options.get("--slots", ())) == {"a", "b"}:
                    stock.save_unrooted(context, tool.device.serial, options["--partition"], session.build)
                    items.append(session.leave_to_user("unrootcheck", "common.step.unrootcheck"))
                return session.finish(tool, items)
        except EngineError as error:
            raise _changed() if error.reason == "file-missing" else error

    return fastboot_work.run(
        context,
        FASTBOOTD,
        lambda device: plan.flash_plan(context, device),
        plan.show,
        planned=tasks,
        work=work,
        inputs=_inputs(context, expected),
    )


def flash(context: Context) -> Outcome:
    """이미 Fastboot 모드인 기기에 기록한다."""
    path, names = context.options["--file"], _partitions(context)
    if not tools.exists(path):
        raise EngineError("file-missing", {"name": path.name}, Exit.INPUT_ERROR)

    def work(tool: DeviceTool, job: jobs.Job, items: list[dict]) -> Outcome:
        with images.hold(path, context.control) as (image, target):
            job.add_inputs(sha256=image.sha256)
            with job.step("recheck", "common.step.recheck", jobs.READ):
                _check_partitions(tool, names, image.size)
            return _send(context, tool, names, path.name, target, items)

    return device_work.run(
        context,
        lambda tool, job: run_steps(
            job, [_task(name, path.name, "") for name in names], lambda items: work(tool, job, items)
        ),
        lambda _, device: plans.flash(device, names, path.name, reboot_after=False),
        plan.show,
        modes=(FASTBOOTD,),
        inputs=_inputs(context),
    )


def _partitions(context: Context) -> list[str]:
    return plans.flash_targets(context.options["--partition"], context.options.get("--slots", ()))


def _inputs(context: Context, sha256: str | None = None) -> dict:
    options = context.options
    inputs = {
        "partition": ", ".join(options["--partition"]),
        "slots": list(options.get("--slots", ())),
        "file": options["--file"].name,
    }
    return inputs | ({"sha256": sha256} if sha256 else {})


def _changed() -> EngineError:
    return EngineError("recheck", data={"mismatch": "file"})


def _task(name: str, file_name: str, target: str, **more: object) -> Task:
    return Task(
        name,
        STEP_FLASH,
        ("flash", name, target),
        plans.flash_command(name, file_name),
        args={"partition": name},
        limit=_LIMIT,
        is_done=_is_done,
        is_error=lambda line: bool(_FAILED.search(line)),
        verdicts=_VERDICTS,
        **more,
    )


def _is_done(completed: Completed) -> bool:
    return completed.exit_code == 0 and not any(_FAILED.search(line) for line in completed.stdout.splitlines())


def _send(
    context: Context, tool: DeviceTool, names: list[str], file_name: str, target: str, items: list[dict]
) -> Outcome:
    def note(name: str) -> Callable[[], None]:
        # 도중에 실패해도 앞서 한 언루팅의 기록이 남지 않게 기록하기 직전에 고친다.
        return lambda: stock.note_write(context, tool.device.serial, name)

    tasks = [_task(name, file_name, target, find_problem=note(name)) for name in names]
    outcome = tool.send_all(tasks, counts=True, stops_on_failure=True)
    items += outcome.items
    return outcome


def _check_partitions(tool: DeviceTool, names: list[str], size: int) -> None:
    """기기에 없거나 파일보다 작거나 정보를 읽지 못한 파티션이 있으면 아무것도 기록하지 않는다."""
    wrong = []
    for name in names:
        capacity = _size_of(tool, name)
        if capacity is None or capacity < size:
            wrong.append(name)
    if wrong:
        tool.fail_check("common.flash.error.partition", partition=", ".join(wrong))
        raise EngineError("partition-check", {"partition": ", ".join(wrong)})


def _size_of(tool: DeviceTool, name: str) -> int | None:
    size = _hex_variable(tool, name)
    if size is not None or _SLOTTED.search(name):
        return size
    # 슬롯을 붙이지 않은 이름은 fastboot가 지금 쓰는 슬롯에 기록한다.
    slot = re.search(r"^current-slot:\s*_?([ab])\s*$", _read(tool, "current-slot"), re.MULTILINE)
    return _hex_variable(tool, f"{name}_{slot[1]}") if slot else None


def _hex_variable(tool: DeviceTool, name: str) -> int | None:
    answer = _read(tool, f"partition-size:{name}")
    found = re.search(rf"^partition-size:{name}:\s*(?:0x)?([0-9a-f]+)\s*$", answer, re.IGNORECASE | re.MULTILINE)
    return int(found[1], 16) if found else None


def _read(tool: DeviceTool, name: str) -> str:
    try:
        return tool.read_variable(name, _QUERY_LIMIT)
    except (EngineError, ToolTimeout):
        return ""
