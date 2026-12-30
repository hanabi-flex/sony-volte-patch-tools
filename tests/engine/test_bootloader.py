"""run unlock, run lock, bootloader unlock과 bootloader lock. 실제 기기 대신 예시 출력만 쓴다."""

import json
import sys
import threading
import time
import unittest
from unittest import mock

from support import GETPROP, OTHER_SERIAL, SERIAL, EngineTest, adb_devices, failed

from sonyvolte import connection, fastboot_work, locks, winapi
from sonyvolte.commands import bootloader
from sonyvolte.contract import EngineError
from sonyvolte.paths import AppFolder
from sonyvolte.process import Completed, ToolTimeout

ON = (SERIAL, "device")
NONE = ""
BOOTLOADER = f"{SERIAL}\t fastboot\n"
FASTBOOTD = f"{SERIAL}\t fastbootd\n"
OTHER = f"{OTHER_SERIAL}\t fastboot\n"

# 형식만 맞춘 값이다.
CODE = "0123456789ABCDEF"
MESSAGE = {"type": "unlock-code", "code": CODE}
OKAY = "OKAY [  0.052s]\nFinished. Total time: 0.052s\n"
STATE = f"fastboot -s {SERIAL} getvar unlocked"
LOCKED, UNLOCKED = (Completed(0, "", f"unlocked: {value}\nFinished. Total time: 0.001s\n") for value in ("no", "yes"))
# 상태를 물었지만 기기가 답하지 않았다.
UNANSWERED = ("", ToolTimeout(), failed("FAILED (Status read failed (Too many links))"))
ACCEPTED = "common.lock.unverified.log.accepted"


class FastbootTest(EngineTest):
    """Bootloader나 Fastboot 모드의 기기를 기다리는 명령."""

    def setUp(self):
        super().setUp()
        self.install_adb()
        self.messages = [MESSAGE]
        self.tools.answers |= {
            f"fastboot -s {SERIAL} getvar is-userspace": Completed(0, "", "is-userspace: no\n"),
            f"fastboot -s {OTHER_SERIAL} getvar is-userspace": Completed(0, "", "is-userspace: no\n"),
            f"adb -s {SERIAL} shell getprop": GETPROP,
            f"adb -s {SERIAL} reboot bootloader": "",
            f"adb -s {SERIAL} reboot fastboot": "",
            f"fastboot -s {SERIAL} reboot": OKAY,
            STATE: LOCKED,
        }
        for patch in (
            mock.patch.object(connection, "_DEPARTURE_INTERVAL", 0.01),
            mock.patch.object(connection, "_INTERVAL", 0.01),
            mock.patch.object(fastboot_work, "_wait_limit", 0.3),
        ):
            patch.start()
            self.addCleanup(patch.stop)

    def _listen(self, inbox):
        super()._listen(inbox)
        for message in self.messages:
            inbox.receive(message)
        inbox.close()

    def connect(self, *fastboot, adb=((),)):
        """조회할 때마다 보일 기기. fastboot는 fastboot devices의 출력, adb는 행의 목록이다."""
        self.tools.calls.clear()
        self.tools.answers["fastboot devices"] = list(fastboot) or [NONE]
        self.tools.answers["adb devices -l"] = [adb_devices(*rows) for rows in adb]

    def sent(self):
        """기기를 바꾸는 명령."""
        words = (" oem ", " flashing ", " reboot", " flash ")
        return [call for call in self.tools.calls if any(word in call for word in words)]

    def statuses(self, result):
        return [(item["id"], item["status"]) for item in result["items"]]

    def steps(self, events):
        return [event["id"] for event in events if event["type"] == "step" and event["phase"] == "start"]

    def assert_result(self, result, code, reason=None):
        self.assertEqual((result["exitCode"], result["reason"]), (code, reason), result)

    def everything_written(self):
        return "".join(
            path.read_text(encoding="utf-8")
            for folder in ("history", "logs")
            for path in (self.app / "data" / folder).glob("*")
        )


class RunUnlockTest(FastbootTest):
    def setUp(self):
        super().setUp()
        self.unlock_call = f"fastboot -s {SERIAL} oem unlock 0x{CODE}"
        self.reboot_call = f"fastboot -s {SERIAL} reboot"
        self.tools.answers |= {
            self.unlock_call: OKAY,
            f"fastboot -s {SERIAL} oem unlock": OKAY,
            f"fastboot -s {SERIAL} flashing unlock": OKAY,
        }

    def unlock(self, *options, serial=True):
        named = (f"--serial={SERIAL}",) if serial else ()
        return self.run_events("run", "unlock", *named, "--yes", *options)

    def test_wizard(self):
        self.connect(NONE, NONE, BOOTLOADER)
        events, result = self.unlock("--code-stdin", "--reboot-after", "--source=wizard", "--task=unlock")
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["wait", "recheck", "unlock", "reboot"])
        self.assertEqual(events[0]["args"], {"mode": "Bootloader"})
        self.assertEqual(events[0]["historyId"], result["historyId"])
        self.assertEqual(self.sent(), [self.unlock_call, self.reboot_call])
        self.assertEqual(self.statuses(result), [("unlock", "done"), ("reboot", "done")])
        self.assertEqual(result["items"][1]["nameKey"], "common.step.reboot.system")
        shown = [event["text"] for event in events if event["type"] == "log" and event["line"] == "command"]
        # 언락 명령을 보내기 직전에 상태를 읽는다.
        self.assertEqual(shown[-3:-1], ["fastboot getvar unlocked", "fastboot oem unlock 0x" + "*" * 16])
        self.assertNotIn("alreadyUnlocked", result["data"])

    def test_code_is_hidden_everywhere(self):
        self.tools.answers[self.unlock_call] = failed(f"FAILED (remote: 'bad code {CODE.lower()}')")
        self.connect(BOOTLOADER)
        code, text = self.run_text("run", "unlock", f"--serial={SERIAL}", "--code-stdin", "--yes", "--events")
        self.assertEqual(code, 1)
        for content in (text, self.stderr, self.everything_written()):
            self.assertNotIn(CODE.lower(), content.lower())
        self.assertIn("0x••••", text)
        record = self.read_record(self.record_ids()[0])
        self.assertEqual(record["inputs"], {"method": "oem"})

    def test_wrong_code(self):
        cases = ([], [{"type": "unlock-code"}], [{"type": "unlock-code", "code": 5}]) + tuple(
            [{"type": "unlock-code", "code": code}] for code in ("", "0x" + CODE, CODE[1:], CODE[1:] + "G", CODE + "\n")
        )
        self.connect(BOOTLOADER)
        for messages in cases:
            with self.subTest(messages):
                self.messages = messages
                _, result = self.unlock("--code-stdin")
                self.assert_result(result, 5, "invalid-args")
                self.assertEqual(result["args"], {"name": "--code-stdin"})
        self.assertEqual((self.tools.calls, self.record_ids()), ([], []))

    def test_no_timeout_option(self):
        _, result = self.unlock("--timeout=5")
        self.assert_result(result, 5, "invalid-args")

    def test_no_code(self):
        self.connect(BOOTLOADER)
        _, result = self.unlock()
        self.assert_result(result, 0)
        self.assertEqual(self.sent(), [f"fastboot -s {SERIAL} oem unlock"])

    def test_already_unlocked(self):
        """언락 명령을 보내지 않고 재부팅은 한다."""
        for answer in (UNLOCKED, "(bootloader) unlocked: true\n"):
            for options, items in (
                (("--code-stdin", "--reboot-after"), [("unlock", "skipped"), ("reboot", "done")]),
                (("--reboot-after",), [("unlock", "skipped"), ("reboot", "done")]),
                (("--method=flashing",), [("unlock", "skipped")]),
            ):
                with self.subTest(answer=answer, options=options):
                    self.tools.answers[STATE] = answer
                    self.connect(BOOTLOADER)
                    events, result = self.unlock(*options)
                    self.assert_result(result, 0)
                    self.assertEqual(result["data"], {"alreadyUnlocked": True})
                    self.assertEqual(self.statuses(result), items)
                    self.assertEqual(self.sent(), [self.reboot_call] if len(items) == 2 else [])
                    checks = [event["key"] for event in events if event.get("line") == "check"]
                    self.assertEqual(checks, ["adv.bootloader.result.already"])
                    self.assertNotIn("action", [event["type"] for event in events])
                    record = self.read_record(result["historyId"])
                    self.assertEqual(
                        [(step["id"], step["status"]) for step in record["steps"]],
                        [("wait", "done"), ("recheck", "done"), *items],
                    )
        self.assertNotIn(CODE.lower(), self.everything_written().lower())

    def test_already_unlocked_and_the_reboot_does_not_finish(self):
        def cancel():
            self.cancel()
            return LOCKED if self.stops_unlock else UNLOCKED

        self.tools.answers |= {STATE: UNLOCKED, self.reboot_call: failed()}
        self.connect(BOOTLOADER)
        _, result = self.unlock("--reboot-after")
        self.assert_result(result, 2, "command-failed")
        self.assertEqual(result["data"], {"alreadyUnlocked": True})
        self.assertEqual(self.statuses(result), [("unlock", "skipped"), ("reboot", "failed")])
        # 상태를 읽는 동안 취소하면 언락됐는지와 관계없이 아무 명령도 보내지 않는다.
        for self.stops_unlock in (True, False):
            with self.subTest(self.stops_unlock):
                self.tools.answers[STATE] = cancel
                self.connect(BOOTLOADER)
                _, result = self.unlock("--code-stdin", "--reboot-after")
                self.assert_result(result, 4)
                self.assertEqual(self.statuses(result), [("unlock", "skipped"), ("reboot", "skipped")])
                self.assertEqual(self.sent(), [])

    def test_answered_state_does_not_stop_the_unlock(self):
        """답했으면 언락됐는지 알 수 없어도 이 변수를 모르는 기기로 보고 보낸다."""
        blanks = (Completed(0, "", answer) for answer in ("unlocked: \n", "(bootloader) unlocked:\n", "unlocked: 1\n"))
        for answer in (LOCKED, *blanks, failed("FAILED (remote: 'GetVar Variable Not found')")):
            with self.subTest(answer=answer):
                self.tools.answers[STATE] = answer
                self.connect(BOOTLOADER)
                _, result = self.unlock("--code-stdin")
                self.assert_result(result, 0)
                self.assertEqual((self.statuses(result), result["data"]), ([("unlock", "done")], {}))
                self.assertEqual(self.sent(), [self.unlock_call])

    def test_unanswered_state_stops_the_unlock(self):
        for answer in UNANSWERED:
            for options in (("--code-stdin",), ("--method=flashing",)):
                with self.subTest(answer=answer, options=options):
                    self.tools.answers[STATE] = answer
                    self.connect(BOOTLOADER)
                    events, result = self.unlock(*options, "--reboot-after")
                    self.assert_result(result, 1, "device-not-found")
                    self.assertEqual(self.statuses(result), [("unlock", "skipped"), ("reboot", "skipped")])
                    self.assertEqual((self.sent(), result["data"]), ([], {}))
                    checks = [(event["key"], event["level"]) for event in events if event.get("line") == "check"]
                    self.assertEqual(checks, [("adv.bootloader.error.state", "error")])
                    self.assertNotIn("action", [event["type"] for event in events])
                    steps = self.read_record(result["historyId"])["steps"]
                    self.assertEqual(
                        [(step["id"], step["status"]) for step in steps],
                        [("wait", "done"), ("recheck", "failed"), ("unlock", "skipped"), ("reboot", "skipped")],
                    )

    def test_state_that_cannot_be_asked(self):
        """fastboot를 실행하지 못했으면 그 이유로 끝난다."""
        self.tools.answers[STATE] = EngineError("tool-missing", {"name": "fastboot.exe"})
        self.connect(BOOTLOADER)
        _, result = self.unlock("--code-stdin")
        self.assert_result(result, 1, "tool-missing")
        self.assertEqual((self.statuses(result), self.sent()), ([("unlock", "skipped")], []))

    def test_cancel_while_the_state_is_not_answered(self):
        def cancel():
            self.cancel()
            raise ToolTimeout

        self.tools.answers[STATE] = cancel
        self.connect(BOOTLOADER)
        events, result = self.unlock("--code-stdin")
        self.assert_result(result, 4)
        self.assertEqual((self.statuses(result), self.sent()), ([("unlock", "skipped")], []))
        self.assertNotIn("adv.bootloader.error.state", [event.get("key") for event in events])

    def test_device_does_not_come(self):
        cases = (
            ((NONE,), ((),), "device-not-found"),
            ((OTHER,), ((),), "device-other-serial"),
            ((NONE,), ((ON,),), "device-not-found"),
        )
        for fastboot, adb, reason in cases:
            with self.subTest(reason, adb=adb):
                self.connect(*fastboot, adb=adb)
                _, result = self.unlock("--reboot-after")
                self.assert_result(result, 1, reason)
                self.assertEqual(self.statuses(result), [("unlock", "skipped"), ("reboot", "skipped")])
                self.assertEqual(self.sent(), [])

    def test_recheck(self):
        cases = (
            # 대상을 찾을 때, 기다릴 때 보였다가 재확인에서 달라진다.
            (OTHER, "recheck", "serial"),
            (NONE, "device-not-found", None),
        )
        for last, reason, mismatch in cases:
            with self.subTest(reason):
                self.connect(BOOTLOADER, BOOTLOADER, last)
                _, result = self.unlock()
                self.assert_result(result, 1, reason)
                self.assertEqual(result["data"].get("mismatch"), mismatch)
                self.assertEqual(self.sent(), [])

    def test_recheck_finds_another_mode(self):
        self.connect(BOOTLOADER, BOOTLOADER, NONE, adb=((), (), (ON,)))
        _, result = self.unlock()
        self.assert_result(result, 1, "recheck")
        self.assertEqual(result["data"], {"mismatch": "mode"})
        self.assertEqual(self.sent(), [])

    def test_reboot_first(self):
        self.connect(NONE, NONE, NONE, BOOTLOADER, adb=((ON,), (ON,), (), ()))
        events, result = self.unlock("--code-stdin", "--reboot-first")
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["reboot-first", "wait", "recheck", "unlock"])
        self.assertEqual(self.sent(), [f"adb -s {SERIAL} reboot bootloader", self.unlock_call])
        self.assertEqual(self.read_record(result["historyId"])["device"]["model"], "Xperia 1 VI")

    def test_reboot_first_when_already_there(self):
        self.connect(BOOTLOADER)
        _, result = self.unlock("--reboot-first")
        self.assert_result(result, 0)
        self.assertEqual(self.statuses(result), [("unlock", "done")])

    def test_reboot_first_fails(self):
        self.tools.answers[f"adb -s {SERIAL} reboot bootloader"] = failed("error: closed")
        self.connect(NONE, adb=((ON,),))
        _, result = self.unlock("--reboot-first")
        self.assert_result(result, 1, "command-failed")
        self.assertEqual(self.statuses(result), [("reboot-first", "failed"), ("unlock", "skipped")])

    def test_list_does_not_finish_before_the_reboot(self):
        self.connect(NONE, adb=((ON,),))
        self.tools.answers["adb devices -l"] = [adb_devices(ON), ToolTimeout()]
        _, result = self.unlock("--reboot-first")
        self.assert_result(result, 1, "command-failed")
        self.assertEqual(self.sent(), [])

    def test_unlock_fails(self):
        cases = (
            (failed("FAILED (remote: 'Command did not succeed')"), "failed", "command-failed"),
            ("FAILED (remote: 'not allowed')\n", "failed", "output-error"),
            (ToolTimeout(), "unknown", "timeout"),
        )
        for answer, status, reason in cases:
            with self.subTest(reason):
                self.tools.answers[self.unlock_call] = answer
                self.connect(BOOTLOADER)
                _, result = self.unlock("--code-stdin", "--reboot-after")
                self.assert_result(result, 1, reason)
                self.assertEqual(self.statuses(result), [("unlock", status), ("reboot", "skipped")])
                self.assertEqual(self.sent(), [self.unlock_call])

    def test_connection_is_lost(self):
        self.tools.answers[self.unlock_call] = failed("error: closed")
        self.connect(BOOTLOADER, BOOTLOADER, BOOTLOADER, NONE)
        events, result = self.unlock("--code-stdin")
        self.assert_result(result, 1, "device-lost")
        self.assertEqual(self.statuses(result), [("unlock", "unknown")])
        steps = self.read_record(result["historyId"])["steps"]
        self.assertEqual([step["connectionLost"] for step in steps], [False, False, True])

    def test_only_the_reboot_fails(self):
        self.tools.answers[self.reboot_call] = failed()
        self.connect(BOOTLOADER)
        _, result = self.unlock("--reboot-after")
        self.assert_result(result, 2, "command-failed")
        self.assertEqual(self.statuses(result), [("unlock", "done"), ("reboot", "failed")])

    def test_stop_during_the_unlock(self):
        def answer():
            self.cancel()
            return OKAY

        self.tools.answers[self.unlock_call] = answer
        for options, code, items in (
            (("--reboot-after",), 4, [("unlock", "done"), ("reboot", "skipped")]),
            ((), 0, [("unlock", "done")]),
        ):
            with self.subTest(options):
                self.connect(BOOTLOADER)
                _, result = self.unlock("--code-stdin", *options)
                self.assert_result(result, code)
                self.assertTrue(result["cancelRequested"])
                self.assertEqual(self.statuses(result), items)

    def test_cancel_while_waiting(self):
        self.messages = [{"type": "cancel"}]
        self.connect(NONE)
        _, result = self.unlock()
        self.assert_result(result, 4)
        self.assertEqual(self.sent(), [])

    def test_locked(self):
        folder = AppFolder(self.app)
        self.connect(BOOTLOADER)
        with locks.hold(folder, locks.DEVICE, "adv.flash", SERIAL):
            _, result = self.unlock()
        self.assert_result(result, 1, "locked")

    def test_without_a_serial(self):
        self.connect(NONE, BOOTLOADER)
        events, result = self.unlock(serial=False)
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["wait", "recheck", "unlock"])
        self.connect(BOOTLOADER + OTHER)
        _, result = self.unlock(serial=False)
        self.assert_result(result, 5, "device-multiple")
        self.connect(NONE, adb=((ON,),))
        _, result = self.unlock(serial=False)
        self.assert_result(result, 1, "device-not-found")

    def test_device_list_does_not_finish(self):
        """아무 명령도 보내지 않았으므로 적용 여부를 모른다고 하지 않는다."""
        self.connect(BOOTLOADER)
        self.tools.answers["adb devices -l"] = ToolTimeout()
        for options in (("--yes", "--reboot-first"), ()):
            result = self.run_json("run", "lock", "--allow-unverified", *options)
            self.assert_result(result, 1, "command-failed")
        self.assertEqual(self.sent(), [])

    def test_confirmation(self):
        self.messages = []
        self.connect(BOOTLOADER)
        result = self.run_json("run", "unlock", "--code-stdin")
        self.assert_result(result, 3, "confirm-needed")
        self.assertTrue(result["data"]["plan"]["wipesData"])
        self.assertEqual(result["data"]["plan"]["commands"], ["fastboot oem unlock 0x••••"])
        self.assertEqual((self.sent(), self.record_ids()), ([], []))

    def test_terminal(self):
        self.connect(BOOTLOADER)
        lines = iter(["y\n", json.dumps(MESSAGE) + "\n"])
        with mock.patch.object(sys, "stdin", mock.Mock(isatty=lambda: True, readline=lambda: next(lines))):
            code, _ = self.run_text("run", "unlock", "--code-stdin")
        self.assertEqual((code, self.sent()), (0, [self.unlock_call]))
        self.assertNotIn(CODE, self.stderr)


class HoldTest(RunUnlockTest):
    """앱이 이동을 묻는 동안에는 기기를 찾아도 언락하지 않는다."""

    def _listen(self, inbox):
        EngineTest._listen(self, inbox)
        for message in self.messages:
            inbox.receive(message)

    def hold(self, then):
        self.messages = [MESSAGE, {"type": "hold"}]
        self.connect(BOOTLOADER)

        def act():
            while "fastboot devices" not in self.tools.calls:
                time.sleep(0.01)
            time.sleep(0.5)
            self.sent_before = self.sent()
            then()

        thread = threading.Thread(target=act)
        thread.start()
        events, result = self.unlock("--code-stdin")
        thread.join()
        self.assertEqual(self.sent_before, [])
        return events, result

    def test_resume(self):
        # 기다린 시간이 모드 연결의 제한 시간을 넘어도 실패가 아니다.
        events, result = self.hold(lambda: self.inbox.receive({"type": "resume"}))
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["wait", "recheck", "unlock"])

    def test_cancel(self):
        _, result = self.hold(lambda: self.cancel())
        self.assert_result(result, 4)
        self.assertEqual(self.sent(), [])

    def test_app_is_gone(self):
        _, result = self.hold(lambda: self.inbox.close())
        self.assert_result(result, 4)
        self.assertEqual(self.sent(), [])

    def hold_during_recheck(self, afterwards):
        """재확인하는 동안 앱이 이동을 묻기 시작하고 조금 뒤 계속한다."""

        def resume():
            self.sent_before = self.sent()
            self.inbox.receive({"type": "resume"})

        def answer():
            self.inbox.receive({"type": "hold"})
            threading.Timer(0.3, resume).start()
            return BOOTLOADER

        self.connect(BOOTLOADER, BOOTLOADER, answer, afterwards)
        events, result = self.unlock("--code-stdin")
        self.assertEqual(self.sent_before, [])
        return events, result

    def test_hold_during_the_recheck(self):
        events, result = self.hold_during_recheck(BOOTLOADER)
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["wait", "recheck", "wait", "recheck", "unlock"])
        _, result = self.hold_during_recheck(OTHER)
        self.assert_result(result, 1, "recheck")
        self.assertEqual(self.sent(), [])

    def test_hold_while_the_state_is_read(self):
        """상태를 읽는 동안 앱이 이동을 묻기 시작하면 언락 명령을 보내지 않고 기다렸다가 다시 읽는다."""

        def resume():
            self.sent_before = self.sent()
            self.inbox.receive({"type": "resume"})

        def answer():
            self.inbox.receive({"type": "hold"})
            threading.Timer(0.3, resume).start()
            return LOCKED

        for last, sent in ((LOCKED, [self.unlock_call]), (UNLOCKED, [])):
            with self.subTest(sent):
                self.tools.answers[STATE] = [answer, last]
                self.connect(BOOTLOADER)
                events, result = self.unlock("--code-stdin")
                self.assert_result(result, 0)
                self.assertEqual((self.sent_before, self.sent()), ([], sent))
                self.assertEqual(self.steps(events)[:4], ["wait", "recheck", "wait", "recheck"])

    def test_known_state_is_kept(self):
        """이미 언락된 것을 읽었으면 다시 읽지 못해도 언락 명령을 보내지 않는다."""
        for last in (*UNANSWERED, failed("FAILED (remote: 'unknown')"), EngineError("tool-missing", {"name": "x"})):
            with self.subTest(last):
                self.tools.answers[STATE] = [lambda: self.ask_while_read(UNLOCKED), last]
                self.connect(BOOTLOADER)
                events, result = self.unlock("--code-stdin")
                self.assert_result(result, 0)
                self.assertEqual(self.steps(events)[:4], ["wait", "recheck", "wait", "recheck"])
                self.assertEqual((self.sent(), result["data"]["alreadyUnlocked"]), ([], True))

    def test_locked_state_is_not_kept(self):
        """언락되지 않은 것을 읽었어도 다시 읽을 때 답이 없으면 언락 명령을 보내지 않는다."""
        self.tools.answers[STATE] = [lambda: self.ask_while_read(LOCKED), ToolTimeout()]
        self.connect(BOOTLOADER)
        events, result = self.unlock("--code-stdin")
        self.assert_result(result, 1, "device-not-found")
        self.assertEqual(self.steps(events), ["wait", "recheck", "wait", "recheck"])
        self.assertEqual((self.statuses(result), self.sent()), ([("unlock", "skipped")], []))

    def ask_while_read(self, state):
        """상태를 읽는 동안 앱이 이동을 묻기 시작하고 조금 뒤 계속한다."""
        self.inbox.receive({"type": "hold"})
        threading.Timer(0.3, lambda: self.inbox.receive({"type": "resume"})).start()
        return state

    # 코드를 보내지 않고 입력을 열어 두면 계속 기다린다.
    test_wrong_code = None


class FlashingTest(FastbootTest):
    """기기 화면에서 고르는 fastboot flashing."""

    def setUp(self):
        super().setUp()
        self.tools.answers |= {
            f"fastboot -s {SERIAL} flashing unlock": OKAY,
            f"fastboot -s {SERIAL} flashing lock": OKAY,
        }
        self.messages = []
        for name, value in (("_VERIFY_LIMIT", 0.5), ("_VERIFY_INTERVAL", 0.05)):
            patch = mock.patch.object(bootloader, name, value)
            patch.start()
            self.addCleanup(patch.stop)

    def run_flashing(self, action, answer, *options):
        """answer는 명령을 보낸 뒤에 읽는 상태다. 언락은 보내기 전에도 읽는다."""
        answers = answer if isinstance(answer, list) else [answer]
        self.tools.answers[STATE] = [LOCKED, *answers] if action == "unlock" else answers
        options += ("--allow-unverified",) if action == "lock" else ()
        return self.run_events("run", action, f"--serial={SERIAL}", "--method=flashing", "--yes", *options)

    def test_state_afterwards(self):
        cases = (
            ("unlock", "unlocked: yes\nFinished.", "done", None, 0),
            ("unlock", "unlocked: no\n", "failed", "not-applied", 1),
            ("lock", "unlocked: no\n", "done", None, 0),
            ("lock", "(bootloader) unlocked: yes\n", "failed", "not-applied", 1),
            ("unlock", "unlocked: \n", "unknown", "unverified", 0),
            ("unlock", failed("FAILED (remote: 'unknown')"), "unknown", "unverified", 0),
            ("unlock", ToolTimeout(), "unknown", "unverified", 0),
        )
        for action, answer, status, reason, code in cases:
            with self.subTest(action, answer=answer):
                self.connect(BOOTLOADER)
                if isinstance(answer, str):
                    answer = Completed(0, "", answer)
                events, result = self.run_flashing(action, answer)
                self.assertEqual(result["exitCode"], code)
                [item] = result["items"]
                self.assertEqual((item["status"], item["reason"]), (status, reason))
                actions = [event["action"] for event in events if event["type"] == "action"]
                self.assertEqual(actions, ["device-confirm"])

    def test_chosen_after_the_command(self):
        """기기가 확인 화면을 띄우면서 바로 답했다."""
        self.connect(BOOTLOADER)
        _, result = self.run_flashing("unlock", [LOCKED, LOCKED, UNLOCKED])
        self.assert_result(result, 0)
        self.assertEqual(self.statuses(result), [("unlock", "done")])
        self.connect(BOOTLOADER, BOOTLOADER, BOOTLOADER, NONE)
        _, result = self.run_flashing("unlock", LOCKED)
        self.assert_result(result, 0)
        self.assertEqual(result["items"][0]["reason"], "unverified")

    def test_rebooted_by_itself(self):
        # 없는 기기에 재부팅 명령을 보내면 fastboot가 끝나지 않는다.
        self.tools.answers[f"fastboot -s {SERIAL} reboot"] = ToolTimeout()
        self.connect(BOOTLOADER, BOOTLOADER, BOOTLOADER, NONE)
        _, result = self.run_flashing("unlock", "", "--reboot-after")
        self.assert_result(result, 0)
        self.assertEqual(result["items"][0]["reason"], "unverified")
        self.assertEqual(self.statuses(result), [("unlock", "unknown"), ("reboot", "skipped")])

    def test_rebooted_by_itself_after_the_check(self):
        self.tools.answers[f"fastboot -s {SERIAL} reboot"] = ToolTimeout()
        self.connect(BOOTLOADER, BOOTLOADER, BOOTLOADER, BOOTLOADER, NONE)
        _, result = self.run_flashing("unlock", "unlocked: yes\n", "--reboot-after")
        self.assert_result(result, 0)
        self.assertEqual(self.statuses(result), [("unlock", "done"), ("reboot", "skipped")])

    def test_reboots_when_only_the_state_is_unreadable(self):
        self.connect(BOOTLOADER)
        _, result = self.run_flashing("unlock", failed("FAILED"), "--reboot-after")
        self.assert_result(result, 0)
        self.assertEqual(self.statuses(result), [("unlock", "unknown"), ("reboot", "done")])

    def test_whether_it_has_left(self):
        reboot = f"fastboot -s {SERIAL} reboot"
        unread = failed("FAILED")
        self.connect(BOOTLOADER, BOOTLOADER, BOOTLOADER, ToolTimeout(), BOOTLOADER)
        _, result = self.run_flashing("unlock", unread, "--reboot-after")
        self.assertEqual(self.statuses(result), [("unlock", "unknown"), ("reboot", "done")])
        # Android로 돌아왔다.
        self.tools.answers[reboot] = ToolTimeout()
        self.connect(BOOTLOADER, BOOTLOADER, BOOTLOADER, NONE, adb=((), (), (), (ON,)))
        _, result = self.run_flashing("unlock", unread, "--reboot-after")
        self.assert_result(result, 0)
        self.assertEqual(self.statuses(result), [("unlock", "unknown"), ("reboot", "skipped")])

    def test_stop_while_the_device_reboots(self):
        def answer():
            self.cancel()
            return OKAY

        self.tools.answers[f"fastboot -s {SERIAL} flashing unlock"] = answer
        self.connect(BOOTLOADER, BOOTLOADER, BOOTLOADER, NONE)
        _, result = self.run_flashing("unlock", "", "--reboot-after")
        self.assert_result(result, 0)
        self.assertEqual(self.statuses(result), [("unlock", "unknown"), ("reboot", "skipped")])

    def test_json_cannot_ask(self):
        self.connect(BOOTLOADER)
        result = self.run_json("run", "unlock", f"--serial={SERIAL}", "--method=flashing", "--yes")
        self.assert_result(result, 3, "user-action")
        self.assertEqual(result["args"], {"action": "device-confirm"})
        self.assertEqual((self.tools.calls, self.record_ids()), ([], []))

    def test_no_code(self):
        for command in (("run", "unlock"), ("bootloader", "unlock"), ("plan", "run", "unlock")):
            result = self.run_json(*command, "--method=flashing", "--code-stdin")
            self.assert_result(result, 5, "invalid-args")
        self.assert_result(self.run_json("run", "lock", "--code-stdin", "--yes"), 5, "invalid-args")


class SingleCommandTest(FastbootTest):
    def test_unlock_and_lock(self):
        for action, call in (("unlock", f"oem unlock 0x{CODE}"), ("lock", "oem lock")):
            with self.subTest(action):
                self.tools.answers[f"fastboot -s {SERIAL} {call}"] = OKAY
                self.connect(BOOTLOADER)
                options = ("--code-stdin",) if action == "unlock" else ("--allow-unverified",)
                events, result = self.run_events("bootloader", action, "--yes", *options)
                self.assert_result(result, 0)
                self.assertEqual(self.sent(), [f"fastboot -s {SERIAL} {call}"])
                self.assertEqual(self.steps(events), [action])

    def test_already_unlocked(self):
        self.tools.answers |= {STATE: UNLOCKED, f"fastboot -s {SERIAL} oem lock": OKAY}
        self.connect(BOOTLOADER)
        for options in (("--code-stdin",), (), ("--method=flashing",)):
            with self.subTest(options):
                events, result = self.run_events("bootloader", "unlock", "--yes", *options)
                self.assert_result(result, 0)
                self.assertEqual((self.statuses(result), self.sent()), ([("unlock", "skipped")], []))
                self.assertEqual(result["data"], {"alreadyUnlocked": True})
        code, text = self.run_text("bootloader", "unlock", "--yes")
        self.assertEqual((code, text.split()[-1]), (0, "건너뜀"))
        self.assertIn("이미 언락된 기기", self.stderr)
        # 락은 상태를 읽지 않고 그대로 보낸다.
        self.connect(BOOTLOADER)
        _, result = self.run_events("bootloader", "lock", "--allow-unverified", "--yes")
        self.assert_result(result, 0)
        self.assertEqual((self.sent(), result["data"]), ([f"fastboot -s {SERIAL} oem lock"], {}))
        self.assertNotIn(STATE, self.tools.calls)

    def test_unanswered_state_stops_the_unlock(self):
        userspace = f"fastboot -s {SERIAL} getvar is-userspace"
        # 연결된 채 어느 질문에도 답하지 않는 기기도 있다.
        for mode_answer in (self.tools.answers[userspace], ToolTimeout()):
            for answer in UNANSWERED:
                for options in (("--code-stdin",), ("--method=flashing",)):
                    with self.subTest(mode_answer=mode_answer, answer=answer, options=options):
                        self.tools.answers |= {userspace: mode_answer, STATE: answer}
                        self.connect(BOOTLOADER)
                        events, result = self.run_events("bootloader", "unlock", "--yes", *options)
                        self.assert_result(result, 1, "device-not-found")
                        self.assertEqual((self.statuses(result), self.sent()), ([("unlock", "skipped")], []))
                        self.assertIn("adv.bootloader.error.state", [event.get("key") for event in events])
                        self.assertNotIn("action", [event["type"] for event in events])
        self.connect(BOOTLOADER)
        code, _ = self.run_text("bootloader", "unlock", "--yes")
        self.assertEqual((code, self.sent()), (1, []))
        self.assertIn("이미 언락된 기기인지 확인하지 못해", self.stderr)
        self.assertIn("Bootloader 모드에서 기기를 찾지 못했습니다", self.stderr)

    def test_cancel_while_the_state_is_read(self):
        def cancel():
            self.cancel()
            return LOCKED

        self.tools.answers[STATE] = cancel
        self.connect(BOOTLOADER)
        _, result = self.run_events("bootloader", "unlock", "--yes", "--code-stdin")
        self.assert_result(result, 4)
        self.assertEqual((self.statuses(result), self.sent()), ([("unlock", "skipped")], []))

    def test_does_not_wait(self):
        for fastboot, adb, reason in ((NONE, (), "device-not-found"), (FASTBOOTD, (), "device-other-mode")):
            with self.subTest(reason):
                self.connect(fastboot, adb=(adb,))
                result = self.run_json("bootloader", "lock", "--allow-unverified", "--yes")
                self.assert_result(result, 1, reason)
                self.assertEqual(self.record_ids(), [])

    def test_lock_records_the_note(self):
        self.tools.answers[f"fastboot -s {SERIAL} oem lock"] = OKAY
        self.connect(BOOTLOADER)
        events, result = self.run_events(
            "run", "lock", f"--serial={SERIAL}", "--allow-unverified", "--yes", f"--note={ACCEPTED}"
        )
        self.assert_result(result, 0)
        self.assertEqual(events[0]["key"], ACCEPTED)


if __name__ == "__main__":
    unittest.main()
