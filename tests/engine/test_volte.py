"""volte enable과 run volte. 실제 기기 대신 예시 출력만 쓴다."""

import unittest
from unittest import mock

from efs_support import GONE, ON, RESET, SETTING, SU_ID, DeviceTest
from support import GETPROP, OTHER_SERIAL, SERIAL, adb_devices, failed

from sonyvolte import connection
from sonyvolte.process import ToolTimeout

NAMES = ("ims", "volte", "vt", "wfc")
VOLTE = [f"adb -s {SERIAL} shell su -c setprop persist.dbg.{name}_avail_ovr 1" for name in NAMES]
REBOOT = f"adb -s {SERIAL} reboot"


class VolteCase(DeviceTest):
    def setUp(self):
        super().setUp()
        self.tools.answers |= {call: "" for call in VOLTE} | {REBOOT: self.restart}
        for name in ("_DEPARTURE_INTERVAL", "_INTERVAL"):
            patch = mock.patch.object(connection, name, 0.01)
            patch.start()
            self.addCleanup(patch.stop)

    def restart(self):
        self.tools.answers["adb devices -l"] = [GONE, GONE, adb_devices((SERIAL, "device", 5))]
        booted = GETPROP + "[sys.boot_completed]: [1]\n"
        self.tools.answers[f"adb -s {SERIAL} shell getprop"] = booted
        self.tools.answers[f"adb -s {SERIAL} shell getprop sys.boot_completed"] = "1\n"
        return ""

    def run_volte(self, *options):
        return self.run_events("run", "volte", f"--serial={SERIAL}", "--yes", *options)


class VolteTest(VolteCase):
    def test_enable(self):
        events, result = self.run_events("volte", "enable", "--yes")
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["root", "volte"])
        self.assertEqual(self.sent(), VOLTE)

    def test_everything(self):
        self.tools.answers[SETTING] = "1\n"
        events, result = self.run_volte("--close-diag", "--reboot-after", "--reconnect-timeout=5")
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["recheck", "close", "volte", "reboot", "wait"])
        self.assertEqual(self.sent(), [RESET, *VOLTE, REBOOT])
        self.assertEqual(self.statuses(result), [(name, "done") for name in ("close", "volte", "reboot", "wait")])
        self.assertEqual(result["data"], {"diagReset": "reset"})

    def test_failed_reset_does_not_stop(self):
        self.tools.answers |= {SETTING: "1\n", RESET: failed("bad")}
        _, result = self.run_volte("--close-diag")
        self.assert_result(result, 0)
        self.assertEqual(self.statuses(result), [("close", "failed"), ("volte", "done")])
        self.assertEqual(result["data"], {"diagReset": "failed"})

    def test_setting_fails(self):
        cases = ((failed("bad"), "command-failed", "failed"), (ToolTimeout(), "timeout", "unknown"))
        for answer, reason, status in cases:
            with self.subTest(reason):
                self.tools.answers[VOLTE[1]] = answer
                _, result = self.run_volte("--reboot-after")
                self.assert_result(result, 1, reason)
                self.assertEqual(
                    self.statuses(result), [("volte", status), ("reboot", "skipped"), ("wait", "skipped")]
                )
                self.assertEqual(result["data"], {"diagReset": None})
        self.assertNotIn(REBOOT, self.sent())

    def test_reboot_or_reconnection_fails(self):
        self.tools.answers[REBOOT] = failed("bad")
        _, result = self.run_volte("--reboot-after")
        self.assert_result(result, 2, "command-failed")
        self.assertEqual(self.statuses(result), [("volte", "done"), ("reboot", "failed"), ("wait", "skipped")])

        def leave():
            self.tools.answers["adb devices -l"] = GONE
            return ""

        self.tools.answers[REBOOT] = leave
        _, result = self.run_volte("--reboot-after", "--reconnect-timeout=1")
        self.assert_result(result, 2, "device-not-found")
        self.assertEqual(self.statuses(result)[-1], ("wait", "failed"))

    def test_stop(self):
        def stop():
            self.cancel()
            return ""

        self.tools.answers[VOLTE[0]] = stop
        _, result = self.run_volte("--reboot-after")
        self.assert_result(result, 4)
        self.assertEqual(self.sent(), VOLTE[:1])
        self.assertEqual(self.statuses(result)[0], ("volte", "failed"))

        self.tools.calls.clear()
        self.tools.answers[VOLTE[0]] = ""

        def reboot():
            self.cancel()
            return self.restart()

        self.tools.answers[REBOOT] = reboot
        _, result = self.run_volte("--reboot-after")
        self.assert_result(result, 4)
        self.assertEqual(self.statuses(result), [("volte", "done"), ("reboot", "done"), ("wait", "skipped")])

    def test_recheck(self):
        cases = (
            (GONE, "device-not-found", {}),
            (adb_devices((OTHER_SERIAL, "device")), "recheck", {"mismatch": "serial"}),
            (adb_devices((SERIAL, "recovery")), "recheck", {"mismatch": "mode"}),
            (adb_devices((SERIAL, "unauthorized")), "unauthorized", {}),
        )
        for devices, reason, data in cases:
            with self.subTest(reason, data=data):
                self.tools.answers["adb devices -l"] = devices
                _, result = self.run_volte("--reboot-after")
                self.assert_result(result, 1, reason)
                self.assertEqual(result["data"], data | {"diagReset": None})
                self.assertEqual({status for _, status in self.statuses(result)}, {"skipped"})
        self.assertEqual(self.sent(), [])

    def test_earlier_reset_is_kept(self):
        """되돌리기까지 가지 못한 실행은 기록에 앞서 남긴 결과를 지우지 않는다."""
        options = ("--close-diag", "--source=wizard", "--task=efs")
        _, result = self.run_volte("--history=new", *options)
        self.tools.answers["adb devices -l"] = GONE
        _, result = self.run_volte(f"--history={result['historyId']}", *options)
        self.assert_result(result, 1, "device-not-found")
        self.assertEqual(self.read_record(result["historyId"])["diagReset"], "unchanged")

    def test_root(self):
        self.tools.answers[SU_ID] = failed("Permission denied")
        for options in ((), ("--wait-root=5",)):
            self.assert_result(self.run_volte(*options)[1], 1, "root-denied")
        self.tools.answers[SU_ID] = ToolTimeout()
        self.assert_result(self.run_json("run", "volte", "--yes", f"--serial={SERIAL}"), 3, "user-action")
        self.assertEqual(self.sent(), [])

    def test_plan_and_confirmation(self):
        result = self.run_json("plan", "run", "volte", "--close-diag", "--reboot-after")
        commands = result["data"]["commands"]
        self.assertEqual((len(commands), commands[-1], result["data"]["needsReboot"]), (6, "adb reboot", True))
        result = self.run_json("run", "volte", "--close-diag", "--reboot-after")
        self.assert_result(result, 3, "confirm-needed")
        self.assertEqual(result["data"]["plan"]["commands"], commands)
        self.assertEqual((self.sent(), self.record_ids()), ([], []))


if __name__ == "__main__":
    unittest.main()
