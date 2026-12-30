from __future__ import annotations

import os
import re
from collections.abc import Callable
from pathlib import Path

from .. import packages, tools
from ..context import Context
from ..contract import EngineError, Outcome
from ..device_work import DeviceTool, Task, find, run
from ..plans import Plan, device_target
from ..process import Completed
from ..table import write_table
from . import plan

_FAILURE = re.compile(r"\[((?:INSTALL|DELETE)_[A-Z0-9_]+)\b")
_REFUSED = re.compile(r"^\s*(?:adb: .*)?Failure\b", re.MULTILINE)

# 명령과 제한 시간(초). bg-dexopt-job은 끝날 때까지 결과를 출력하지 않는다.
_OPTIMIZE = {
    "bg-dexopt-job": (("bg-dexopt-job",), 3600.0),
    "compile": (("compile", "-m", "everything", "-f", "-a"), 600.0),
}
_JOB_FAILED = re.compile(r"^\s*(?:Failure\b|Job cancelled\b|Job encountered a fatal error\b)", re.MULTILINE)
# Android 14부터 앱마다 한 줄씩 '[패키지] Success'나 '[패키지] Failure'를 출력하고 종료 코드는 항상 0이다.
_APP_RESULT = re.compile(r"^\s*\[[\w.]+\] (Success|Failure)\b", re.MULTILINE)

# Android 13까지는 '1/250: 패키지'를 출력하고, 하나라도 실패하면 마지막에 실패한 앱을 적고 1로 끝난다.
_APP_COUNT = re.compile(r"^\s*\d+/(\d+): ", re.MULTILINE)
_NOT_COMPILED = re.compile(
    r"^\s*Failure: (?:package (\S+) could not be compiled|the following packages could not be compiled: (.+))",
    re.MULTILINE,
)
# 이 앱의 정보를 읽지 못하면 Android는 다른 앱도 최적화하지 않고 바로 끝낸다.
_UNREADABLE_APP = re.compile(r"^\s*Error: Unable to get package ([A-Za-z][\w.]*)\s*$", re.ASCII | re.MULTILINE)
_DUMP_TIMEOUT = 20.0
# 보관 처리된 앱의 dumpsys package 출력. 1 VIII(Android 16)은 이름을 'ArchiveActivityInfo { title = 이름, …'으로
# 쓴다. 형식이 다르면 보관 여부와 이름을 모르는 것으로 둔다.
_ARCHIVED = re.compile(r"\barchiveTime=(?!0\b|null\b)\S")
_ARCHIVED_TITLE = re.compile(r"(?<![A-Za-z])title *= *([^\n]+)")
_MAX_TITLE = 100


def install(context: Context) -> Outcome:
    return _run(
        context,
        _install_tasks(context),
        counts=True,
        inputs={"file": ", ".join(path.name for path in context.options["--file"])},
    )


def uninstall(context: Context) -> Outcome:
    return _run(context, _uninstall_tasks(context), inputs={"package": context.options["--package"]})


def optimize(context: Context) -> Outcome:
    return _run(context, _optimize_tasks(context))


def plan_install(context: Context) -> Outcome:
    return _plan(context, _install_tasks(context))


def plan_uninstall(context: Context) -> Outcome:
    return _plan(context, _uninstall_tasks(context))


def plan_optimize(context: Context) -> Outcome:
    return _plan(context, _optimize_tasks(context))


def _run(context: Context, tasks: list[Task], counts: bool = False, inputs: dict | None = None) -> Outcome:
    return run(
        context,
        lambda tool, _: tool.send_all(tasks, counts=counts),
        lambda _, device: Plan(commands=[task.shown for task in tasks], targets=[device_target(device)]),
        plan.show,
        inputs=inputs,
    )


def _plan(context: Context, tasks: list[Task]) -> Outcome:
    device = find(context)[1]
    return Plan(commands=[task.shown for task in tasks], targets=[device_target(device)]).to_outcome()


def _find_failure(output: str) -> str | None:
    match = _FAILURE.search(output)
    return match[1] if match else None


def _is_changed(completed: Completed) -> bool:
    """오래된 adb는 설치하지 못해도 0으로 끝난다."""
    return completed.exit_code == 0 and not _REFUSED.search(completed.stdout)


def _install_tasks(context: Context) -> list[Task]:
    magisk = tools.locate("magisk", context.settings, context.folder).path

    def check(path: Path) -> EngineError | None:
        if tools.exists(path):
            return None
        # 앱에 든 파일이 없으면 locate는 다른 이름을 돌려주므로 폴더로도 확인한다.
        parents = (magisk, context.folder.util / path.name)
        is_ours = any(os.path.normcase(path) == os.path.normcase(os.path.abspath(ours)) for ours in parents)
        return EngineError("tool-missing" if is_ours else "file-missing", {"name": path.name})

    # 파일이 여럿이면 끝난 수를 알린다.
    has_progress = len(context.options["--file"]) == 1
    return [
        install_task(f"apk{number}", path, path.name, lambda path=path: check(path), has_progress)
        for number, path in enumerate(context.options["--file"], 1)
    ]


def install_task(
    step_id: str, path: Path, name: str, find_problem: Callable[[], EngineError | None], has_progress: bool = False
) -> Task:
    """이미 설치된 앱은 데이터를 유지하며 바꾼다."""
    return Task(
        step_id,
        "common.step.install",
        ("install", str(path)),
        f'adb install "{path.name}"',
        args={"name": name},
        counts_io=True,
        has_progress=has_progress,
        find_problem=find_problem,
        is_done=_is_changed,
        find_code=_find_failure,
        is_error=lambda line: _find_failure(line) is not None,
    )


def _uninstall_tasks(context: Context) -> list[Task]:
    package = context.options["--package"]
    return [
        Task(
            "remove",
            "common.step.remove",
            ("uninstall", package),
            f"adb uninstall {package}",
            args={"name": package},
            is_done=_is_changed,
            find_code=_find_failure,
            is_error=lambda line: _find_failure(line) is not None,
        )
    ]


def _optimize_tasks(context: Context) -> list[Task]:
    return [
        Task(
            step_id,
            "common.step.optimize",
            ("shell", "cmd", "package", *arguments),
            " ".join(("adb shell cmd package", *arguments)),
            args={"current": number, "total": len(_OPTIMIZE)},
            limit=limit,
            is_done=_is_optimized,
            explain=_explain_unreadable_app,
            is_error=lambda line: bool(_JOB_FAILED.search(line)) and not _NOT_COMPILED.search(line),
        )
        for number, (step_id, (arguments, limit)) in enumerate(_OPTIMIZE.items(), 1)
    ]


def _explain_unreadable_app(tool: DeviceTool, output: str) -> EngineError | None:
    """최적화를 막은 앱. 보관 처리된 앱이면 사용자가 복원하거나 지울 수 있다."""
    match = _UNREADABLE_APP.search(output)
    if not match:
        return None
    package = match[1]
    is_archived, name = _read_archive(tool.query(("dumpsys", "package", package), _DUMP_TIMEOUT) or "")
    return EngineError("app-archived" if is_archived else "app-unreadable", {"package": package, "name": name})


def _read_archive(dump: str) -> tuple[bool, str | None]:
    """보관 처리된 앱인지와 그 앱의 이름."""
    archived = _ARCHIVED.search(dump)
    if not archived:
        return False, None
    title = _ARCHIVED_TITLE.search(dump, archived.end())
    # 한 줄에 여러 값을 함께 쓰는 형식이면 다음 값의 앞까지다.
    name = re.split(r",\s*\w+ *=|[}\]]\s*$", title[1])[0].strip() if title else ""
    is_name = name and name != "null" and len(name) <= _MAX_TITLE and name.isprintable()
    return True, name if is_name else None


def _is_optimized(completed: Completed) -> bool:
    """최적화하지 못하는 앱이 섞여 있는 것은 실패가 아니다. 하나도 못했을 때만 실패로 본다."""
    if total := _APP_COUNT.search(completed.stdout):
        if failed := _NOT_COMPILED.search(completed.stdout):
            return len((failed[1] or failed[2]).split(",")) < int(total[1])
    if completed.exit_code != 0 or _JOB_FAILED.search(completed.stdout):
        return False
    results = set(_APP_RESULT.findall(completed.stdout))
    return results != {"Failure"}


def status(context: Context) -> Outcome:
    scanner, device = find(context)
    found = packages.query(scanner, device, context.options["--package"])
    return Outcome(data={"installed": found.is_installed, "version": found.version})


def show_status(context: Context, outcome: Outcome) -> None:
    data = outcome.data
    state = context.strings(f"tools.shizuku.app.{'installed' if data['installed'] else 'missing'}")
    write_table(context.output, [(context.options["--package"], state, data["version"] or "")])
