"""files push와 files pull. 가짜 도구와 임시 폴더만 쓰고, 파일을 쓰는 양을 보는 시험만 짧은 python을 실행한다."""

import hashlib
import json
import shutil
import sys
import tempfile
import time
import unittest
from pathlib import Path
from unittest import mock

from support import GETPROP, OTHER_SERIAL, SERIAL, EngineTest, adb_devices, exclusive, failed

from sonyvolte import files, jobs, locks, process
from sonyvolte.control import Cancelled, Control
from sonyvolte.paths import AppFolder
from sonyvolte.process import ToolTimeout

NAME = "init_boot X.img"
IMAGE = b"patched image"
SOURCE = f"/sdcard/Download/{NAME}"
WRONG_PATHS = (
    *("", "/", "sdcard", "/sdcard2", "/storage/emulated/0", "/data/local/tmp"),
    *("/sdcard/../data", "/sdcard/./a", "/sdcard//a", "/sdcard/a\nb"),
)


class TransferTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.install_adb()
        self.tools.answers["adb devices -l"] = adb_devices((SERIAL, "device"))
        self.tools.answers[f"adb -s {SERIAL} shell getprop"] = GETPROP
        self.pc = self.app / "pc"
        self.pc.mkdir()
        # 도구를 실행한 제한 시간, 취소 여부와 읽고 쓴 양을 보는지.
        self.streams = []
        stream = jobs.stream

        def watch(control, executable, arguments, on_output, idle_timeout, **settings):
            self.streams.append({"control": control, "idle_timeout": idle_timeout, **settings})
            return stream(control, executable, arguments, on_output, idle_timeout, **settings)

        patch = mock.patch.object(jobs, "stream", watch)
        patch.start()
        self.addCleanup(patch.stop)

    def lose_device(self, *after):
        """처음 조회에서는 보이고 그다음부터는 after만 보인다."""
        self.tools.answers["adb devices -l"] = [adb_devices((SERIAL, "device")), adb_devices(*after)]

    def sent(self, command):
        return [call for call in self.tools.calls if f" {command} " in call]

    def saved(self):
        return {path.name: path.read_bytes() for path in self.pc.iterdir() if path.is_file()}

    def assert_ends(self, result, code, reason):
        self.assertEqual((result["exitCode"], result["reason"]), (code, reason))

    def verdicts(self, events):
        return [(event["key"], event["args"]) for event in events if event.get("line") == "verdict"]


class PushTest(TransferTest):
    def setUp(self):
        super().setUp()
        self.source = self.pc / NAME
        self.source.write_bytes(IMAGE)
        self.answer(f"{self.source}: 1 file pushed, 0 skipped.\n")

    def answer(self, answer, folder="/sdcard/Download"):
        self.tools.answers[f"adb -s {SERIAL} push {self.source} {folder}/{NAME}"] = answer

    def push(self, *options, source=None):
        return self.run_events("files", "push", "--file", str(source or self.source), "--yes", *options)

    def test_push(self):
        events, result = self.push("--task=root", "--source=wizard", "--history=new")
        item = {"id": "push", "nameKey": "common.step.push", "args": {}, "status": "done", "reason": None}
        self.assertEqual((result["exitCode"], result["items"]), (0, [item]))
        steps = [event for event in events if event["type"] == "step"]
        self.assertEqual([(step["id"], step["kind"], step["phase"]) for step in steps][0], ("push", "write", "start"))
        self.assertEqual(steps[-1]["status"], "done")
        self.assertIn(None, [event["value"] for event in events if event["type"] == "progress"])
        # 화면과 로그에는 시리얼과 PC 폴더를 보이지 않는다.
        command = next(event for event in events if event["type"] == "log")
        self.assertEqual((command["line"], command["text"]), ("command", f'adb push "{NAME}" "/sdcard/Download"'))
        record = self.read_record(result["historyId"])
        self.assertEqual(record["inputs"], {"file": NAME, "path": "/sdcard/Download"})
        self.assertEqual([(step["kind"], step["status"]) for step in record["steps"]], [("write", "done")])
        self.assertEqual(record["device"]["model"], "Xperia 1 VI")
        self.assertNotIn(SERIAL, json.dumps(record))

    def test_progress_belongs_to_a_started_step(self):
        """B1: 진행률이 그 단계의 시작보다 먼저 온다."""
        events, _ = self.push()
        self.assertEqual([event["type"] for event in events][:2], ["step", "progress"])

    def test_the_folder_and_the_file_name_are_joined(self):
        for given, folder in (("/sdcard", "/sdcard"), ("/sdcard/", "/sdcard"), ("/sdcard/내\u3000폴더", "/sdcard/내\u3000폴더")):
            with self.subTest(given):
                self.answer("", folder)
                self.assertEqual(self.push("--to", given)[1]["exitCode"], 0)
                self.assertEqual(self.sent("push")[-1], f"adb -s {SERIAL} push {self.source} {folder}/{NAME}")

    def test_wrong_input_does_nothing(self):
        for name in ("files push", "plan files push"):
            for path in WRONG_PATHS:
                with self.subTest(name, path=path):
                    result = self.run_json(*name.split(), "--file", str(self.source), f"--to={path}")
                    self.assert_ends(result, 5, "invalid-args")
                    self.assertEqual(result["args"]["name"], "--to")
            for source in (self.pc / "none.img", self.pc):
                with self.subTest(name, source=source.name):
                    result = self.run_json(*name.split(), "--file", str(source))
                    self.assert_ends(result, 5, "file-missing")
                    self.assertEqual(result["args"], {"name": source.name})
        self.assertEqual((self.tools.calls, self.record_ids()), ([], []))

    def test_plan_and_confirmation(self):
        argv = ("files", "push", "--file", str(self.source), "--to=/sdcard")
        plan = self.run_json("plan", *argv)
        self.assertEqual(plan["data"]["commands"], [f'adb push "{NAME}" "/sdcard"'])
        self.assertEqual([target["serial"] for target in plan["data"]["targets"]], [SERIAL])
        self.assertFalse(plan["data"]["needsReboot"] or plan["data"]["wipesData"])
        refused = self.run_json(*argv)
        self.assert_ends(refused, 3, "confirm-needed")
        self.assertEqual(refused["data"], {"plan": plan["data"]})
        self.assertEqual((self.sent("push"), self.record_ids()), ([], []))

    def test_no_usable_device(self):
        both = adb_devices((SERIAL, "device"), (OTHER_SERIAL, "device", 2))
        cases = (
            (adb_devices(), 1, "device-not-found"),
            (adb_devices((SERIAL, "unauthorized")), 1, "unauthorized"),
            (adb_devices((SERIAL, "recovery")), 1, "device-other-mode"),
            (both, 5, "device-multiple"),
        )
        for devices, code, reason in cases:
            with self.subTest(reason):
                self.tools.answers["adb devices -l"] = devices
                self.assert_ends(self.push()[1], code, reason)
                self.assert_ends(self.run_json("plan", "files", "push", "--file", str(self.source)), code, reason)
        self.assertEqual((self.sent("push"), self.record_ids()), ([], []))
        self.tools.answers["adb devices -l"] = both
        self.assertEqual(self.push(f"--serial={SERIAL}")[1]["exitCode"], 0)

    def test_locked(self):
        with locks.hold(AppFolder(self.app), locks.DEVICE, "other", SERIAL):
            self.assert_ends(self.push()[1], 1, "locked")
        self.assertEqual((self.sent("push"), self.record_ids()), ([], []))

    def test_adb_fails(self):
        self.answer(failed("adb: error: failed to copy: No space left on device"))
        events, result = self.push()
        self.assert_ends(result, 1, "command-failed")
        self.assertEqual(result["args"], {"command": "adb push", "code": 1})
        self.assertEqual([(item["status"], item["args"]) for item in result["items"]], [("failed", {"code": 1})])
        self.assertIn("No space left", " ".join(event.get("text", "") for event in events))
        self.assertEqual(self.verdicts(events), [("common.log.verdict.exitcode", {"code": 1})])
        error = self.read_record(result["historyId"])["error"]
        self.assertEqual((error["stepId"], error["messageKey"]), ("push", "cli.error.command"))

    def test_connection_is_lost(self):
        # 같은 시리얼이어도 연결 번호가 바뀌었으면 끊겼다가 다시 연결된 것이다.
        for after in ((), ((SERIAL, "offline"),), ((SERIAL, "device", 2),)):
            with self.subTest(after):
                self.lose_device(*after)
                self.answer(failed())
                events, result = self.push()
                self.assert_ends(result, 1, "device-lost")
                self.assertEqual([item["status"] for item in result["items"]], ["unknown"])
                step = {"key": "common.step.push", "args": {}}
                self.assertEqual(self.verdicts(events), [("common.log.verdict.devicelost", {"step": step})])
                record = self.read_record(result["historyId"])
                self.assertEqual(record["steps"][0]["status"], "unknown")
                self.assertEqual(record["error"]["messageKey"], "common.run.devicelost.body")

    def test_timeout(self):
        self.answer(ToolTimeout())
        events, result = self.push()
        self.assert_ends(result, 1, "timeout")
        self.assertEqual([(item["status"], item["reason"]) for item in result["items"]], [("unknown", "timeout")])
        [(key, args)] = self.verdicts(events)
        self.assertEqual((key, args["seconds"]), ("common.log.verdict.timeout", 120))
        record = self.read_record(result["historyId"])
        self.assertEqual(record["error"]["messageKey"], "common.run.timeout.body")

    def test_the_limit_counts_idle_time(self):
        for option, limit in (((), 120.0), (("--timeout=5",), 5.0), (("--timeout=0",), None)):
            with self.subTest(option):
                self.push(*option)
                used = self.streams[-1]
                self.assertEqual((used["idle_timeout"], used["counts_io"], used["can_cancel"]), (limit, True, False))
                self.assertIsNone(used["control"].remaining())

    def test_cancel_before_sending(self):
        self.tools.answers[f"adb -s {SERIAL} shell getprop"] = lambda: self.cancel() or GETPROP
        _, result = self.push()
        self.assert_ends(result, 4, None)
        self.assertEqual([item["status"] for item in result["items"]], ["skipped"])
        self.assertEqual(self.sent("push"), [])
        self.assertEqual(self.read_record(result["historyId"])["outcome"], "cancelled")

    def test_cancel_while_sending_keeps_the_real_result(self):
        for answer, code, reason in (("", 0, None), (failed(), 1, "command-failed")):
            with self.subTest(code):
                self.answer(lambda answer=answer: self.cancel() or answer)
                _, result = self.push()
                self.assert_ends(result, code, reason)
                self.assertTrue(result["cancelRequested"])

    def test_terminal(self):
        argv = ("files", "push", "--file", str(self.source))
        with mock.patch.object(sys, "stdin") as stdin:
            stdin.isatty.return_value = True
            stdin.readline.return_value = "y\n"
            code, text = self.run_text(*argv)
            self.assertEqual(code, 0)
            # 계획을 보이고 묻는다.
            self.assertIn(f'  adb push "{NAME}" "/sdcard/Download"', text)
            self.assertRegex(text, r"파일 복사\s+완료")
            self.assertIn("[명령어 실행함] adb push", self.stderr)

            # 답을 기다리는 동안 기기를 뽑았으면 보내지 않는다.
            self.lose_device()
            self.assertEqual(self.run_text(*argv)[0], 1)
        self.assertEqual(len(self.sent("push")), 1)
        self.lose_device()
        self.answer(failed())
        self.assertEqual(self.run_text(*argv, "--yes")[0], 1)
        self.assertIn("기기에 적용되었는지 알 수 없습니다.", self.stderr)

    def test_terminal_shows_the_item_that_failed(self):
        """B4: 실패하면 결과의 data가 비어 있어 항목 표를 보이지 않는다."""
        self.answer(failed())
        code, text = self.run_text("files", "push", "--file", str(self.source), "--yes")
        self.assertEqual(code, 1)
        self.assertRegex(text, r"파일 복사\s+실패")


class PullTest(TransferTest):
    def setUp(self):
        super().setUp()
        self.output = self.pc / NAME
        self.work = self.app / "data" / "work"
        run = self.tools.run

        def receive(executable, arguments, timeout):
            # 받는 임시 파일은 부를 때마다 이름이 다르다.
            if "pull" in arguments:
                self.received = Path(arguments[-1])
                arguments = [*arguments[:-1], "TEMP"]
            return run(executable, arguments, timeout)

        self.tools.run = receive
        self.offer()

    def offer(self, source=SOURCE, quoted=f"'{SOURCE}'", content=IMAGE):
        self.query = f"adb -s {SERIAL} shell [ -f {quoted} ] && echo file || echo none"
        self.command = f"adb -s {SERIAL} pull {source} TEMP"
        self.tools.answers[self.query] = "file\n"
        self.tools.answers[self.command] = lambda: self.write(content)

    def write(self, content=IMAGE):
        self.assertEqual(self.received.parent.parent, self.work)
        self.received.write_bytes(content)
        return f"{SOURCE}: 1 file pulled, 0 skipped.\n"

    def argv(self, source=SOURCE):
        return ("files", "pull", "--from", source, "--to", str(self.pc))

    def pull(self, *options, source=SOURCE):
        return self.run_events(*self.argv(source), *options)

    def assert_nothing_saved(self, saved=None):
        """저장 폴더에 임시 파일도 남지 않고 작업 폴더도 비었다."""
        self.assertEqual(self.saved(), saved or {})
        self.assertEqual(list(self.work.iterdir()) if self.work.is_dir() else [], [])

    def test_pull(self):
        self.pc = self.pc / "new" / "folder"
        events, result = self.pull("--history=new", "--source=adv")
        path = self.pc / NAME
        expected = {"path": str(path), "sha256": hashlib.sha256(IMAGE).hexdigest(), "bytes": len(IMAGE)}
        self.assertEqual((result["exitCode"], result["data"]), (0, expected))
        self.assert_nothing_saved({NAME: IMAGE})
        self.assertEqual([event["type"] for event in events], ["step", "progress", "log", "log", "step"])
        self.assertEqual([events[0][name] for name in ("id", "kind")], ["pull", "read"])
        self.assertEqual(events[2]["text"], f'adb pull "{SOURCE}" "{NAME}"')
        record = self.read_record(result["historyId"])
        self.assertEqual(record["inputs"], {"file": NAME, "path": SOURCE})
        self.assertEqual([step["status"] for step in record["steps"]], ["done"])
        self.assertNotIn(SERIAL, json.dumps(record))

    def test_the_path_is_quoted_for_the_device_shell(self):
        source = "/sdcard/a'b; $(reboot) 한글.img"
        self.offer(source, quoted="'/sdcard/a'\"'\"'b; $(reboot) 한글.img'")
        self.assertEqual(self.pull(source=source)[1]["exitCode"], 0)
        self.assertEqual(list(self.saved()), ["a'b; $(reboot) 한글.img"])

    def test_wrong_path_does_nothing(self):
        # 뒤의 것은 Windows에서 쓸 수 없는 파일 이름이다.
        names = ("a:b.img", "a?.img", "a\\b.img", 'a"b.img', "a.img.", "a.img ", "NUL.img", "com1")
        for source in (*WRONG_PATHS, "/sdcard", "/sdcard/", *(f"/sdcard/{name}" for name in names)):
            for plan in ((), ("plan",)):
                with self.subTest(source, plan=plan):
                    result = self.run_json(*plan, "files", "pull", f"--from={source}", "--to", str(self.pc))
                    self.assert_ends(result, 5, "invalid-args")
                    self.assertEqual(result["args"]["name"], "--from")
        self.assertEqual((self.tools.calls, self.record_ids()), ([], []))

    def test_plan(self):
        plan = self.run_json("plan", *self.argv())
        self.assertEqual(plan["data"]["commands"], [f'adb pull "{SOURCE}" "{NAME}"'])
        self.assertEqual([target["serial"] for target in plan["data"]["targets"]], [SERIAL])
        self.assertEqual(plan["data"]["outputs"], [{"path": str(self.output), "exists": False}])
        self.output.write_bytes(b"old")
        self.assertTrue(self.run_json("plan", *self.argv())["data"]["outputs"][0]["exists"])
        self.assertEqual((self.sent("pull"), self.record_ids()), ([], []))
        self.tools.answers["adb devices -l"] = adb_devices()
        self.assert_ends(self.run_json("plan", *self.argv()), 1, "device-not-found")

    def test_existing_output(self):
        self.output.write_bytes(b"old")
        _, result = self.pull()
        self.assert_ends(result, 5, "output-exists")
        self.assertEqual((result["args"], result["historyId"]), ({"name": NAME}, None))
        self.assertEqual((self.saved(), self.tools.calls), ({NAME: b"old"}, []))
        self.assertEqual(self.pull("--overwrite")[1]["exitCode"], 0)
        self.assert_nothing_saved({NAME: IMAGE})

    def test_a_file_created_while_pulling_is_not_replaced(self):
        self.tools.answers[self.command] = lambda: self.output.write_bytes(b"mine") and self.write()
        _, result = self.pull()
        self.assert_ends(result, 5, "output-exists")
        self.assert_nothing_saved({NAME: b"mine"})
        self.assertEqual(self.read_record(result["historyId"])["error"]["messageKey"], "cli.error.pullexists")

    def test_not_a_file_on_the_device(self):
        self.tools.answers[self.query] = "none\n"
        _, result = self.pull()
        self.assert_ends(result, 1, "file-missing")
        self.assertEqual((result["args"], self.sent("pull")), ({"name": NAME}, []))

    def test_the_file_check_fails(self):
        self.tools.answers[self.query] = failed()
        _, result = self.pull()
        self.assert_ends(result, 1, "command-failed")
        self.assertEqual(result["args"], {"command": "adb shell", "code": 1})
        self.lose_device()
        self.assert_ends(self.pull()[1], 1, "device-lost")
        self.tools.answers["adb devices -l"] = adb_devices((SERIAL, "device"))
        self.tools.answers[self.query] = ToolTimeout()
        self.assert_ends(self.pull()[1], 1, "timeout")
        self.assertEqual(self.sent("pull"), [])

    def test_adb_fails(self):
        """반쯤 받은 파일을 저장하지 않고 있던 파일도 그대로 둔다."""
        self.output.write_bytes(b"old")
        cases = (
            (failed(), False, "command-failed"),
            (failed(), True, "device-lost"),
            (ToolTimeout(), False, "timeout"),
        )
        for answer, is_lost, reason in cases:
            with self.subTest(reason):
                self.tools.answers["adb devices -l"] = adb_devices((SERIAL, "device"))
                if is_lost:
                    self.lose_device()
                self.tools.answers[self.command] = lambda answer=answer: self.write(b"half") and answer
                if isinstance(answer, Exception):
                    self.tools.answers[self.command] = answer
                events, result = self.pull("--overwrite")
                self.assert_ends(result, 1, reason)
                # 기기를 바꾸지 않았으므로 적용 여부를 모르는 것이 아니라 실패다.
                self.assertEqual((events[-1]["status"], result["data"]), ("failed", {}))
                self.assert_nothing_saved({NAME: b"old"})

    def test_saving_fails(self):
        self.output.write_bytes(b"old")
        with exclusive(self.output):
            _, result = self.pull("--overwrite")
        self.assert_ends(result, 1, "save-failed")
        self.assertEqual(result["args"], {"name": NAME})
        self.assert_nothing_saved({NAME: b"old"})
        folder, self.pc = self.pc, self.output / "below a file"
        self.assert_ends(self.pull()[1], 1, "save-failed")
        self.pc = folder
        self.assert_nothing_saved({NAME: b"old"})

    def test_no_work_folder(self):
        shutil.rmtree(self.work, ignore_errors=True)
        self.work.parent.mkdir(exist_ok=True)
        self.work.write_bytes(b"")
        self.assert_ends(self.pull()[1], 1, "save-failed")
        self.assertEqual((self.sent("pull"), self.saved()), ([], {}))

    def test_cancel(self):
        copy = files.copy

        def cancel_copy(*given):
            self.cancel()
            return copy(*given)

        for name in ("checking", "receiving", "saving"):
            with self.subTest(name):
                self.offer()
                if name == "checking":
                    self.tools.answers[self.query] = lambda: self.cancel() or "file\n"
                if name == "receiving":
                    self.tools.answers[self.command] = lambda: self.cancel() or self.write(b"half")
                with mock.patch.object(files, "copy", cancel_copy if name == "saving" else copy):
                    events, result = self.pull()
                self.assert_ends(result, 4, None)
                self.assertEqual(events[-1]["status"], "skipped")
                self.assert_nothing_saved()

    def test_the_limit_counts_idle_time_and_can_be_cancelled(self):
        for option, limit in (((), 120.0), (("--timeout=0",), None)):
            with self.subTest(option):
                self.pull("--overwrite", *option)
                used = self.streams[-1]
                self.assertEqual((used["idle_timeout"], used["counts_io"], used["can_cancel"]), (limit, True, True))
                self.assertIsNone(used["control"].remaining())

    def test_a_given_limit_does_not_stop_a_moving_transfer(self):
        """B2: --timeout이 받는 동안의 변화와 관계없이 명령 전체를 끊는다."""
        self.pull("--timeout=60")
        self.assertEqual(self.streams[-1]["idle_timeout"], 60.0)
        self.assertIsNone(self.streams[-1]["control"].remaining())

    def test_terminal(self):
        code, text = self.run_text(*self.argv())
        self.assertEqual(code, 0)
        self.assertIn(str(self.output), text)
        self.assertEqual(self.run_text(*self.argv())[0], 5)
        self.assertIn("덮어쓰려면 --overwrite를 붙여 주세요.", self.stderr)

    def test_terminal_does_not_call_it_a_conversion(self):
        """B3: 파일을 복사했는데 sin 변환의 완료 문구를 보인다."""
        code, text = self.run_text(*self.argv())
        self.assertEqual(code, 0)
        self.assertNotIn("변환", text)


class SaveTest(unittest.TestCase):
    def setUp(self):
        self.folder = Path(tempfile.mkdtemp(prefix="sonyvolte-"))
        self.addCleanup(shutil.rmtree, self.folder, ignore_errors=True)
        self.source = self.folder / "work"
        self.source.write_bytes(IMAGE)
        self.output = self.folder / "new" / "saved.img"

    def save(self, overwrites=False, control=None):
        return files.save_as(self.source, self.output, overwrites, control or Control())

    def assert_only(self, content):
        """임시 파일이 남지 않았다."""
        saved = {path.name: path.read_bytes() for path in self.output.parent.iterdir()}
        self.assertEqual(saved, {} if content is None else {"saved.img": content})

    def test_save(self):
        self.assertEqual(self.save(), (hashlib.sha256(IMAGE).hexdigest(), len(IMAGE)))
        self.assert_only(IMAGE)
        self.source.write_bytes(b"next")
        with self.assertRaises(files.AlreadyExists):
            self.save()
        self.assert_only(IMAGE)
        self.save(overwrites=True)
        self.assert_only(b"next")
        self.assertTrue(self.source.exists())

    def test_failure_keeps_the_previous_file(self):
        self.output.parent.mkdir()
        self.output.write_bytes(b"old")
        with exclusive(self.output), self.assertRaises(PermissionError):
            self.save(overwrites=True)
        self.assert_only(b"old")
        control = Control()
        control.cancel()
        with self.assertRaises(Cancelled):
            self.save(overwrites=True, control=control)
        self.assert_only(b"old")

    def test_a_folder_with_the_same_name(self):
        self.output.mkdir(parents=True)
        with self.assertRaises(files.AlreadyExists):
            self.save()
        with self.assertRaises(OSError):
            self.save(overwrites=True)
        self.assertEqual([path.name for path in self.output.parent.iterdir()], ["saved.img"])


class TransferredBytesTest(unittest.TestCase):
    """adb처럼 출력 없이 파일을 쓰는 실제 프로세스."""

    WRITING = (
        "import sys, time\n"
        "with open(sys.argv[1], 'wb', 0) as file:\n"
        "    for _ in range(12): file.write(b'x' * 1000); time.sleep(0.2)\n"
    )

    def setUp(self):
        folder = tempfile.mkdtemp(prefix="sonyvolte-")
        self.addCleanup(shutil.rmtree, folder, ignore_errors=True)
        self.path = Path(folder) / "file"

    def stream(self, script, **settings):
        arguments = ["-I", "-c", script, str(self.path)]
        return process.stream(Control(), Path(sys.executable), arguments, self.fail, 1.0, **settings)

    def test_a_silent_transfer_is_not_stopped(self):
        self.assertEqual(self.stream(self.WRITING, counts_io=True).exit_code, 0)
        self.assertEqual(self.path.stat().st_size, 12_000)

    def test_only_when_asked(self):
        with self.assertRaises(ToolTimeout):
            self.stream(self.WRITING)
        self.assertLess(self.path.stat().st_size, 12_000)

    def test_a_stalled_transfer_is_stopped(self):
        started = time.monotonic()
        with self.assertRaises(ToolTimeout):
            self.stream("import sys, time; open(sys.argv[1], 'wb', 0).write(b'x'); time.sleep(30)", counts_io=True)
        self.assertLess(time.monotonic() - started, 10)
        self.assertEqual(self.path.read_bytes(), b"x")


if __name__ == "__main__":
    unittest.main()
