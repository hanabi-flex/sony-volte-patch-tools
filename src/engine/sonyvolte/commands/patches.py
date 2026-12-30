from __future__ import annotations

from functools import partial
from pathlib import Path

from .. import files, jobs, locks, patches
from ..context import Context
from ..contract import EngineError, Exit, Outcome
from ..control import Control, TimedOut
from ..github import GitHub, checked_format
from ..patches import (
    DAMAGED,
    MISMATCH,
    MISSING,
    NONE,
    STABLE,
    Blob,
    CacheStatus,
    PatchCache,
    Target,
    channel_of,
    list_tags,
)
from ..steps import read_step
from ..table import write_table
from . import plan

DOWNLOAD = "download"
VERIFY = "verify"

CLEAR_TIMEOUT = 120.0

_PARALLEL_FILES = 8


def list_versions(context: Context) -> Outcome:
    repository = context.settings["patches.repository"]
    try:
        with checked_format():
            tags = list_tags(GitHub(context.control, repository), context.options.get("--channel", STABLE))
    except TimedOut:
        # 앱은 시간 초과도 연결할 수 없는 것으로 보고 저장된 프로필을 쓴다(V01-01 설계서).
        raise EngineError("network", {"cause": "timeout"}) from None
    return Outcome(data={"tags": tags})


def status(context: Context) -> Outcome:
    try:
        found = PatchCache(context.folder, context.control).status()
    except OSError as error:
        raise EngineError("command-failed", {"command": "patches status", "code": error.winerror}) from error
    return _status_outcome(found)


def _status_outcome(found: CacheStatus) -> Outcome:
    return Outcome(
        data={
            "tag": found.tag,
            "displayVersion": found.version,
            "commit": found.commit,
            "updatedAt": found.updated_at,
            "integrity": found.integrity,
            # 네트워크를 쓰지 않는 명령이라 연결 상태를 모른다. 앱은 patches list의 network로 정한다.
            "offline": False,
            "cacheCommits": found.commits,
            "cacheBytes": found.size,
            "bandsetSame": found.bandset_same,
        }
    )


def verify(context: Context) -> Outcome:
    options = context.options
    with read_step(context, VERIFY, "common.step.profile.verify") as step:
        try:
            found = PatchCache(context.folder, context.control).verify(
                options["--carrier"], int(options["--sim"]), options.get("--commit")
            )
        except OSError as error:
            raise EngineError("command-failed", {"command": "patches verify", "code": error.winerror}) from error
        reason = {MISMATCH: "integrity", MISSING: "cache-missing"}.get(found.state)
        if reason:
            step.status = "failed"
    data = {"state": found.state, "commit": found.commit, "files": list(found.files)}
    return Outcome(Exit.FAILED if reason else Exit.DONE, reason, data=data)


def show_list(context: Context, outcome: Outcome) -> None:
    text, tags = context.strings, outcome.data["tags"]
    if not tags:
        context.output.line(text("cli.patches.empty"))
        return
    header = tuple(text(f"cli.patches.{name}") for name in ("tag", "version", "commit", "time"))
    rows = [(tag["tag"], tag["displayVersion"], tag["commit"], text.date_time(tag["commitTime"])) for tag in tags]
    write_table(context.output, [header, *rows])


def show_status(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    if data["integrity"] == NONE:
        context.output.line(text("cli.patches.nocache"))
        return
    unknown = text("common.profile.unknown")
    rows = [
        (text("common.profile.current"), _version(context, data, unknown)),
        (text("cli.patches.tag"), data["tag"] or unknown),
        (text("cli.patches.commit"), data["commit"] or unknown),
        (text("common.profile.updated"), text.date_time(data["updatedAt"]) if data["updatedAt"] else unknown),
    ]
    write_table(context.output, rows)


def show_verify(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    state = {MISMATCH: "failed", MISSING: "missing"}.get(data["state"], "ok")
    context.output.line(f"{text('efs.confirm.verify')}: {text(f'efs.confirm.verify.{state}')}")
    for path in data["files"]:
        context.output.line(f"  {path}")


def _version(context: Context, data: dict, unknown: str) -> str:
    key = "common.profile.damaged" if data["integrity"] == DAMAGED else "common.profile.version"
    channel = context.strings(f"common.profile.channel.{channel_of(data['tag'])}") if data["tag"] else unknown
    return context.strings(key, version=data["displayVersion"] or unknown, channel=channel)


def update(context: Context) -> Outcome:
    return jobs.run(
        context,
        partial(_update, context),
        plan=plan.update_patches,
        show_plan=plan.show,
        lock=(locks.PATCHES,),
        inputs={"repository": context.settings["patches.repository"]},
    )


def _update(context: Context, job: jobs.Job) -> Outcome:
    options, control = context.options, context.control
    repository = context.settings["patches.repository"]
    github, cache = GitHub(control, repository), PatchCache(context.folder, control)
    with checked_format():
        target = patches.find_target(github, options.get("--tag"), options.get("--expect-commit"))
    source = " · ".join((repository.rpartition("/")[2], target.tag, target.commit[:7]))
    job.add_inputs(tag=target.tag, commit=target.commit, source=source)
    try:
        with files.workspace(patches.extended(context.folder.work)) as work:
            received, wanted = None, {}
            if not cache.holds(target.commit):
                received = work / target.commit
                with job.step(DOWNLOAD, "common.step.profile.download", jobs.READ):
                    wanted = _download(job, github, target.commit, received / "files")
            with job.step(VERIFY, "common.step.profile.verify", jobs.READ):
                if received:
                    _verify_received(job, received, repository, target, wanted)
                    if not cache.is_whole(received):
                        raise EngineError("integrity")
                control.check()
                cache.use(target, received)
        # 캐시를 바꾼 뒤에는 취소를 받았어도 완료다.
        return _status_outcome(PatchCache(context.folder, Control()).status())
    except OSError as error:
        raise EngineError("save-failed") from error


def _download(job: jobs.Job, github: GitHub, commit: str, folder: Path) -> dict[str, Blob]:
    """커밋의 파일을 folder에 저장하고 트리에 적힌 목록을 돌려준다."""
    control = job.context.control
    with checked_format():
        tree = github.tree(commit)
        wanted, unusable = patches.stored_files(tree)
    if unusable:
        raise _mismatch(job, unusable)
    # ZIP에는 맨 위 폴더도 항목으로 들어 있다.
    total = len(tree) + 1
    content = github.archive(commit, lambda count: job.progress(DOWNLOAD, min(count / total, 1.0)))
    with checked_format():
        found = patches.read_archive(content, wanted)
    missing = [path for path in wanted if path not in found]
    for start in range(0, len(missing), _PARALLEL_FILES):
        done = len(wanted) - len(missing) + start
        job.progress(DOWNLOAD, done / len(wanted), done, len(wanted))
        paths = missing[start : start + _PARALLEL_FILES]
        contents = control.run_all([partial(github.raw_content, commit, path) for path in paths])
        found |= {path: content for path, content in zip(paths, contents) if content is not None}
    job.progress(DOWNLOAD, 1.0, len(wanted), len(wanted))
    for path, content in found.items():
        control.check()
        target = folder / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(content)
    return wanted


def _verify_received(job: jobs.Job, folder: Path, repository: str, target: Target, wanted: dict[str, Blob]) -> None:
    """받은 커밋 폴더를 트리와 대조하고 목록 파일을 쓴다."""
    entries, wrong = patches.check_files(folder / "files", wanted, job.context.control)
    if wrong:
        raise _mismatch(job, wrong)
    patches.write_manifest(folder, repository, target, entries)


def _mismatch(job: jobs.Job, lines: list[str]) -> EngineError:
    """저장소와 다른 파일을 작업 기록에 남긴다."""
    for line in lines:
        job.output(line, jobs.ERROR)
    return EngineError("integrity")


def clear_cache(context: Context) -> Outcome:
    return jobs.run(
        context,
        partial(_clear, context),
        plan=plan.clear_patches,
        show_plan=plan.show,
        lock=(locks.PATCHES,),
        records=False,
    )


def _clear(context: Context, job: jobs.Job) -> Outcome:
    try:
        PatchCache(context.folder, context.control).clear(job.idle_limit(CLEAR_TIMEOUT))
    except TimeoutError:
        raise EngineError("timeout") from None
    except OSError as error:
        raise EngineError("command-failed", {"command": context.command, "code": error.winerror}) from error
    return Outcome()
