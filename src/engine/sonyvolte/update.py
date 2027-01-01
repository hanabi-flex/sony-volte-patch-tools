"""
새 버전을 찾아 받고 바꿀 준비를 한다(docs/gui-planning.md '프로그램 업데이트').

실행 중인 파일은 바꿀 수 없으므로 여기서는 바뀐 파일을 data\\update\\에 풀어 확인하는 데까지만 한다. 바꾸는 일은
앱과 엔진이 끝난 뒤 updater.py가 한다.
"""

from __future__ import annotations

import hashlib
import os
import re
import shutil
import time
import zipfile
import zlib
from collections.abc import Collection, Iterator
from contextlib import contextmanager
from dataclasses import dataclass
from pathlib import Path

from . import files, updater
from .contract import EngineError
from .control import Control
from .github import GitHub, checked_format
from .jobs import READ, Job
from .patches import extended, is_safe
from .paths import AppFolder

DOWNLOAD = "download"
PREPARE = "prepare"

# 배포 ZIP의 맨 위 폴더. 나머지는 모두 이 안에 있다(tools/release.py의 TOP).
_TOP = "SonyVoLTE"
_VERSION = re.compile(r"(\d{1,6})\.(\d{1,6})(?:-(dev|hotfix)([1-9]\d{0,5}))?", re.ASCII)
_DEV = "dev"
# 1.0-dev1 < 1.0-dev2 < 1.0 < 1.0-hotfix1 < 1.1-dev1. SemVer와 순서가 다르다.
_ORDER = {_DEV: 0, None: 1, "hotfix": 2}
_DIGEST = re.compile(r"sha256:([0-9a-f]{64})")
_SHA256 = re.compile(r"[0-9a-f]{64}")
_CHUNK = 1024 * 1024
# 막 그만둔 runner가 끝나기를 기다리는 시간.
_CLEAR_LIMIT = 3.0


@dataclass(frozen=True)
class Release:
    version: str
    published_at: str
    url: str
    archive_url: str
    size: int
    # GitHub이 계산한 값. 오래된 파일에는 없을 수 있고, 없으면 받은 파일을 확인할 수 없다.
    sha256: str | None


def version_order(version: str) -> tuple[int, int, int, int] | None:
    """버전을 비교할 값. 앱의 버전 형식이 아니면 None이다."""
    match = _VERSION.fullmatch(version)
    if not match:
        return None
    major, minor, kind, number = match.groups()
    return int(major), int(minor), _ORDER[kind], int(number or 0)


def is_newer(version: str, current: str) -> bool:
    return version_order(version) > (version_order(current) or (0, 0, 0, 0))


def find_latest(github: GitHub, repository: str, current: str) -> Release | None:
    """
    지금 버전에서 받을 수 있는 가장 높은 버전. 지금보다 낮을 수도 있다. 개발 버전은 개발 버전을 쓸 때만 알린다.
    앱의 ZIP이 없는 릴리스는 올리는 중이거나 앱의 릴리스가 아니다.
    """
    with checked_format():
        found = [_read_release(item, repository) for item in github.releases() if not item["draft"]]
    accepts_dev = f"-{_DEV}" in current
    usable = [item for item, is_test in filter(None, found) if accepts_dev or not is_test]
    return max(usable, key=lambda item: version_order(item.version), default=None)


def _read_release(item: dict, repository: str) -> tuple[Release, bool] | None:
    """릴리스와 시험 버전인지. 앱의 버전이 아니거나 ZIP이 없으면 None이다."""
    version = item["tag_name"]
    if version_order(version) is None:
        return None
    for asset in item["assets"]:
        if asset["name"] == f"{_TOP}-{version}.zip" and asset["state"] == "uploaded":
            digest = _DIGEST.fullmatch(asset.get("digest") or "")
            release = Release(
                version,
                item["published_at"],
                f"https://github.com/{repository}/releases/tag/{version}",
                asset["browser_download_url"],
                int(asset["size"]),
                digest[1] if digest else None,
            )
            return release, item["prerelease"] or f"-{_DEV}" in version
    return None


def can_install(folder: AppFolder) -> bool:
    """배포한 앱 폴더인지. 직접 만든 앱에는 파일 목록이 없어 무엇을 바꿔야 하는지 알 수 없다."""
    return folder.cli.is_file() and _read_installed(folder) is not None


def _read_installed(folder: AppFolder) -> dict[str, str] | None:
    try:
        return _read_list(files.read_json(folder.release))
    except (OSError, files.Unreadable):
        return None


def _read_list(content: dict | None) -> dict[str, str] | None:
    """release.json의 파일과 SHA-256. 형식이 다르거나 앱 폴더 밖이나 data를 가리키면 None이다."""
    found = content.get("files") if content else None
    if not isinstance(found, dict) or not found:
        return None
    names: dict[str, str] = {}
    for path, checksum in found.items():
        if not is_app_path(path, names) or not isinstance(checksum, str) or not _SHA256.fullmatch(checksum):
            return None
    return found


def is_app_path(path: str, names: dict[str, str]) -> bool:
    return is_safe(path, names) and path.split("/")[0].casefold() != "data"


def prepare(job: Job, folder: AppFolder, github: GitHub, release: Release, restarts: bool) -> None:
    """
    새 버전을 받아 확인하고 바뀐 파일을 푼 뒤 바꿀 목록(apply.json)을 쓴다. 목록을 쓰기 전에 끝나면 앱 폴더는
    그대로다.
    """
    control = job.context.control
    installed = _read_installed(folder)
    if installed is None or release.sha256 is None:
        raise EngineError("update-unsupported")
    update = extended(folder.update)
    try:
        _clear_all(folder)
        update.mkdir(parents=True, exist_ok=True)
        if os.stat(update).st_dev != os.stat(extended(folder.root)).st_dev:
            # data가 다른 드라이브를 가리키면 파일을 이름만 바꿔 옮길 수 없다.
            raise EngineError("update-unsupported")
        archive = update / f"{_TOP}-{release.version}.zip"
        with job.step(DOWNLOAD, "common.step.update.download", READ, version=release.version):
            _download(job, github, release, archive)
        with job.step(PREPARE, "common.step.update.prepare", READ):
            with _checked_archive(), zipfile.ZipFile(archive) as package:
                wanted = _read_archive_list(package, release.version)
                current = {path: files.checksum(extended(folder.root) / path, control) for path in wanted}
                changed = {path: (current[path], wanted[path]) for path in wanted if current[path] != wanted[path]}
                for path in changed:
                    _extract(package, path, wanted[path], update / updater.NEW / path, control)
                _extract_list(package, update / updater.NEW)
            # 배포한 그대로가 아니면 사용자가 고치거나 추가한 파일이다.
            kept = [path for path, (before, _) in changed.items() if before not in (None, installed.get(path))]
            removed = _find_removed(folder, installed, wanted, control)
            copy_runner(folder)
            control.check()
            # 목록은 마지막에 바꿔, 도중에 멈춘 폴더를 새 버전으로 보지 않게 한다.
            changed[updater.LIST] = (
                files.checksum(extended(folder.release)),
                files.checksum(update / updater.NEW / updater.LIST),
            )
            updater.write_plan(folder, updater.Plan(release.version, restarts, changed, removed, kept))
    except BaseException:
        clear(folder)
        raise


def clear(folder: AppFolder) -> None:
    """앞선 업데이트가 남긴 파일을 지운다. 붙잡힌 파일은 다음에 지운다."""
    files.remove_tree(extended(folder.update))


def _clear_all(folder: AppFolder) -> None:
    """앞선 업데이트의 파일이 섞이면 잘못 되돌리므로 하나라도 남으면 시작하지 않는다."""
    until = time.monotonic() + _CLEAR_LIMIT
    update = extended(folder.update)
    while True:
        clear(folder)
        if not any((update / name).exists() for name in (updater.PLAN, updater.NEW, updater.OLD, updater.RUNNER)):
            return
        if time.monotonic() >= until:
            raise PermissionError(f"{folder.update}")
        time.sleep(0.1)


def copy_runner(folder: AppFolder) -> None:
    files.remove_tree(extended(folder.update) / updater.RUNNER)
    shutil.copytree(extended(folder.cli.parent), extended(folder.update) / updater.RUNNER, copy_function=_copy)


def _copy(source: str, target: str) -> None:
    with open(source, "rb") as reader, open(target, "wb") as writer:
        shutil.copyfileobj(reader, writer, _CHUNK)
        files.flush(writer)


@contextmanager
def _checked_archive() -> Iterator[None]:
    """ZIP이 배포 도구가 만든 형식이 아니면 integrity로 끝낸다."""
    try:
        yield
    except (zipfile.BadZipFile, zlib.error, files.Unreadable, LookupError, ValueError, RuntimeError, EOFError) as error:
        raise EngineError("integrity") from error


def _download(job: Job, github: GitHub, release: Release, archive: Path) -> None:
    shown = -1

    def on_received(received: int) -> None:
        nonlocal shown
        percent = received * 100 // release.size
        if percent != shown:
            shown = percent
            job.progress(DOWNLOAD, min(received / release.size, 1.0))

    github.save(release.archive_url, release.size, release.sha256, archive, on_received)


def _read_archive_list(package: zipfile.ZipFile, version: str) -> dict[str, str]:
    """ZIP에 든 목록. 목록과 ZIP에 든 파일이 하나라도 다르면 쓰지 않는다."""
    content = files.parse_json(package.read(f"{_TOP}/{updater.LIST}"))
    wanted = _read_list(content)
    names = package.namelist()
    if (
        wanted is None
        or content.get("version") != version
        or len(names) != len(set(names))
        or set(names) != {f"{_TOP}/{path}" for path in (*wanted, updater.LIST)}
        or not {"SonyVoLTE.exe", "cli/sonyvolte.exe"} <= wanted.keys()
    ):
        raise EngineError("integrity")
    return wanted


def _extract(package: zipfile.ZipFile, path: str, checksum: str, target: Path, control: Control) -> None:
    target.parent.mkdir(parents=True, exist_ok=True)
    digest = hashlib.sha256()
    with package.open(f"{_TOP}/{path}") as reader, open(target, "wb") as writer:
        while chunk := reader.read(_CHUNK):
            control.check()
            writer.write(chunk)
            digest.update(chunk)
        files.flush(writer)
    if digest.hexdigest() != checksum:
        raise EngineError("integrity")


def _extract_list(package: zipfile.ZipFile, folder: Path) -> None:
    target = folder / updater.LIST
    target.parent.mkdir(parents=True, exist_ok=True)
    with open(target, "wb") as writer:
        writer.write(package.read(f"{_TOP}/{updater.LIST}"))
        files.flush(writer)


def _find_removed(
    folder: AppFolder, installed: dict[str, str], wanted: Collection[str], control: Control
) -> dict[str, str]:
    """새 버전에 없는 파일. 사용자가 고친 파일은 남긴다."""
    kept = {path.casefold() for path in wanted}
    root = extended(folder.root)
    return {
        path: checksum
        for path, checksum in installed.items()
        if path.casefold() not in kept and files.checksum(root / path, control) == checksum
    }
