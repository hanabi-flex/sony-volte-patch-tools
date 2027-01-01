"""실제 프로세스로 확인하는 것: 외부 도구 실행, 표준 입력의 취소, 출력 형식과 여러 엔진의 동시 저장."""

import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import unittest
import zipfile
from datetime import datetime, timedelta
from pathlib import Path
from unittest import mock

from support import ENGINE, REPOSITORY, adb_devices

from sonyvolte import enginelog, process, winapi
from sonyvolte.contract import EngineError
from sonyvolte.control import Cancelled, Control
from sonyvolte.paths import AppFolder
from sonyvolte.redact import Redactor

PYTHON = Path(sys.executable)


class StreamTest(unittest.TestCase):
    """오래 걸리는 도구: 줄마다 알리고 출력이 없는 시간으로 제한한다."""

    def stream(self, script, idle_timeout=20.0, control=None, **settings):
        self.lines = []
        return process.stream(
            control or Control(), PYTHON, ["-I", "-c", script], self.lines.append, idle_timeout, **settings
        )

    def test_lines_arrive_in_order(self):
        script = (
            "import os\n"
            "os.write(1, b'a\\r\\nb\\n'); os.write(2, b'c\\n'); os.write(1, b'10%\\r20%\\r\\n\\nlast')\n"
            "raise SystemExit(3)"
        )
        completed = self.stream(script)
        self.assertEqual(self.lines, ["a", "b", "c", "10%", "20%", "last"])
        self.assertEqual((completed.exit_code, completed.stdout), (3, "a\nb\nc\n10%\n20%\nlast"))

    def test_output_that_is_not_utf8(self):
        self.stream("import os; os.write(1, '\\ub4dc\\n'.encode('utf-8') + '\\ub4dc'.encode('oem', 'replace'))")
        self.assertEqual(self.lines[0], "\ub4dc")

    def test_output_resets_the_limit(self):
        script = "import time\nfor i in range(6): print(i, flush=True); time.sleep(0.25)"
        self.assertEqual(self.stream(script, 1.0).exit_code, 0)
        self.assertEqual(len(self.lines), 6)

    def test_silent_tool_is_stopped(self):
        started = time.monotonic()
        with self.assertRaises(process.ToolTimeout):
            self.stream("import time; print('x', flush=True); time.sleep(30)", 0.5)
        self.assertLess(time.monotonic() - started, 10)
        self.assertEqual(self.lines, ["x"])

    def test_activity_resets_the_limit(self):
        ticks = iter(range(10_000))
        completed = self.stream("import time; time.sleep(1.2)", 0.4, activity=lambda: next(ticks))
        self.assertEqual(completed.exit_code, 0)

    def test_activity_after_the_output_is_closed(self):
        script = "import os, time; os.close(1); os.close(2); time.sleep(1.2); os._exit(0)"
        ticks = iter(range(10_000))
        self.assertEqual(self.stream(script, 0.4, activity=lambda: next(ticks)).exit_code, 0)
        with self.assertRaises(process.ToolTimeout):
            self.stream(script, 0.4, activity=lambda: 0)

    def test_cancel(self):
        control = Control()
        control.cancel()
        # 기록하는 도구는 취소를 받아도 끝까지 실행한다.
        self.assertEqual(self.stream("print('done')", control=control).stdout, "done")
        control = Control()
        threading.Timer(0.5, control.cancel).start()
        with self.assertRaises(Cancelled):
            self.stream("import time; time.sleep(30)", None, control, can_cancel=True)

    def test_child_that_keeps_the_output_open(self):
        script = (
            "import subprocess, sys\n"
            "child = subprocess.Popen([sys.executable, '-I', '-c', 'import time; time.sleep(8)'])\n"
            "print('parent', flush=True)"
        )
        started = time.monotonic()
        self.stream(script)
        self.assertLess(time.monotonic() - started, 6)
        self.assertEqual(self.lines, ["parent"])


class RunnerTest(unittest.TestCase):
    def run_python(self, *arguments, timeout=20.0, control=None):
        return process.Runner(control or Control()).run(PYTHON, ["-I", "-c", *arguments], timeout)

    def test_output_and_exit_code(self):
        code = "import sys; print('out'); sys.stderr.write('err'); sys.exit(3)"
        self.assertEqual(self.run_python(code), process.Completed(3, "out\n", "err"))

    def test_arguments_are_not_interpreted(self):
        arguments = ['a "b" & c', "%PATH%"]
        self.assertEqual(self.run_python("import sys; print(sys.argv[1:])", *arguments).stdout, f"{arguments}\n")

    def test_timeout(self):
        started = time.monotonic()
        with self.assertRaises(process.ToolTimeout):
            self.run_python("import time; time.sleep(30)", timeout=0.3)
        self.assertLess(time.monotonic() - started, 5)

    def test_cancel(self):
        control = Control()
        threading.Timer(0.3, control.cancel).start()
        started = time.monotonic()
        with self.assertRaises(Cancelled):
            self.run_python("import time; time.sleep(30)", control=control)
        self.assertLess(time.monotonic() - started, 5)

    def test_child_that_keeps_the_pipe_open(self):
        # adb devices가 띄우는 서버처럼 출력 핸들을 물려받은 프로세스가 남는다.
        code = (
            "import subprocess, sys; print('done', flush=True);"
            "subprocess.Popen([sys.executable, '-I', '-c', 'import time; time.sleep(6)'], close_fds=False)"
        )
        started = time.monotonic()
        self.assertEqual(self.run_python(code).stdout, "done\n")
        self.assertLess(time.monotonic() - started, 5)

    def test_works_run_together_and_can_be_cancelled(self):
        control = Control()
        self.assertEqual(control.run_all([lambda: 1, lambda: 2]), [1, 2])
        threading.Timer(0.2, control.cancel).start()
        started = time.monotonic()
        with self.assertRaises(Cancelled):
            control.run_all([lambda: time.sleep(2)])
        self.assertLess(time.monotonic() - started, 1)

    def test_missing_program(self):
        with self.assertRaises(EngineError) as caught:
            process.Runner(Control()).run(Path("C:/no/such/tool.exe"), [], 1)
        self.assertEqual(caught.exception.reason, "tool-missing")


class RedactorTest(unittest.TestCase):
    def test_everything_personal_is_hidden(self):
        redact = Redactor("C:\\Users\\Tester")
        for serial in ("QV71TEST00A2", "QV71TEST00A2XY", "ABC123"):
            redact.add_serial(serial)
        self.assertEqual(redact("QV71TEST00A2XY QV71TEST00A2 ABC123"), "QV71••••XY QV71••••A2 ••••")
        self.assertEqual(redact("imei 350000000000001, 1234567890123456"), "imei ••••, 1234567890123456")
        self.assertEqual(redact("c:/users/tester/a C:\\\\Users\\\\Tester\\\\b"), "%USERPROFILE%/a %USERPROFILE%\\\\b")
        for before, after in (("(", ")"), ("", ";D:\\x"), ("", ", x"), ("[", "]"), ("{", "}"), ("", "."), ("", ". x"), ('"', '."')):
            with self.subTest(after=after):
                self.assertEqual(redact(f"{before}C:\\Users\\Tester{after}"), f"{before}%USERPROFILE%{after}")
        for other in ("Tester2", "Tester.bak", "Tester-1"):
            self.assertEqual(redact(f"C:\\Users\\{other}\\a"), f"C:\\Users\\{other}\\a")

    def test_unknown_serial_in_a_usb_instance_is_hidden(self):
        """pnputil의 출력에는 엔진이 모르는 기기의 시리얼이 있다."""
        redact = Redactor("C:\\Users\\Tester")
        cases = {
            "USB\\VID_0FCE&PID_0DDE\\QV71TEST00A2": "USB\\VID_0FCE&PID_0DDE\\QV71••••A2",
            "장치: USB\\VID_18D1&PID_4EE0\\QV71TEST00A2.": "장치: USB\\VID_18D1&PID_4EE0\\QV71••••A2.",
            "USB\\VID_18D1&PID_4EE0\\QV71TEST00A2에 설치": "USB\\VID_18D1&PID_4EE0\\QV71••••A2에 설치",
            "USB\\VID_0FCE&PID_320D&MI_01\\ABC123.": "USB\\VID_0FCE&PID_320D&MI_01\\••••.",
            '{"id": "USB\\\\VID_05C6&PID_90F7\\\\QV71TEST00A2"}': '{"id": "USB\\\\VID_05C6&PID_90F7\\\\QV71••••A2"}',
            "\\\\?\\usb#vid_0fce&pid_320d#qv71test00a2#{a5dcbf10}": "\\\\?\\usb#vid_0fce&pid_320d#qv71••••a2#{a5dcbf10}",
            "Enum\\USB\\VID_0FCE&PID_0DDE\\QV71TEST00A2\\Control": "Enum\\USB\\VID_0FCE&PID_0DDE\\QV71••••A2\\Control",
            "USB\\VID_0FCE&PID_0DDE\\5&1a2b&0&3 (28)": "USB\\VID_0FCE&PID_0DDE\\5&1a••••&3 (28)",
            "USB\\VID_0FCE&PID_0DDE\\350000000000001": "USB\\VID_0FCE&PID_0DDE\\••••",
        }
        for text, expected in cases.items():
            with self.subTest(text):
                self.assertEqual(redact(text), expected)
                self.assertEqual(redact(expected), expected)
        for text in (
            "USB\\VID_0FCE&PID_0DDE",
            "USB\\VID_0FCE&PID_0DDE&REV_0100 a.inf",
            "PCI\\VEN_8086&DEV_1234\\3&11583659&0&A0",
        ):
            self.assertEqual(redact(text), text)
        # 아는 시리얼은 먼저 가려지고 다시 가려도 같은 모양이다.
        redact.add_serial("QV71TEST00A2")
        self.assertEqual(redact("USB\\VID_0FCE&PID_0DDE\\QV71TEST00A2"), "USB\\VID_0FCE&PID_0DDE\\QV71••••A2")


class ProcessTest(unittest.TestCase):
    def setUp(self):
        self.app = Path(tempfile.mkdtemp(prefix="sonyvolte-"))
        self.addCleanup(shutil.rmtree, self.app, ignore_errors=True)
        shutil.copytree(REPOSITORY / "src" / "lang", self.app / "lang")
        shutil.copy(REPOSITORY / "src" / "defaults.json", self.app)

    def start(self, *argv, stdin=subprocess.PIPE):
        environment = os.environ | {
            "SONYVOLTE_APP_DIR": str(self.app),
            "PYTHONPATH": str(ENGINE),
            "PYTHONDONTWRITEBYTECODE": "1",
        }
        return subprocess.Popen(
            [sys.executable, "-m", "sonyvolte", *argv],
            stdin=stdin,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            env=environment,
        )

    def install_fake_adb(self):
        """pip에 든 실행기로 기기가 없는 예시 출력을 내는 adb.exe와 fastboot.exe를 만든다."""
        import pip

        launcher = Path(pip.__file__).parent / "_vendor" / "distlib" / "t64.exe"
        if not launcher.exists():
            self.skipTest("pip의 실행기가 없다")
        folder = self.app / "data" / "tools" / "platform-tools"
        folder.mkdir(parents=True)
        for name, text in (("adb.exe", adb_devices()), ("fastboot.exe", "")):
            program = io.BytesIO()
            with zipfile.ZipFile(program, "w") as archive:
                archive.writestr("__main__.py", f"import sys; sys.stdout.write({text!r})")
            head = launcher.read_bytes() + f'#!"{sys.executable}" -I\n'.encode()
            (folder / name).write_bytes(head + program.getvalue())

    def test_tool_missing(self):
        for mode in ("--json", "--events"):
            engine = self.start("devices", "list", mode)
            stdout, _ = engine.communicate(timeout=20)
            [line] = stdout.decode("utf-8").splitlines()
            self.assertEqual((engine.returncode, json.loads(line)["reason"]), (1, "tool-missing"))

    def test_cancel_over_standard_input(self):
        self.install_fake_adb()
        engine = self.start("devices", "wait", "--events", "--timeout", "0")
        first = json.loads(engine.stdout.readline())
        self.assertEqual((first["type"], first["phase"]), ("step", "start"))
        engine.stdin.write(b'not json\n{"type":"action-done","action":"root-consent"}\n')
        engine.stdin.flush()
        time.sleep(1.0)
        self.assertIsNone(engine.poll())
        self.assertEqual(json.loads(engine.stdout.readline())["text"], "adb devices -l")
        started = time.monotonic()
        stdout, _ = engine.communicate(b'{"type":"cancel"}\n', timeout=20)
        self.assertLess(time.monotonic() - started, 5)
        result = json.loads(stdout.decode("utf-8").splitlines()[-1])
        self.assertEqual((engine.returncode, result["status"], result["cancelRequested"]), (4, "cancelled", True))

    def test_closed_input_is_not_a_cancel(self):
        self.install_fake_adb()
        engine = self.start("devices", "wait", "--json", "--timeout", "1", stdin=subprocess.DEVNULL)
        stdout, _ = engine.communicate(timeout=20)
        result = json.loads(stdout)
        self.assertEqual((result["reason"], result["cancelRequested"]), ("device-not-found", False))

    def test_confirmation_with_input_from_nul(self):
        engine = self.start("patches", "cache", "clear", stdin=subprocess.DEVNULL)
        _, stderr = engine.communicate(timeout=20)
        self.assertEqual(engine.returncode, 3)
        self.assertIn(b"--yes", stderr)

    def test_parent_that_ended_before_the_engine_was_ready(self):
        with mock.patch("os.getppid", return_value=self.ended_process()):
            self.assertTrue(winapi.ParentProcess().has_exited)
        self.assertFalse(winapi.ParentProcess().has_exited)

    def ended_process(self):
        process = subprocess.Popen([sys.executable, "-I", "-c", ""])
        process.wait()
        pid = process.pid
        # 핸들을 모두 닫아야 Windows가 PID를 놓는다.
        process._handle.Close()
        return pid

    def test_open_input_does_not_delay_the_end(self):
        # 출력이 파이프의 버퍼(4096바이트)보다 길면 읽어 줄 때까지 끝나지 않으므로 짧은 명령을 쓴다.
        engine = self.start("patches", "status", "--json")
        self.assertEqual(engine.wait(timeout=20), 0)
        engine.communicate()

    def test_reader_that_goes_away(self):
        engine = self.start("config", "set", "language", "ja-JP", "--json")
        engine.stdout.close()
        self.assertEqual(engine.wait(timeout=20), 0)
        engine.stdin.close()
        engine.stderr.close()
        self.assertIn("ja-JP", (self.app / "data" / "settings.json").read_text(encoding="utf-8"))

    def test_json_is_utf8_without_bom(self):
        engine = self.start("config", "set", "pathWarning.dismissedPath", "D:\\한글", "--json")
        stdout, _ = engine.communicate(timeout=20)
        self.assertTrue(stdout.startswith(b"{") and stdout.endswith(b"}\n") and b"\r" not in stdout)
        self.assertIn("한글", stdout.decode("utf-8"))

    def test_simultaneous_saves(self):
        changes = {
            "language": "ja-JP",
            "agreement.version": "1",
            "agreement.acceptedAt": "2026-12-24T00:00:00Z",
            "pathWarning.dismissedPath": "D:\\x",
            "patches.repository": "someone/fork",
        }
        engines = [self.start("config", "set", key, value, "--json") for key, value in changes.items()]
        for engine in engines:
            engine.communicate(timeout=30)
            self.assertEqual(engine.returncode, 0)
        content = json.loads((self.app / "data" / "settings.json").read_text(encoding="utf-8"))
        self.assertEqual(content["settings"], changes)
        [log] = (self.app / "data" / "logs").iterdir()
        self.assertEqual(len(log.read_text(encoding="utf-8").splitlines()), len(changes))

    def test_old_logs_are_removed(self):
        logs = self.app / "data" / "logs"
        logs.mkdir(parents=True)
        today = datetime.now()
        names = {days: f"engine-{today - timedelta(days=days):%Y%m%d}.log" for days in (29, 31)}
        for name in (*names.values(), "notes.txt"):
            (logs / name).write_text("")
        enginelog.write(
            AppFolder(self.app),
            Redactor(),
            {"command": "version", "exitCode": 0, "reason": None, "historyId": None},
            {"text": "a\tb\nc"},
        )
        left = {path.name for path in logs.iterdir()}
        self.assertEqual(left, {names[29], "notes.txt", f"engine-{today:%Y%m%d}.log"})
        [line] = (logs / f"engine-{today:%Y%m%d}.log").read_text(encoding="utf-8").splitlines()
        self.assertEqual(len(line.split("\t")), 6)


if __name__ == "__main__":
    unittest.main()
