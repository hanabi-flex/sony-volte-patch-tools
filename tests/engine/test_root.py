import time
import unittest
from unittest import mock

from support import OTHER_SERIAL, SERIAL, EngineTest, adb_devices, failed

from sonyvolte import connection, process, su
from sonyvolte.control import Cancelled, TimedOut

CHECK = f"adb -s {SERIAL} shell su -c id"
ROOT_ID = "uid=0(root) gid=0(root) groups=0(root) context=u:r:magisk:s0\n"


class RootTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.install_adb()
        self.tools.answers["adb devices -l"] = adb_devices((SERIAL, "device"))


class CheckTest(RootTest):
    def setUp(self):
        super().setUp()
        patch = mock.patch.object(su, "_GRACE", 0.05)
        patch.start()
        self.addCleanup(patch.stop)

    def slow(self, answer, seconds=0.3):
        def wait():
            time.sleep(seconds)
            return answer

        self.tools.answers[CHECK] = wait

    def test_granted_without_asking(self):
        self.tools.answers[CHECK] = ROOT_ID
        events, result = self.run_events("root", "check")
        self.assertEqual(
            [(event["type"], event.get("phase"), event.get("status")) for event in events],
            [("step", "start", None), ("step", "end", "done")],
        )
        self.assertEqual((events[0]["nameKey"], events[0]["kind"]), ("common.step.root", "read"))
        self.assertEqual((result["exitCode"], result["data"]), (0, {"granted": True, "denial": None}))
        self.assertIsNone(result["historyId"])
        self.assertIn("루트 권한 확인됨", self.run_text("root", "check")[1])

    def test_slow_answer_asks_for_consent_once(self):
        self.slow(ROOT_ID)
        events, result = self.run_events("root", "check")
        self.assertEqual([event["type"] for event in events], ["step", "action", "step"])
        self.assertEqual((events[1]["action"], events[1]["args"]), ("root-consent", {}))
        self.assertEqual(result["exitCode"], 0)
        self.run_text("root", "check")
        self.assertIn("루트 권한 요청을 허용해 주세요", self.stderr)

    def test_reasons_for_denial(self):
        for answer, denial in (
            (process.Completed(127, "", "/system/bin/sh: su: inaccessible or not found\n"), "no-su"),
            (process.Completed(13, "", "Permission denied\n"), "denied"),
            (process.Completed(0, "uid=2000(shell)\n", ""), "denied"),
        ):
            self.tools.answers[CHECK] = answer
            events, result = self.run_events("root", "check")
            self.assertEqual((result["exitCode"], result["reason"]), (1, "root-denied"))
            self.assertEqual(result["data"], {"granted": False, "denial": denial})
            self.assertEqual(events[-1]["status"], "failed")
        self.assertIn('"denial": "denied"', self.read_log())
        self.run_text("root", "check")
        self.assertIn("루트 권한을 확인하지 못했습니다.", self.stderr)

    def test_time_limit_is_a_denial(self):
        self.tools.answers[CHECK] = TimedOut()
        _, result = self.run_events("root", "check")
        self.assertEqual((result["reason"], result["data"]["denial"]), ("root-denied", "timeout"))

    def test_caller_is_gone(self):
        with mock.patch.object(connection.winapi, "ParentProcess") as parent:
            parent.return_value.has_exited = True
            _, result = self.run_events("root", "check", "--timeout=0")
        self.assertEqual(result["exitCode"], 4)

    def test_device_that_disappears_is_not_a_denial(self):
        self.tools.answers["adb devices -l"] = [adb_devices((SERIAL, "device")), adb_devices()]
        self.tools.answers[CHECK] = failed("error: device not found")
        _, result = self.run_events("root", "check")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "device-lost"))

    def test_json_does_not_wait_for_consent(self):
        self.tools.answers[CHECK] = process.ToolTimeout()
        result = self.run_json("root", "check")
        self.assertEqual((result["exitCode"], result["reason"]), (3, "user-action"))
        self.assertEqual(result["args"], {"action": "root-consent"})
        self.tools.answers[CHECK] = ROOT_ID
        self.assertEqual(self.run_json("root", "check")["exitCode"], 0)

    def test_cancel(self):
        def cancel():
            self.cancel()
            raise Cancelled

        self.tools.answers[CHECK] = cancel
        events, result = self.run_events("root", "check")
        self.assertEqual((result["exitCode"], result["reason"], events[-1]["status"]), (4, None, "skipped"))

    def test_device_reasons(self):
        for devices, options, expected in (
            (adb_devices(), (), (1, "device-not-found")),
            (adb_devices((SERIAL, "unauthorized")), (), (1, "unauthorized")),
            (adb_devices((SERIAL, "recovery")), (), (1, "device-other-mode")),
            (adb_devices((OTHER_SERIAL, "device")), ("--serial", SERIAL), (1, "device-other-serial")),
            (adb_devices((SERIAL, "device"), (OTHER_SERIAL, "device")), (), (5, "device-multiple")),
        ):
            self.tools.answers["adb devices -l"] = devices
            events, result = self.run_events("root", "check", *options)
            self.assertEqual((result["exitCode"], result["reason"], events), (*expected, []))


if __name__ == "__main__":
    unittest.main()
