"""
앱이 닫힌 뒤 프로그램 파일을 새 버전으로 바꾸는 프로세스(docs/gui-planning.md '프로그램 업데이트').

실행 중인 cli\\를 바꿔야 하므로 data\\update\\runner\\에 복사한 엔진이 실행한다. apply.json에 적힌 일만 한다.
파일은 이름만 바꿔 옮기고, 하나라도 옮기지 못하면 모두 되돌린다. 도중에 끊겨도 어느 파일까지 옮겼는지 폴더에 남으므로
다시 실행하면 이어서 한다. data를 다른 앱 폴더로 복사했을 수 있어, 먼저 제자리의 파일이 준비할 때의 것인지 확인한다.
"""

from __future__ import annotations

import itertools
import os
import shutil
import subprocess
import sys
import time
import traceback
from collections.abc import Callable, Iterable, Iterator
from dataclasses import dataclass
from pathlib import Path

from . import enginelog, files, locks, winapi
from .contract import EngineError, Exit
from .patches import extended, is_safe
from .paths import AppFolder
from .redact import Redactor

# 엔진을 이 프로세스로 실행하는 숨은 인수.
ARGUMENT = "--apply-update"
# 마치지 않은 교체를 이어서 하려고 앱이 실행했다. 끝나면 앱을 다시 실행한다.
RESTART = "--restart"

# data\update\ 안의 이름.
NEW = "new"
OLD = "old"
RUNNER = "runner"
PLAN = "apply.json"
# 배포한 파일의 목록. AppFolder.release와 같은 파일이다.
LIST = "bin/release.json"

# 앱을 다시 시작할 때 알리는 결과.
DONE = "done"
FAILED = "failed"
IN_USE = "inuse"
# 바꾸지도 되돌리지도 못한 파일이 남았다. 앱을 다시 실행하면 이어서 한다.
INCOMPLETE = "incomplete"

# 앱과 엔진이 끝나기를 기다리는 시간.
CLOSE_LIMIT = 60.0
# 백신처럼 파일을 잠깐 붙잡는 프로그램을 기다리는 시간.
MOVE_LIMIT = 10.0

_POLL = 0.2
# 기다리는 동안 앱이 업데이트를 그만두었다.
_DISCARDED = "discarded"
# 이 앱 폴더에서 준비한 교체가 아니다.
_FOREIGN = "foreign"
_CREATE_BREAKAWAY_FROM_JOB = 0x01000000


@dataclass
class Plan:
    version: str
    restarts: bool
    # 경로마다 바꾸기 전과 바꾼 뒤의 SHA-256. 새로 생기는 파일은 앞이 None이다.
    changed: dict[str, tuple[str | None, str]]
    # 새 버전에 없어 지울 파일과 그 SHA-256.
    removed: dict[str, str]
    # changed 가운데 바꾸기 전에 data\\replaced\\에 복사해 둘 사용자의 파일.
    kept: list[str]
    is_reverting: bool = False


def write_plan(folder: AppFolder, plan: Plan) -> None:
    files.write_json(
        extended(folder.update) / PLAN,
        {
            "formatVersion": files.FORMAT_VERSION,
            "version": plan.version,
            "restarts": plan.restarts,
            "changed": plan.changed,
            "removed": plan.removed,
            "kept": plan.kept,
            "isReverting": plan.is_reverting,
        },
    )


def read_plan(folder: AppFolder) -> Plan | None:
    """마치지 않은 교체. 앱 폴더 밖이나 data를 가리키면 받지 않는다."""
    try:
        content = files.read_json(extended(folder.update) / PLAN)
    except files.Unreadable:
        return None
    if content is None:
        return None
    try:
        plan = Plan(
            str(content["version"]),
            content["restarts"] is True,
            {path: (before, after) for path, (before, after) in content["changed"].items()},
            dict(content["removed"]),
            list(content["kept"]),
            content["isReverting"] is True,
        )
        is_valid = (
            _are_app_paths(plan.changed) and _are_app_paths(plan.removed) and set(plan.kept) <= plan.changed.keys()
        )
    except (KeyError, TypeError, ValueError, AttributeError):
        return None
    return plan if is_valid else None


def _are_app_paths(paths: Iterable[str]) -> bool:
    # 두 버전의 폴더 이름이 대소문자만 다를 수 있으므로 목록마다 따로 본다.
    names: dict[str, str] = {}
    return all(is_safe(path, names) and path.split("/")[0].casefold() != "data" for path in paths)


def set_restarts(folder: AppFolder, restarts: bool) -> None:
    """남아 있던 교체를 이어서 할 때 앱을 다시 시작할지 새로 정한다."""
    if (plan := read_plan(folder)) is not None and plan.restarts != restarts:
        plan.restarts = restarts
        write_plan(folder, plan)


def has_started(folder: AppFolder) -> bool:
    """앱 폴더의 파일을 바꾸다 말았다."""
    return read_plan(folder) is not None and (extended(folder.update) / OLD).exists()


def has_runner(folder: AppFolder) -> bool:
    return (folder.update / RUNNER / folder.cli.name).is_file()


def start(folder: AppFolder) -> None:
    """이 엔진이 끝나면 파일을 바꾸도록 복사한 엔진을 창 없이 실행한다."""
    command = [str(folder.update / RUNNER / folder.cli.name), ARGUMENT]
    try:
        _launch(command, _CREATE_BREAKAWAY_FROM_JOB)
    except PermissionError:
        # 부른 프로그램의 작업(Job)에서 나갈 수 없다. 그 프로그램을 닫으면 함께 끝날 수 있지만 다음에 이어서 한다.
        _launch(command)


def _launch(command: list[str], flags: int = 0) -> None:
    quiet = subprocess.DEVNULL
    subprocess.Popen(
        command,
        stdin=quiet,
        stdout=quiet,
        stderr=quiet,
        cwd=winapi.system_folder(),
        creationflags=subprocess.CREATE_NO_WINDOW | flags,
    )


def is_app_running(folder: AppFolder) -> bool:
    return bool(_find_running(folder, (folder.executable,)))


def _find_running(folder: AppFolder, executables: tuple[Path, ...]) -> list[int]:
    """이 앱 폴더의 실행 파일로 실행 중인 다른 프로세스."""
    names = {path.name.casefold() for path in executables}
    found = []
    for pid, _, name in winapi.processes():
        if pid == os.getpid() or name.casefold() not in names:
            continue
        path = winapi.process_path(pid)
        # 드라이브 문자와 네트워크 경로처럼 같은 파일의 경로가 달라 보일 수 있다.
        if path and any(_is_same(path, executable) for executable in executables):
            found.append(pid)
    return found


def _is_same(path: str, executable: Path) -> bool:
    try:
        return os.path.samefile(path, executable)
    except OSError:
        return os.path.normcase(path) == os.path.normcase(executable)


def serve() -> int:
    """복사한 엔진(data\\update\\runner\\)의 진입점."""
    # data가 링크일 수 있으므로 링크를 풀지 않는다.
    folder = AppFolder(Path(os.path.abspath(sys.executable)).parents[3])
    try:
        # 다른 엔진이 바꾸는 중이면 기다린다. 사용자가 그사이 앱을 실행했을 때다.
        with files.file_lock(folder.update / "runner.lock", 2 * CLOSE_LIMIT):
            finish(folder, restarts=RESTART in sys.argv[2:])
    except OSError:
        return 1
    return 0


def finish(
    folder: AppFolder, launch: Callable[[list[str]], None] = _launch, restarts: bool = False
) -> str | None:
    """apply.json의 일을 마치고 결과를 돌려준다. 할 일이 없으면 None이다."""
    plan = read_plan(folder)
    if plan is None:
        if restarts:
            # 읽을 수 없는 apply.json이 남아 있어도 앱이 다시 이 엔진을 실행하지 않게 인수를 붙인다.
            _restart(folder, "none", launch)
        return None
    detail: dict = {"version": plan.version}
    try:
        status = _apply(folder)
    except Exception:
        detail["error"] = traceback.format_exc()
        if has_started(folder):
            # 되돌리지도 못했다. apply.json이 남아 있으므로 앱을 다음에 시작할 때 이어서 한다.
            status = INCOMPLETE
        else:
            status = FAILED
            _clean(folder)
    if status == _DISCARDED:
        return None
    _log(folder, status, detail)
    # 업데이트를 그만두고 앱을 계속 쓰고 있으면 다시 실행하지 않는다.
    if (plan.restarts or restarts) and not is_app_running(folder):
        _restart(folder, "none" if status == _FOREIGN else status, launch)
    return status


def _restart(folder: AppFolder, status: str, launch: Callable[[list[str]], None]) -> None:
    try:
        launch([str(folder.executable), f"--update={status}"])
    except OSError:
        pass


def _apply(folder: AppFolder) -> str:
    until = time.monotonic() + CLOSE_LIMIT
    while True:
        # 앱이 apply.json을 지워 그만두거나 다시 준비했을 수 있다.
        if read_plan(folder) is None:
            return _DISCARDED
        if not _find_running(folder, (folder.executable, folder.cli)):
            try:
                with locks.hold(folder, locks.UPDATE, "update install"):
                    plan = read_plan(folder)
                    return _replace(folder, plan) if plan else _DISCARDED
            except EngineError:
                # 그사이 다른 작업이 시작됐다.
                pass
        if time.monotonic() >= until:
            return _give_up(folder)
        time.sleep(_POLL)


def _give_up(folder: AppFolder) -> str:
    """앱이 닫히지 않았다. 이미 바꾸던 중이면 남겨 두고 다음에 이어서 한다."""
    if has_started(folder):
        return INCOMPLETE
    _clean(folder)
    return IN_USE


def _find_problem(folder: AppFolder, plan: Plan) -> str | None:
    """
    배포 목록이 이 교체의 것이 아니면 다른 앱 폴더이거나 사용자가 새로 푼 폴더이므로 _FOREIGN, 새 파일이 없어졌거나
    이전 파일로 돌아가 있으면 되돌려야 하므로 FAILED다. 그사이 사용자가 고친 파일은 plan.kept에 더한다.
    """
    problem = None
    # 목록은 마지막에 바꾸므로 먼저 본다.
    for path in (LIST, *(path for path in plan.changed if path != LIST)):
        before, after = plan.changed[path]
        target, old, new = _places(folder, path)
        has_new = new.is_file()
        is_lost = not has_new and not old.is_file() and before is not None
        try:
            found = _checksum(target)
        except OSError:
            # 다른 프로그램이 잡고 있다. 목록이면 어느 앱 폴더인지 알 수 없으므로 아무것도 바꾸지 않는다.
            if path == LIST:
                raise
            # 새 파일이 있으면 옮길 때 다시 시도하고, 안 되면 되돌린다.
            if is_lost:
                problem = FAILED
            continue
        if found == (before if has_new else after) or (found is None and has_new):
            continue
        if not has_new and found in (None, before):
            problem = FAILED
        elif path == LIST:
            return _FOREIGN
        elif is_lost:
            # 바꾸기 전에 사용자가 고쳤고 새 파일이 없어졌다.
            problem = FAILED
        elif path not in plan.kept:
            plan.kept.append(path)
    return problem


def _replace(folder: AppFolder, plan: Plan) -> str:
    problem = _find_problem(folder, plan)
    if problem == _FOREIGN:
        _clean(folder)
        return _FOREIGN
    # 이전 파일이 없어졌으면 되돌릴 수 없으므로 새 파일로 마친다.
    if not (plan.is_reverting or problem) or not _can_revert(folder, plan):
        if problem:
            raise FileNotFoundError("new and previous files are missing")
        try:
            _advance(folder, plan)
        except OSError:
            if not _can_revert(folder, plan):
                raise
        else:
            _clean(folder)
            return DONE
    if not plan.is_reverting:
        plan.is_reverting = True
        write_plan(folder, plan)
    _revert(folder, plan)
    _clean(folder)
    return FAILED


def _advance(folder: AppFolder, plan: Plan) -> None:
    """새 파일로 바꾼다. 여러 번 해도 결과가 같다."""
    for path in plan.kept:
        _save(folder, plan, path)
    # 이 폴더가 있으면 바꾸기 시작한 것이다.
    (extended(folder.update) / OLD).mkdir(exist_ok=True)
    for path, checksum in plan.removed.items():
        # 준비한 뒤에 사용자가 고쳤으면 남긴다.
        target, old, _ = _places(folder, path)
        if old.is_file() or _checksum(target) == checksum:
            _move_out(folder, plan, path)
    # 폴더가 같은 이름의 파일로 바뀌었을 수 있다.
    _remove_empty(folder, plan.removed)
    for path in plan.changed:
        target, _, new = _places(folder, path)
        # 새 파일이 없으면 지난번에 이미 옮겼다.
        if new.is_file():
            _move_out(folder, plan, path)
            _save(folder, plan, path)
            _make_way(folder, plan, path)
            _move(new, target)
    _require(folder, plan.changed)


def _revert(folder: AppFolder, plan: Plan) -> None:
    """이전 파일로 되돌린다. 여러 번 해도 결과가 같다."""
    for path in reversed(plan.changed):
        target, old, new = _places(folder, path)
        # 새 파일을 먼저 돌려놓아야 되돌리다 멈췄을 때 제자리의 파일이 어느 쪽인지 안다.
        if target.is_file() and not new.is_file() and (plan.changed[path][0] is None or old.is_file()):
            _save(folder, plan, path)
            _move(target, new)
        _restore(folder, plan, path)
    # 파일이 같은 이름의 폴더로 바뀌었을 수 있다.
    _remove_empty(folder, plan.changed)
    for path in plan.removed:
        _restore(folder, plan, path)
    _require(folder, [*(path for path, (before, _) in plan.changed.items() if before is not None), *plan.removed])


def _can_revert(folder: AppFolder, plan: Plan) -> bool:
    """옮겨 둔 이전 파일이 모두 있다. 백신이 격리하거나 사용자가 지웠을 수 있다."""
    for path, (before, after) in plan.changed.items():
        target, old, new = _places(folder, path)
        if before is None or old.is_file():
            continue
        if not target.is_file() or (not new.is_file() and _checksum(target) == after):
            return False
    return all(old.is_file() or target.is_file() for target, old, _ in (_places(folder, path) for path in plan.removed))


def _require(folder: AppFolder, paths: Iterable[str]) -> None:
    """옮긴 파일을 백신이 바로 격리했을 수 있다."""
    for path in paths:
        target, _, _ = _places(folder, path)
        if not target.is_file():
            raise FileNotFoundError(str(target))


def _checksum(path: Path) -> str | None:
    return files.retry(lambda: files.checksum(path), MOVE_LIMIT)


def _places(folder: AppFolder, path: str) -> tuple[Path, Path, Path]:
    """제자리, 이전 파일을 둘 곳, 새 파일이 있는 곳."""
    update = extended(folder.update)
    return extended(folder.root) / path, update / OLD / path, update / NEW / path


def _save(folder: AppFolder, plan: Plan, path: str) -> None:
    """제자리의 파일이 사용자가 고치거나 추가한 것이면 data\\replaced\\에 복사해 둔다. 옮기거나 덮어쓰기 직전마다 본다."""
    target, old, _ = _places(folder, path)
    found = _checksum(target)
    before, after = plan.changed[path] if path in plan.changed else (plan.removed[path], None)
    if found in (None, after) or (found == before and (path not in plan.kept or old.is_file())):
        return
    copy = _find_free(folder, plan, path, found)
    if copy is None:
        return
    copy.parent.mkdir(parents=True, exist_ok=True)
    try:
        files.retry(lambda: _copy(target, copy), MOVE_LIMIT)
    except OSError:
        copy.unlink(missing_ok=True)
        raise


def _copy(source: Path, target: Path) -> None:
    with open(source, "rb") as reader, open(target, "wb") as writer:
        shutil.copyfileobj(reader, writer)
        files.flush(writer)


def _find_free(folder: AppFolder, plan: Plan, path: str, checksum: str | None = None) -> Path | None:
    """data\\replaced\\ 안의 빈 이름. 앞서 남긴 파일은 덮어쓰지 않고 번호를 붙인다. 같은 내용이 이미 있으면 None이다."""
    *parents, name = path.split("/")
    parent = extended(folder.replaced) / plan.version
    for part in parents:
        # 폴더가 될 이름의 파일을 앞서 남겼을 수 있다.
        parent = next(copy for copy in _numbered(parent / part) if not copy.is_file())
    for copy in _numbered(parent / name):
        if not copy.exists():
            return copy
        if checksum is not None and files.checksum(copy) == checksum:
            return None


def _numbered(path: Path) -> Iterator[Path]:
    yield path
    for number in itertools.count(2):
        yield path.with_name(f"{path.stem} ({number}){path.suffix}")


def _move_out(folder: AppFolder, plan: Plan, path: str) -> None:
    target, old, _ = _places(folder, path)
    if target.is_file() and not old.is_file():
        _save(folder, plan, path)
        # 사용자가 추가한 파일의 이름이 이전 버전에서는 폴더나 파일이었으면 복사본만 남긴다.
        names = {*old.parents} - {*(extended(folder.update) / OLD).parents}
        if not old.is_dir() and not any(name.is_file() for name in names):
            _move(target, old)


def _restore(folder: AppFolder, plan: Plan, path: str) -> None:
    target, old, _ = _places(folder, path)
    if old.is_file():
        _save(folder, plan, path)
        _make_way(folder, plan, path)
        _move(old, target)


def _make_way(folder: AppFolder, plan: Plan, path: str) -> None:
    """파일을 옮길 자리에 사용자가 만든 폴더가 있거나 상위 폴더의 이름으로 만든 파일이 있으면 data\\replaced\\로 옮긴다."""
    parts = path.split("/")
    for count in range(1, len(parts) + 1):
        name = "/".join(parts[:count])
        target = extended(folder.root) / name
        if target.is_dir() if count == len(parts) else target.is_file():
            _move(target, _find_free(folder, plan, name))


def _move(source: Path, target: Path) -> None:
    target.parent.mkdir(parents=True, exist_ok=True)
    files.retry(lambda: os.replace(source, target), MOVE_LIMIT)


def _clean(folder: AppFolder) -> None:
    """apply.json을 먼저 지워야 다시 시작한 앱이 끝난 일을 이어서 하지 않는다. 실행 중인 runner는 앱이 지운다."""
    update = extended(folder.update)
    files.remove(update / PLAN, MOVE_LIMIT)
    for name in (OLD, NEW):
        files.remove_tree(update / name)
    for archive in update.glob("*.zip"):
        try:
            archive.unlink()
        except OSError:
            pass


def _remove_empty(folder: AppFolder, paths: Iterable[str]) -> None:
    root = extended(folder.root)
    for path in paths:
        for parent in (root / path).parents:
            if parent == root:
                break
            try:
                parent.rmdir()
            except OSError:
                break


def _log(folder: AppFolder, status: str, detail: dict) -> None:
    code = Exit.DONE if status == DONE else Exit.FAILED
    result = {
        "command": "update apply",
        "exitCode": int(code),
        "reason": None if status == DONE else status,
        "historyId": None,
    }
    enginelog.write(folder, Redactor(), result, detail)
