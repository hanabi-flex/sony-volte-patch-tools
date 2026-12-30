"""수동 업데이트용 펌웨어 폴더의 검사, 정리와 newflasher 준비(V05-01 '폴더 검사와 삭제 규칙')."""

from __future__ import annotations

import hashlib
import os
from collections.abc import Iterable, Iterator
from contextlib import suppress
from dataclasses import dataclass, replace
from fnmatch import fnmatchcase
from pathlib import Path

from . import tools, winapi
from .contract import EngineError, Exit, invalid_args
from .control import Control
from .paths import AppFolder
from .settings import Settings

OK = "ok"
NO_SIN = "nosin"
READ_ONLY = "readonly"
UNSAFE = "unsafe"

SIN = "*.sin"
MODEM = "modem*.sin"
DSP = "dsp*.sin"
TA = "*.ta"
USER_DATA = "userdata*.sin"
NEWFLASHER = "newflasher*"

KEEP_DATA = (TA, USER_DATA)
IMAGES = {"modem": MODEM, "dsp": DSP}

# newflasher가 기기별 트림 영역을 백업해 두는 폴더. 지우면 되돌릴 수 없다.
TA_DUMP = "tadump"

_SYSTEM_FOLDERS = (winapi.WINDOWS, winapi.PROGRAM_FILES, winapi.PROGRAM_FILES_X86, winapi.PROGRAM_FILES_X64)
_USER_FOLDERS = (
    winapi.PROFILE,
    winapi.DESKTOP,
    winapi.DOCUMENTS,
    winapi.DOWNLOADS,
    winapi.PICTURES,
    winapi.MUSIC,
    winapi.VIDEOS,
    winapi.ONEDRIVE,
    winapi.LOCAL_APP_DATA,
    winapi.ROAMING_APP_DATA,
    winapi.PUBLIC,
)
# 회사 계정의 OneDrive는 Windows의 기본 폴더 목록에 없다.
_ONEDRIVE_VARIABLES = ("OneDrive", "OneDriveCommercial", "OneDriveConsumer")


@dataclass(frozen=True)
class Item:
    """고른 폴더 안의 파일이나 폴더. 링크는 가리키는 곳이 아니라 링크 자체다."""

    path: str
    is_folder: bool
    is_link: bool
    size: int

    @property
    def name(self) -> str:
        return os.path.basename(self.path)

    @property
    def is_top(self) -> bool:
        return os.sep not in self.path

    def matches(self, pattern: str) -> bool:
        return not self.is_folder and fnmatchcase(self.name.lower(), pattern)


@dataclass(frozen=True)
class Inspection:
    check: str
    items: tuple[Item, ...] = ()
    has_ta_dump: bool = False
    # 링크를 모두 풀어 낸 실제 경로.
    root: str = ""

    def count(self, pattern: str) -> int:
        """바로 아래에 있는 파일의 수. 링크는 세지 않는다."""
        return sum(1 for item in self.items if item.is_top and not item.is_link and item.matches(pattern))


@dataclass(frozen=True)
class Deletion:
    item: Item
    pattern: str | None = None


@dataclass(frozen=True)
class Cleanup:
    root: str
    deletions: tuple[Deletion, ...]
    keeps: dict[str, int]

    @property
    def files(self) -> int:
        return sum(1 for deletion in self.deletions if not deletion.item.is_folder)

    @property
    def folders(self) -> int:
        return len(self.deletions) - self.files

    @property
    def digest(self) -> str:
        """--expect-plan과 비교하는 값. 한 줄에 상대 경로와 크기 하나씩이고 폴더의 크기는 '-'다."""
        lines = (
            f"{deletion.item.path}\t{'-' if deletion.item.is_folder else deletion.item.size}\n"
            for deletion in self.deletions
        )
        return hashlib.sha256("".join(lines).encode("utf-8", "surrogatepass")).hexdigest()

    def require(self, digest: str) -> None:
        """사용자가 확인한 목록과 같은지 본다."""
        if digest != self.digest:
            raise EngineError("plan-changed", exit_code=Exit.INPUT_ERROR)


def plan_from(options: dict, settings: Settings, folder: AppFolder, control: Control) -> Cleanup:
    """firmware prepare-update의 인수대로 지금 폴더를 검사해 만든 지울 목록."""
    keep_only = options.get("--keep-only", ())
    if keep_only and {"--keep-data", "--exclude"} & options.keys():
        raise invalid_args("--keep-only")
    if not {"--keep-data", "--exclude", "--keep-only", "--newflasher"} & options.keys():
        raise invalid_args("--keep-data")
    found = inspect(options["--folder"], folder, control)
    chosen = control.run_blocking(lambda: _find_chosen(found, settings, folder)) if keep_only else frozenset()
    return plan(
        found,
        keep_data="--keep-data" in options,
        exclude=options.get("--exclude", ()),
        keep_only=keep_only,
        chosen=chosen,
    )


def inspect(path: Path, folder: AppFolder, control: Control) -> Inspection:
    # 연결이 끊긴 네트워크 드라이브는 오래 멈출 수 있다.
    return control.run_blocking(lambda: _inspect(path, folder, control))


def plan(
    found: Inspection,
    *,
    keep_data: bool,
    exclude: tuple[str, ...],
    keep_only: tuple[str, ...],
    chosen: frozenset[str] = frozenset(),
) -> Cleanup:
    """
    검사를 마친 폴더에서 지울 항목. 파일이 먼저이고 폴더는 안쪽부터다. chosen은 모뎀 정리에서도 남길 newflasher zip의
    상대 경로다.
    """
    if found.check != OK:
        raise unusable(found.check)
    if keep_only:
        return _keep_only(found, keep_only, chosen)
    patterns = [*(KEEP_DATA if keep_data else ())] + [IMAGES[name] for name in IMAGES if name in exclude]
    deletions = tuple(
        Deletion(item, pattern)
        for pattern in patterns
        for item in found.items
        # 트림 영역 파일은 하위 폴더에도 있다. 나머지는 바로 아래만 본다.
        if item.matches(pattern) and (item.is_top or pattern == TA)
    )
    return Cleanup(found.root, deletions, {})


def _keep_only(found: Inspection, names: tuple[str, ...], chosen: frozenset[str]) -> Cleanup:
    if set(names) != IMAGES.keys():
        raise invalid_args("--keep-only")
    if not all(found.count(pattern) for pattern in IMAGES.values()):
        raise unusable("images")
    if found.has_ta_dump:
        # 지우지 않는 폴더라 나머지를 모두 지울 수 없다.
        raise unusable(TA_DUMP)
    keeps: dict[str, int] = {}
    deletions = []
    holders = {str(parent) for path in chosen for parent in Path(path).parents}
    for item in found.items:
        # 고른 zip이 이름으로 남는 파일이 아니면 상대 경로로 알린다.
        pattern = _kept_by(item) or (item.path if item.path in chosen else None)
        if pattern:
            keeps[pattern] = keeps.get(pattern, 0) + 1
        elif item.path not in holders:
            deletions.append(Deletion(item))
    files = [deletion for deletion in deletions if not deletion.item.is_folder]
    # 폴더는 비어야 지울 수 있으므로 깊은 것부터다.
    folders = sorted(
        (deletion for deletion in deletions if deletion.item.is_folder),
        key=lambda deletion: deletion.item.path.count(os.sep),
        reverse=True,
    )
    kept = {name: keeps.pop(name) for name in (MODEM, DSP, NEWFLASHER) if name in keeps}
    return Cleanup(found.root, (*files, *folders), kept | keeps)


def _find_chosen(found: Inspection, settings: Settings, folder: AppFolder) -> frozenset[str]:
    """
    폴더 안에 있는, 설정에서 고른 newflasher zip의 상대 경로. 링크를 거쳐 골랐으면 폴더 안의 링크와 가리키는 파일
    모두다.
    """
    if found.check != OK or not settings["tools.newflasher"]:
        return frozenset()
    chosen = tools.locate("newflasher", settings, folder).path
    identity = _identities([chosen])
    # 고른 경로에 있는 링크마다 그 링크가 실제로 놓인 곳을 구한다.
    paths = {_comparable(os.path.join(os.path.realpath(path.parent), path.name)) for path in [chosen, *chosen.parents]}
    paths.add(_comparable(os.path.realpath(chosen)))

    def is_chosen(item: Item) -> bool:
        path = os.path.join(found.root, item.path)
        if item.is_folder:
            return item.is_link and _comparable(path) in paths
        # 파일 번호를 알려 주지 않는 드라이브는 경로로만 비교한다.
        return _comparable(path) in paths or not identity.isdisjoint(_identities([path]))

    return frozenset(item.path for item in found.items if is_chosen(item))


def _kept_by(item: Item) -> str | None:
    if not item.is_top:
        return None
    if item.matches(NEWFLASHER):
        return NEWFLASHER
    if item.is_link:
        return None
    return next((pattern for pattern in IMAGES.values() if item.matches(pattern)), None)


def delete(root: str, item: Item) -> None:
    """
    목록에 있는 항목 하나를 영구 삭제한다. 실제 위치, 종류나 크기가 목록을 만들 때와 다르면 지우지 않고 OSError를
    낸다. 폴더는 비어 있어야 지워진다.
    """
    expected = winapi.extended_path(os.path.join(root, item.path))

    def is_same(opened: winapi.OpenedItem) -> bool:
        if os.path.normcase(opened.path) != os.path.normcase(expected) or opened.is_link != item.is_link:
            return False
        if item.is_link:
            return True
        return opened.is_folder == item.is_folder and (item.is_folder or opened.size == item.size)

    winapi.delete_if(expected, is_same)


def read_newflasher(settings: Settings, folder: AppFolder) -> bytes:
    """설정에서 고른 zip의 newflasher."""
    try:
        if not settings["tools.newflasher"]:
            raise tools.NotNewflasher
        return tools.read_newflasher(tools.locate("newflasher", settings, folder).path)
    except (tools.NotNewflasher, OSError):
        raise EngineError("tool-missing", {"name": tools.NEWFLASHER_NAME}) from None


def put_newflasher(content: bytes, root: str) -> None:
    """폴더에 newflasher.exe로 넣는다. 다른 버전이나 링크가 있으면 바꾼다."""
    if os.path.realpath(root, strict=True) != root:
        raise winapi.file_changed()
    target = Path(root, tools.NEWFLASHER_NAME)
    if tools.exists(target) and not _is_link(target) and target.read_bytes() == content:
        return
    temporary = target.with_name(f"{target.name}.{os.getpid()}.tmp")
    try:
        with open(temporary, "xb") as stream:
            stream.write(content)
        # 링크이면 가리키는 파일이 아니라 링크가 바뀐다.
        os.replace(temporary, target)
    finally:
        temporary.unlink(missing_ok=True)
    # 백신이 넣자마자 지우거나 막을 수 있다.
    if target.read_bytes() != content:
        raise winapi.file_changed()


def unusable(cause: str) -> EngineError:
    """cause는 검사 결과이거나 missing, read, images(modem과 dsp 가운데 없는 것이 있음), tadump다."""
    return EngineError("folder-unusable", {"cause": cause}, Exit.INPUT_ERROR)


def _inspect(path: Path, folder: AppFolder, control: Control) -> Inspection:
    try:
        if not os.path.isdir(path):
            raise unusable("missing")
        if _is_link(path) or _is_protected(str(path), folder):
            return Inspection(UNSAFE)
        real = os.path.realpath(path, strict=True)
        if _is_protected(real, folder):
            return Inspection(UNSAFE)
        items: list[Item] = []
        has_ta_dump = _walk(real, "", items, control)
        found = Inspection(OK, tuple(items), has_ta_dump, real)
        if not found.count(SIN):
            return replace(found, check=NO_SIN)
        return replace(found, check=READ_ONLY) if _is_read_only(real, found) else found
    except OSError as error:
        raise unusable("read") from error


def _walk(root: str, parent: str, items: list[Item], control: Control) -> bool:
    """parent 안의 항목을 items에 모으고 tadump 폴더가 있었는지 돌려준다. 그 폴더와 링크 안으로는 들어가지 않는다."""
    has_ta_dump = False
    with os.scandir(os.path.join(root, parent)) as scanned:
        entries = sorted(scanned, key=lambda entry: (entry.name.lower(), entry.name))
    for entry in entries:
        control.check()
        path = os.path.join(parent, entry.name)
        is_folder, is_link = entry.is_dir(), entry.is_symlink() or entry.is_junction()
        if is_folder and entry.name.lower() == TA_DUMP:
            has_ta_dump = True
            continue
        items.append(Item(path, is_folder, is_link, 0 if is_folder else entry.stat(follow_symlinks=False).st_size))
        if is_folder and not is_link:
            has_ta_dump |= _walk(root, path, items, control)
    return has_ta_dump


def _is_read_only(root: str, found: Inspection) -> bool:
    """시험 파일을 만들지 않고, 폴더에 파일을 더하고 펌웨어 파일을 지울 권한이 있는지 본다."""
    return winapi.is_denied(root, winapi.FILE_ADD_FILE) or any(
        winapi.is_denied(os.path.join(root, item.path), winapi.DELETE)
        for item in found.items
        if item.is_top and item.matches(SIN)
    )


def _is_link(path: Path) -> bool:
    normal = os.path.normpath(path)
    return os.path.islink(normal) or os.path.isjunction(normal)


def _is_protected(path: str, folder: AppFolder) -> bool:
    target = _comparable(path)
    if not os.path.splitroot(target)[2]:
        # 드라이브나 네트워크 공유의 최상위.
        return True
    system = [winapi.known_folder(folder_id) for folder_id in _SYSTEM_FOLDERS]
    users = [winapi.known_folder(folder_id) for folder_id in _USER_FOLDERS]
    users += [os.environ.get(name) for name in _ONEDRIVE_VARIABLES]
    app = str(folder.root)
    outer = list(_locations([*system, app]))
    # 다른 드라이브로 옮긴 문서 폴더를 품은 폴더도 함께 막는다.
    inner = list(_locations([*users, app]))
    if any(_contains(parent, target) for parent in outer) or any(_contains(target, child) for child in inner):
        return True
    # 같은 폴더도 네트워크 표기(\\localhost\C$ 등)로 고르면 경로가 다르므로 폴더 자체도 비교한다.
    return bool(
        _identities(outer) & _identities(_with_parents(target))
        or _identities([target]) & _identities(parent for child in inner for parent in _with_parents(child))
    )


def _with_parents(path: str) -> list[Path]:
    return [Path(path), *Path(path).parents]


def _identities(paths: Iterable[str | Path]) -> set[tuple[int, int]]:
    """폴더마다 볼륨과 파일 번호. 열 수 없거나 번호를 알려 주지 않는 폴더는 뺀다."""
    found = set()
    for path in set(paths):
        with suppress(OSError):
            status = os.stat(path)
            if status.st_ino:
                found.add((status.st_dev, status.st_ino))
    return found


def _locations(paths: list[str | None]) -> Iterator[str]:
    for path in paths:
        if path:
            yield _comparable(path)
            yield _comparable(os.path.realpath(path))


def _comparable(path: str) -> str:
    for prefix, plain in (("\\\\?\\UNC\\", "\\\\"), ("\\\\?\\", ""), ("\\\\.\\", "")):
        if path.upper().startswith(prefix):
            path = plain + path[len(prefix) :]
            break
    return os.path.normcase(os.path.abspath(path))


def _contains(parent: str, child: str) -> bool:
    return child == parent or child.startswith(parent.rstrip("\\") + "\\")
