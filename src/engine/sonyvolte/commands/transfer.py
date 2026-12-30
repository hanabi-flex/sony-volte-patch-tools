from __future__ import annotations

import os
import re
import shlex
from pathlib import Path, PurePosixPath, PureWindowsPath

from .. import files, jobs, tools
from ..context import Context
from ..contract import EngineError, Exit, Outcome, invalid_args, output_exists
from ..device_work import DeviceTool, Task, find, run
from ..devices import DeviceScanner
from ..plans import Plan, device_target
from . import plan

DEFAULT_FOLDER = "/sdcard/Download"

_QUERY_TIMEOUT = 20.0
_NOT_WINDOWS_NAME = re.compile(r'[<>:"\\|?*]|[. ]$')


def push(context: Context) -> Outcome:
    task = _push_task(context)

    return run(
        context,
        lambda tool, _: tool.send_all([task]),
        lambda _, device: Plan(commands=[task.shown], targets=[device_target(device)]),
        plan.show,
        inputs={"file": context.options["--file"].name, "path": _folder(context)},
    )


def plan_push(context: Context) -> Outcome:
    task = _push_task(context)
    return Plan(commands=[task.shown], targets=[device_target(find(context)[1])]).to_outcome()


def _folder(context: Context) -> str:
    return context.options.get("--to", DEFAULT_FOLDER)


def _push_task(context: Context) -> Task:
    source, folder = context.options["--file"], _folder(context)
    if not tools.exists(source):
        raise EngineError("file-missing", {"name": source.name}, Exit.INPUT_ERROR)
    return Task(
        "push",
        "common.step.push",
        # 폴더만 넘기면 없는 폴더의 이름으로 파일을 만든다.
        ("push", str(source), f"{folder}/{source.name}"),
        f'adb push "{source.name}" "{folder}"',
        counts_io=True,
        has_progress=True,
    )


def pull(context: Context) -> Outcome:
    source, output = _pull_paths(context)
    overwrites = "--overwrite" in context.options
    if not overwrites and os.path.lexists(output):
        raise output_exists(output.name)
    scanner, device = find(context)

    def receive(job: jobs.Job) -> Outcome:
        with job.step("pull", "common.step.push", jobs.READ):
            job.progress("pull", None)
            tool = DeviceTool(job, scanner, device)
            return Outcome(data=_receive(job, scanner, tool, source, output, overwrites))

    return jobs.run(context, receive, device=device, inputs={"file": output.name, "path": source})


def plan_pull(context: Context) -> Outcome:
    source, output = _pull_paths(context)
    return Plan(
        commands=[_pull_command(source, output)],
        targets=[device_target(find(context)[1])],
        outputs=[{"path": str(output), "exists": os.path.lexists(output)}],
    ).to_outcome()


def _pull_paths(context: Context) -> tuple[str, Path]:
    source = context.options["--from"]
    name = PurePosixPath(source).name
    if source == "/sdcard" or _NOT_WINDOWS_NAME.search(name) or PureWindowsPath(name).is_reserved():
        raise invalid_args("--from")
    return source, context.options["--to"] / name


def _pull_command(source: str, output: Path) -> str:
    return f'adb pull "{source}" "{output.name}"'


def _receive(
    job: jobs.Job, scanner: DeviceScanner, tool: DeviceTool, source: str, output: Path, overwrites: bool
) -> dict:
    # 폴더를 주면 안의 파일을 모두 가져오므로 먼저 파일인지 본다.
    test = f"[ -f {shlex.quote(source)} ] && echo file || echo none"
    answer = scanner.shell(tool.device, (test,), _QUERY_TIMEOUT)
    if answer.stdout.strip() == "none":
        raise EngineError("file-missing", {"name": output.name})
    if answer.stdout.strip() != "file":
        tool.require_connection()
        raise EngineError("command-failed", {"command": "adb shell", "code": answer.exit_code})
    context = job.context
    try:
        with files.workspace(context.folder.work) as folder:
            received = folder / "file"
            task = Task(
                "pull",
                "common.step.push",
                ("pull", source, str(received)),
                _pull_command(source, output),
                counts_io=True,
            )
            tool.call(task, can_cancel=True)
            digest, size = files.save_as(received, output, overwrites, context.control)
    except files.AlreadyExists:
        raise output_exists(output.name) from None
    except OSError as error:
        raise EngineError("save-failed", {"name": output.name}) from error
    return {"path": str(output), "sha256": digest, "bytes": size}


def show_pulled(context: Context, outcome: Outcome) -> None:
    context.output.line(context.strings("common.status.done"))
    context.output.line(outcome.data["path"])
