from __future__ import annotations

from functools import partial

from .. import __version__, jobs, locks, updater
from .. import update as updates
from ..context import Context
from ..contract import EngineError, Outcome
from ..control import TimedOut
from ..github import GitHub
from ..plans import Plan
from ..table import write_table
from . import plan


def check(context: Context) -> Outcome:
    try:
        latest = _find_latest(context)
    except TimedOut:
        raise EngineError("network", {"cause": "timeout"}) from None
    return _outcome(context, latest)


def _find_latest(context: Context) -> updates.Release | None:
    repository = context.settings["app.repository"]
    return updates.find_latest(GitHub(context.control, repository), repository, __version__)


def _outcome(context: Context, latest: updates.Release | None, is_replacing: bool = False) -> Outcome:
    return Outcome(
        data={
            "current": __version__,
            "latest": latest.version if latest else None,
            "isAvailable": latest is not None and updates.is_newer(latest.version, __version__),
            "publishedAt": latest.published_at if latest else None,
            "url": latest.url if latest else None,
            "bytes": latest.size if latest else None,
            # 배포한 앱 폴더이고 받은 파일을 확인할 수 있다.
            "canInstall": latest is not None and latest.sha256 is not None and updates.can_install(context.folder),
            # 준비를 마쳤고, 이 명령이 끝나면 파일을 바꾼다.
            "isReplacing": is_replacing,
        }
    )


def _resumed(version: str) -> Outcome:
    """바꾸다 만 교체를 이어서 한다. 새 버전은 다시 찾지 않는다."""
    return Outcome(
        data={
            "current": __version__,
            "latest": version,
            "isAvailable": True,
            "publishedAt": None,
            "url": None,
            "bytes": None,
            "canInstall": True,
            "isReplacing": True,
        }
    )


def install(context: Context) -> Outcome:
    _require_installable(context)
    return jobs.run(
        context,
        partial(_install, context),
        plan=plan_install,
        show_plan=plan.show,
        lock=(locks.UPDATE,),
        records=False,
    )


def plan_install(context: Context) -> Outcome:
    _require_installable(context)
    if updater.has_started(context.folder):
        version = updater.read_plan(context.folder).version
    else:
        latest = _find_latest(context)
        version = latest.version if latest and updates.is_newer(latest.version, __version__) else None
    outcome = Plan(outputs=[{"path": str(context.folder.root), "exists": True}] if version else []).to_outcome()
    outcome.data["version"] = version
    return outcome


def _require_installable(context: Context) -> None:
    # 바꾸던 중에는 파일 목록이 없을 수 있다.
    if not updater.has_started(context.folder) and not updates.can_install(context.folder):
        raise EngineError("update-unsupported")
    if "--restart" not in context.options and updater.is_app_running(context.folder):
        raise EngineError("app-running")


def _install(context: Context, job: jobs.Job) -> Outcome:
    folder = context.folder
    restarts = "--restart" in context.options
    if updater.has_started(folder):
        version = updater.read_plan(folder).version
        _start(context, restarts, is_new=False)
        return _resumed(version)
    latest = _find_latest(context)
    if latest is None or not updates.is_newer(latest.version, __version__):
        return _outcome(context, latest)
    prepared = updater.read_plan(folder)
    if prepared is None or prepared.version != latest.version:
        try:
            github = GitHub(context.control, context.settings["app.repository"])
            updates.prepare(job, folder, github, latest, restarts)
        except OSError as error:
            raise EngineError("save-failed") from error
    _start(context, restarts, is_new=True)
    return _outcome(context, latest, is_replacing=True)


def _start(context: Context, restarts: bool, is_new: bool) -> None:
    folder = context.folder
    try:
        updater.set_restarts(folder, restarts)
        if not is_new and not updater.has_runner(folder):
            updates.copy_runner(folder)
    except OSError as error:
        raise EngineError("save-failed") from error
    try:
        updater.start(folder)
    except OSError as error:
        # 이미 바꾸던 중이면 되돌릴 파일이 있으므로 지우지 않는다.
        if is_new:
            updates.clear(folder)
        raise EngineError("command-failed", {"command": context.command, "code": error.winerror}) from error


def show(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    rows = [(text("common.profile.current"), data["current"])]
    if data["isAvailable"]:
        rows += [
            (text("home.update.latest"), data["latest"]),
        ]
        if data["url"]:
            rows.append((text("settings.about.changes"), data["url"]))
    write_table(context.output, rows)
    if data["isReplacing"]:
        context.output.line(text("cli.update.replacing"))
    elif not data["isAvailable"]:
        context.output.line(text("common.profile.status.uptodate"))
    elif not data["canInstall"]:
        context.output.line(text("settings.about.manual"))
