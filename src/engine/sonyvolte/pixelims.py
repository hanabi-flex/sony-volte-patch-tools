"""Pixel IMS 앱의 상태와 내려받아 설치할 두 앱(docs/gui-planning.md의 'tools pixelims-setup')."""

from __future__ import annotations

import re
from dataclasses import dataclass

from . import packages, shizuku
from .devices import Device, DeviceScanner
from .settings import Settings

PACKAGE = "dev.bluehouse.enablevolte"

MISSING = "missing"
OLDER = "older"
SAME = "same"
NEWER = "newer"

# 시작 화면의 이름은 버전에 따라 다를 수 있어 기기에서 찾는다.
OPEN = f"am start -n $(cmd package resolve-activity --brief {PACKAGE} | tail -n 1)"

_VERSION = re.compile(r"\d+(?:\.\d+)*")


@dataclass(frozen=True)
class Apk:
    """확인한 버전의 APK. 값은 defaults.json의 apps.*에 있다."""

    # 단계 id와 파일 이름에 쓴다.
    id: str
    name: str
    version: str
    url: str
    size: int
    sha256: str

    @property
    def file_name(self) -> str:
        return f"{self.id}-{self.version}.apk"


@dataclass(frozen=True)
class State:
    shizuku: shizuku.State
    is_installed: bool
    version: str | None
    # 앱이 확인한 버전.
    expected: str

    @property
    def comparison(self) -> str | None:
        """확인한 버전과 견준 것. 설치되어 있는데 버전을 읽지 못했으면 None이다."""
        if not self.is_installed:
            return MISSING
        found, expected = _numbers(self.version), _numbers(self.expected)
        if not found or not expected:
            return None
        return SAME if found == expected else OLDER if found < expected else NEWER

    @property
    def needs_pixelims(self) -> bool:
        return self.comparison in (MISSING, OLDER)

    def fields(self) -> dict:
        return {
            "shizuku": self.shizuku.fields(),
            "pixelIms": {
                "installed": self.is_installed,
                "version": self.version,
                "expected": self.expected,
                "state": self.comparison,
            },
        }


def query(scanner: DeviceScanner, device: Device, settings: Settings) -> State:
    service = shizuku.query(scanner, device)
    found = packages.query(scanner, device, PACKAGE)
    return State(service, found.is_installed, found.version, settings["apps.pixelIms.version"])


def shizuku_apk(settings: Settings) -> Apk:
    return _apk(settings, "shizuku", "Shizuku", "apps.shizuku")


def pixelims_apk(settings: Settings) -> Apk:
    return _apk(settings, "pixelims", "Pixel IMS", "apps.pixelIms")


def _apk(settings: Settings, apk_id: str, name: str, prefix: str) -> Apk:
    version, url, size, sha256 = (settings[f"{prefix}.{key}"] for key in ("version", "url", "size", "sha256"))
    return Apk(apk_id, name, version, url, int(size or 0), sha256)


def _numbers(version: str | None) -> tuple[int, ...]:
    """앞에 있는 숫자 부분. 1.3과 1.3.0은 같다."""
    match = _VERSION.match(version or "")
    numbers = [int(part) for part in match[0].split(".")] if match else []
    while len(numbers) > 1 and numbers[-1] == 0:
        numbers.pop()
    return tuple(numbers)
