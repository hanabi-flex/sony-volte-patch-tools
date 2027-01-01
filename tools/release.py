"""
배포할 ZIP을 만든다. 저장소의 작업 폴더에서 실행한다.

    build/python/3.12.16/python.exe -B -X utf8 tools/release.py build/release/1.0-dev1

배포할 커밋에서 새로 만든 build/app이 있어야 한다. 순서는 docs/구현 안내.md의 '버전과 배포'에 있다. 받은 폴더에
SonyVoLTE-<버전>.zip, 이전 도구 정리를 담은 SonyVoLTE-<버전>-cleanup.zip과 각각의 SHA-256을 적은 파일을 만든다. 앱의 ZIP에는
SonyVoLTE 폴더 하나만 있고 그 안에 앱과, 앱이 스스로 업데이트할 때 쓰는 파일 목록(bin/release.json)만 든다. 번역 템플릿으로 따로
올릴 언어 파일 3개도 함께 둔다. build/app은 고치지 않으며, 앱 폴더의 data(설정, 작업 기록, 모뎀 백업)와 PDB는 넣지 않는다.
문제가 하나라도 있으면 모두 적고 ZIP을 만들지 않는다. C# 소스와 앱의 DLL이 맞는지는 알 수 없으므로 앱은 반드시 새로 게시한다.
"""

from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import stat
import sys
import xml.etree.ElementTree as ElementTree
import zipfile
from pathlib import Path

# 시험 묶음을 만드는 도구와 앱을 확인하고 압축하는 부분을 함께 쓴다.
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tests" / "remote"))
import prepare  # noqa: E402

from sonyvolte import apk, drivers, tools, updater, winapi  # noqa: E402

TOP = "SonyVoLTE"
# 이전 도구 정리는 앱과 따로 받게 한다. src/cleanup에는 이 PC에서 정리한 백업이 남아 있을 수 있어 파일을 하나씩 정한다.
CLEANUP = "SonyVoLTE-Cleanup"
CLEANUP_FILES = ("src/cleanup/이전 도구 정리.bat", "src/cleanup/cleanup-legacy.ps1", "LICENSE")
# 앱에 적힌 저장소 주소와 저작권의 공개 계정. PC의 사용자 이름이 이 안에 들어 있어도 문제로 보지 않는다.
ACCOUNT = "hanabi-flex"

# 버전을 적은 소스와 찾는 방법. 첫 번째를 기준으로 비교한다.
VERSIONS = {
    "src/app/Directory.Build.props": r"<Version>(.+)</Version>",
    "src/engine/sonyvolte/__init__.py": r'^__version__ = "(.+)"$',
    "src/engine/pyproject.toml": r'^version = "([^"]+)"',
    "src/skills/sony-volte/SKILL.md": r'^ *version: "(.+)"$',
}
BUILT_VERSIONS = ("SonyVoLTE.exe", "bin/SonyVoLTE.dll", "bin/SonyVoLTE.Core.dll", "cli/sonyvolte.exe")
VERSION = re.compile(r"\d+\.\d+(-(dev|hotfix)[1-9]\d*)?", re.ASCII)

LANGUAGES = ("ko-KR", "en-US", "ja-JP")

# 앱 폴더의 맨 위에 둘 수 있는 것. .NET과 Windows App SDK의 파일은 bin에 있다.
TOP_LEVEL = {"SonyVoLTE.exe", "bin", "cli", "util", "필수 프로그램", *prepare.COPIED}
# 앱 폴더에 있어야 할 파일의 이름. 여기에 없는 파일은 앱이 아닌 것으로 본다. Windows App SDK를 바꿔 새 파일이 생기면 더한다.
# lang, skills, licenses, util과 필수 프로그램은 아래에서 파일마다 확인한다.
APP_FILES = re.compile(
    "|".join((
        r"SonyVoLTE\.exe",
        r"bin/[^/]+\.(dll|winmd|pri)",
        # 앱을 실행하는 파일은 맨 위에만 둔다. bin의 SonyVoLTE.exe는 앱 폴더를 잘못 찾는다.
        r"bin/(RestartAgent|createdump)\.exe",
        r"bin/SonyVoLTE\.(deps|runtimeconfig)\.json",
        r"bin/[^/]+/Microsoft\.UI\.Xaml(\.Phone)?\.dll\.mui",
        r"bin/Microsoft\.UI\.Xaml/Assets/(map\.html|NoiseAsset_256x256_PNG\.png)",
        r"bin/Assets/(app\.ico|Fonts/PretendardJP[^/]+)",
        r"cli/sonyvolte\.exe",
        r"cli/runtime/[^/]+\.(dll|pyd|zip|txt|_pth)",
        r"(lang|skills|licenses|util|필수 프로그램)/.+",
        r"defaults\.json|LICENSE|NOTICE\.txt|THIRD-PARTY-NOTICES\.txt",
    )),
    re.IGNORECASE,
)  # fmt: skip

# 함께 넣는 파일의 SHA-256. INF 5개의 값은 src/engine/sonyvolte/drivers.py에 있다. 2026-12-31에 build/app에 든 파일에서
# 잰 값이며, Magisk는 공개 전 점검에서 공식 릴리스 v30.7의 파일과 같다고 확인한 값과 맞추어 보았다. 받는 곳은
# docs/구현 안내.md의 '함께 넣는 도구'에 있다.
DRIVER = "필수 프로그램/Driver/"
QUD = DRIVER + "qud-win-v1.00.95.10/"
PLATFORM_TOOLS = "필수 프로그램/platform-tools/"
BUNDLED = {
    "util/Magisk-30.7(30700).apk": "e0d32d2123532860f97123d927b1bb86c4e08e6fd8a48bfc6b5bee0afae9ebd5",
    QUD + "qcfilter.cat": "e2c36fb60a0f9baf0721a0c182b1b7701a319677766ecb01ec79c47e254ca308",
    QUD + "qcwdfserial.cat": "d4a483c768e4b47c16266ae10a45112fa3982d54346f9a9c733363912bf04168",
    QUD + "qcwwan.cat": "7544f9015f68883980fee853825a73c2417879bf349006670b4aabc5d3e3ef1b",
    QUD + "qdbusb.cat": "6dda73365748b551f2bd751a93be4a8f9409bc33adb5a99f0031f337dbea4f7b",
    QUD + "filter/amd64/qcusbfilter.sys": "54045e5d3c8f8f8d4695e8c7c2dd423dcb131d3f7d4212a2784bbb844d0c2dd6",
    QUD + "ndis/amd64/qcusbwwan.sys": "a31f5f9171cd82a15aa6695380ce00d6412d1d92d20983a638601bc6931b797d",
    QUD + "qdss/amd64/qdbusb.sys": "fca363b0bac32f7e286375da02e0a90349c609e0ff96c45f337cef89a5eb8617",
    QUD + "wdfserial/amd64/qcwdfserial.sys": "f109b03717a4abacce519a17c66b691f8bbadd13756de54acac2eab5e2a9e054",
    PLATFORM_TOOLS + "adb.exe": "0e606318957baac81b997ccd8ee4bcdff79964a9921da07c716aea3e8d856af7",
    PLATFORM_TOOLS + "fastboot.exe": "e1b1537a9f5e73c746a96f6f2fe3461477320867a4206b7ece138ac1aeef5300",
    PLATFORM_TOOLS + "AdbWinApi.dll": "db92f418f6c384faeebccadbc592fb339af3d51ecfec3ec04bd3572080247bae",
    PLATFORM_TOOLS + "AdbWinUsbApi.dll": "3ba13420d47c60d958e0d5b333440f9895704879bb7c983b55f195717f621a3e",
    PLATFORM_TOOLS + "libwinpthread-1.dll": "06e94287b2025b22d6c6665a3a49f20bd115a301db0e5635931e041b41f25dec",
    PLATFORM_TOOLS + "NOTICE.txt": "51fad5f1496aad5b898f3e2526c433fd6a996d7a11e78a3b35879f4807e3ae00",
    PLATFORM_TOOLS + "source.properties": "a2abc4b12c27a0661ff872eb090c23bdc8d3cace2809359d21f30ff247153dfa",
}

EFSTOOLS = "util/EfsTools/"
EFSTOOLS_DEPS = "EfsTools.deps.json"
# deps.json에 나오지 않는 파일.
EFSTOOLS_OTHERS = {EFSTOOLS_DEPS, "EfsTools.exe", "EfsTools.dll.config", "EfsTools.runtimeconfig.json", "License.md"}


def main() -> None:
    if len(sys.argv) != 2:
        sys.exit("만들 폴더를 적으세요. 예: build/release/1.0-dev1")
    make(prepare.BUILT, Path(sys.argv[1]).resolve())


def make(app: Path, output: Path) -> None:
    if not app.is_dir():
        sys.exit(f"앱 폴더가 없습니다: {app}")
    if output.exists():
        sys.exit(f"이미 있는 폴더입니다: {output}")
    if output.is_relative_to(app):
        sys.exit(f"앱 폴더 안에는 만들 수 없습니다: {output}")
    commit = prepare.git("rev-parse", "HEAD")
    uncommitted = find_uncommitted()

    output.mkdir(parents=True)
    try:
        # 확인한 것과 압축한 것이 같도록 복사본을 확인하고 압축한다.
        staged = output / TOP
        prepare.copy_app(app, staged)
        stop_if(uncommitted + find_problems(staged))
        version = source_versions()[0]
        write_list(staged, version)
        # 앱에 든 파일을 그대로 쓴다. 소스와 같은지는 위에서 확인했다.
        templates = [f"{locale}.json" for locale in LANGUAGES]
        for name in templates:
            shutil.copyfile(staged / "lang" / name, output / name)
        archives = [pack(staged, output / f"{TOP}-{version}.zip"), make_cleanup(output, version)]
    except BaseException:
        remove(output)
        raise

    print(f"커밋: {commit}")
    print(f"버전: {version}")
    for archive in archives:
        size = archive.stat().st_size
        print(f"압축 파일: {archive}")
        print(f"크기: {size:,}바이트({size / 1024 / 1024:.1f} MB)")
        print(f"SHA-256: {prepare.digest(archive)}")
    print(f"번역 템플릿: {', '.join(templates)}")


def write_list(staged: Path, version: str) -> None:
    """앱이 스스로 업데이트할 때 쓰는 파일 목록. 이 목록이 있는 폴더만 업데이트하므로 build/app에는 두지 않는다."""
    found = {path.relative_to(staged).as_posix(): prepare.digest(path) for path in prepare.files(staged)}
    content = {"formatVersion": 1, "version": version, "files": dict(sorted(found.items()))}
    with open(staged / updater.LIST, "w", encoding="utf-8", newline="\n") as stream:
        json.dump(content, stream, ensure_ascii=False, indent=1)
        stream.write("\n")


def make_cleanup(output: Path, version: str) -> Path:
    staged = output / CLEANUP
    staged.mkdir()
    for name in CLEANUP_FILES:
        source = prepare.REPOSITORY / name
        stop_if([] if source.is_file() else [f"파일이 없습니다: {name}"])
        shutil.copyfile(source, staged / source.name)
    stop_if([f"이 PC의 정보({', '.join(labels)})가 들어 있습니다: {name}" for name, labels in prepare.find_leaks(staged, ACCOUNT)])
    return pack(staged, output / f"{TOP}-{version}-cleanup.zip")


def pack(staged: Path, archive: Path) -> Path:
    """확인한 폴더를 압축하고 SHA-256 파일을 만든 뒤 폴더를 지운다."""
    # 확인을 마치기 전에 끝나면 ZIP으로 보이지 않게 한다.
    partial = archive.with_name(f"{archive.name}.partial")
    prepare.pack(staged, partial)
    stop_if(find_archive_problems(partial, staged))
    remove(staged)
    listed = archive.with_name(f"{archive.name}.sha256.txt")
    listed.write_text(f"{prepare.digest(partial)}  {archive.name}\n", "utf-8", newline="\n")
    partial.rename(archive)
    return archive


def remove(folder: Path) -> None:
    def retry(function, path, _) -> None:
        # Windows에서는 읽기 전용 파일을 지울 수 없다.
        os.chmod(path, stat.S_IWRITE)
        function(path)

    shutil.rmtree(folder, onexc=retry)


def stop_if(problems: list[str]) -> None:
    if problems:
        lines = "\n".join(f"- {problem}" for problem in dict.fromkeys(problems))
        sys.exit(f"ZIP을 만들지 않았습니다.\n{lines}")


def find_uncommitted() -> list[str]:
    lines = prepare.git("-c", "core.quotePath=false", "status", "--porcelain", "--untracked-files=all").splitlines()
    return [f"커밋하지 않은 변경이 있습니다: {line.split(maxsplit=1)[1]}" for line in lines]


def find_problems(app: Path) -> list[str]:
    problems = [f"파일이 없습니다: {name}" for name in (*prepare.REQUIRED, *prepare.COPIED) if not (app / name).exists()]
    checks = [] if problems else [prepare.find_app_problems]
    checks += [
        find_version_problems, find_extra_copies, find_language_problems, find_empty_defaults, find_bundled_problems,
        find_efstools_problems,
    ]  # fmt: skip
    for check in checks:
        try:
            problems += check(app)
        except (OSError, ValueError, LookupError, AttributeError, SyntaxError, zipfile.BadZipFile, apk.NotApk) as error:
            # 깨진 파일이 있어도 나머지를 마저 확인한다.
            problems.append(f"읽을 수 없는 파일이 있어 확인을 마치지 못했습니다({check.__name__}): {error!r}")
    names = [path.relative_to(app).as_posix() for path in prepare.files(app)]
    problems += [f"배포하지 않는 파일입니다: {name}" for name in names if is_forbidden(name)]
    problems += find_top_level_problems(names)
    problems += [
        f"앱의 파일이 아닙니다: {name}" for name in names if name.split("/")[0] in TOP_LEVEL and not APP_FILES.fullmatch(name)
    ]
    for name, labels in prepare.find_leaks(app, allowed=ACCOUNT):
        problems.append(f"이 PC의 정보({', '.join(labels)})가 들어 있습니다: {name}")
    return problems


def find_top_level_problems(names: list[str]) -> list[str]:
    """맨 위에 정한 것만 있는지. 예전 배치의 폴더에 게시하면 수백 개가 남으므로 한 줄로 적는다."""
    found = sorted({name.split("/")[0] for name in names} - TOP_LEVEL)
    if not found:
        return []
    more = f" 외 {len(found) - 5}개" if len(found) > 5 else ""
    return [
        f"앱 폴더의 맨 위에 앱의 것이 아닌 파일이나 폴더가 있습니다: {', '.join(found[:5])}{more}. "
        "docs/구현 안내.md의 '버전과 배포' 3번에 적은 방법으로 치우고 다시 게시하세요"
    ]


def source_versions() -> list[str | None]:
    found = []
    for place, pattern in VERSIONS.items():
        match = re.search(pattern, (prepare.REPOSITORY / place).read_text("utf-8"), re.MULTILINE)
        found.append(match[1] if match else None)
    return found


def find_version_problems(app: Path) -> list[str]:
    found = dict(zip(VERSIONS, source_versions(), strict=True))
    found |= {name: winapi.file_version(str(app / name)) for name in BUILT_VERSIONS if (app / name).is_file()}
    first = next(iter(VERSIONS))
    version = found.pop(first)
    if not version or not VERSION.fullmatch(version):
        return [f"버전의 형식이 다릅니다: {first} {version or '없음'}"]
    # pyproject.toml에는 Python의 표기로 적는다.
    python = version.replace("-dev", ".dev").replace("-hotfix", ".post")
    return [
        f"버전이 {first}의 {version}과 다릅니다: {name} {value or '없음'}"
        for name, value in found.items()
        if value != (python if name.endswith("pyproject.toml") else version)
    ]


def find_extra_copies(app: Path) -> list[str]:
    """소스에서 지웠지만 앱 폴더에 남은 파일. 게시해도 전에 만든 파일은 지워지지 않는다."""
    problems = []
    for name, place in prepare.COPIED.items():
        source = prepare.REPOSITORY / place
        if source.is_dir():
            extra = [path.relative_to(app / name) for path in prepare.files(app / name)]
            problems += [f"소스에 없는 파일입니다: {(name / path).as_posix()}" for path in extra if not (source / path).is_file()]
    return problems


def find_language_problems(app: Path) -> list[str]:
    paths = {locale: app / "lang" / f"{locale}.json" for locale in LANGUAGES}
    missing = [f"파일이 없습니다: lang/{path.name}" for path in paths.values() if not path.is_file()]
    if missing:
        return missing
    strings = {locale: json.loads(path.read_text("utf-8"))["strings"] for locale, path in paths.items()}
    base = strings[LANGUAGES[0]].keys()
    problems = []
    for locale, texts in strings.items():
        problems += [f"빈 문구가 있습니다: {locale} {key}" for key, text in texts.items() if not text.strip()]
        problems += [f"문구의 키가 {LANGUAGES[0]}와 다릅니다: {locale} {key}" for key in sorted(base ^ texts.keys())]
    return problems


def find_empty_defaults(app: Path) -> list[str]:
    path = app / "defaults.json"
    if not path.is_file():
        return ["파일이 없습니다: defaults.json"]
    settings = json.loads(path.read_text("utf-8"))["settings"]
    return [
        f"defaults.json의 값이 비어 있습니다: {key}"
        for key, value in settings.items()
        if key.startswith(("urls.", "apps.")) and not value.strip()
    ]


def find_bundled_problems(app: Path) -> list[str]:
    """util과 필수 프로그램에 정한 파일만 있는지."""
    expected = BUNDLED | {DRIVER + driver.path.replace("\\", "/"): driver.sha256 for driver in drivers.DRIVERS}
    found = {path.relative_to(app).as_posix(): path for name in ("util", "필수 프로그램") for path in prepare.files(app / name)}
    allowed = set(expected)
    if EFSTOOLS + EFSTOOLS_DEPS in found:
        allowed |= {EFSTOOLS + name for name in efstools_files(found[EFSTOOLS + EFSTOOLS_DEPS])}
    else:
        # 목록이 없으면 EfsTools의 다른 파일은 비교할 수 없다.
        found = {name: path for name, path in found.items() if not name.startswith(EFSTOOLS)}
        allowed.add(EFSTOOLS + EFSTOOLS_DEPS)
    problems = [f"파일이 없습니다: {name}" for name in sorted(allowed - found.keys())]
    problems += [f"정한 파일이 아닙니다: {name}" for name in sorted(found.keys() - allowed)]
    problems += [
        f"SHA-256이 다릅니다: {name}"
        for name, checksum in expected.items()
        if name in found and prepare.digest(found[name]) != checksum
    ]
    return problems


def efstools_files(deps: Path) -> set[str]:
    """dotnet publish가 deps.json에 적은 파일과 EFSTOOLS_OTHERS. 언어별 DLL은 언어 이름의 폴더에 있다."""
    names = set(EFSTOOLS_OTHERS)
    for target in json.loads(deps.read_text("utf-8"))["targets"].values():
        for library in target.values():
            for path in (*library.get("runtime", {}), *library.get("native", {})):
                names.add(path.rpartition("/")[2])
            for path, resource in library.get("resources", {}).items():
                names.add(f"{resource['locale']}/{path.rpartition('/')[2]}")
    return names


def find_efstools_problems(app: Path) -> list[str]:
    """docs/구현 안내.md의 '함께 넣는 도구'에서 게시한 뒤 확인하는 것."""
    folder = app / EFSTOOLS
    names = ("EfsTools.exe", "EfsTools.dll", "EfsTools.runtimeconfig.json", "EfsTools.dll.config", "License.md")
    problems = [f"파일이 없습니다: {EFSTOOLS}{name}" for name in names if not (folder / name).is_file()]
    if problems:
        return problems
    lowest = ".".join(map(str, tools._MIN_EFSTOOLS))
    for name in ("EfsTools.exe", "EfsTools.dll"):
        version = winapi.file_version(str(folder / name)) or ""
        if not re.match(r"\d+\.\d+", version) or tools._is_older(version, tools._MIN_EFSTOOLS):
            problems.append(f"{name}의 버전이 {lowest}보다 낮거나 없습니다: {version or '없음'}")
    options = json.loads((folder / "EfsTools.runtimeconfig.json").read_text("utf-8"))["runtimeOptions"]
    if not options.get("includedFrameworks") or not all((folder / name).is_file() for name in ("hostfxr.dll", "coreclr.dll")):
        problems.append("EfsTools에 .NET이 함께 들어 있지 않습니다")
    element = ElementTree.parse(folder / "EfsTools.dll.config").getroot().find("efstool")
    port = None if element is None else element.get("port")
    if port != "auto":
        problems.append(f"EfsTools 설정의 포트가 auto가 아닙니다: {port or '없음'}")
    return problems


def is_forbidden(name: str) -> bool:
    *folders, file = name.lower().split("/")
    return "data" in folders or file.endswith((".pdb", ".log"))


def find_archive_problems(archive: Path, staged: Path) -> list[str]:
    """ZIP을 다시 열어 확인한 복사본과 같은지 본다."""
    expected = {path.relative_to(staged.parent).as_posix(): prepare.digest(path) for path in prepare.files(staged)}
    with zipfile.ZipFile(archive) as package:
        names = package.namelist()
        found = {name: hashlib.sha256(package.read(name)).hexdigest() for name in names}
    problems = []
    if len(names) != len(found) or found != expected:
        problems.append("ZIP의 내용이 확인한 파일과 다릅니다")
    problems += [f"배포하지 않는 파일이 ZIP에 있습니다: {name}" for name in names if is_forbidden(name)]
    return problems


if __name__ == "__main__":
    main()
