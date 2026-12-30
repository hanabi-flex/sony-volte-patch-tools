"""
vmtest.py로 시험할 폴더를 만든다. 저장소의 작업 폴더에서 실행한다.

    python -B tests/vm/prepare.py build/vm-test/SonyVoLTE-Test

앱은 Debug 빌드, 엔진은 소스, 드라이버와 ADB는 배포용으로 만든 build/app, Python은 이 PC에 설치된 것을 복사하므로 시험할 PC에는 아무것도 설치하지 않아도 된다.
앱 폴더의 data(설정, 작업 기록, 모뎀 백업)는 넣지 않는다.
"""

from __future__ import annotations

import json
import shutil
import subprocess
import sys
from pathlib import Path

REPOSITORY = Path(__file__).resolve().parents[2]
SOURCE = REPOSITORY / "src" / "engine"
BUILT = REPOSITORY / "src/app/SonyVoLTE.App/bin/Debug/net10.0-windows10.0.26100.0/win-x64"
INSTALLERS = REPOSITORY / "build/app/필수 프로그램"
VM = Path(__file__).resolve().parent

sys.path.insert(0, str(SOURCE))
from sonyvolte import drivers  # noqa: E402


def main() -> None:
    target = Path(sys.argv[1]).resolve()
    if target.exists():
        sys.exit(f"이미 있는 폴더입니다: {target}")
    no_cache = shutil.ignore_patterns("__pycache__", "*.pyc")

    def without_data(folder: str, names: list[str]) -> set[str]:
        return {"data"} & set(names) if Path(folder) == BUILT else set()

    shutil.copytree(BUILT, target / "app", ignore=without_data)
    shutil.copytree(SOURCE / "sonyvolte", target / "src/engine/sonyvolte", ignore=no_cache)

    python = Path(sys.base_prefix)
    shutil.copytree(
        python,
        target / "python",
        ignore=lambda folder, names: (
            {"Doc", "Scripts", "include", "libs", "tcl"} & set(names)
            if Path(folder) == python
            else no_cache(folder, names) | ({"site-packages"} & set(names))
        ),
    )

    # 여러 드라이버가 한 폴더를 함께 쓴다.
    for folder in {driver.source(INSTALLERS).parent for driver in drivers.DRIVERS}:
        shutil.copytree(folder, target / "app/필수 프로그램/Driver" / folder.name)
    shutil.copytree(INSTALLERS / "platform-tools", target / "app/필수 프로그램/platform-tools")

    for name in ("vmtest.py", "start.cmd", "읽어 주세요.txt"):
        shutil.copy2(VM / name, target)
    commit = subprocess.run(
        ["git", "rev-parse", "--short", "HEAD"], cwd=REPOSITORY, capture_output=True, text=True, check=True
    ).stdout.strip()
    (target / "bundle.json").write_text(json.dumps({"commit": commit, "python": sys.version.split()[0]}), "utf-8")


if __name__ == "__main__":
    main()
