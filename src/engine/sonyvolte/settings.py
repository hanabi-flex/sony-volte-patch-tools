"""설정 읽기와 저장(docs/gui-planning.md '설정 키와 새 버전으로 옮기기'). 값은 모두 문자열이고 빈 문자열이 '없음'이다."""

from __future__ import annotations

import os
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path

from . import files
from .contract import EngineError
from .paths import AppFolder

TOOL_KEYS = ("tools.adb", "tools.efstools", "tools.magisk", "tools.newflasher")

# 앱이 내려받아 기기에 설치하는 앱.
APP_KEYS = tuple(
    f"apps.{app}.{name}" for app in ("shizuku", "pixelIms") for name in ("version", "url", "size", "sha256")
)

URL_KEYS = (
    "urls.guide",
    "urls.sonyCafeVoLTE",
    "urls.sonyCafe",
    "urls.download",
    "urls.unlock",
    "urls.newflasherGuide",
    "urls.newflasherUpdateGuide",
    "urls.newflasherDownload",
    "urls.tempRootGuide",
    "urls.xperifirmGuide",
    "urls.firmwareCloud",
    "urls.magiskPatchGuide",
    "urls.magiskRootGuide",
    "urls.omdGuide",
    "urls.efsAppGuide",
    "urls.xperiaCompanion",
    "urls.shizuku",
    "urls.pixelIms",
    "urls.cliGuide",
    "urls.skillGuide",
)

# 배포할 때 정하고 사용자가 바꾸지 않는 키.
READ_ONLY_KEYS = ("app.repository", "bundled.magiskVersion", *APP_KEYS, *URL_KEYS)

KEYS = (
    "app.repository",
    "agreement.acceptedAt",
    "agreement.version",
    "language",
    "patches.repository",
    "patches.channel",
    "patches.labTag",
    "patches.labCommit",
    *TOOL_KEYS,
    "bundled.magiskVersion",
    *APP_KEYS,
    "pathWarning.dismissedPath",
    "updates.dismissedVersion",
    *URL_KEYS,
)

# defaults.json을 읽을 수 없을 때도 조회 명령이 동작하도록 둔 값. 기준은 defaults.json이다.
_ESSENTIAL_DEFAULTS = {
    "app.repository": "hanabi-flex/sony-volte-patch-tools",
    "language": "system",
    "patches.repository": "hellojo011/Xperia_KR_EFS_REPO",
    "patches.channel": "stable",
}

_LOCK_TIMEOUT = 3.0


@dataclass(frozen=True)
class Setting:
    key: str
    value: str
    is_default: bool


class Settings:
    def __init__(self, folder: AppFolder):
        self._folder = folder
        # 있는데 읽지 못해 기본값으로 대신한 파일. 엔진 로그에 남긴다.
        self.unreadable: list[str] = []
        self._defaults = {key: "" for key in KEYS} | _ESSENTIAL_DEFAULTS | self._read(folder.defaults)
        self._overrides = self._read(folder.settings)

    def __getitem__(self, key: str) -> str:
        return self._overrides.get(key, self._defaults[key])

    def get(self, key: str) -> Setting:
        return Setting(key, self[key], self[key] == self._defaults[key])

    def all(self) -> list[Setting]:
        return [self.get(key) for key in KEYS]

    def preview(self, changes: dict[str, str]) -> dict[str, str]:
        """changes를 저장한 뒤의 값. 빈 값은 기본값으로 되돌린다."""
        return {key: (changes.get(key) or self._defaults[key]) if key in changes else self[key] for key in KEYS}

    def save(self, changes: dict[str, str], before_write: Callable[[], None]) -> None:
        """
        바뀐 값만 settings.json에 쓴다. before_write는 설정 파일의 잠금을 잡은 뒤, 쓰기 직전에 부른다.
        """
        try:
            with files.file_lock(self._folder.locks / "settings.lock", _LOCK_TIMEOUT):
                # 그사이 다른 엔진이 저장한 값을 덮어쓰지 않도록 다시 읽는다.
                content = self._read_for_update()
                stored = content["settings"]
                for key, value in changes.items():
                    if value in ("", self._defaults[key]):
                        stored.pop(key, None)
                    else:
                        stored[key] = value
                before_write()
                files.write_json(self._folder.settings, content)
                self._overrides = _known_strings(content)
        except OSError as error:
            raise EngineError("save-failed", {"key": next(iter(changes))}) from error

    def _read(self, path: Path) -> dict[str, str]:
        try:
            return _known_strings(_load(path))
        except (OSError, files.Unreadable):
            self.unreadable.append(path.name)
            return {}

    def _read_for_update(self) -> dict:
        """지금 파일의 내용. 이 엔진이 모르는 키는 그대로 둔다."""
        try:
            content = _load(self._folder.settings)
        except files.Unreadable as error:
            if error.newer:
                # 더 새로운 버전이 쓴 설정은 덮어쓰지 않는다.
                raise OSError("newer settings format") from None
            # 손상된 파일은 앱도 읽지 못한다. 저장이 계속 막히지 않도록 이름을 바꿔 남겨 둔다.
            os.replace(self._folder.settings, self._folder.settings.with_name("settings.damaged.json"))
            content = None
        return content or {"formatVersion": files.FORMAT_VERSION, "settings": {}}


def _load(path: Path) -> dict | None:
    content = files.read_json(path)
    if content is not None and not isinstance(content.get("settings"), dict):
        raise files.Unreadable
    return content


def _known_strings(content: dict | None) -> dict[str, str]:
    values = content["settings"] if content else {}
    return {key: value for key, value in values.items() if key in KEYS and isinstance(value, str)}
