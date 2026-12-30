"""EFS 프로필의 채널 규칙, 표시 버전과 로컬 캐시(docs/gui-planning.md 'GitHub에서 VoLTE 패치 가져오기')."""

from __future__ import annotations

import errno
import hashlib
import os
import re
import time
import zlib
from collections.abc import Callable, Iterator
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone
from io import BytesIO
from pathlib import Path, PurePosixPath
from typing import NamedTuple
from zipfile import ZIP_DEFLATED, ZIP_STORED, BadZipFile, ZipFile

from . import files
from .contract import EngineError, Exit, utc_now
from .control import Control
from .github import MAX_BODY, GitHub
from .paths import AppFolder

STABLE = "stable"
LAB = "lab"
LAB_SUFFIX = "-LAB"
CHANNELS = (STABLE, LAB)

CARRIERS = ("SKT", "KT", "LGU")
SIMS = (1, 2)

OK = "ok"
DAMAGED = "damaged"
NONE = "none"

MISMATCH = "mismatch"
MISSING = "missing"

INFO_FILE = "info.json"
GLOBAL_BANDSET = "GLOBAL/band_set_01.xml"

_KST = timezone(timedelta(hours=9))
_SHA1 = re.compile(r"[0-9a-f]{40}")
_SHA256 = re.compile(r"[0-9a-f]{64}")
_INFO_VERSION = re.compile(r"""^\s*["']?version["']?\s*:\s*["']([^"']*)["']""", re.MULTILINE)
_VERSION = re.compile(r"\d{6}-\d{4}")
_SYMLINK = "120000"
# Windows에서 만들 수 없거나 다른 이름이 되는 파일 이름.
_UNSAFE_NAME = re.compile(
    r'''\.{1,2}|.*[<>:"|?*\\\x00-\x1f].*|.*[ .]|(con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³]|con(in|out)\$) *(\..*)?''',
    re.IGNORECASE | re.DOTALL,
)
_BUSY_LIMIT = 3.0


def channel_of(tag: str) -> str:
    return LAB if tag.endswith(LAB_SUFFIX) else STABLE


def info_version(info: str | None) -> str | None:
    """info.json의 version. 키에 따옴표가 없어 JSON으로 읽을 수 없으므로 그 줄의 값만 읽는다."""
    match = _INFO_VERSION.search(info or "")
    return match[1] if match and _VERSION.fullmatch(match[1]) else None


def display_version(tag: str, version: str | None, commit_time: str) -> str:
    if channel_of(tag) == LAB:
        return tag
    return version or datetime.fromisoformat(commit_time).astimezone(_KST).strftime("%y%m%d-%H%M")


def list_tags(github: GitHub, channel: str) -> list[dict]:
    return _stable_release(github) if channel == STABLE else _lab_tags(github)


class Target(NamedTuple):
    """받을 태그와 그 태그가 가리키는 커밋."""

    tag: str
    commit: str
    commit_time: str


def find_target(github: GitHub, tag: str | None, expected_commit: str | None) -> Target:
    """tag를 커밋으로 확정한다. tag를 주지 않으면 안정 채널의 릴리스다."""
    if tag and channel_of(tag) == LAB:
        commit = github.tags().get(tag)
        target = Target(tag, commit, github.commit_time(commit)) if commit else None
    else:
        tags = _stable_tags(github)
        chosen = tag or next(iter(tags), None)
        target = Target(chosen, *github.resolve_tag(chosen)) if chosen in tags else None
    if target is None:
        raise EngineError("notfound", exit_code=Exit.INPUT_ERROR)
    if expected_commit and target.commit != expected_commit:
        raise EngineError("tag-moved")
    return target


def _stable_release(github: GitHub) -> list[dict]:
    tags = _stable_tags(github)
    if not tags:
        return []
    commit, time = github.resolve_tag(tags[0])
    return [_entry(tags[0], commit, time, info_version(github.raw_file(commit, INFO_FILE)))]


def _stable_tags(github: GitHub) -> list[str]:
    """안정 채널에 게시된 릴리스의 태그. 가장 최근에 게시한 것이 먼저다."""
    releases = [
        release
        for release in github.releases()
        if not release["draft"] and release["published_at"] and channel_of(release["tag_name"]) == STABLE
    ]
    return [r["tag_name"] for r in sorted(releases, key=lambda release: release["published_at"], reverse=True)]


def _lab_tags(github: GitHub) -> list[dict]:
    tags = {tag: commit for tag, commit in github.tags().items() if channel_of(tag) == LAB}
    if not tags:
        return []
    times = github.recent_commits()
    for commit in tags.values():
        if commit not in times:
            times[commit] = github.commit_time(commit)
    entries = [_entry(tag, commit, times[commit], None) for tag, commit in tags.items()]
    return sorted(entries, key=lambda entry: (entry["commitTime"], entry["tag"]), reverse=True)


def _entry(tag: str, commit: str, time: str, version: str | None) -> dict:
    return {"tag": tag, "displayVersion": display_version(tag, version, time), "commit": commit, "commitTime": time}


class Blob(NamedTuple):
    """커밋의 트리에 적힌 파일."""

    size: int
    sha: str


def stored_files(tree: list[dict]) -> tuple[dict[str, Blob], list[str]]:
    """
    커밋의 트리에서 저장할 파일(통신사별 SIM 폴더, GLOBAL, info.json)과, 하나라도 있으면 그 커밋을 쓸 수 없는
    경로(링크, 서브모듈, Windows에서 같은 이름으로 만들 수 없는 파일, 빠진 폴더와 글로벌 밴드셋).
    """
    folders = [f"{sim_path(carrier, sim)}/" for carrier in CARRIERS for sim in SIMS]
    found: dict[str, Blob] = {}
    unusable: list[str] = []
    names: dict[str, str] = {}
    total = 0
    for entry in tree:
        path = entry["path"]
        if entry["type"] == "tree" or not (path == INFO_FILE or path.startswith((*folders, "GLOBAL/"))):
            continue
        if entry["type"] != "blob" or entry["mode"] == _SYMLINK or not _is_safe(path, names):
            unusable.append(path)
            continue
        size, sha = entry["size"], entry["sha"]
        if type(size) is not int or size < 0 or not _SHA1.fullmatch(sha):
            raise ValueError
        total += size
        if total > MAX_BODY:
            unusable.append(path)
            break
        found[path] = Blob(size, sha)
    if GLOBAL_BANDSET not in found:
        unusable.append(GLOBAL_BANDSET)
    # 일부 SIM 폴더만 없으면 나머지는 쓸 수 있다. 없는 SIM은 verify가 missing으로 알린다.
    if not any(path.startswith(tuple(folders)) for path in found):
        unusable += folders
    return found, unusable


def _is_safe(path: str, names: dict[str, str]) -> bool:
    """names는 앞서 본 파일과 폴더다. 대소문자만 다르면 Windows에서 서로 덮어쓴다."""
    parts = path.split("/")
    if any(not part or _UNSAFE_NAME.fullmatch(part) for part in parts):
        return False
    prefixes = ["/".join(parts[:count]) for count in range(1, len(parts) + 1)]
    return all(names.setdefault(prefix.casefold(), prefix) == prefix for prefix in prefixes)


def read_archive(content: bytes, wanted: dict[str, Blob]) -> dict[str, bytes]:
    """
    커밋의 ZIP에 원본 그대로 든 파일. 저장소의 .gitattributes 때문에 ZIP에는 빠지거나 줄바꿈이 바뀐 파일이 있을 수
    있다. 트리에 적힌 경로로만 찾으므로 ZIP에 적힌 경로는 쓰지 않는다.
    """
    found = {}
    with ZipFile(BytesIO(content)) as archive:
        # 맨 위에는 저장소와 커밋 이름의 폴더가 있다.
        entries = {info.filename.partition("/")[2]: info for info in archive.infolist()}
        for path, blob in wanted.items():
            info = entries.get(path)
            # 다른 압축 방식은 한 번에 푸는 크기를 제한할 수 없다.
            if info is None or info.compress_type not in (ZIP_STORED, ZIP_DEFLATED):
                continue
            try:
                with archive.open(info) as stream:
                    data = stream.read(blob.size + 1)
            except (BadZipFile, EOFError, RuntimeError, zlib.error):
                continue
            if blob_sha(data) == blob.sha:
                found[path] = data
    return found


def blob_sha(content: bytes) -> str:
    """git이 파일에 붙이는 SHA-1. 크기도 함께 계산한다."""
    return hashlib.sha1(b"blob %d\0" % len(content) + content, usedforsecurity=False).hexdigest()


def check_files(folder: Path, wanted: dict[str, Blob], control: Control) -> tuple[list[dict], list[str]]:
    """저장한 파일을 커밋의 트리와 대조한다. manifest.json의 files와 다른 파일의 설명을 돌려준다."""
    entries, wrong = [], []
    for path, blob in sorted(wanted.items()):
        control.check()
        try:
            content = (folder / path).read_bytes()
        except FileNotFoundError:
            wrong.append(f"{path}: {blob.sha} != -")
            continue
        sha = blob_sha(content)
        if sha != blob.sha:
            wrong.append(f"{path}: {blob.sha} != {sha}")
        entries.append({"path": path, "size": len(content), "sha256": hashlib.sha256(content).hexdigest()})
    return entries, wrong


def write_manifest(folder: Path, repository: str, target: Target, entries: list[dict]) -> None:
    try:
        info = (folder / "files" / INFO_FILE).read_text(encoding="utf-8", errors="replace")
    except FileNotFoundError:
        info = None
    content = {
        "formatVersion": files.FORMAT_VERSION,
        "repository": repository,
        "commit": target.commit,
        "commitTime": target.commit_time,
        "infoVersion": info_version(info),
        "files": entries,
    }
    files.write_json(folder / "manifest.json", content)


@dataclass
class CacheStatus:
    integrity: str
    tag: str | None = None
    version: str | None = None
    commit: str | None = None
    updated_at: str | None = None
    commits: int = 0
    size: int = 0
    bandset_same: list[dict] = field(default_factory=list)


@dataclass(frozen=True)
class Verification:
    state: str
    commit: str | None = None
    # 빠지거나 다른 파일의 저장소 경로.
    files: tuple[str, ...] = ()
    # 글로벌 밴드셋으로 바꿀 파일이 SIM 폴더에 있는지.
    has_bandset: bool = False


@dataclass(frozen=True)
class _Manifest:
    commit_time: str
    version: str | None
    files: dict[str, tuple[int, str]]


class PatchCache:
    """
    data\\cache\\patches\\

    current.json             지금 쓰는 프로필: tag, commit, updatedAt
    <커밋>\\manifest.json    commit, commitTime, infoVersion, files[path, size, sha256]
    <커밋>\\files\\          저장소와 같은 경로의 파일

    커밋 폴더를 완성한 뒤 current.json을 마지막에 바꾸므로 잠금 없이 읽는다.
    """

    def __init__(self, folder: AppFolder, control: Control):
        self._root = extended(folder.patch_cache)
        self._control = control

    def status(self) -> CacheStatus:
        """지금 쓰는 커밋의 파일을 모두 대조한다. 다른 커밋은 수와 크기만 센다."""
        commits, size = self._measure()
        try:
            current = files.read_json(self._root / "current.json")
        except files.Unreadable:
            return CacheStatus(DAMAGED, commits=commits, size=size)
        if current is None:
            # 비우기가 일부만 지웠으면 커밋 폴더가 남아 있다.
            return CacheStatus(DAMAGED if commits else NONE, commits=commits, size=size)

        tag, commit, updated_at = (_text(current, name) for name in ("tag", "commit", "updatedAt"))
        status = CacheStatus(DAMAGED, tag, None, commit, updated_at, commits, size)
        if tag and channel_of(tag) == LAB:
            status.version = tag
        try:
            manifest = self._read_manifest(self._root / commit) if commit and _SHA1.fullmatch(commit) else None
        except OSError:
            manifest = None
        if manifest is None or not tag:
            return status
        status.version = display_version(tag, manifest.version, manifest.commit_time)
        if self._matches(self._root / commit / "files", manifest):
            status.integrity = OK
            status.bandset_same = _compare_bandsets(manifest)
        return status

    def verify(self, carrier: str, sim: int, commit: str | None = None) -> Verification:
        """올릴 SIM 폴더와 글로벌 밴드셋이 받은 때와 같은지. commit을 주지 않으면 지금 쓰는 커밋이다.

        파일이 있는데 읽지 못하면 손상과 구분하도록 OSError를 그대로 올린다.
        """
        commit = commit or self._current_commit()
        manifest = self._read_manifest(self._root / commit) if commit else None
        if manifest is None:
            return Verification(MISSING, commit)
        prefix = f"{sim_path(carrier, sim)}/"
        expected = {path for path in manifest.files if path.startswith(prefix)}
        if not expected:
            return Verification(MISSING, commit)
        folder = self._root / commit / "files"
        # 더 있는 파일도 함께 업로드될 수 있다.
        present = {path.relative_to(folder).as_posix() for path in (folder / prefix).rglob("*") if path.is_file()}
        wrong = [
            path
            for path in sorted(expected | present | {GLOBAL_BANDSET})
            if not self._is_intact(folder / path, manifest.files.get(path))
        ]
        has_bandset = bandset_path(carrier, sim) in expected
        return Verification(MISMATCH if wrong else OK, commit, tuple(wrong), has_bandset)

    def files_of(self, commit: str) -> Path:
        """그 커밋의 저장소 파일이 든 폴더."""
        return self._root / commit / "files"

    def describe(self, commit: str) -> str:
        """작업 기록에 남기는 출처. 지금 쓰는 커밋이 아니면 태그를 알 수 없다."""
        names = []
        for path, name in ((self._root / commit / "manifest.json", "repository"), (self._root / "current.json", "tag")):
            try:
                content = files.read_json(path) or {}
            except (OSError, files.Unreadable):
                continue
            if content.get("commit") == commit and (value := _text(content, name)):
                names.append(value.rpartition("/")[2] if name == "repository" else value)
        return " · ".join((*names, commit[:7]))

    def holds(self, commit: str) -> bool:
        """그 커밋이 온전하게 저장되어 있는지."""
        return self.is_whole(self._root / commit)

    def is_whole(self, folder: Path) -> bool:
        """커밋 폴더의 파일이 목록과 모두 같은지. 캐시에 넣기 전의 폴더도 같은 기준으로 본다."""
        try:
            manifest = self._read_manifest(folder)
        except OSError:
            return False
        return manifest is not None and self._matches(folder / "files", manifest)

    def use(self, target: Target, received: Path | None = None) -> None:
        """
        지금 쓰는 프로필을 바꾼다. received는 새로 받은 커밋 폴더이고, 같은 커밋의 손상된 폴더가 있으면 바꿔 넣는다.
        실패하면 앞의 캐시로 되돌린다. 바꾸는 동안에는 취소를 보지 않는다.
        """
        folder, replaced = self._root / target.commit, None
        try:
            if received:
                self._root.mkdir(parents=True, exist_ok=True)
                if os.path.lexists(folder):
                    old = received.with_name("replaced")
                    _persist(lambda: folder.rename(old))
                    replaced = old
                _persist(lambda: received.rename(folder))
            files.write_json(
                self._root / "current.json",
                {
                    "formatVersion": files.FORMAT_VERSION,
                    "tag": target.tag,
                    "commit": target.commit,
                    "updatedAt": utc_now(),
                },
            )
        except OSError:
            if received and not received.exists():
                _persist(lambda: folder.rename(received))
            if replaced:
                _persist(lambda: replaced.rename(folder))
            raise

    def entries(self) -> list[Path]:
        """비울 때 지우는 것을 지우는 순서대로. current.json이 먼저 없어져야 도중에 멈춰도 손상으로 보인다."""
        if not self._root.is_dir():
            return []
        commits = [path for path in self._root.iterdir() if _SHA1.fullmatch(path.name)]
        return [*sorted(self._root.glob("current.json*")), *sorted(commits)]

    def clear(self, idle_limit: float | None) -> None:
        """모두 지운다. 항목 하나를 idle_limit 안에 지우지 못하면 TimeoutError다."""
        # 지우다 만 캐시는 쓸 수 없으므로 취소를 받아도 끝까지 지운다.
        control = Control()
        for entry in self.entries():
            for path in _inside_out(entry):
                control.run_blocking(lambda path=path: _persist(lambda: _remove(path)), idle_limit)

    def _current_commit(self) -> str | None:
        try:
            current = files.read_json(self._root / "current.json")
        except files.Unreadable:
            return None
        commit = _text(current, "commit") if current else None
        return commit if commit and _SHA1.fullmatch(commit) else None

    def _is_intact(self, path: Path, entry: tuple[int, str] | None) -> bool:
        try:
            return entry is not None and self._hash(path) == entry
        except (FileNotFoundError, NotADirectoryError):
            return False

    def _measure(self) -> tuple[int, int]:
        if not self._root.is_dir():
            return 0, 0
        commits = sum(1 for path in self._root.iterdir() if path.is_dir() and _SHA1.fullmatch(path.name))
        size = 0
        for path in self._root.rglob("*"):
            self._control.check()
            try:
                size += path.stat().st_size if path.is_file() else 0
            except FileNotFoundError:
                # 세는 동안 다른 엔진이 지운 파일.
                pass
        return commits, size

    def _read_manifest(self, folder: Path) -> _Manifest | None:
        try:
            content = files.read_json(folder / "manifest.json")
        except files.Unreadable:
            return None
        if content is None or content.get("commit") != folder.name:
            return None
        try:
            listed = {item["path"]: (item["size"], item["sha256"]) for item in content["files"]}
            time = content["commitTime"]
            if datetime.fromisoformat(time).tzinfo is None or not listed:
                return None
            if not all(_is_valid_entry(path, *entry) for path, entry in listed.items()):
                return None
        except (KeyError, TypeError, ValueError):
            return None
        version = _text(content, "infoVersion")
        return _Manifest(time, version if version and _VERSION.fullmatch(version) else None, listed)

    def _matches(self, folder: Path, manifest: _Manifest) -> bool:
        try:
            present = {path.relative_to(folder).as_posix() for path in folder.rglob("*") if path.is_file()}
            # 더 있는 파일도 함께 업로드될 수 있으므로 손상으로 본다.
            return present == manifest.files.keys() and all(
                self._hash(folder / path) == entry for path, entry in manifest.files.items()
            )
        except OSError:
            return False

    def _hash(self, path: Path) -> tuple[int, str]:
        digest, size = hashlib.sha256(), 0
        with open(path, "rb") as stream:
            while chunk := stream.read(1024 * 1024):
                self._control.check()
                digest.update(chunk)
                size += len(chunk)
        return size, digest.hexdigest()


def extended(path: Path) -> Path:
    """260자가 넘는 경로도 쓸 수 있는 표기. 커밋과 저장소의 경로가 길어 앱 폴더가 깊으면 넘는다."""
    text = str(path)
    if text.startswith("\\\\?\\"):
        return path
    return Path(f"\\\\?\\UNC{text[1:]}" if text.startswith("\\\\") else f"\\\\?\\{text}")


def _persist(action: Callable[[], object]) -> None:
    """백신이나 다른 엔진이 파일을 읽는 동안에는 옮기거나 지울 수 없으므로 잠깐 다시 시도한다."""
    until = time.monotonic() + _BUSY_LIMIT
    while True:
        try:
            action()
            return
        except OSError as error:
            # 지운 파일을 아직 붙잡고 있으면 폴더가 비지 않은 것으로 보인다.
            is_busy = isinstance(error, PermissionError) or error.errno == errno.ENOTEMPTY
            if not is_busy or time.monotonic() >= until:
                raise
            time.sleep(0.05)


def _is_real_folder(path: Path) -> bool:
    return path.is_dir() and not path.is_symlink() and not path.is_junction()


def _inside_out(path: Path) -> Iterator[Path]:
    """폴더 안의 것을 먼저 낸다. 링크와 정션은 안으로 들어가지 않고 그 자체만 낸다."""
    if _is_real_folder(path):
        for child in list(path.iterdir()):
            yield from _inside_out(child)
    yield path


def _remove(path: Path) -> None:
    try:
        path.rmdir() if _is_real_folder(path) else path.unlink()
    except FileNotFoundError:
        pass


def sim_path(carrier: str, sim: int) -> str:
    return f"{carrier}/sim{sim}"


def bandset_path(carrier: str, sim: int) -> str:
    return f"{sim_path(carrier, sim)}/policyman/band_set_01.xml"


def _compare_bandsets(manifest: _Manifest) -> list[dict]:
    shared = manifest.files.get(GLOBAL_BANDSET)
    return [
        {
            "carrier": carrier,
            "sim": sim,
            "same": shared is not None and manifest.files.get(bandset_path(carrier, sim)) == shared,
        }
        for carrier in CARRIERS
        for sim in SIMS
    ]


def _is_valid_entry(path: object, size: object, sha256: object) -> bool:
    if not isinstance(path, str) or type(size) is not int or not isinstance(sha256, str):
        return False
    parts = PurePosixPath(path).parts
    # 목록 파일이 바뀌었어도 커밋 폴더 밖의 파일을 읽지 않는다.
    is_inside = bool(parts) and not re.search(r"[\\:]", path) and not {"..", "/"} & set(parts)
    return is_inside and _SHA256.fullmatch(sha256) is not None


def _text(content: dict, name: str) -> str | None:
    value = content.get(name)
    return value if isinstance(value, str) and value else None
