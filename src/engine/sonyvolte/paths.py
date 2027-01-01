"""앱 폴더와 그 안의 위치(docs/gui-planning.md '앱 데이터 위치')."""

from __future__ import annotations

import os
import re
import sys
from pathlib import Path

from . import winapi

DEV_APP_FOLDER_VARIABLE = "SONYVOLTE_APP_DIR"

# 외부 도구가 실패할 수 있는 문자를 뺀 보수적인 목록이다. 실제로 실패하는 문자는 확인하지 않았다(R-302).
_SAFE_PATH = re.compile(r"[A-Za-z0-9\\:._-]+")


class AppFolder:
    def __init__(self, root: Path):
        self.root = root
        self.executable = root / "SonyVoLTE.exe"
        self.defaults = root / "defaults.json"
        # 배포한 파일의 목록. 배포 도구가 ZIP에 넣으며, 없으면 직접 만든 앱이라 스스로 업데이트하지 않는다.
        self.release = root / "bin" / "release.json"
        self.lang = root / "lang"
        self.util = root / "util"
        # 설치 파일(Driver, Installer, platform-tools)의 원본.
        self.installers = root / "필수 프로그램"
        self.cli = root / "cli" / "sonyvolte.exe"
        self.skill = root / "skills" / "sony-volte"
        self.data = root / "data"
        self.settings = self.data / "settings.json"
        self.dependencies = self.data / "dependencies.json"
        self.history = self.data / "history"
        self.logs = self.data / "logs"
        self.locks = self.data / "locks"
        self.tools = self.data / "tools"
        self.patch_cache = self.data / "cache" / "patches"
        self.work = self.data / "work"
        self.backup = self.data / "backup"
        self.stock = self.data / "stock"
        self.update = self.data / "update"
        # 업데이트로 바뀌기 전의 사용자가 고치거나 추가한 파일.
        self.replaced = self.data / "replaced"

    @property
    def version(self) -> str | None:
        """앱의 제품 버전. 빌드 도구가 '+' 뒤에 붙이는 커밋은 버전이 아니다."""
        version = winapi.file_version(str(self.executable))
        return version.partition("+")[0] if version else None

    @property
    def has_unsafe_characters(self) -> bool:
        return _SAFE_PATH.fullmatch(str(self.root)) is None


def find_app_folder() -> AppFolder:
    if getattr(sys, "frozen", False):
        # 배포한 엔진은 cli\ 폴더의 상위 폴더만 쓰고 환경 변수를 보지 않는다.
        return AppFolder(Path(sys.executable).resolve().parent.parent)
    override = os.environ.get(DEV_APP_FOLDER_VARIABLE)
    if override:
        return AppFolder(Path(os.path.abspath(override)))
    return AppFolder(Path(__file__).resolve().parents[3] / "build" / "app")
