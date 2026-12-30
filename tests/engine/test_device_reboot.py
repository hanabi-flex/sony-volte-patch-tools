"""device reboot, plan device reboot와 --wait의 재연결 대기. 실제 기기 대신 예시 출력만 쓴다."""

import json
import sys
import unittest
from unittest import mock

from support import GETPROP, OTHER_SERIAL, SERIAL, EngineTest, adb_devices, failed

from sonyvolte import cli, connection, locks, winapi
from sonyvolte.paths import AppFolder
from sonyvolte.process import Completed, ToolTimeout

ON = (SERIAL, "device")
OTHER = (OTHER_SERIAL, "device")
WAITING = (SERIAL, "unauthorized")

NONE = ""
BOOTLOADER = f"{SERIAL}\t fastboot\n"
FASTBOOTD = f"{SERIAL}\t fastbootd\n"

OKAY = "Rebooting into fastboot                            OKAY [  0.003s]"


class RebootTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.install_adb()
        self.tools.answers[f"fastboot -s {SERIAL} getvar is-userspace"] = Completed(0, "", "is-userspace: no\n")
        for serial in (SERIAL, OTHER_SERIAL):
            self.tools.answers[f"adb -s {serial} shell getprop"] = GETPROP
            for tool in ("adb", "fastboot"):
                for target in ("", " bootloader", " fastboot", " recovery", " edl"):
                    self.tools.answers[f"{tool} -s {serial} reboot{target}"] = ""
        patch = mock.patch.object(connection, "_DEPARTURE_INTERVAL", 0.01)
        patch.start()
        self.addCleanup(patch.stop)

    def connect(self, *adb, fastboot=(NONE,)):
        """
        조회할 때마다 보일 기기. adb는 행의 목록, fastboot는 fastboot devices의 출력이다. 첫 조회는 재부팅 전에
        대상을 찾을 때다.
        """
        self.tools.calls.clear()
        self.tools.answers["adb devices -l"] = [adb_devices(*rows) for rows in adb or ([],)]
        self.tools.answers["fastboot devices"] = list(fastboot)

    def reboot(self, target="system", *options):
        return self.run_events("device", "reboot", f"--to={target}", "--yes", *options)

    def sent(self):
        return [call for call in self.tools.calls if " reboot" in call]

    def scans(self):
        return self.tools.calls.count("adb devices -l")

    def statuses(self, result):
        return [(item["id"], item["status"], item["reason"]) for item in result["items"]]

    def named(self, events, kind):
        return [event for event in events if event["type"] == kind]


class SendTest(RebootTest):
    def test_command_for_each_mode(self):
        cases = (
            ([ON], NONE, "system", "adb", ""),
            ([ON], NONE, "bootloader", "adb", " bootloader"),
            ([ON], NONE, "fastboot", "adb", " fastboot"),
            ([ON], NONE, "recovery", "adb", " recovery"),
            ([(SERIAL, "recovery")], NONE, "system", "adb", ""),
            ([], BOOTLOADER, "system", "fastboot", ""),
            ([], FASTBOOTD, "bootloader", "fastboot", " bootloader"),
        )
        for rows, listed, target, tool, argument in cases:
            with self.subTest(target, tool=tool):
                self.connect(rows, fastboot=[listed])
                events, result = self.reboot(target)
                self.assertEqual((result["exitCode"], result["reason"]), (0, None))
                self.assertEqual(self.sent(), [f"{tool} -s {SERIAL} reboot{argument}"])
                step, log, end = events
                self.assertEqual(
                    [step[name] for name in ("id", "kind", "nameKey", "args", "phase")],
                    ["reboot", "write", f"common.step.reboot.{target}", {}, "start"],
                )
                self.assertEqual((log["line"], log["text"]), ("command", f"{tool} reboot{argument}"))
                self.assertEqual((end["phase"], end["status"]), ("end", "done"))
                [item] = result["items"]
                self.assertEqual(
                    item,
                    {
                        "id": "reboot",
                        "nameKey": f"common.step.reboot.{target}",
                        "args": {},
                        "status": "done",
                        "reason": None,
                    },
                )

    def test_custom_target(self):
        self.connect([ON])
        events, result = self.reboot("edl")
        self.assertEqual(self.sent(), [f"adb -s {SERIAL} reboot edl"])
        for found in (events[0], result["items"][0]):
            self.assertEqual((found["nameKey"], found["args"]), ("common.step.reboot.custom", {"target": "edl"}))

    def test_invalid_arguments(self):
        cases = (
            ([], "--to"),
            (["--to="], "--to"),
            # 'fastboot reboot -w'는 데이터를 지운다.
            (["--to=-w"], "--to"),
            (["--to=EDL"], "--to"),
            (["--to=a b"], "--to"),
            (["--to=" + "a" * 33], "--to"),
            (["--to=edl", "--wait=5"], "--wait"),
            (["--to=system", "--wait=-1"], "--wait"),
            (["--to=system", "--wait=nan"], "--wait"),
            (["--to=system", "--wait"], "--wait"),
        )
        self.connect([ON])
        for argv, name in cases:
            for command in (("device", "reboot", "--yes"), ("plan", "device", "reboot")):
                with self.subTest(argv, command=command):
                    result = self.run_json(*command, *argv)
                    self.assertEqual((result["exitCode"], result["reason"]), (5, "invalid-args"))
                    self.assertEqual(result["args"]["name"], name)
        self.assertEqual(self.tools.calls, [])
        self.assertEqual(self.record_ids(), [])

    def test_device_is_not_ready(self):
        cases = (
            ([], NONE, (), (1, "device-not-found")),
            ([(SERIAL, "offline")], NONE, (), (1, "device-not-found")),
            ([WAITING], NONE, (), (1, "unauthorized")),
            ([OTHER], BOOTLOADER, (), (5, "device-multiple")),
            ([OTHER], NONE, (f"--serial={SERIAL}",), (1, "device-other-serial")),
        )
        for rows, listed, options, expected in cases:
            with self.subTest(rows):
                self.connect(rows, fastboot=[listed])
                _, result = self.reboot("system", *options)
                self.assertEqual((result["exitCode"], result["reason"]), expected)
                self.assertIsNone(result["historyId"])
                self.assertEqual(self.sent(), [])

    def test_serial_chooses_the_device(self):
        self.connect([OTHER, ON])
        _, result = self.reboot("system", f"--serial={SERIAL}")
        self.assertEqual((result["exitCode"], self.sent()), (0, [f"adb -s {SERIAL} reboot"]))

    def test_without_fastboot(self):
        self.connect([ON])
        (self.app / "data" / "tools" / "platform-tools" / "fastboot.exe").unlink()
        _, result = self.reboot()
        self.assertEqual((result["exitCode"], result["reason"], self.sent()), (1, "tool-missing", []))


class FailureTest(RebootTest):
    def test_command_failed(self):
        self.connect([ON])
        self.tools.answers[f"adb -s {SERIAL} reboot"] = failed("error: closed")
        events, result = self.reboot("system", "--wait=5")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "command-failed"))
        self.assertEqual(result["args"], {"command": "adb reboot", "code": 1})
        # 재부팅하지 못했으면 기다리지 않는다.
        self.assertEqual(self.statuses(result), [("reboot", "failed", "command-failed"), ("wait", "skipped", None)])
        self.assertEqual([event["id"] for event in self.named(events, "step")], ["reboot", "reboot"])
        verdict = self.named(events, "log")[-1]
        self.assertEqual((verdict["key"], verdict["args"]), ("common.log.verdict.exitcode", {"code": 1}))

    def test_connection_lost(self):
        self.tools.answers[f"adb -s {SERIAL} reboot"] = failed()
        for name, after in (("gone", []), ("offline", [(SERIAL, "offline")]), ("reconnected", [(*ON, 2)])):
            with self.subTest(name):
                self.connect([ON], after)
                events, result = self.reboot("system", "--wait=5")
                self.assertEqual((result["exitCode"], result["reason"]), (1, "device-lost"))
                self.assertEqual(
                    self.statuses(result), [("reboot", "unknown", "device-lost"), ("wait", "skipped", None)]
                )
                self.assertEqual(self.named(events, "log")[-1]["key"], "common.log.verdict.devicelost")

    def test_timeout(self):
        self.connect([ON])
        self.tools.answers[f"adb -s {SERIAL} reboot"] = ToolTimeout()
        for options, seconds in (((), 30), (("--timeout=5",), 5)):
            with self.subTest(seconds):
                events, result = self.reboot("system", *options)
                self.assertEqual((result["exitCode"], result["reason"]), (1, "timeout"))
                self.assertEqual(self.statuses(result), [("reboot", "unknown", "timeout")])
                verdict = self.named(events, "log")[-1]
                self.assertEqual(verdict["key"], "common.log.verdict.timeout")
                self.assertEqual(
                    verdict["args"],
                    {"step": {"key": "common.step.reboot.system", "args": {}}, "seconds": seconds},
                )

    def test_fastboot_accepts_before_it_fails(self):
        """fastboot reboot fastboot은 보낸 뒤 스스로 기기를 기다리다 실패할 수 있다."""
        waiting = "< waiting for any device >"
        cases = (
            ("fastboot", Completed(1, f"{OKAY}\nfastboot: error: Failed to boot into userspace fastboot", ""), "done"),
            ("fastboot", ToolTimeout(f"{OKAY}\n{waiting}"), "done"),
            ("fastboot", Completed(1, "Rebooting into fastboot  FAILED (remote: 'unknown command')", ""), "failed"),
            ("fastboot", ToolTimeout(waiting), "unknown"),
            ("bootloader", Completed(1, "Rebooting into bootloader  OKAY [  0.003s]", ""), "failed"),
        )
        for target, answer, status in cases:
            with self.subTest(target, answer=answer):
                self.connect([], fastboot=[BOOTLOADER])
                self.tools.answers[f"fastboot -s {SERIAL} reboot {target}"] = answer
                _, result = self.reboot(target)
                self.assertEqual(result["items"][0]["status"], status)
                self.assertEqual(result["exitCode"], 0 if status == "done" else 1)


class WaitTest(RebootTest):
    def test_steps_and_items(self):
        self.connect([ON], [ON], [], [(*ON, 2)])
        events, result = self.reboot("system", "--wait=5")
        self.assertEqual((result["exitCode"], result["reason"]), (0, None))
        steps = [
            (event["id"], event["kind"], event["phase"], event.get("status")) for event in self.named(events, "step")
        ]
        self.assertEqual(
            steps,
            [("reboot", "write", "start", None), ("reboot", "write", "end", "done")]
            + [("wait", "read", "start", None), ("wait", "read", "end", "done")],
        )
        self.assertEqual(
            result["items"][1],
            {
                "id": "wait",
                "nameKey": "common.step.wait",
                "args": {"mode": "ADB"},
                "status": "done",
                "reason": None,
            },
        )
        logs = [event["text"] for event in self.named(events, "log")]
        self.assertEqual(
            logs, ["adb reboot", "adb devices -l", "QV71••••A2 adb device", "QV71••••A2 adb device"]
        )

    def test_reconnected(self):
        """재부팅 전의 연결을 다시 연결된 것으로 보지 않고, 새 연결은 바로 알아본다."""
        cases = {
            "gone": ("system", [[ON], [ON], [], [(*ON, 2)]], [NONE], 4),
            "transport changed": ("system", [[ON], [ON], [(*ON, 2)]], [NONE], 3),
            "offline": ("system", [[ON], [(SERIAL, "offline")], [(*ON, 2)]], [NONE], 3),
            "mode changed": ("bootloader", [[ON], [ON], []], [NONE, NONE, BOOTLOADER], 3),
            "bootloader again": ("bootloader", [[]], [BOOTLOADER, BOOTLOADER, NONE, BOOTLOADER], 4),
            "bootloader to fastbootd": ("fastboot", [[]], [BOOTLOADER, NONE, FASTBOOTD], 3),
            "fastbootd to system": ("system", [[], [], [ON]], [FASTBOOTD, FASTBOOTD, NONE], 3),
            "another mode first": ("recovery", [[ON], [(*ON, 2)], [(SERIAL, "recovery", 3)]], [NONE], 3),
            # fastboot는 이미 Fastboot 모드인 기기를 재부팅하지 않는다.
            "already fastbootd": ("fastboot", [[]], [FASTBOOTD], 2),
        }
        labels = {"system": "ADB", "bootloader": "Bootloader", "fastboot": "Fastboot", "recovery": "Recovery"}
        for name, (target, adb, fastboot, scans) in cases.items():
            with self.subTest(name):
                self.connect(*adb, fastboot=fastboot)
                _, result = self.reboot(target, "--wait=5")
                self.assertEqual((result["exitCode"], self.scans()), (0, scans))
                self.assertEqual(result["items"][1]["args"], {"mode": labels[target]})

    def test_fastbootd_that_reboots_elsewhere_must_leave(self):
        self.connect([], fastboot=[FASTBOOTD, FASTBOOTD])
        _, result = self.reboot("bootloader", "--wait=0.1")
        self.assertEqual((result["exitCode"], result["reason"]), (2, "device-not-found"))

    def test_not_reconnected(self):
        cases = {
            "never left": ([[ON]], [NONE], "device-not-found"),
            "gone": ([[ON], []], [NONE], "device-not-found"),
            "offline": ([[ON], [(SERIAL, "offline")]], [NONE], "device-not-found"),
            "other mode": ([[ON], []], [NONE, BOOTLOADER], "device-other-mode"),
            "other device": ([[ON], [OTHER]], [NONE], "device-other-serial"),
            "not allowed": ([[ON], [(*WAITING, 2)]], [NONE], "unauthorized"),
        }
        for name, (adb, fastboot, reason) in cases.items():
            with self.subTest(name):
                self.connect(*adb, fastboot=fastboot)
                events, result = self.reboot("system", "--wait=0.1")
                # 재부팅은 됐으므로 실패가 아니라 일부 적용이다.
                self.assertEqual((result["exitCode"], result["reason"]), (2, reason))
                self.assertEqual(self.statuses(result), [("reboot", "done", None), ("wait", "failed", reason)])
                self.assertEqual(self.named(events, "step")[-1]["status"], "failed")

    def test_the_device_list_cannot_be_read(self):
        for answer in (failed("cannot connect to daemon"), ToolTimeout()):
            with self.subTest(answer):
                self.connect([ON])
                self.tools.answers["adb devices -l"].append(answer)
                _, result = self.reboot("system", "--wait=0.1")
                self.assertEqual((result["exitCode"], result["reason"]), (2, "device-not-found"))
                self.assertEqual(result["items"][0]["status"], "done")

    def test_the_device_list_fails_once(self):
        for answer in (failed("cannot connect to daemon"), ToolTimeout()):
            with self.subTest(answer):
                self.connect([ON])
                self.tools.answers["adb devices -l"] += ["", answer, adb_devices((*ON, 2))]
                self.assertEqual(self.reboot("system", "--wait=5")[1]["exitCode"], 0)

    def test_the_mode_cannot_be_read(self):
        """꺼지거나 켜지는 중의 통신 실패는 Bootloader의 답이 아니다."""
        answer = f"fastboot -s {SERIAL} getvar is-userspace"
        yes, no = (Completed(0, "", f"is-userspace: {value}\n") for value in ("yes", "no"))
        for problem in (ToolTimeout(), failed("getvar:is-userspace FAILED (Status read failed (Too many links))")):
            with self.subTest(problem):
                # 재부팅하기 전의 Fastboot 모드 기기가 아직 목록에 남아 있다.
                self.connect([], fastboot=[BOOTLOADER])
                self.tools.answers[answer] = [yes, problem]
                _, result = self.reboot("bootloader", "--wait=0.1")
                self.assertEqual((result["exitCode"], result["reason"]), (2, "device-not-found"))
                # 연결된 뒤의 첫 물음에만 답하지 않는다.
                for target, mode in (("fastboot", yes), ("bootloader", no)):
                    self.connect([ON], [], fastboot=[NONE, BOOTLOADER])
                    self.tools.answers[answer] = [problem, mode]
                    self.assertEqual(self.reboot(target, "--wait=5")[1]["exitCode"], 0)

    def test_restarted_while_asking_the_mode(self):
        """fastboot는 끊긴 기기가 다시 나타날 때까지 기다렸다가 답을 받는다."""
        self.connect([], fastboot=[BOOTLOADER])
        no = Completed(0, "", "is-userspace: no\n")
        waited = Completed(0, "", f"< waiting for {SERIAL} >\nis-userspace: no\n")
        self.tools.answers[f"fastboot -s {SERIAL} getvar is-userspace"] = [no, waited, no]
        self.assertEqual(self.reboot("bootloader", "--wait=5")[1]["exitCode"], 0)

    def test_unreadable_fastboot_list_is_not_a_departure(self):
        self.connect([], fastboot=[BOOTLOADER, failed(), BOOTLOADER])
        _, result = self.reboot("bootloader", "--wait=0.1")
        self.assertEqual((result["exitCode"], result["reason"]), (2, "device-not-found"))

    def test_consent(self):
        self.connect([ON], [], [WAITING], [WAITING], [(*ON, 2)])
        events, result = self.reboot("system", "--wait=5")
        self.assertEqual(result["exitCode"], 0)
        self.assertEqual([event["action"] for event in self.named(events, "action")], ["usb-debugging-consent"])

    def test_no_consent_for_another_mode(self):
        self.connect([ON], [WAITING], [], fastboot=[NONE, NONE, BOOTLOADER])
        events, result = self.reboot("bootloader", "--wait=5")
        self.assertEqual((result["exitCode"], self.named(events, "action")), (0, []))

    def test_json_does_not_wait_for_consent(self):
        argv = ("device", "reboot", "--to=system", "--yes", "--wait=5")
        self.connect([ON], [], [WAITING], [(*ON, 2)])
        result = self.run_json(*argv)
        # 이미 재부팅했으므로 3이 아니다.
        self.assertEqual((result["exitCode"], result["reason"]), (2, "unauthorized"))
        self.assertEqual(self.statuses(result), [("reboot", "done", None), ("wait", "failed", "unauthorized")])
        # 저장된 키로 인증하는 중이면 기다린다.
        self.connect([ON], [], [(SERIAL, "authorizing")], [(*ON, 2)])
        self.assertEqual(self.run_json(*argv)["exitCode"], 0)

    def test_no_limit(self):
        self.connect([ON], [ON], [], [], [(*ON, 2)])
        self.assertEqual(self.reboot("system", "--wait=0")[1]["exitCode"], 0)
        self.connect([ON])
        with mock.patch.object(winapi, "ParentProcess") as parent:
            parent.return_value.has_exited = True
            _, result = self.reboot("system", "--wait=0")
        self.assertEqual((result["exitCode"], result["items"][1]["status"]), (4, "skipped"))


class CancelTest(RebootTest):
    def cancelling(self, answer=""):
        return lambda: self.cancel() or answer

    def test_before_the_command(self):
        self.connect([ON])
        self.tools.answers[f"adb -s {SERIAL} shell getprop"] = self.cancelling(GETPROP)
        _, result = self.reboot("system", "--wait=5")
        self.assertEqual((result["exitCode"], result["reason"], self.sent()), (4, None, []))
        self.assertEqual([item["status"] for item in result["items"]], ["skipped", "skipped"])

    def test_during_the_command(self):
        """재부팅 명령은 끝까지 하고 기다리지 않는다."""
        self.tools.answers[f"adb -s {SERIAL} reboot"] = self.cancelling()
        self.connect([ON])
        events, result = self.reboot("system", "--wait=5")
        self.assertEqual((result["exitCode"], result["reason"], result["cancelRequested"]), (4, None, True))
        self.assertEqual(self.statuses(result), [("reboot", "done", None), ("wait", "skipped", None)])
        self.assertEqual({event["id"] for event in self.named(events, "step")}, {"reboot"})
        self.assertEqual(self.scans(), 1)
        steps = self.read_record(result["historyId"])["steps"]
        self.assertEqual([(step["id"], step["status"]) for step in steps], [("reboot", "done"), ("wait", "skipped")])
        # 남긴 일이 없으면 취소를 받았어도 완료다.
        _, result = self.reboot("system")
        self.assertEqual((result["exitCode"], result["cancelRequested"]), (0, True))

    def test_during_the_wait(self):
        self.connect([ON])
        self.tools.answers["adb devices -l"].append(self.cancelling(adb_devices()))
        events, result = self.reboot("system", "--wait=5")
        self.assertEqual((result["exitCode"], result["reason"]), (4, None))
        self.assertEqual(self.statuses(result), [("reboot", "done", None), ("wait", "skipped", None)])
        self.assertEqual(self.named(events, "step")[-1]["status"], "skipped")
        self.assertEqual(self.read_record(result["historyId"])["outcome"], "cancelled")


class ConfirmTest(RebootTest):
    def answer(self, text, *argv):
        with mock.patch.object(sys, "stdin") as stdin:
            stdin.isatty.return_value = True
            stdin.readline.return_value = text
            return self.run_text("device", "reboot", *argv)

    def test_confirmation_is_needed(self):
        self.connect([ON])
        plan = self.run_json("plan", "device", "reboot", "--to=bootloader")["data"]
        result = self.run_json("device", "reboot", "--to=bootloader", "--wait=5")
        self.assertEqual((result["exitCode"], result["reason"]), (3, "confirm-needed"))
        self.assertEqual((result["data"], result["historyId"]), ({"plan": plan}, None))
        self.assertEqual((self.sent(), self.record_ids()), ([], []))

    def test_terminal(self):
        self.connect([ON])
        self.assertEqual(self.answer("n\n", "--to=system")[0], 4)
        self.assertEqual(self.sent(), [])
        code, text = self.answer("y\n", "--to=system")
        self.assertEqual((code, self.sent()), (0, [f"adb -s {SERIAL} reboot"]))
        for shown in ("Xperia 1 VI (ADB)", "실행할 명령어", "  adb reboot"):
            self.assertIn(shown, text)
        self.assertIn("(y/N)", self.stderr)

    def test_answers(self):
        """한글 입력 상태에서 y를 누르면 ㅛ가 들어온다. 그 밖의 글자는 취소다."""
        for texts, code, count in (
            (("Y\n", "yes\n", "ㅛ\n", " ㅛ \r\n"), 0, 1),
            (("ㅁ\n", "ㅛㅛ\n", "요\n", "ㅜ\n", "\n"), 4, 0),
        ):
            for text in texts:
                with self.subTest(text):
                    self.connect([ON])
                    self.assertEqual((self.answer(text, "--to=system")[0], len(self.sent())), (code, count))

    def test_the_device_is_gone_after_the_answer(self):
        self.connect([ON], [])
        self.assertEqual(self.answer("y\n", "--to=system")[0], 1)
        self.assertEqual(self.sent(), [])

    def test_another_device_after_the_answer(self):
        """승인한 기기가 아니면 재부팅하지 않는다."""
        self.connect([ON], [OTHER])
        code, _ = self.answer("y\n", "--to=system")
        self.assertEqual((code, self.sent()), (1, []))

    def test_another_mode_after_the_answer(self):
        """승인한 명령은 adb reboot이므로 Bootloader로 바뀐 기기에 fastboot를 쓰지 않는다."""
        self.connect([ON], [], fastboot=[NONE, BOOTLOADER])
        code, _ = self.answer("y\n", "--to=system")
        self.assertEqual((code, self.sent()), (1, []))


class LockTest(RebootTest):
    def test_locked(self):
        folder = AppFolder(self.app)
        self.connect([ON])
        with locks.hold(folder, locks.DEVICE, "adv.flash", SERIAL):
            _, result = self.reboot()
        self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (1, "locked", None))
        self.assertEqual((self.sent(), self.record_ids()), ([], []))
        with locks.hold(folder, locks.DEVICE, "adv.flash", OTHER_SERIAL):
            self.assertEqual(self.reboot()[1]["exitCode"], 0)

    def test_held_until_the_wait_ends(self):
        folder, held = AppFolder(self.app), []

        def answer(output):
            return lambda: held.append([lock["task"] for lock in locks.active_locks(folder)]) or output

        self.connect([ON])
        self.tools.answers["adb devices -l"] += [answer(adb_devices()), answer(adb_devices((*ON, 2)))]
        self.tools.answers[f"adb -s {SERIAL} reboot"] = answer("")
        self.assertEqual(self.reboot("system", "--wait=5", "--task=adv.reboot")[1]["exitCode"], 0)
        self.assertEqual(held, [["adv.reboot"]] * 3)
        self.assertEqual(locks.active_locks(folder), [])


class RecordTest(RebootTest):
    def test_record(self):
        self.connect([ON], [], [(*ON, 2)])
        _, result = self.reboot("system", "--wait=5", "--task=adv.reboot", "--source=adv")
        record = self.read_record(result["historyId"])
        self.assertEqual((record["task"], record["inputs"]), ("adv.reboot", {"target": "system"}))
        self.assertEqual((record["outcome"], record["exitCode"], record["error"]), ("done", 0, None))
        self.assertEqual((record["device"]["model"], record["device"]["maskedSerial"]), ("Xperia 1 VI", "QV71••••A2"))
        self.assertEqual(
            [(step["id"], step["kind"], step["status"]) for step in record["steps"]],
            [("reboot", "write", "done"), ("wait", "read", "done")],
        )
        self.assertNotIn(SERIAL, json.dumps(record))
        self.assertNotIn(SERIAL, self.read_log())

    def test_failures(self):
        self.connect([ON], [])
        _, result = self.reboot("system", "--wait=0.1")
        record = self.read_record(result["historyId"])
        self.assertEqual((record["outcome"], record["exitCode"]), ("partial", 2))
        self.assertEqual(
            (record["error"]["stepId"], record["error"]["messageKey"]), ("wait", "adv.reboot.result.timeout")
        )

        self.connect([ON])
        self.tools.answers[f"adb -s {SERIAL} reboot"] = ToolTimeout()
        _, result = self.reboot()
        record = self.read_record(result["historyId"])
        self.assertEqual((record["outcome"], record["steps"][0]["status"]), ("failed", "unknown"))
        self.assertEqual(record["error"]["messageKey"], "common.run.timeout.body")

    def test_no_record(self):
        self.connect([ON], [], [(*ON, 2)])
        _, result = self.reboot("system", "--wait=5", "--history=none")
        self.assertEqual((result["exitCode"], result["historyId"], self.record_ids()), (0, None, []))


class PlanTest(RebootTest):
    def plan(self, target, *options):
        return self.run_json("plan", "device", "reboot", f"--to={target}", *options)

    def test_commands(self):
        cases = (
            ([ON], NONE, "system", "adb reboot"),
            ([ON], NONE, "edl", "adb reboot edl"),
            ([(SERIAL, "recovery")], NONE, "fastboot", "adb reboot fastboot"),
            ([], BOOTLOADER, "system", "fastboot reboot"),
            ([], FASTBOOTD, "recovery", "fastboot reboot recovery"),
        )
        for rows, listed, target, command in cases:
            with self.subTest(command):
                self.connect(rows, fastboot=[listed])
                result = self.plan(target)
                data = result["data"]
                self.assertEqual((result["exitCode"], data["commands"]), (0, [command]))
                self.assertEqual((data["needsReboot"], data["wipesData"]), (True, False))
                [found] = data["targets"]
                self.assertEqual((found["kind"], found["serial"]), ("device", SERIAL))
                self.assertEqual(self.sent(), [])

    def test_reads_only(self):
        self.connect([ON])
        with locks.hold(AppFolder(self.app), locks.DEVICE, "adv.flash", SERIAL):
            result = self.plan("system", "--wait=180")
        self.assertEqual((result["exitCode"], result["historyId"], self.record_ids()), (0, None, []))
        self.assertEqual(self.scans(), 1)

    def test_no_device(self):
        for rows, expected in (([], (1, "device-not-found")), ([ON, OTHER], (5, "device-multiple"))):
            self.connect(rows)
            result = self.plan("system")
            self.assertEqual((result["exitCode"], result["reason"]), expected)


class TerminalTest(RebootTest):
    def run_human(self, *options):
        return self.run_text("device", "reboot", "--to=system", "--yes", *options)

    def test_done(self):
        self.connect([ON], [], [WAITING], [(*ON, 2)])
        code, text = self.run_human("--wait=5")
        self.assertEqual(code, 0)
        self.assertEqual(
            [line.split() for line in text.splitlines()],
            [["Android로", "재부팅", "완료"], ["ADB", "연결", "대기", "완료"]],
        )
        for shown in ("Android로 재부팅", "[명령어 실행함] adb reboot", "ADB 연결 대기"):
            self.assertIn(shown, self.stderr)
        self.assertIn(f"USB 디버깅 권한을 허용해 주세요. ({SERIAL})", self.stderr)

    def test_problems(self):
        reboot = f"adb -s {SERIAL} reboot"
        cases = (
            ([[ON], []], "", 2, "다시 연결을 확인하지 못했습니다."),
            ([[ON], [(*WAITING, 2)]], "", 2, "USB 디버깅 권한이 허용되지 않았습니다."),
            ([[ON]], failed(), 1, "명령을 실행하지 못했습니다: adb reboot"),
            ([[ON], []], failed(), 1, "작업 중 기기 연결이 끊겼습니다."),
            ([[ON]], ToolTimeout(), 1, "제한 시간 안에 명령이 끝나지 않아 작업을 멈췄습니다."),
            ([[ON]], lambda: self.cancel() or "", 4, "취소했습니다."),
        )
        # 터미널에서는 Ctrl+C로 취소한다.
        with mock.patch.object(cli.signal, "signal") as handler:
            self.cancel = lambda: handler.call_args.args[1]()
            for adb, answer, expected, message in cases:
                with self.subTest(message):
                    self.connect(*adb)
                    self.tools.answers[reboot] = answer
                    code, _ = self.run_human("--wait=0.1")
                    self.assertEqual(code, expected)
                    self.assertIn(message, self.stderr)


if __name__ == "__main__":
    unittest.main()
