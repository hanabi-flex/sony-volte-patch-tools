"""
다른 사람에게 보낼 시험 묶음을 만든다. 저장소의 작업 폴더에서 실행한다.

    build/python/3.12.16/python.exe -B -X utf8 tests/remote/prepare.py read build/remote-test
    build/python/3.12.16/python.exe -B -X utf8 tests/remote/prepare.py patch build/patch-test

read는 읽기와 재부팅만 하는 시험, patch는 앱으로 드라이버 설치부터 VoLTE 패치까지 하는 시험이다. 받은 폴더 안에 묶음 폴더와
같은 이름의 zip, zip의 SHA-256을 적은 파일을 만든다. 배포용으로 만든 build/app을 먼저 새로 만들어 둔다. build/app은
고치지 않고, 앱 폴더의 data(설정, 작업 기록, 모뎀 백업)는 넣지 않는다.
"""

from __future__ import annotations

import datetime
import hashlib
import importlib.util
import io
import json
import os
import re
import shutil
import subprocess
import sys
import zipfile
from dataclasses import dataclass
from pathlib import Path

REPOSITORY = Path(__file__).resolve().parents[2]
ENGINE = REPOSITORY / "src" / "engine"
SOURCE = Path(__file__).resolve().parent
BUILT = REPOSITORY / "build" / "app"
CLEANUP = REPOSITORY / "src" / "cleanup"
EXPORT = "3. 로그 내보내기.bat"


@dataclass(frozen=True)
class Kind:
    name: str
    guide: str
    # 묶음에서의 이름과 저장소에서의 이름.
    scripts: dict[str, str]
    tools: tuple[str, ...]


KINDS = {
    "read": Kind(
        "SonyVoLTE-Test",
        "시험 절차.html",
        {name: name for name in ("2. 읽기와 재부팅 시험.bat", EXPORT)},
        ("common.ps1", "device-test.ps1", "export-logs.ps1"),
    ),
    "patch": Kind(
        "SonyVoLTE-Patch-Test",
        "패치 시험 절차.html",
        {"2. 로그 내보내기.bat": EXPORT},
        ("common.ps1", "export-logs.ps1"),
    ),
}

REQUIRED = (
    "SonyVoLTE.exe", "bin/SonyVoLTE.dll", "bin/SonyVoLTE.Core.dll", "bin/SonyVoLTE.pri", "cli/sonyvolte.exe",
    "cli/runtime/engine.zip", "cli/runtime/python312.dll", "cli/runtime/python312.zip", "필수 프로그램/platform-tools/adb.exe",
    "필수 프로그램/platform-tools/fastboot.exe", "필수 프로그램/platform-tools/AdbWinApi.dll", "필수 프로그램/platform-tools/AdbWinUsbApi.dll",
    "필수 프로그램/platform-tools/NOTICE.txt", "util/EfsTools/License.md",
)  # fmt: skip
# 앱 폴더에 그대로 복사되는 것. 앱 폴더의 이름과 저장소의 위치.
COPIED = {
    "lang": "src/lang", "skills": "src/skills", "licenses": "licenses", "defaults.json": "src/defaults.json",
    "LICENSE": "LICENSE", "NOTICE.txt": "NOTICE.txt", "THIRD-PARTY-NOTICES.txt": "THIRD-PARTY-NOTICES.txt",
}  # fmt: skip

sys.path.insert(0, str(ENGINE))
from sonyvolte import apk, drivers, winapi  # noqa: E402


def main() -> None:
    if len(sys.argv) != 3 or sys.argv[1] not in KINDS:
        sys.exit("종류(read, patch)와 만들 폴더를 적으세요. 예: patch build/patch-test")
    kind = KINDS[sys.argv[1]]
    output = Path(sys.argv[2]).resolve()
    if output.exists():
        sys.exit(f"이미 있는 폴더입니다: {output}")
    problems = find_problems(kind)
    if problems:
        sys.exit("묶음을 만들지 않았습니다.\n" + "\n".join(f"- {problem}" for problem in problems))

    target = output / kind.name
    copy(target, kind)
    write_lists(target)
    archive = output / f"{kind.name}.zip"
    pack(target, archive)
    # sha256sum -c로도 확인할 수 있는 형식.
    checksum = digest(archive)
    (output / f"{archive.name}.sha256.txt").write_text(f"{checksum}  {archive.name}\n", "utf-8")

    print(f"폴더: {target}")
    print(f"압축 파일: {archive} ({archive.stat().st_size / 1024 / 1024:.1f} MB)")
    print(f"SHA-256: {checksum}")
    leaks = find_leaks(target)
    print(f"이 PC의 사용자 이름이나 저장소 경로가 든 파일: {len(leaks)}개")
    for name, found in leaks:
        print(f"- {name}: {', '.join(found)}")


def find_problems(kind: Kind) -> list[str]:
    sources = [SOURCE / kind.guide, CLEANUP / "이전 도구 정리.bat", CLEANUP / "cleanup-legacy.ps1"]
    sources += [SOURCE / name for name in kind.scripts.values()] + [SOURCE / "tools" / name for name in kind.tools]
    return find_missing(sources + [BUILT / name for name in REQUIRED]) or find_app_problems(BUILT)


def find_missing(paths: list[Path]) -> list[str]:
    return [f"파일이 없습니다: {path}" for path in paths if not path.is_file()]


def find_app_problems(app: Path) -> list[str]:
    """앱 폴더가 지금 소스와 다른 곳. REQUIRED의 파일이 모두 있어야 한다."""
    problems = []
    if not winapi.file_version(str(app / "cli/sonyvolte.exe")):
        problems.append("cli/sonyvolte.exe에 버전이 없습니다")
    if packed_sources(app) != {
        path.relative_to(ENGINE).with_suffix(".pyc").as_posix(): importlib.util.source_hash(path.read_bytes())
        for path in ENGINE.rglob("*.py")
    }:
        problems.append("앱에 든 엔진이 지금 소스와 다릅니다. src/cli/build.py로 다시 묶으세요")
    for name, place in COPIED.items():
        original = REPOSITORY / place
        for path in files(original) if original.is_dir() else [original]:
            built = app / name / path.relative_to(original)
            if not built.is_file() or built.read_bytes() != path.read_bytes():
                problems.append(f"지금 소스와 다릅니다. 앱을 새로 빌드하세요: {built.relative_to(app)}")
    folder = app / "필수 프로그램" / "Driver"
    if {str(path.relative_to(folder)) for path in folder.rglob("*.inf")} != {driver.path for driver in drivers.DRIVERS}:
        problems.append("앱 폴더의 드라이버가 필수 드라이버 목록과 다릅니다")
    notices = (app / "THIRD-PARTY-NOTICES.txt").read_text("utf-8")
    for name in sorted(set(re.findall(r"(?:licenses|bin\\Assets\\Fonts)\\[\w.-]+\.txt", notices))):
        if not (app / name).is_file():
            problems.append(f"고지 문서가 가리키는 파일이 없습니다: {name}")
    expected = json.loads((app / "defaults.json").read_text("utf-8"))["settings"]["bundled.magiskVersion"]
    packages = list((app / "util").glob("Magisk-*.apk"))
    versions = [apk.read_info(path).version_name for path in packages]
    if not expected or versions != [expected]:
        problems.append(f"Magisk 버전이 다릅니다: defaults.json {expected or '없음'}, 앱 폴더 {versions or '없음'}")
    return problems


def packed_sources(app: Path) -> dict[str, bytes]:
    """묶은 엔진의 모듈과 소스의 해시. src/cli/build.py는 .pyc의 머리글(8~16바이트)에 해시를 넣는다."""
    with zipfile.ZipFile(app / "cli/runtime/engine.zip") as engine:
        return {name: engine.read(name)[8:16] for name in engine.namelist()}


def copy_app(app: Path, target: Path) -> None:
    """앱의 data(설정, 작업 기록, 모뎀 백업)와 PDB를 빼고 복사한다."""

    def excluded(folder: str, names: list[str]) -> set[str]:
        path = Path(folder)
        found = {name for name in names if name.lower().endswith(".pdb")}
        if path == app:
            found |= {"data"} & set(names)
        return found

    shutil.copytree(app, target, ignore=excluded)


def copy(target: Path, kind: Kind) -> None:
    copy_app(BUILT, target / "SonyVoLTE")
    (target / "tools").mkdir()
    for name in kind.tools:
        shutil.copyfile(SOURCE / "tools" / name, target / "tools" / name)
    for name, original in kind.scripts.items():
        shutil.copyfile(SOURCE / original, target / name)
    shutil.copyfile(SOURCE / kind.guide, target / kind.guide)
    # 정리 도구의 bat은 같은 폴더의 ps1을 부른다.
    shutil.copyfile(CLEANUP / "이전 도구 정리.bat", target / "1. 이전 도구 정리.bat")
    shutil.copyfile(CLEANUP / "cleanup-legacy.ps1", target / "cleanup-legacy.ps1")


def write_lists(target: Path) -> None:
    bundle = {
        "commit": git("rev-parse", "--short", "HEAD"),
        # 커밋하지 않은 소스로 만들었는지.
        "modified": bool(git("status", "--porcelain", "--", "src", "tests/remote", *COPIED.values())),
        "createdAt": datetime.datetime.now().astimezone().isoformat(timespec="seconds"),
        "appVersion": winapi.file_version(str(BUILT / "SonyVoLTE.exe")),
        "cliVersion": winapi.file_version(str(BUILT / "cli/sonyvolte.exe")),
    }
    (target / "bundle.json").write_text(json.dumps(bundle, ensure_ascii=False, indent=2) + "\n", "utf-8")
    lines = [f"{digest(path)} {str(path.relative_to(target))}\n" for path in files(target)]
    (target / "files.txt").write_text("".join(lines), "utf-8")


def pack(target: Path, archive: Path) -> None:
    # zipfile은 한글 이름에 UTF-8 표시를 붙이므로 Windows 탐색기에서 깨지지 않는다.
    with zipfile.ZipFile(archive, "x", zipfile.ZIP_DEFLATED, strict_timestamps=False) as package:
        for path in files(target):
            package.write(path, path.relative_to(target.parent).as_posix())


def files(folder: Path) -> list[Path]:
    return sorted(path for path in folder.rglob("*") if path.is_file())


def digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def git(*arguments: str) -> str:
    command = ["git", *arguments]
    return subprocess.run(command, cwd=REPOSITORY, capture_output=True, encoding="utf-8", check=True).stdout.strip()


def find_leaks(target: Path, allowed: str = "") -> list[tuple[str, list[str]]]:
    """이 PC의 사용자 폴더 이름과 저장소 경로가 든 파일. 압축 파일은 안쪽도 본다. allowed에 적은 글은 보지 않는다."""
    texts = {"사용자 이름": [Path.home().name, os.environ.get("USERNAME", "")]}
    root = str(REPOSITORY)
    texts["저장소 경로"] = [root, root.replace("\\", "/"), root.replace("\\", "\\\\")]
    needles = {
        label: {text.lower().encode(encoding) for text in values if text for encoding in ("utf-8", "utf-16-le")}
        for label, values in texts.items()
    }

    def look(name: str, content: bytes) -> list[tuple[str, list[str]]]:
        # bytes.lower()는 ASCII만 바꾸므로 UTF-16에서도 쓸 수 있다.
        lowered = content.lower()
        for text in {allowed.lower().encode(encoding) for encoding in ("utf-8", "utf-16-le")} - {b""}:
            lowered = lowered.replace(text, b"\0")
        labels = [label for label, values in needles.items() if any(value in lowered for value in values)]
        found = [(name, labels)] if labels else []
        if content[:4] == b"PK\x03\x04" and zipfile.is_zipfile(io.BytesIO(content)):
            with zipfile.ZipFile(io.BytesIO(content)) as package:
                for entry in package.infolist():
                    found += look(f"{name} > {entry.filename}", package.read(entry))
        return found

    return [item for path in files(target) for item in look(str(path.relative_to(target)), path.read_bytes())]


if __name__ == "__main__":
    main()
