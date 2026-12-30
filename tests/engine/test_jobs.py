"""기록하는 명령의 공통 순서: 실행 확인, 잠금, 작업 기록, 취소와 닫기."""

import json
import os
import sys
import unittest
from datetime import datetime
from unittest import mock

from support import SERIAL, EngineTest, failed

from sonyvolte import cli, human, jobs, locks, records
from sonyvolte.contract import EngineError, Outcome
from sonyvolte.devices import ADB, DEVICE, Device
from sonyvolte.process import ToolTimeout

NAME = "common.step.convert"


class JobTest(EngineTest):
    """실제 명령 대신 시험용 명령 하나를 등록해 공통 순서만 본다."""

    def setUp(self):
        super().setUp()
        self.body = lambda job: Outcome()
        self.settings = {}
        syntax = cli.Syntax((*cli._CONFIRMED, *cli._REBOOTS))
        command = cli.Command(self.run_body, human.show_done, syntax, "", None, is_write=True)
        patch = mock.patch.dict(cli.COMMANDS, {"dev write": command})
        patch.start()
        self.addCleanup(patch.stop)

    def run_body(self, context):
        self.context = context
        return jobs.run(context, lambda job: self.body(job), **self.settings)

    def step(self, job, **settings):
        with job.step("one", NAME, **settings):
            job.command("tool one")
        return Outcome()

    def write(self, *argv):
        return self.run_events("dev", "write", *argv)

    def test_events_and_record(self):
        def body(job):
            with job.step("one", NAME, pattern="*.ta"):
                job.command("tool one")
                job.output("first\n\nsecond\n")
                job.verdict("deps.reason.ok", jobs.OK)
                job.progress("one", 0.5, 1, 2)
            with job.step("two", NAME, kind=jobs.READ) as step:
                step.status = "skipped"
            return Outcome()

        self.body, self.settings = body, {"inputs": {"file": "a.sin"}}
        events, result = self.write("--task=adv.unsin", "--source=adv", "--history=new", "--group=g1")
        self.assertEqual(
            [event["type"] for event in events],
            ["step", "log", "log", "log", "log", "progress", "step", "step", "step"],
        )
        first = events[0]
        self.assertEqual((first["phase"], first["kind"], first["args"]), ("start", "write", {"pattern": "*.ta"}))
        # 첫 단계에서만 기록 id를 알린다.
        self.assertEqual([event["historyId"] for event in events if "historyId" in event], [result["historyId"]])
        self.assertEqual([event["status"] for event in events if event.get("phase") == "end"], ["done", "skipped"])

        record = self.read_record(result["historyId"])
        self.assertEqual((record["task"], record["source"], record["group"]), ("adv.unsin", "adv", "g1"))
        self.assertEqual(record["inputs"], {"file": "a.sin"})
        self.assertEqual([step["status"] for step in record["steps"]], ["done", "skipped"])
        self.assertEqual([line.get("text") or line["key"] for line in record["log"]][-1], "deps.reason.ok")
        # 앱이 연 기록은 앱이 닫는다.
        self.assertIsNone(record["outcome"])
        self.assertEqual((record["owner"]["pid"], record["engine"]["pid"]), (os.getppid(), os.getpid()))
        self.assertIsNotNone(datetime.fromisoformat(record["startedAt"]).tzinfo)

    def test_the_engine_closes_a_record_the_app_did_not_open(self):
        cases = {
            ("--history=new", "--source=adv"): None,
            ("--source=adv",): "done",
            ("--history=new",): "done",
            (): "done",
        }
        for argv, outcome in cases.items():
            with self.subTest(argv):
                _, result = self.write(*argv)
                self.assertEqual(self.read_record(result["historyId"])["outcome"], outcome)
        record = self.read_record(result["historyId"])
        self.assertEqual((record["task"], record["taskArgs"]), ("cli", {"command": "dev write"}))
        self.assertEqual(record["owner"], record["engine"])
        self.assertEqual(self.run_json("history", "list")["data"]["records"][0]["outcome"], "done")

    def test_no_record(self):
        self.body = self.step
        events, result = self.write("--history=none")
        self.assertIsNone(result["historyId"])
        self.assertNotIn("historyId", events[0])
        self.assertEqual(self.record_ids(), [])

    def test_failure_is_recorded(self):
        def body(job):
            with job.step("one", NAME):
                job.command(f"tool -s {SERIAL}")
                job.output("line 1\nline 2")
                raise EngineError("command-failed", {"command": "tool"})

        self.body = body
        _, result = self.write(f"--group={'g' * 8}")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "command-failed"))
        record = self.read_record(result["historyId"])
        self.assertEqual((record["outcome"], record["exitCode"]), ("failed", 1))
        error = record["error"]
        self.assertEqual((error["stepId"], error["output"]), ("one", ["line 1", "line 2"]))
        self.assertEqual((error["messageKey"], error["messageArgs"]), ("cli.error.command", {"command": "tool"}))

    def test_a_crash_and_a_timeout_still_end_with_a_result(self):
        for error, reason, status in ((ValueError(), "engine-exit", "failed"), (ToolTimeout(), "timeout", "unknown")):
            with self.subTest(reason):

                def body(job, error=error):
                    with job.step("one", NAME):
                        raise error

                self.body = body
                events, result = self.write()
                self.assertEqual((result["exitCode"], result["reason"]), (1, reason))
                self.assertEqual(events[-1]["status"], status)
                self.assertEqual(self.read_record(result["historyId"])["steps"][0]["status"], status)

    def test_serials_are_hidden_everywhere(self):
        def body(job):
            with job.step("one", NAME, name=SERIAL):
                job.command(f"tool {SERIAL}")
                job.output(f"{SERIAL} 123456789012345")
            return Outcome()

        self.body, self.settings = body, {"inputs": {"file": f"{SERIAL}.img"}, "device": Device(SERIAL, ADB, DEVICE)}
        events, result = self.write()
        text = json.dumps(self.read_record(result["historyId"])) + json.dumps([e for e in events if e["type"] == "log"])
        self.assertNotIn(SERIAL, text)
        self.assertNotIn("123456789012345", text)

    def test_device(self):
        device = Device(SERIAL, ADB, DEVICE, model_code="XQ-EC72", build="69.1.A.2.78")
        self.settings = {"device": device, "lock": (locks.DEVICE,)}
        held = []
        self.body = lambda job: held.extend(locks.active_locks(self.context.folder)) or Outcome()
        _, result = self.write("--task=adv.reboot")
        self.assertEqual([(lock["target"], lock["task"]) for lock in held], [("device", "adv.reboot")])
        self.assertEqual(locks.active_locks(self.context.folder), [])
        saved = self.read_record(result["historyId"])["device"]
        self.assertEqual((saved["maskedSerial"], saved["build"]), ("QV71\u2022\u2022\u2022\u2022A2", "69.1.A.2.78"))
        self.assertNotIn(SERIAL, json.dumps(saved))

        other = Device("HQ63TEST00K9", ADB, DEVICE)
        self.settings = {"device": other}
        _, refused = self.write(f"--history={result['historyId']}")
        self.assertEqual((refused["exitCode"], refused["args"]["name"]), (5, "--history"))

    def test_locked(self):
        self.settings = {"lock": (locks.PATCHES,)}
        self.body = lambda job: self.fail("잠겨 있는데 실행했다")
        with locks.hold(self.app_folder(), locks.PATCHES, "other"):
            _, result = self.write()
        self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (1, "locked", None))
        self.assertEqual(self.record_ids(), [])

    def app_folder(self):
        from sonyvolte.paths import AppFolder

        return AppFolder(self.app)

    def test_confirmation(self):
        plan = Outcome(data={"commands": ["tool"]}, warnings=["partition-risk"])
        ran = []
        self.settings = {"plan": lambda context: plan, "lock": (locks.PATCHES,)}
        self.body = lambda job: ran.append(1) or Outcome()
        for run in (self.run_events, lambda *argv: (None, self.run_json(*argv))):
            _, result = run("dev", "write")
            self.assertEqual((result["exitCode"], result["reason"]), (3, "confirm-needed"))
            self.assertEqual((result["data"], result["warnings"]), ({"plan": plan.data}, ["partition-risk"]))
        self.assertEqual((ran, self.record_ids()), ([], []))
        self.write("--yes")
        self.assertEqual(ran, [1])

    def test_confirmation_in_a_terminal(self):
        ran, shown = [], []
        self.settings = {"plan": lambda context: Outcome(), "show_plan": lambda *given: shown.append(given)}
        self.body = lambda job: ran.append(1) or Outcome()
        for answer, code in (("y\n", 0), ("\n", 4), ("n\n", 4), ("", 3)):
            with self.subTest(answer), mock.patch.object(sys, "stdin") as stdin:
                stdin.isatty.return_value = True
                stdin.readline.return_value = answer
                self.assertEqual(self.run_text("dev", "write")[0], code)
        self.assertEqual((ran, len(shown)), ([1], 4))
        with mock.patch.object(sys, "stdin") as stdin:
            # Ctrl+C로 끊긴 입력도 빈 문자열이다.
            stdin.isatty.return_value = True
            stdin.readline.side_effect = lambda: shown[-1][0].control.cancel() or ""
            self.assertEqual(self.run_text("dev", "write")[0], 4)
        with mock.patch.object(sys, "stdin") as stdin:
            stdin.isatty.return_value = False
            self.assertEqual(self.run_text("dev", "write")[0], 3)
        self.assertIn("--yes", self.stderr)

    def test_unwritable_history(self):
        self.body = lambda job: self.fail("기록을 남기지 못하는데 실행했다")
        (self.app / "data").mkdir()
        (self.app / "data" / "history").write_text("파일이 폴더 자리를 막는다", encoding="utf-8")
        _, result = self.write()
        self.assertEqual((result["reason"], result["historyId"]), ("history-unwritable", None))

    def test_unwritable_folder(self):
        self.body = lambda job: self.fail("앱 폴더에 쓸 수 없는데 실행했다")
        (self.app / "data").write_text("파일이 폴더 자리를 막는다", encoding="utf-8")
        cases = (
            ({}, (), "history-unwritable"),
            ({"lock": (locks.DEPENDENCIES,)}, (), "history-unwritable"),
            ({"lock": (locks.DEPENDENCIES,)}, ("--history=none",), "save-failed"),
            ({"lock": (locks.PATCHES,), "records": False}, (), "save-failed"),
        )
        for self.settings, argv, reason in cases:
            with self.subTest(self.settings, argv=argv):
                _, result = self.write(*argv)
                self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (1, reason, None))

    def test_saving_fails_before_the_first_write(self):
        def body(job):
            with job.step("read", NAME, kind=jobs.READ):
                mock.patch.object(records.files, "write_json", side_effect=OSError).start()
            with job.step("write", NAME):
                self.fail("기록을 남기지 못하는데 기록했다")

        self.body = body
        self.addCleanup(mock.patch.stopall)
        _, result = self.write()
        self.assertEqual((result["reason"], result["warnings"]), ("history-unwritable", []))

    def test_unsaved_warning(self):
        def body(job):
            with job.step("write", NAME):
                mock.patch.object(records.files, "write_json", side_effect=OSError).start()
            return Outcome()

        self.body = body
        self.addCleanup(mock.patch.stopall)
        _, result = self.write()
        self.assertEqual((result["exitCode"], result["warnings"]), (0, ["history-unsaved"]))

    def test_continuing_a_record(self):
        self.body = self.step
        _, first = self.write("--history=new", "--source=adv", "--task=root")
        record_id = first["historyId"]
        self.settings = {"inputs": {"partition": "init_boot"}}
        _, second = self.write(f"--history={record_id}", "--source=adv", "--task=root")
        self.assertEqual(second["historyId"], record_id)
        record = self.read_record(record_id)
        self.assertEqual((len(record["steps"]), record["inputs"]), (2, {"partition": "init_boot"}))
        self.assertIsNone(record["outcome"])
        _, missing = self.write("--history=20261219T063012Z-a1b2c3")
        self.assertEqual((missing["exitCode"], missing["args"]["name"]), (5, "--history"))
        self.assertEqual(len(self.record_ids()), 1)

    def test_continuing_an_interrupted_record(self):
        _, first = self.write("--history=new", "--source=adv")
        path = self.app / "data" / "history" / f"{first['historyId']}.json"
        record = json.loads(path.read_text(encoding="utf-8"))
        gone = {"pid": 4_000_000, "startedAt": "1"}
        path.write_text(json.dumps(record | {"owner": gone, "engine": gone}), encoding="utf-8")
        self.write(f"--history={first['historyId']}", "--source=adv")
        self.assertEqual(self.read_record(first["historyId"])["interruptedAt"], record["savedAt"])

    def test_a_record_used_by_another_engine(self):
        _, first = self.write("--history=new", "--source=adv")
        path = self.app / "data" / "history" / f"{first['historyId']}.json"
        record = json.loads(path.read_text(encoding="utf-8"))
        parent = {"pid": os.getppid(), "startedAt": records.winapi.process_start_id(os.getppid())}
        path.write_text(json.dumps(record | {"engine": parent}), encoding="utf-8")
        with mock.patch.object(records, "_BUSY_LIMIT", 0.1):
            _, result = self.write(f"--history={first['historyId']}")
            self.assertEqual(result["reason"], "locked")
            self.assertEqual(self.run_json("history", "finish", first["historyId"], "--outcome=done")["reason"], "locked")

    def test_finish(self):
        def body(job):
            with job.step("one", NAME):
                raise EngineError("command-failed", {"command": "tool"})

        self.body = body
        _, first = self.write("--history=new", "--source=adv")
        record_id = first["historyId"]
        result = self.run_json(
            "history", "finish", record_id, "--outcome=failed", "--message-key=common.flash.failed.body",
            '--message-args={"partition":"init_boot_a"}',
        )  # fmt: skip
        self.assertEqual((result["exitCode"], result["historyId"]), (0, record_id))
        record = self.read_record(record_id)
        self.assertEqual((record["outcome"], record["exitCode"]), ("failed", 1))
        self.assertEqual((record["error"]["stepId"], record["error"]["messageArgs"]["partition"]), ("one", "init_boot_a"))
        self.assertIsNotNone(record["endedAt"])
        self.run_json("history", "finish", record_id, "--outcome=done")
        self.assertIsNone(self.read_record(record_id)["error"])

        bad = (["--outcome=interrupted"], [], ["--outcome=done", "--message-args={}"], ["--outcome=done", "x"])
        for argv in bad:
            self.assertEqual(self.run_json("history", "finish", record_id, *argv)["exitCode"], 5, argv)
        self.assertEqual(self.run_json("history", "finish", "../x", "--outcome=done")["exitCode"], 5)

    def test_cancelled(self):
        def body(job):
            with job.step("one", NAME):
                self.cancel()
                self.assertTrue(job.stop_requested)
            items = [jobs.item("one", NAME, "done"), jobs.item("two", NAME, "skipped")]
            job.skip("two", NAME)
            return Outcome(jobs.exit_code(items, job.stop_requested), items=items)

        self.body = body
        events, result = self.write()
        self.assertEqual((result["exitCode"], result["cancelRequested"]), (4, True))
        self.assertEqual(events[-1]["status"], "done")
        record = self.read_record(result["historyId"])
        self.assertEqual((record["outcome"], [step["status"] for step in record["steps"]]), ("cancelled", ["done", "skipped"]))

    def test_exit_code(self):
        cases = {
            ("done", "done"): 0,
            ("done", "failed"): 2,
            ("unknown", "skipped"): 1,
            ("failed", "failed"): 1,
            ("done", "unknown", "skipped"): 2,
        }
        for statuses, code in cases.items():
            items = [jobs.item(str(index), NAME, status) for index, status in enumerate(statuses)]
            self.assertEqual(jobs.exit_code(items), code, statuses)
        # 남긴 일이 없으면 취소를 받았어도 실제 결과다.
        self.assertEqual(jobs.exit_code([jobs.item("1", NAME, "done")], is_cancelled=True), 0)

    def test_tool_output_and_exit_code(self):
        tool = self.app / "tool.exe"
        self.tools.answers["tool go"] = failed("bad\n", 7)

        def body(job):
            with job.step("one", NAME):
                self.assertEqual(job.run_tool(tool, ["go"], "tool go", 5).exit_code, 7)
            return Outcome()

        self.body = body
        events, _ = self.write()
        logs = [event for event in events if event["type"] == "log"]
        self.assertEqual([(log["line"], log.get("text")) for log in logs[:2]], [("command", "tool go"), ("output", "bad")])
        self.assertEqual((logs[2]["key"], logs[2]["args"], logs[2]["level"]), ("common.log.exitcode", {"code": 7}, "error"))

    def test_notes_come_first(self):
        self.body = self.step
        events, result = self.write("--note=common.lock.rooted.log.accepted", "--note=deps.reason.ok")
        self.assertEqual([event.get("key") for event in events[:2]], ["common.lock.rooted.log.accepted", "deps.reason.ok"])
        self.assertEqual(self.read_record(result["historyId"])["log"][0]["line"], "check")


if __name__ == "__main__":
    unittest.main()
