"""
묶은 CLI(cli\\sonyvolte.exe)가 소스의 엔진과 같은지. 시험할 때마다 임시 폴더에 새로 묶는다.

    python -B -m unittest discover -s tests/cli
"""

import json
import os
import re
import secrets
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path
from unittest import mock

REPOSITORY = Path(__file__).resolve().parents[2]
ENGINE = REPOSITORY / "src" / "engine"
sys.path[:0] = [str(ENGINE), str(REPOSITORY / "src" / "cli")]

import build  # noqa: E402

from sonyvolte import elevation, winapi  # noqa: E402

# 연결된 기기가 없다고 답하는 adb. 진짜 ADB 서버를 띄우지 않는다.
ADB = """
internal static class Adb
{
    private static void Main(string[] arguments)
    {
        System.Console.WriteLine(arguments[0] == "devices"
            ? "List of devices attached\\n"
            : "Android Debug Bridge version 1.0.41\\nVersion 37.0.0-1");
    }
}
"""
# Ctrl+C는 같은 콘솔의 모든 프로세스가 받으므로 새 콘솔에서 실행한다.
PRESS_CTRL_C = """
import ctypes, subprocess, sys, time
# 이 시험을 실행한 프로그램이 Ctrl+C를 무시하게 해 두었으면 물려받는다.
ctypes.windll.kernel32.SetConsoleCtrlHandler(None, False)
process = subprocess.Popen(sys.argv[2:], stdout=open(sys.argv[1], "wb"), stdin=subprocess.DEVNULL)
time.sleep(2)
if process.poll() is not None:
    sys.exit(100)
ctypes.windll.kernel32.SetConsoleCtrlHandler(None, True)
ctypes.windll.kernel32.GenerateConsoleCtrlEvent(0, 0)
try:
    sys.exit(process.wait(10))
except subprocess.TimeoutExpired:
    process.kill()
    sys.exit(101)
"""


SILENT = {"stdin": subprocess.PIPE, "stdout": subprocess.DEVNULL, "stderr": subprocess.DEVNULL}


def compile_adb(folder: Path) -> None:
    folder.mkdir(parents=True)
    source = folder / "adb.cs"
    source.write_text(ADB, encoding="utf-8")
    subprocess.run([build.COMPILER, "/nologo", f"/out:{folder / 'adb.exe'}", source], check=True, capture_output=True)
    source.unlink()
    shutil.copy(folder / "adb.exe", folder / "fastboot.exe")


class BundleTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = Path(tempfile.mkdtemp(prefix="한글 폴더-"))
        cls.addClassCleanup(shutil.rmtree, cls.app, ignore_errors=True)
        shutil.copytree(REPOSITORY / "src" / "lang", cls.app / "lang")
        shutil.copy(REPOSITORY / "src" / "defaults.json", cls.app)
        compile_adb(cls.app / "data" / "tools" / "platform-tools")
        subprocess.run([sys.executable, "-B", "-X", "utf8", build.__file__, cls.app], check=True, capture_output=True)
        cls.cli = cls.app / "cli" / "sonyvolte.exe"

    def run_cli(self, *arguments, **options):
        return subprocess.run([self.cli, *arguments], capture_output=True, timeout=30, **options)

    def run_source(self, *arguments):
        environment = os.environ | {"PYTHONPATH": str(ENGINE), "SONYVOLTE_APP_DIR": str(self.app)}
        command = [sys.executable, "-B", "-P", "-m", "sonyvolte", *arguments]
        return subprocess.run(command, capture_output=True, timeout=30, env=environment)

    def test_same_as_the_source(self):
        """인수, 표준 출력의 인코딩과 종료 코드."""
        cases = (
            ("version",),
            ("--help",),
            ("config", "get", "--json"),
            ("history", "list"),
            ("devices", "list", "--json"),
            ("devices", "info"),
            ("plan", "flash", "--image", r"D:\a b\끝\\", "--json"),
            ("없는 명령", "--json"),
            ('a"b', "--json"),
            ('a\\"b c\\', "--json"),
            ("", "--json"),
            ("--serial", 'x"" y', "devices", "info", "--json"),
            (),
        )
        for arguments in cases:
            with self.subTest(arguments):
                bundled, source = self.run_cli(*arguments), self.run_source(*arguments)
                self.assertEqual(bundled.returncode, source.returncode)
                self.assertEqual(self.without_time(bundled.stdout), self.without_time(source.stdout))
                self.assertEqual(bundled.stderr, source.stderr)

    @staticmethod
    def without_time(output):
        try:
            return json.loads(output) | {"time": None}
        except ValueError:
            return output

    def test_every_module(self):
        """배포에서 뺀 표준 라이브러리를 엔진이 쓰지 않는다. 필요할 때만 불러오는 모듈도 본다."""
        names = [".".join(path.relative_to(ENGINE).with_suffix("").parts) for path in ENGINE.rglob("*.py")]
        names = [name.removesuffix(".__init__") for name in names if not name.endswith("__main__")]
        script = (
            "import importlib, multiprocessing.connection, ssl, sys\n"
            "for name in sys.argv[1:]: importlib.import_module(name)\n"
            "ssl.create_default_context()\n"
            "print(all('runtime' in (getattr(m, '__file__', None) or 'runtime') for m in sys.modules.values()))"
        )
        # 같은 DLL과 설정으로 확인 코드를 실행한다.
        runtime = self.app / "runtime-check"
        shutil.copytree(self.cli.parent / "runtime", runtime)
        shutil.copy(build.PYTHON / "python.exe", runtime)
        command = [runtime / "python.exe", "-B", "-c", script, *names]
        completed = subprocess.run(command, capture_output=True, text=True, timeout=30)
        self.assertEqual((completed.stdout.strip(), completed.stderr), ("True", ""))

    def test_ignores_the_python_of_this_pc(self):
        """PC의 Python 설정이나 실행한 폴더의 파일을 읽지 않고, 앱 폴더도 자기 위치로 정한다."""
        folder = self.app / "current"
        folder.mkdir()
        for name in ("json.py", "sonyvolte.py", "site.py"):
            (folder / name).write_text("raise SystemExit(77)", encoding="utf-8")
        environment = os.environ | {
            "PYTHONHOME": str(folder),
            "PYTHONPATH": str(folder),
            "PYTHONSTARTUP": str(folder / "json.py"),
            "SONYVOLTE_APP_DIR": str(folder),
            "__PYVENV_LAUNCHER__": str(folder / "python.exe"),
        }
        completed = self.run_cli("version", "--json", cwd=folder, env=environment)
        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assertEqual(json.loads(completed.stdout)["data"]["cliPath"], str(self.cli))

    def test_does_not_write_in_its_folder(self):
        def files():
            return {path: path.stat().st_mtime_ns for path in self.cli.parent.rglob("*")}

        before = files()
        self.run_cli("version")
        self.assertEqual(files(), before)

    def test_cancel_by_standard_input(self):
        command = [self.cli, "devices", "wait", "--timeout=0", "--events"]
        process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        with process:
            time.sleep(1)
            self.assertIsNone(process.poll())
            process.stdin.write(b'{"type":"cancel"}\n')
            process.stdin.flush()
            # 앱은 입력을 닫지 않고 끝나기를 기다린다.
            self.assertEqual(process.wait(10), 4)
            self.assertTrue(json.loads(process.stdout.read().splitlines()[-1])["cancelRequested"])

    def test_ctrl_c(self):
        output = self.app / "ctrl-c.txt"
        command = [sys.executable, "-B", "-c", PRESS_CTRL_C, output, self.cli, "devices", "wait", "--timeout=0", "--events"]
        hidden = subprocess.STARTUPINFO(dwFlags=subprocess.STARTF_USESHOWWINDOW, wShowWindow=subprocess.SW_HIDE)
        flags = subprocess.CREATE_NEW_CONSOLE
        completed = subprocess.run(command, creationflags=flags, startupinfo=hidden, timeout=30)
        self.assertEqual(completed.returncode, 4)
        self.assertTrue(json.loads(output.read_bytes().splitlines()[-1])["cancelRequested"])

    def test_helper_runs_in_the_started_process(self):
        """권한 상승 보조 프로세스는 띄운 프로세스가 직접 파이프에 연결해야 한다. 여기서는 승인 없이 띄운다."""
        name = f"sonyvolte-{secrets.token_hex(16)}"
        pipe = winapi.create_pipe(name)
        connection, waiting = elevation._connect(pipe), winapi.wait_for_client(pipe)
        process = subprocess.Popen([self.cli, elevation.ARGUMENT, name])
        with process:
            until = time.monotonic() + 10
            while not winapi.is_connected(waiting, 0.05):
                self.assertLess(time.monotonic(), until)
            self.assertEqual(winapi.pipe_client(pipe), process.pid)
            connection.close()
            self.assertEqual(process.wait(10), 0)

    def test_exits_reliably(self):
        """표준 입력을 기다리는 스레드가 남은 채로 끝나도 종료 코드가 그대로다."""
        for _ in range(5):
            processes = [
                subprocess.Popen(
                    [self.cli, "devices", "list", "--json"], stdin=subprocess.PIPE, stdout=subprocess.DEVNULL
                )
                for _ in range(8)
            ]
            codes = [process.wait(30) for process in processes]
            for process in processes:
                process.stdin.close()
            self.assertEqual(codes, [0] * len(processes))

    def test_same_access_as_the_app_folder(self):
        """다른 계정으로 앱을 실행해도 엔진을 읽을 수 있다."""
        folder = self.app / "plain"
        folder.mkdir()
        self.assertEqual(self.access(self.cli.parent), self.access(folder))
        self.assertEqual([path.name for path in self.app.glob("cli*")], ["cli"])

    @staticmethod
    def access(folder):
        shown = subprocess.run(["icacls", folder], capture_output=True, check=True).stdout.decode("oem", "replace")
        return re.findall(r"[^\s\\]+:\(\S+", shown)

    def test_rebuild(self):
        """실행 중이면 바꾸지 않고, 바꾸다 실패하면 있던 폴더를 되돌린다."""
        app = self.app / "rebuild"
        for name in ("cli", "lang", "data"):
            shutil.copytree(self.app / name, app / name)
        shutil.copy(self.app / "defaults.json", app)
        (app / "cli" / "mark").touch()
        self.assertFalse(build.is_running(app / "cli"))
        process = subprocess.Popen([app / "cli" / "sonyvolte.exe", "devices", "wait", "--timeout=0"], **SILENT)
        try:
            self.assertTrue(self.wait_until(lambda: build.is_running(app / "cli")))
            with self.assertRaises(SystemExit):
                build.replace(app / "cli", app / "cli-new", app / "cli-old")
            self.assertTrue((app / "cli" / "mark").exists())
            # 기기를 계속 기다리고 있었다.
            self.assertIsNone(process.poll())
        finally:
            process.kill()
            process.wait()
        built = app / "cli-new"
        built.mkdir()
        with (built / "scanned").open("w"), mock.patch.object(build, "_ATTEMPTS", 1), self.assertRaises(OSError):
            build.replace(app / "cli", built, app / "cli-old")
        self.assertTrue((app / "cli" / "mark").exists())
        build.replace(app / "cli", built, app / "cli-old")
        self.assertFalse((app / "cli" / "mark").exists())

    def test_restores_after_an_interrupted_rebuild(self):
        """바꾸는 도중에 꺼졌으면 다음 실행이 있던 폴더부터 되돌린다."""
        app = self.app / "interrupted"
        (app / "cli-old").mkdir(parents=True)
        (app / "cli-old" / "mark").touch()
        (app / "defaults.json").touch()
        with (
            mock.patch.object(sys, "argv", ["build.py", str(app)]),
            mock.patch.object(build, "build", side_effect=OSError),
            self.assertRaises(OSError),
        ):
            build.main()
        self.assertEqual([path.name for path in app.glob("cli*")], ["cli"])
        self.assertTrue((app / "cli" / "mark").exists())

    @staticmethod
    def wait_until(condition):
        until = time.monotonic() + 5
        while not (is_met := condition()) and time.monotonic() < until:
            time.sleep(0.02)
        return is_met

    def test_missing_runtime(self):
        copy = self.app / "broken" / "sonyvolte.exe"
        copy.parent.mkdir()
        shutil.copy(self.cli, copy)
        completed = subprocess.run([copy, "version"], capture_output=True, timeout=30)
        self.assertEqual((completed.returncode, completed.stdout), (1, b""))
        self.assertIn(b"python312.dll", completed.stderr)


if __name__ == "__main__":
    unittest.main()
