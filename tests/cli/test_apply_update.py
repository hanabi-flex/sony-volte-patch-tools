"""
앱이 닫힌 뒤 묶은 엔진이 실제로 프로그램 파일을 바꾸는지. 실행 중인 cli\\를 포함해 임시 앱 폴더의 파일을 바꾼다.
새 버전은 GitHub 대신 이 시험이 만든 ZIP이고, 앱은 받은 인수를 적기만 하는 실행 파일이다.
"""

import hashlib
import json
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
import zipfile
from contextlib import nullcontext
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

import test_bundle
from test_bundle import REPOSITORY, build

from sonyvolte import update, updater
from sonyvolte.paths import AppFolder

NEXT = "99.0"
# 인수를 started.txt에 적는다. wait로 실행하면 표준 입력이 닫힐 때까지 끝나지 않는다.
APP = """
internal static class App
{
    private static void Main(string[] arguments)
    {
        if (arguments.Length > 0 && arguments[0] == "wait")
        {
            System.Console.In.ReadToEnd();
            return;
        }

        var folder = System.AppDomain.CurrentDomain.BaseDirectory;
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "started.txt"), string.Join(" ", arguments));
    }
}
"""


def checksums(folder: Path) -> dict[str, str]:
    return {
        path.relative_to(folder).as_posix(): hashlib.sha256(path.read_bytes()).hexdigest()
        for path in folder.rglob("*")
        if path.is_file()
    }


def write_list(folder: Path, version: str) -> None:
    listed = checksums(folder)
    (folder / "bin").mkdir(exist_ok=True)
    content = {"formatVersion": 1, "version": version, "files": listed}
    (folder / updater.LIST).write_text(json.dumps(content), encoding="utf-8")


class ApplyUpdateTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.base = Path(tempfile.mkdtemp(prefix="한글 폴더-"))
        cls.addClassCleanup(shutil.rmtree, cls.base, ignore_errors=True)
        cls.old, cls.new = cls.base / "old", cls.base / "new"
        shutil.copytree(REPOSITORY / "src" / "lang", cls.old / "lang")
        shutil.copy(REPOSITORY / "src" / "defaults.json", cls.old)
        subprocess.run([sys.executable, "-B", "-X", "utf8", build.__file__, cls.old], check=True, capture_output=True)
        source = cls.base / "app.cs"
        source.write_text(APP, encoding="utf-8")
        command = [build.COMPILER, "/nologo", "/target:winexe", f"/out:{cls.old / 'SonyVoLTE.exe'}", source]
        subprocess.run(command, check=True, capture_output=True)
        shutil.copytree(cls.old, cls.new)
        (cls.old / "bin").mkdir()
        (cls.old / "bin" / "gone.dll").write_bytes(b"gone")
        # 실행 파일의 끝에 더한 내용은 실행에 영향을 주지 않는다.
        for name in ("SonyVoLTE.exe", "cli/sonyvolte.exe", "cli/runtime/python312.dll"):
            with open(cls.new / name, "ab") as stream:
                stream.write(b"new version!")
        (cls.new / "added").mkdir()
        (cls.new / "added" / "new.txt").write_bytes(b"added")
        write_list(cls.old, "1.0")
        write_list(cls.new, NEXT)
        cls.archive = cls.base / "new.zip"
        with zipfile.ZipFile(cls.archive, "w") as package:
            for path in cls.new.rglob("*"):
                if path.is_file():
                    package.write(path, f"SonyVoLTE/{path.relative_to(cls.new).as_posix()}")

    def setUp(self):
        self.root = Path(tempfile.mkdtemp(dir=self.base)) / "app"
        shutil.copytree(self.old, self.root)
        self.folder = AppFolder(self.root)
        # 사용자의 파일.
        (self.root / "data").mkdir()
        (self.root / "data" / "settings.json").write_text('{"formatVersion": 1}', encoding="utf-8")
        (self.root / "lang" / "fr-FR.json").write_text('{"strings": {}}', encoding="utf-8")

    def prepare(self, restarts=True):
        job = SimpleNamespace(
            context=SimpleNamespace(control=mock.Mock()), step=lambda *_, **__: nullcontext(), progress=lambda *_: None
        )
        github = SimpleNamespace(save=lambda url, size, sha256, path, _: shutil.copy(self.archive, path))
        release = update.Release(NEXT, "", "", "", self.archive.stat().st_size, "0" * 64)
        update.prepare(job, self.folder, github, release, restarts)

    def wait_for(self, is_done, seconds=40):
        until = time.monotonic() + seconds
        while not is_done():
            self.assertLess(time.monotonic(), until, "시간 안에 끝나지 않았다.")
            time.sleep(0.1)

    def started(self):
        path = self.root / "started.txt"
        return path.read_text(encoding="utf-8") if path.exists() else None

    def program_files(self):
        """사용자의 파일과 시험이 만든 파일을 뺀 것."""
        return {
            path: checksum
            for path, checksum in checksums(self.root).items()
            if not path.startswith("data/") and path not in ("started.txt", "lang/fr-FR.json")
        }

    def assert_version(self, expected: Path):
        self.assertEqual(self.program_files(), checksums(expected))
        self.assertTrue((self.root / "lang" / "fr-FR.json").exists())
        self.assertTrue((self.root / "data" / "settings.json").exists())
        completed = subprocess.run([self.folder.cli, "version", "--json"], capture_output=True, timeout=30)
        self.assertEqual(completed.returncode, 0, completed.stderr)

    def test_replaces_after_the_app_closes(self):
        self.prepare()
        app = subprocess.Popen([self.folder.executable, "wait"], stdin=subprocess.PIPE)
        try:
            updater.start(self.folder)
            time.sleep(3)
            self.assertIsNone(self.started())
            self.assertEqual(self.program_files(), checksums(self.old))
        finally:
            app.communicate()
        self.wait_for(lambda: self.started() is not None)
        self.assertEqual(self.started(), "--update=done")
        self.assert_version(self.new)
        self.assertFalse((self.root / "data" / "update" / updater.PLAN).exists())

    def test_restores_when_a_file_is_held(self):
        self.prepare()
        # 공유를 허용하지 않고 연 파일은 옮길 수 없다. 파일을 몇 개 바꾼 뒤에 걸리는 이름이다.
        with open(self.root / "cli" / "runtime" / "python312.dll", "rb"):
            updater.start(self.folder)
            self.wait_for(lambda: self.started() is not None)
        self.assertEqual(self.started(), "--update=failed")
        self.assert_version(self.old)

    def test_finishes_an_interrupted_replacement(self):
        """바꾸다가 PC가 꺼진 뒤 앱이 복사한 엔진을 다시 실행했을 때."""
        self.prepare(restarts=False)
        plan = updater.read_plan(self.folder)
        target, _, new = updater._places(self.folder, "SonyVoLTE.exe")
        for path in ("bin/gone.dll", "SonyVoLTE.exe", "cli/sonyvolte.exe"):
            updater._move_out(self.folder, plan, path)
        updater._move(new, target)
        runner = self.root / "data" / "update" / updater.RUNNER / "sonyvolte.exe"
        subprocess.run([runner, updater.ARGUMENT, updater.RESTART], check=True, timeout=40)
        self.wait_for(lambda: self.started() is not None)
        self.assertEqual(self.started(), "--update=done")
        self.assert_version(self.new)


if __name__ == "__main__":
    unittest.main()
