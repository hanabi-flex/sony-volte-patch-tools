"""기기에 설치된 앱을 조회한다."""

from __future__ import annotations

import re
from dataclasses import dataclass

from .contract import EngineError
from .devices import Device, DeviceScanner

_TIMEOUT = 20.0
# 버전 이름이 없는 앱은 null로 나온다.
_VERSION = re.compile(r"versionName=(?!null$)(.+)")


@dataclass(frozen=True)
class Package:
    is_installed: bool
    version: str | None
    # 함께 조회한 값.
    extra: dict[str, str]


def query(scanner: DeviceScanner, device: Device, name: str, extra: dict[str, str] | None = None) -> Package:
    """
    name은 형식을 검사한 패키지 이름이다. extra는 함께 실행해 출력을 한 줄로 받을 셸 명령이고 설치 경로를 $p로 쓴다.
    셸의 종료 코드는 앱이 없는 것과 연결이 끊긴 것을 가리지 못하므로 답을 글자로 받는다.
    """
    commands = {
        # 부팅하는 중이라 패키지를 조회할 수 없으면 비어 있다.
        "ready": "pm path android",
        "path": "echo ${p#package:}",
        "version": f"dumpsys package {name} | grep -m 1 versionName=",
        **(extra or {}),
    }
    script = [f"p=$(pm path {name} 2>/dev/null | head -n 1)"]
    script += [f"echo {key}=$({command} 2>/dev/null)" for key, command in commands.items()]
    completed = scanner.shell(device, ("; ".join([*script, "echo end="]),), _TIMEOUT)
    answers = dict(line.strip().partition("=")[::2] for line in completed.stdout.splitlines() if "=" in line)
    if "end" not in answers or not answers.get("ready", "").startswith("package:"):
        raise EngineError("command-failed", {"command": "adb shell", "code": completed.exit_code})
    is_installed = bool(answers.get("path"))
    version = _VERSION.search(answers.get("version", "")) if is_installed else None
    return Package(is_installed, version[1] if version else None, {key: answers.get(key, "") for key in extra or {}})
