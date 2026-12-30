"""
ADB, EfsTools, newflasher와 Magisk APK의 위치, 검사와 버전.

version, config set과 dependencies check가 같은 도구를 다르게 알리지 않도록 이 모듈만 쓴다.
"""

from __future__ import annotations

import hashlib
import os
import re
import struct
import time
import zlib
from dataclasses import dataclass
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZIP_STORED, BadZipFile, ZipFile

from . import apk, winapi
from .contract import EngineError
from .control import Control
from .paths import AppFolder
from .process import Runner, ToolTimeout
from .settings import Settings

IDS = ("adb", "efstools", "newflasher", "magisk")

MAGISK_PACKAGE = "com.topjohnwu.magisk"
NEWFLASHER_NAME = "newflasher.exe"

# 검사 결과. 앞의 셋은 config set의 이유 코드와 같다.
FILE_MISSING = "file-missing"
TOOL_INVALID = "tool-invalid"
FASTBOOT_MISSING = "fastboot-missing"

_EXECUTABLE_NAMES = {"adb": "adb.exe", "efstools": "EfsTools.exe"}
# 이보다 낮은 EfsTools에는 진단 포트를 정해 주는 --serialPort가 없다.
_MIN_EFSTOOLS = (0, 14, 3)
_VERSION = re.compile(r"(\d+)\.(\d+)(?:\.(\d+))?")
_ADB_VERSION = re.compile(r"^Android Debug Bridge version (\S+)", re.MULTILINE)

_MAX_NEWFLASHER = 50_000_000
_NEWFLASHER_VERSIONS = {"4467488ee08db92363ae69c4cadf262e95ea70c74ba172f9d633380945e81fd1": "58"}


class NotNewflasher(Exception):
    """newflasher.exe를 꺼낼 수 없는 파일."""


@dataclass(frozen=True)
class Tool:
    id: str
    path: Path
    is_custom: bool


@dataclass(frozen=True)
class Inspection:
    problem: str | None = None
    version: str | None = None
    # Magisk APK의 versionCode.
    version_code: int | None = None
    # 시간 안에 확인하지 못했다. problem은 tool-invalid다.
    timed_out: bool = False

    @property
    def display_version(self) -> str | None:
        """설정 화면에 보이는 버전. Magisk는 '30.7 (30700)'처럼 versionCode를 붙인다."""
        if self.version and self.version_code is not None:
            return f"{self.version} ({self.version_code})"
        return self.version


def locate(tool: str, settings: Settings, folder: AppFolder) -> Tool:
    """
    설정에서 지정한 파일, 없으면 앱이 넣은 도구. PC의 PATH는 찾지 않는다. 파일이 없어도 경로를 돌려준다.
    앱이 넣지 않는 newflasher는 고른 파일이 있을 때만 부른다.
    """
    custom = settings[f"tools.{tool}"]
    if custom:
        return Tool(tool, folder.root / custom, True)
    if tool == "adb":
        path = folder.tools / "platform-tools" / "adb.exe"
    elif tool == "efstools":
        path = folder.util / "EfsTools" / "EfsTools.exe"
    else:
        path = _bundled_magisk(folder.util)
    return Tool(tool, path, False)


def exists(path: Path) -> bool:
    """접근할 수 없는 파일은 없는 것으로 본다. Path.is_file()은 이때 예외를 낸다."""
    return os.path.isfile(path)


def fastboot_path(adb: Path) -> Path:
    return adb.with_name("fastboot.exe")


def inspect(tool: str, path: Path, control: Control, timeout: float) -> Inspection:
    """
    V07-01의 검사 순서대로 확인한다. adb version만 실행하고 나머지 도구는 실행하지 않는다.
    파일 확인과 실행을 합쳐 timeout 안에 끝낸다.
    """
    until = time.monotonic() + timeout
    try:
        # 연결이 끊긴 네트워크 드라이브는 오래 멈출 수 있다.
        found = control.run_blocking(lambda: _inspect_file(tool, path), timeout)
        if tool == "adb" and found.problem is None:
            completed = Runner(control).run(path, ["version"], until - time.monotonic())
            match = _ADB_VERSION.search(completed.stdout)
            return Inspection(version=match[1]) if match else Inspection(TOOL_INVALID)
        return found
    except (TimeoutError, ToolTimeout):
        return Inspection(TOOL_INVALID, timed_out=True)
    except EngineError as error:
        return Inspection(FILE_MISSING if error.reason == "tool-missing" else TOOL_INVALID)


def _inspect_file(tool: str, path: Path) -> Inspection:
    if not exists(path):
        return Inspection(FILE_MISSING)
    if tool == "magisk":
        try:
            info = apk.read_info(path)
        except (apk.NotApk, OSError):
            return Inspection(TOOL_INVALID)
        if info.package != MAGISK_PACKAGE:
            return Inspection(TOOL_INVALID)
        return Inspection(version=info.version_name, version_code=info.version_code)
    if tool == "newflasher":
        try:
            content = read_newflasher(path)
        except (NotNewflasher, OSError):
            return Inspection(TOOL_INVALID)
        return Inspection(version=_NEWFLASHER_VERSIONS.get(hashlib.sha256(content).hexdigest()))
    if path.name.lower() != _EXECUTABLE_NAMES[tool].lower() or not _is_executable(path):
        return Inspection(TOOL_INVALID)
    if tool == "adb":
        return Inspection() if exists(fastboot_path(path)) else Inspection(FASTBOOT_MISSING)
    version = winapi.file_version(str(path))
    is_old = tool == "efstools" and _is_older(version, _MIN_EFSTOOLS)
    return Inspection(TOOL_INVALID if is_old else None, version)


def read_newflasher(path: Path) -> bytes:
    """내려받은 zip 안의 newflasher.exe. 압축 파일에 적힌 경로와 크기는 믿지 않는다."""
    try:
        with ZipFile(path) as archive:
            entries = archive.infolist()
            found = [info for info in entries if info.filename.rpartition("/")[2].lower() == NEWFLASHER_NAME]
            if len(found) != 1 or any(info.flag_bits & 1 for info in entries):
                raise NotNewflasher
            # 다른 압축 방식은 한 번에 푸는 크기를 제한할 수 없다.
            if found[0].file_size > _MAX_NEWFLASHER or found[0].compress_type not in (ZIP_STORED, ZIP_DEFLATED):
                raise NotNewflasher
            with archive.open(found[0]) as stream:
                content = stream.read(_MAX_NEWFLASHER + 1)
    except (BadZipFile, EOFError, RuntimeError, ValueError, struct.error, zlib.error):
        raise NotNewflasher from None
    if len(content) != found[0].file_size:
        raise NotNewflasher
    return content


def _is_older(version: str | None, lowest: tuple[int, int, int]) -> bool:
    """버전을 읽지 못했으면 아니라고 본다."""
    found = _VERSION.match(version or "")
    return found is not None and tuple(int(part or 0) for part in found.groups()) < lowest


def _is_executable(path: Path) -> bool:
    try:
        with open(path, "rb") as stream:
            header = stream.read(64)
            if len(header) < 64 or header[:2] != b"MZ":
                return False
            stream.seek(struct.unpack_from("<I", header, 0x3C)[0])
            return stream.read(4) == b"PE\0\0"
    except OSError:
        return False


def _bundled_magisk(util: Path) -> Path:
    """파일 이름에 버전이 들어가므로 이름 대신 내용으로 찾는다. 여러 개이면 가장 높은 버전을 쓴다."""
    best: tuple[int, Path] | None = None
    try:
        candidates = sorted(util.glob("*.apk"))
    except OSError:
        candidates = []
    for path in candidates:
        try:
            info = apk.read_info(path)
        except (apk.NotApk, OSError):
            continue
        if info.package == MAGISK_PACKAGE and (best is None or (info.version_code or 0) > best[0]):
            best = (info.version_code or 0, path)
    return best[1] if best else util / "Magisk.apk"
