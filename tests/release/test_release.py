"""
tools/release.py가 문제를 찾으면 ZIP을 만들지 않는지. 작은 가짜 저장소와 앱 폴더를 쓴다.

    build/python/3.12.16/python.exe -B -X utf8 -m unittest discover -s tests/release
"""

import contextlib
import hashlib
import io
import json
import os
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest import mock

REPOSITORY = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(REPOSITORY / name) for name in ("tools", "src/cli", "tests/engine")]

import build  # noqa: E402
import release  # noqa: E402
from support import write_apk  # noqa: E402

prepare, drivers, winapi = release.prepare, release.drivers, release.winapi

VERSION = "1.0-dev1"
USER = "release-tester"
MAGISK = "util/Magisk-30.7(30700).apk"
EFSTOOLS = "util/EfsTools/"
DEPS = {
    "targets": {
        "net10.0": {},
        "net10.0/win-x64": {
            "EfsTools/0.14.3": {
                "runtime": {"EfsTools.dll": {}},
                "resources": {"ru/EfsTools.resources.dll": {"locale": "ru"}},
            },
            "runtimepack/10.0.0": {"runtime": {"lib/net10.0/System.dll": {}}, "native": {"hostfxr.dll": {}, "coreclr.dll": {}}},
        },
    }
}
TOP_LEVEL = (
    "앱 폴더의 맨 위에 앱의 것이 아닌 파일이나 폴더가 있습니다: {}. "
    "docs/구현 안내.md의 '버전과 배포' 3번에 적은 방법으로 치우고 다시 게시하세요"
)
SETTINGS = {"bundled.magiskVersion": "30.7", "urls.guide": "https://example.com", "apps.shizuku.sha256": "00", "tools.adb": ""}


def write(path: Path, content: str | bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(content if isinstance(content, bytes) else content.encode())


def language(**strings: str) -> str:
    return json.dumps({"strings": strings})


def write_repository(repository: Path) -> None:
    for name, content in {
        ".gitignore": "/build/\n",
        "LICENSE": "license",
        "NOTICE.txt": "Copyright (C) 2026 hanabi-flex",
        "THIRD-PARTY-NOTICES.txt": "Notices: licenses\\A-LICENSE.txt",
        "licenses/A-LICENSE.txt": "a",
        "src/cleanup/cleanup-legacy.ps1": "cleanup",
        "src/cleanup/이전 도구 정리.bat": "start",
        "src/app/Directory.Build.props": f"<Project>\n<Version>{VERSION}</Version>\n</Project>\n",
        "src/defaults.json": json.dumps({"settings": SETTINGS}),
        "src/engine/pyproject.toml": '[project]\nversion = "1.0.dev1"  # 1.0-dev1\n',
        "src/engine/sonyvolte/__init__.py": f'__version__ = "{VERSION}"\n',
        "src/lang/ko-KR.json": language(a="가", b="나"),
        "src/lang/en-US.json": language(a="A", b="B"),
        "src/lang/ja-JP.json": language(a="あ", b="い"),
        "src/skills/sony-volte/SKILL.md": f'---\nmetadata:\n  version: "{VERSION}"\n---\n',
    }.items():
        write(repository / name, content)


def write_app(repository: Path, app: Path) -> None:
    """버전이 있는 실행 파일은 내용이 곧 버전이다."""
    for name, place in prepare.COPIED.items():
        source = repository / place
        (shutil.copytree if source.is_dir() else shutil.copyfile)(source, app / name)
    for name in {*prepare.REQUIRED, *release.BUNDLED, "data/settings.json", "data/backup/efs.img", "SonyVoLTE.pdb"}:
        write(app / name, name)
    write(app / "bin/coreclr.dll", "dll")
    for name in release.BUILT_VERSIONS:
        write(app / name, VERSION)
    engine = repository / "src/engine"
    build.pack(app / "cli/runtime/engine.zip", engine, build.modules(engine))
    write_apk(app / MAGISK)
    for driver in drivers.DRIVERS:
        write(app / release.DRIVER / driver.path, driver.name)
    for name, content in {
        "EfsTools.deps.json": json.dumps(DEPS),
        "EfsTools.dll": "0.14.3",
        "EfsTools.dll.config": '<?xml version="1.0"?><configuration><efstool port="auto"/></configuration>',
        "EfsTools.exe": "0.14.3",
        "EfsTools.runtimeconfig.json": json.dumps({"runtimeOptions": {"includedFrameworks": [{"name": "Microsoft.NETCore.App"}]}}),
        "License.md": "MIT",
        "System.dll": "dll",
        "coreclr.dll": "dll",
        "hostfxr.dll": "dll",
        "ru/EfsTools.resources.dll": "dll",
    }.items():
        write(app / EFSTOOLS / name, content)


def git(repository: Path, *arguments: str) -> None:
    options = ["-c", "user.name=test", "-c", "user.email=test@example.com", "-c", "commit.gpgSign=false"]
    subprocess.run(["git", *options, *arguments], cwd=repository, check=True, capture_output=True)


def snapshot(folder: Path) -> dict[str, tuple[bytes, int]]:
    return {str(path): (path.read_bytes(), path.stat().st_mtime_ns) for path in prepare.files(folder)}


class ReleaseTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.template = Path(tempfile.mkdtemp(prefix="sonyvolte-release-"))
        cls.addClassCleanup(release.remove, cls.template)
        write_repository(cls.template)
        git(cls.template, "init", "--quiet")
        git(cls.template, "add", ".")
        git(cls.template, "commit", "--quiet", "-m", "test")
        write_app(cls.template, cls.template / "build/app")

    def setUp(self):
        root = Path(tempfile.mkdtemp(prefix="sonyvolte-release-"))
        self.addCleanup(release.remove, root)
        self.repository = root / "저장소"
        shutil.copytree(self.template, self.repository)
        self.app = self.repository / "build/app"
        self.output = self.repository / "build/release/1.0-dev1"

        def checksum(name: str) -> str:
            return prepare.digest(self.app / name)

        for patch in (
            mock.patch.object(prepare, "REPOSITORY", self.repository),
            mock.patch.object(prepare, "ENGINE", self.repository / "src/engine"),
            mock.patch.object(winapi, "file_version", lambda path: Path(path).read_text("utf-8")),
            mock.patch.object(release, "BUNDLED", {name: checksum(name) for name in release.BUNDLED}),
            mock.patch.object(
                drivers,
                "DRIVERS",
                tuple(drivers.Driver(driver.path, checksum(release.DRIVER + driver.path)) for driver in drivers.DRIVERS),
            ),
            mock.patch.dict(os.environ, {"USERNAME": USER, "USERPROFILE": f"C:\\Users\\{USER}"}),
        ):
            patch.start()
            self.addCleanup(patch.stop)

    def make(self) -> str:
        text = io.StringIO()
        with contextlib.redirect_stdout(text):
            release.make(self.app, self.output)
        return text.getvalue()

    def assert_refused(self, *problems: str) -> None:
        """적힌 문제가 problems와 같고 남은 파일이 없다."""
        with self.assertRaises(SystemExit) as raised:
            self.make()
        first, *lines = str(raised.exception.code).splitlines()
        self.assertEqual(first, "ZIP을 만들지 않았습니다.")
        self.assertEqual(sorted(lines), sorted(f"- {problem}" for problem in problems))
        self.assertFalse(self.output.exists())

    def commit(self) -> None:
        git(self.repository, "commit", "--quiet", "--all", "-m", "test")

    def write_both(self, name: str, content: str) -> None:
        """소스와 앱 폴더에 같은 내용을 넣고 커밋한다."""
        write(self.repository / prepare.COPIED[name.split("/")[0]] / name.partition("/")[2], content)
        write(self.app / name, content)
        self.commit()

    def test_package(self):
        before = snapshot(self.app)
        text = self.make()
        self.assertEqual(snapshot(self.app), before)

        archive = self.output / f"SonyVoLTE-{VERSION}.zip"
        listed = self.output / f"{archive.name}.sha256.txt"
        cleanup = f"SonyVoLTE-{VERSION}-cleanup.zip"
        templates = {"ko-KR.json", "en-US.json", "ja-JP.json"}
        self.assertEqual(
            {path.name for path in self.output.iterdir()},
            {archive.name, listed.name, cleanup, f"{cleanup}.sha256.txt", *templates},
        )
        content = archive.read_bytes()
        checksum = hashlib.sha256(content).hexdigest()
        self.assertEqual(listed.read_bytes(), f"{checksum}  {archive.name}\n".encode())
        commit = subprocess.run(["git", "rev-parse", "HEAD"], cwd=self.repository, capture_output=True, text=True).stdout.strip()
        for value in (commit, VERSION, f"{len(content):,}", checksum):
            self.assertIn(value, text)

        expected = {
            f"SonyVoLTE/{path.relative_to(self.app).as_posix()}": path.read_bytes()
            for path in prepare.files(self.app)
            if path.name != "SonyVoLTE.pdb" and "data" not in path.parts
        }
        listed = {name.removeprefix("SonyVoLTE/"): hashlib.sha256(data).hexdigest() for name, data in expected.items()}
        with zipfile.ZipFile(archive) as package:
            found = {name: package.read(name) for name in package.namelist()}
            self.assertEqual(
                json.loads(found.pop("SonyVoLTE/bin/release.json")), {"formatVersion": 1, "version": VERSION, "files": listed}
            )
            self.assertEqual(found, expected)
            for name in templates:
                self.assertEqual((self.output / name).read_bytes(), package.read(f"SonyVoLTE/lang/{name}"))
                self.assertEqual((self.output / name).read_bytes(), (self.repository / "src/lang" / name).read_bytes())
                self.assertIn(name, text)

    def test_cleanup_package(self):
        write(self.repository / ".gitignore", "/build/\n/src/cleanup/정리 백업*/\n")
        self.commit()
        write(self.repository / "src/cleanup/정리 백업 20261231-000000/정리 기록.txt", USER)
        text = self.make()
        archive = self.output / f"SonyVoLTE-{VERSION}-cleanup.zip"
        checksum = prepare.digest(archive)
        self.assertIn(checksum, text)
        self.assertEqual((self.output / f"{archive.name}.sha256.txt").read_bytes(), f"{checksum}  {archive.name}\n".encode())
        with zipfile.ZipFile(archive) as package:
            self.assertEqual(
                {name: package.read(name) for name in package.namelist()},
                {
                    "SonyVoLTE-Cleanup/LICENSE": b"license",
                    "SonyVoLTE-Cleanup/cleanup-legacy.ps1": b"cleanup",
                    "SonyVoLTE-Cleanup/이전 도구 정리.bat": b"start",
                },
            )

    def test_cleanup_problems(self):
        write(self.repository / "src/cleanup/cleanup-legacy.ps1", f"C:\\Users\\{USER}\\x")
        self.commit()
        self.assert_refused("이 PC의 정보(사용자 이름)가 들어 있습니다: cleanup-legacy.ps1")
        (self.repository / "src/cleanup/cleanup-legacy.ps1").unlink()
        self.commit()
        self.assert_refused("파일이 없습니다: src/cleanup/cleanup-legacy.ps1")

    def test_read_only_files(self):
        os.chmod(self.app / "LICENSE", stat.S_IREAD)
        self.make()
        self.assertEqual(len(list(self.output.iterdir())), 7)

    def test_uncommitted_changes(self):
        write(self.repository / "LICENSE", "new")
        write(self.repository / "새 파일.txt", "")
        write(self.app / "LICENSE", "new")
        self.assert_refused("커밋하지 않은 변경이 있습니다: LICENSE", '커밋하지 않은 변경이 있습니다: "새 파일.txt"')

    def test_versions(self):
        write(self.app / "bin/SonyVoLTE.Core.dll", "1.0.0+93d190e")
        write(self.app / "cli/sonyvolte.exe", "1.0-dev2")
        write(self.repository / "src/engine/pyproject.toml", 'version = "1.0-dev1"\n')
        self.commit()
        start = f"버전이 src/app/Directory.Build.props의 {VERSION}과 다릅니다: "
        self.assert_refused(
            start + "bin/SonyVoLTE.Core.dll 1.0.0+93d190e",
            start + "cli/sonyvolte.exe 1.0-dev2",
            start + "src/engine/pyproject.toml 1.0-dev1",
        )

    def test_version_format(self):
        write(self.repository / "src/app/Directory.Build.props", "<Version>1.0-beta</Version>")
        self.commit()
        self.assert_refused("버전의 형식이 다릅니다: src/app/Directory.Build.props 1.0-beta")

    def test_app_differs_from_the_source(self):
        write(self.repository / "src/engine/sonyvolte/new.py", "")
        write(self.app / "skills/sony-volte/SKILL.md", "old")
        write(self.app / "NOTICE.txt", "old")
        write(self.app / "licenses/OLD-LICENSE.txt", "old")
        git(self.repository, "add", ".")
        self.commit()
        self.assert_refused(
            "앱에 든 엔진이 지금 소스와 다릅니다. src/cli/build.py로 다시 묶으세요",
            "지금 소스와 다릅니다. 앱을 새로 빌드하세요: skills\\sony-volte\\SKILL.md",
            "지금 소스와 다릅니다. 앱을 새로 빌드하세요: NOTICE.txt",
            "소스에 없는 파일입니다: licenses/OLD-LICENSE.txt",
        )

    def test_languages(self):
        self.write_both("lang/en-US.json", language(a=" ", b="B"))
        self.write_both("lang/ja-JP.json", language(a="あ", c="う"))
        self.assert_refused(
            "빈 문구가 있습니다: en-US a",
            "문구의 키가 ko-KR와 다릅니다: ja-JP b",
            "문구의 키가 ko-KR와 다릅니다: ja-JP c",
        )

    def test_empty_defaults(self):
        content = json.dumps({"settings": SETTINGS | {"urls.guide": "", "apps.shizuku.sha256": ""}})
        write(self.repository / "src/defaults.json", content)
        write(self.app / "defaults.json", content)
        self.commit()
        self.assert_refused(
            "defaults.json의 값이 비어 있습니다: urls.guide", "defaults.json의 값이 비어 있습니다: apps.shizuku.sha256"
        )

    def test_bundled_files(self):
        folder = "필수 프로그램/platform-tools/"
        write(self.app / folder / "mke2fs.exe", "")
        write(self.app / "util/newflasher.exe", "")
        write(self.app / EFSTOOLS / "efs.log", "")
        (self.app / folder / "libwinpthread-1.dll").unlink()
        (self.app / EFSTOOLS / "ru/EfsTools.resources.dll").unlink()
        self.assert_refused(
            f"정한 파일이 아닙니다: {folder}mke2fs.exe",
            "정한 파일이 아닙니다: util/newflasher.exe",
            f"정한 파일이 아닙니다: {EFSTOOLS}efs.log",
            f"배포하지 않는 파일입니다: {EFSTOOLS}efs.log",
            f"파일이 없습니다: {folder}libwinpthread-1.dll",
            f"파일이 없습니다: {EFSTOOLS}ru/EfsTools.resources.dll",
        )

    def test_bundled_checksums(self):
        folder = release.QUD
        names = [folder + "qcfilter.inf", folder + "qcfilter.cat", "필수 프로그램/platform-tools/adb.exe"]
        for name in names:
            write(self.app / name, "changed")
        with zipfile.ZipFile(self.app / MAGISK, "a") as package:
            package.writestr("changed", "")
        self.assert_refused(*(f"SHA-256이 다릅니다: {name}" for name in [*names, MAGISK]))

    def test_efstools(self):
        write(self.app / EFSTOOLS / "EfsTools.exe", "0.14.2")
        write(self.app / EFSTOOLS / "EfsTools.runtimeconfig.json", '{"runtimeOptions": {"framework": {}}}')
        write(self.app / EFSTOOLS / "EfsTools.dll.config", '<configuration><efstool port="COM7"/></configuration>')
        self.assert_refused(
            "EfsTools.exe의 버전이 0.14.3보다 낮거나 없습니다: 0.14.2",
            "EfsTools에 .NET이 함께 들어 있지 않습니다",
            "EfsTools 설정의 포트가 auto가 아닙니다: COM7",
        )

    def test_missing_required_files(self):
        """앱을 덜 만들었어도 멈추지 않고 모두 적는다."""
        (self.app / "bin/SonyVoLTE.pri").unlink()
        (self.app / "cli/runtime/engine.zip").unlink()
        shutil.rmtree(self.app / "util/EfsTools")
        self.assert_refused(
            "파일이 없습니다: bin/SonyVoLTE.pri",
            "파일이 없습니다: cli/runtime/engine.zip",
            *(f"파일이 없습니다: {EFSTOOLS}{name}" for name in (*release.EFSTOOLS_OTHERS, "EfsTools.dll")),
        )

    def test_missing_copies(self):
        (self.app / "THIRD-PARTY-NOTICES.txt").unlink()
        shutil.rmtree(self.app / "skills")
        self.assert_refused("파일이 없습니다: THIRD-PARTY-NOTICES.txt", "파일이 없습니다: skills")

    def test_broken_files(self):
        """읽을 수 없는 파일이 있어도 나머지를 확인한다."""
        write(self.app / MAGISK, "<html>")
        write(self.app / "util/newflasher.exe", "")
        with self.assertRaises(SystemExit) as raised:
            self.make()
        text = str(raised.exception.code)
        for problem in ("(find_app_problems)", f"SHA-256이 다릅니다: {MAGISK}", "정한 파일이 아닙니다: util/newflasher.exe"):
            self.assertIn(problem, text)
        self.assertFalse(self.output.exists())

    def test_files_outside_the_app(self):
        """CLI를 바꾸다 남은 폴더나 앱 폴더에 따로 둔 파일. 실행할 SonyVoLTE.exe는 맨 위에만 있어야 한다."""
        names = ("bin/SonyVoLTE.exe", "bin/메모.txt", "bin/Assets/photo.png")
        for name in (*names, "cli-old/sonyvolte.exe", "modem.img"):
            write(self.app / name, "")
        self.assert_refused(TOP_LEVEL.format("cli-old, modem.img"), *(f"앱의 파일이 아닙니다: {name}" for name in names))

    def test_files_from_the_flat_layout(self):
        """DLL이 맨 위에 있던 예전 폴더에 게시했다."""
        names = ("Assets/app.ico", "SonyVoLTE.deps.json", "SonyVoLTE.dll", "af-ZA/Microsoft.ui.xaml.dll.mui", "coreclr.dll")
        for name in names:
            write(self.app / name, "")
        self.assert_refused(TOP_LEVEL.format("Assets, SonyVoLTE.deps.json, SonyVoLTE.dll, af-ZA, coreclr.dll"))
        write(self.app / "hostfxr.dll", "")
        write(self.app / "marshal.dll", "")
        self.assert_refused(TOP_LEVEL.format("Assets, SonyVoLTE.deps.json, SonyVoLTE.dll, af-ZA, coreclr.dll 외 2개"))

    def test_missing_license(self):
        self.write_both("THIRD-PARTY-NOTICES.txt", "licenses\\B-LICENSE.txt")
        self.assert_refused("고지 문서가 가리키는 파일이 없습니다: licenses\\B-LICENSE.txt")

    def test_personal_information(self):
        inner = io.BytesIO()
        with zipfile.ZipFile(inner, "w", zipfile.ZIP_DEFLATED) as package:
            package.writestr("a.txt", str(self.repository))
        write(self.app / "cli/runtime/inner.zip", inner.getvalue())
        write(self.app / "cli/runtime/user.txt", f"C:\\Users\\{USER}\\x".encode("utf-16-le"))
        self.assert_refused(
            "이 PC의 정보(저장소 경로)가 들어 있습니다: cli\\runtime\\inner.zip > a.txt",
            "이 PC의 정보(사용자 이름)가 들어 있습니다: cli\\runtime\\user.txt",
        )

    def test_public_account_may_contain_the_user_name(self):
        write(self.app / "cli/runtime/about.txt", f"https://github.com/{USER}-flex/app")
        with mock.patch.object(release, "ACCOUNT", f"{USER}-flex"):
            self.make()
            self.assertTrue((self.output / f"SonyVoLTE-{VERSION}.zip").is_file())

    def test_archive_differs_from_the_checked_files(self):
        original = prepare.pack

        def pack(target, archive):
            original(target, archive)
            with zipfile.ZipFile(archive, "a") as package:
                package.writestr("SonyVoLTE/data/settings.json", "{}")

        with mock.patch.object(prepare, "pack", pack):
            self.assert_refused(
                "ZIP의 내용이 확인한 파일과 다릅니다", "배포하지 않는 파일이 ZIP에 있습니다: SonyVoLTE/data/settings.json"
            )

    def test_output_folder(self):
        with self.assertRaises(SystemExit):
            release.make(self.app, self.app / "release")
        self.assertFalse((self.app / "release").exists())
        write(self.output / "old.txt", "old")
        with self.assertRaises(SystemExit):
            self.make()
        self.assertEqual([path.name for path in self.output.iterdir()], ["old.txt"])


if __name__ == "__main__":
    unittest.main()
