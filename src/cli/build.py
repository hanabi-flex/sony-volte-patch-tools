"""
엔진을 앱 폴더의 cli\\sonyvolte.exe로 묶는다. 저장소의 작업 폴더에서 실행한다.

    build/python/3.12.16/python.exe -B src/cli/build.py build/app

Python은 docs/구현 안내.md의 'CLI 묶음'대로 먼저 받아 둔다. 실행 파일은 Windows에 든 .NET Framework의 컴파일러로 만들고, Python은 이 도구를 실행한 것에서 필요한
파일만 복사한다. 이미 있는 cli 폴더는 새로 만든 것으로 바꾼다.
"""

from __future__ import annotations

import os
import py_compile
import re
import shutil
import subprocess
import sys
import time
import zipfile
from pathlib import Path

REPOSITORY = Path(__file__).resolve().parents[2]
SOURCE = Path(__file__).resolve().parent
ENGINE = REPOSITORY / "src" / "engine"
ICON = REPOSITORY / "src/app/SonyVoLTE.App/Assets/app.ico"
COMPILER = Path(os.environ["SystemRoot"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"

PYTHON = Path(sys.base_prefix)
# 이보다 낮은 3.12에는 알려진 보안 문제가 있다. PC에 설치된 Python으로 잘못 묶지 않게 한다.
_MIN_PYTHON = (3, 12, 16)
TAG = f"python{sys.version_info.major}{sys.version_info.minor}"

# 엔진이 쓰지 않는 표준 라이브러리.
UNUSED_PACKAGES = {
    "__pycache__", "ensurepip", "idlelib", "lib2to3", "pydoc_data", "site-packages", "sqlite3", "test", "tkinter",
    "turtledemo", "venv",
}  # fmt: skip
UNUSED_BINARIES = {"_msi.pyd", "_sqlite3.pyd", "_tkinter.pyd", "sqlite3.dll", "tcl86t.dll", "tk86t.dll", "zlib1.dll"}

_ATTEMPTS = 5


def main() -> None:
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    if sys.version_info[:2] != (3, 12) or sys.version_info < _MIN_PYTHON or sys.maxsize < 2**32:
        sys.exit(f"64비트 Python {'.'.join(map(str, _MIN_PYTHON))} 이상의 3.12로 실행하세요: {sys.executable}")
    app = Path(sys.argv[1]).resolve()
    if not (app / "defaults.json").is_file():
        sys.exit(f"앱 폴더가 아닙니다: {app}")

    target, built, old = app / "cli", app / "cli-new", app / "cli-old"
    if old.exists() and not target.exists():
        # 앞의 실행이 바꾸는 도중에 끝났다.
        old.rename(target)
    require_idle(target)
    # tempfile로 만든 폴더는 만든 계정만 읽을 수 있다. 앱 폴더의 권한을 물려받게 바로 만든다.
    for leftover in (built, old):
        if leftover.exists():
            shutil.rmtree(leftover)
    try:
        build(built)
        replace(target, built, old)
    finally:
        shutil.rmtree(built, ignore_errors=True)
    shutil.rmtree(old, ignore_errors=True)
    size = sum(path.stat().st_size for path in target.rglob("*") if path.is_file())
    print(f"{target / 'sonyvolte.exe'} (Python {sys.version.split()[0]}, {size / 1e6:.1f}MB)")


def require_idle(target: Path) -> None:
    if is_running(target):
        sys.exit(f"CLI가 실행 중입니다. 끝난 뒤에 다시 하세요: {target}")


def is_running(target: Path) -> bool:
    """실행 중인 CLI는 이 DLL을 불러 두었으므로 쓰기로 열 수 없다. 폴더의 이름은 실행 중에도 바뀐다."""
    try:
        (target / "runtime" / f"{TAG}.dll").open("r+b").close()
    except PermissionError:
        return True
    except FileNotFoundError:
        pass
    return False


def replace(target: Path, built: Path, old: Path) -> None:
    """바꾸지 못하면 있던 폴더를 되돌린다."""
    # 묶는 동안 실행했을 수도 있다.
    require_idle(target)
    if target.exists():
        target.rename(old)
    for left in reversed(range(_ATTEMPTS)):
        try:
            built.rename(target)
            return
        except OSError:
            # 백신이 새 파일을 검사하는 동안에는 이름을 바꿀 수 없다.
            if not left:
                if old.exists():
                    old.rename(target)
                raise
            time.sleep(1)


def build(target: Path) -> None:
    runtime = target / "runtime"
    runtime.mkdir(parents=True)
    compile_launcher(target / "sonyvolte.exe")
    for name in (f"{TAG}.dll", "python3.dll", "vcruntime140.dll", "vcruntime140_1.dll"):
        shutil.copy2(PYTHON / name, runtime)
    for path in (PYTHON / "DLLs").iterdir():
        if path.suffix in (".pyd", ".dll") and path.name not in UNUSED_BINARIES and "_test" not in path.name:
            shutil.copy2(path, runtime)
    pack(runtime / f"{TAG}.zip", PYTHON / "Lib", modules(PYTHON / "Lib"))
    pack(runtime / "engine.zip", ENGINE, modules(ENGINE))
    # 이 파일이 있으면 Python은 여기에 적은 곳에서만 모듈을 찾는다.
    (runtime / f"{TAG}._pth").write_text(f"{TAG}.zip\nengine.zip\n.\n", encoding="utf-8")
    shutil.copy2(PYTHON / "LICENSE.txt", runtime / "LICENSE-Python.txt")
    # Astral의 Python에 든 LICENSE.txt에는 OpenSSL과 libffi의 고지가 없다.
    shutil.copy2(SOURCE / "LICENSE-libraries.txt", runtime)


def compile_launcher(executable: Path) -> None:
    text = (ENGINE / "sonyvolte" / "__init__.py").read_text(encoding="utf-8")
    version = re.search(r'^__version__ = "([^"]+)"$', text, re.MULTILINE)[1]
    generated = executable.with_suffix(".cs")
    generated.write_text(
        f"""using System.Reflection;
[assembly: AssemblyTitle("SONY VoLTE Patch Tools CLI")]
[assembly: AssemblyProduct("SONY VoLTE Patch Tools")]
[assembly: AssemblyInformationalVersion("{version}")]
[assembly: AssemblyFileVersion("{version.partition("-")[0]}.0")]
internal static partial class Launcher
{{
    private const string PythonLibrary = "{TAG}.dll";
}}
""",
        encoding="utf-8-sig",
    )
    command = [
        COMPILER, "/nologo", "/noconfig", "/reference:System.dll", "/target:exe", "/platform:x64", "/optimize+", "/warnaserror+", "/codepage:65001",
        "/utf8output", f"/win32icon:{ICON}", f"/win32manifest:{SOURCE / 'cli.manifest'}", f"/out:{executable}",
        SOURCE / "Launcher.cs", generated,
    ]  # fmt: skip
    completed = subprocess.run(command, capture_output=True, encoding="utf-8")
    generated.unlink()
    if completed.returncode:
        sys.exit(completed.stdout)


def modules(root: Path) -> list[Path]:
    """root에서 배포할 .py 파일."""
    found = []
    for folder, folders, names in os.walk(root):
        folders[:] = sorted(name for name in folders if name not in UNUSED_PACKAGES)
        found += [Path(folder) / name for name in sorted(names) if name.endswith(".py")]
    return found


def pack(archive: Path, root: Path, sources: list[Path]) -> None:
    """미리 컴파일해 담는다. 실행할 때 앱 폴더에 __pycache__를 만들지 않고, 처음 실행도 느리지 않다."""
    compiled = archive.with_suffix(".pyc")
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as package:
        for source in sources:
            name = source.relative_to(root).with_suffix(".pyc").as_posix()
            py_compile.compile(
                str(source), str(compiled), name, doraise=True, invalidation_mode=py_compile.PycInvalidationMode.UNCHECKED_HASH
            )
            package.write(compiled, name)
    compiled.unlink()


if __name__ == "__main__":
    main()
