"""Shizuku 앱의 상태와 시작 명령."""

from __future__ import annotations

import re
import shlex
from dataclasses import dataclass

from . import packages
from .devices import Device, DeviceScanner

PACKAGE = "moe.shizuku.privileged.api"

SCRIPT_START = ("sh", f"/storage/emulated/0/Android/data/{PACKAGE}/start.sh")
# 이 버전부터 start.sh를 만들지 않고 앱에 든 실행 파일로 시작한다. 그 전의 실행 파일은 직접 실행하면 아무것도 하지 않는다.
_DIRECT_START = (13, 6)
_LIBRARY = re.compile(r"/data/app/[A-Za-z0-9._~=/-]+/libshizuku\.so")
_NUMBERS = re.compile(r"(\d+)\.(\d+)")


@dataclass(frozen=True)
class State:
    is_installed: bool
    is_running: bool
    version: str | None
    # 앱에 든 시작 프로그램의 위치.
    library: str | None

    def fields(self) -> dict:
        return {"installed": self.is_installed, "running": self.is_running, "version": self.version}

    @property
    def start(self) -> tuple[str, ...]:
        """서비스를 시작하는 셸 명령."""
        numbers = _NUMBERS.match(self.version or "")
        if self.library and numbers and tuple(map(int, numbers.groups())) >= _DIRECT_START:
            return (self.library,)
        return SCRIPT_START


def query(scanner: DeviceScanner, device: Device) -> State:
    found = packages.query(
        scanner,
        device,
        PACKAGE,
        {
            "library": "ls -d $(dirname ${p#package:})/lib/*/libshizuku.so",
            "pid": "pidof shizuku_server",
        },
    )
    library = found.extra["library"]
    return State(
        found.is_installed,
        bool(re.fullmatch(r"[\d ]+", found.extra["pid"])),
        found.version,
        library if _LIBRARY.fullmatch(library) else None,
    )


def command(start: tuple[str, ...]) -> str:
    """화면에 보이는 명령어."""
    return " ".join(("adb shell", *start))


def arguments(start: tuple[str, ...]) -> tuple[str, ...]:
    return "shell", shlex.join(start)
