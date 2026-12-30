"""efs diag-status, diag-setting, open-diag과 close-diag. 실제 기기 대신 예시 출력만 쓴다."""

import subprocess
import threading
import time
import unittest
from unittest import mock

from efs_support import (
    BACK,
    GONE,
    MARK4,
    MDM,
    NOT_FOUND,
    ON,
    OTHER_PORT,
    PARENT,
    PORT,
    RESET,
    SETTING,
    STANDARD,
    SU_ID,
    DeviceTest,
)
from support import OTHER_SERIAL, SERIAL, adb_devices, failed

from sonyvolte import connection, diag, plans, winapi
from sonyvolte.process import Completed, ToolTimeout
from sonyvolte.winapi import SerialPort

# 오류도 표준 출력에 섞여 나온다.
DENIED = Completed(1, "su: Permission denied\n", "")

CNSS = SerialPort("Qualcomm HS-USB CNSS Diagnostics 90F7 (COM4)", "COM4", PARENT)


class LimitTest(unittest.TestCase):
    """기기의 자동 전환이 끝나기 전에 전용 명령어나 직접 바꾸라는 안내로 넘어가지 않는다."""

    def test_order(self):
        switched = plans.SWITCH_AFTER + 5
        self.assertLess(switched, diag._FALLBACK_LIMIT)
        self.assertLess(switched, diag._GUIDE_AFTER)
        self.assertLess(diag._GUIDE_AFTER, diag.WAIT_LIMIT)
        self.assertEqual(diag.WAIT_LIMIT, 180)


class DiagStatusTest(DeviceTest):
    def status(self):
        return self.run_json("efs", "diag-status")["data"]

    def test_ports(self):
        cases = (
            ([], "closed", None),
            ([SerialPort("Qualcomm HS-USB QDLoader 9008 (COM3)", "COM3", PARENT)], "closed", None),
            ([SerialPort("USB Serial Port (COM4)", "COM4", PARENT)], "closed", None),
            ([PORT], "open", "COM5"),
            ([SerialPort("Qualcomm HS-USB Android DIAG 901D (COM7)", "COM7", PARENT)], "open", "COM7"),
            ([PORT, OTHER_PORT], "unknown", None),
        )
        for ports, state, name in cases:
            with self.subTest(ports):
                self.ports = ports
                self.assertEqual(self.status(), {"port": state, "portName": name})

    def test_ports_of_one_device_count_once(self):
        """한 기기가 MSM, MDM, CNSS 포트를 함께 만든다. 모뎀의 포트를 보인다."""
        names = (("MDM", "COM3"), ("CNSS", "COM4"), ("MSM", "COM5"))
        self.ports = [SerialPort(f"Qualcomm HS-USB {chip} Diagnostics 90F7 ({n})", n, PARENT) for chip, n in names]
        self.assertEqual(self.status(), {"port": "open", "portName": "COM5"})

    def test_order_of_chips(self):
        """고른 포트로 업로드한다. 모뎀, 칩을 적지 않은 포트, MDM, 무선랜 칩의 차례다."""
        labels = ("CNSS Diagnostics", "MDM Diagnostics", "Diagnostics", "MSM Diagnostics")
        self.ports = []
        for number, label in enumerate(labels, 3):
            self.ports.insert(0, SerialPort(f"Qualcomm HS-USB {label} 90F7 (COM{number})", f"COM{number}", PARENT))
            self.assertEqual(self.status()["portName"], f"COM{number}")

    def test_unreadable_list(self):
        with mock.patch.object(winapi, "serial_ports", side_effect=OSError):
            self.assertEqual(self.status(), {"port": "unknown", "portName": None})


class DiagSettingTest(DeviceTest):
    def setting(self, answer):
        self.tools.answers[SETTING] = answer
        result = self.run_json("efs", "diag-setting")
        self.assert_result(result, 0)
        self.assertNotIn(SU_ID, self.tools.calls)
        return result["data"]["setting"]

    def test_values(self):
        for answer, setting in (("1\n", "on"), ("0\n", "off"), ("\n", "off"), (failed(), "unknown")):
            with self.subTest(answer):
                self.assertEqual(self.setting(answer), setting)
        self.assertEqual(self.setting(ToolTimeout()), "unknown")

    def test_devices(self):
        for devices in (GONE, adb_devices((SERIAL, "unauthorized"))):
            self.tools.answers["adb devices -l"] = devices
            self.assertEqual(self.setting("1\n"), "unknown")
        self.tools.answers["adb devices -l"] = adb_devices((SERIAL, "device"), (OTHER_SERIAL, "device", 2))
        self.assert_result(self.run_json("efs", "diag-setting"), 5, "device-multiple")


class OpenDiagTest(DeviceTest):
    def open(self, *options):
        return self.run_events("efs", "open-diag", f"--serial={SERIAL}", "--yes", *options)

    def test_open(self):
        events, result = self.open("--wait", "--variant=standard", "--timeout=5", "--wait-root=5")
        self.assert_result(result, 0)
        self.assertEqual(result["data"], {"variant": "standard", "portName": "COM5"})
        self.assertEqual(self.steps(events), ["root", "open"])
        self.assertEqual(self.sent(), [STANDARD])
        self.assertEqual(
            self.keys(events, "check"), ["efs.diag.log.switch", "efs.diag.log.waiting", "efs.diag.log.found"]
        )
        shown = next(event for event in events if event.get("key") == "efs.diag.log.switch")
        self.assertEqual(shown["args"], {"seconds": 10})

    def test_command_is_shown_as_it_is_sent(self):
        """adb에 넘기는 인수는 하나이고, 보이는 글자에는 바깥 큰따옴표와 안쪽 큰따옴표 앞의 \\만 더한다."""
        (argument,) = plans.OPEN_DIAG[plans.STANDARD]
        events, _ = self.open("--variant=standard")
        self.assertEqual(self.sent(), [f"adb -s {SERIAL} shell {argument}"])
        shown = next(event["text"] for event in events if event.get("line") == "command" and "setprop" in event["text"])
        self.assertEqual(shown, subprocess.list2cmdline(["adb", "shell", argument]))
        self.assertLess(argument.index("grep -q 0x0fce"), argument.index("setFunctions mtp"))
        self.assertLess(argument.index(f"sleep {plans.SWITCH_AFTER};"), argument.index("grep -q"))

    def test_without_waiting(self):
        events, result = self.open("--variant=mark4")
        self.assertEqual(result["data"], {"variant": "mark4", "portName": None})
        self.assertEqual(self.sent(), [MARK4])
        self.assertEqual(self.keys(events, "check"), [])
        events, _ = self.open("--variant=standard")
        self.assertEqual(self.keys(events, "check"), ["efs.diag.log.switch"])

    def test_guide(self):
        """오래 걸리면 한 번 안내하고 계속 기다린다. 포트가 먼저 나타나면 안내하지 않는다."""

        def appear(delay):
            def act():
                threading.Timer(delay, self.open_port).start()
                return ""

            return act

        self.tools.answers |= {STANDARD: appear(0.3), MARK4: appear(0.3)}
        for variant in ("standard", "mark4"):
            with self.subTest(variant), mock.patch.object(diag, "_GUIDE_AFTER", 0.05):
                self.ports = []
                events, result = self.open("--wait", f"--variant={variant}", "--timeout=10")
                self.assert_result(result, 0)
                self.assertEqual(self.keys(events).count("efs.diag.log.guide"), 1)
                actions = [(event["action"], event["args"]) for event in events if event["type"] == "action"]
                self.assertEqual(actions, [("usb-mode", {})])
        self.ports = []
        with mock.patch.object(diag, "_GUIDE_AFTER", 0.05):
            result = self.run_json("efs", "open-diag", "--yes", "--wait", "--variant=standard", "--timeout=10")
        self.assert_result(result, 0)
        self.ports = []
        self.assertNotIn("efs.diag.log.guide", self.keys(self.open("--wait", "--timeout=10")[0]))

    def test_no_guide_before_the_other_command(self):
        self.use_mark4()
        self.tools.answers[STANDARD] = ""
        with mock.patch.object(diag, "_GUIDE_AFTER", 0.0), mock.patch.object(diag, "_FALLBACK_LIMIT", 0.1):
            events, result = self.open()
        self.assert_result(result, 0)
        self.assertEqual(result["data"]["variant"], "mark4")
        self.assertNotIn("efs.diag.log.guide", self.keys(events))

    def test_cancel_after_the_guide(self):
        self.tools.answers[STANDARD] = lambda: threading.Timer(0.3, self.cancel).start() or ""
        with mock.patch.object(diag, "_GUIDE_AFTER", 0.05):
            events, result = self.open("--wait", "--timeout=0")
        self.assert_result(result, 4)
        self.assertIn("efs.diag.log.guide", self.keys(events))

    def test_port_appears_after_the_limit(self):
        """기다리는 시간이 끝난 뒤 ADB가 돌아오는 사이에 포트가 나타나면 성공이다."""

        def leave(ports):
            def back():
                self.ports = ports
                return ON

            def act():
                self.tools.answers["adb devices -l"] = [GONE, back]
                return ""

            return act

        for ports, code, reason in (([PORT], 0, None), ([PORT, OTHER_PORT], 1, "diag-multiple")):
            with self.subTest(reason):
                self.ports = []
                self.tools.answers |= {"adb devices -l": ON, STANDARD: leave(ports)}
                _, result = self.open("--wait", "--variant=standard", "--timeout=0.05")
                self.assert_result(result, code, reason)
                self.assertEqual(result["data"]["portName"], None if reason else "COM5")

    def test_port_appears_before_the_other_command(self):
        """재부팅해도 남는 설정은 필요할 때만 켠다."""
        self.use_mark4()

        def back():
            self.ports = [PORT]
            return ON

        def act():
            self.tools.answers["adb devices -l"] = [GONE, back]
            return ""

        self.tools.answers[STANDARD] = act
        events, result = self.open()
        self.assert_result(result, 0)
        self.assertEqual(result["data"], {"variant": "standard", "portName": "COM5"})
        self.assertEqual(self.sent(), [STANDARD])
        self.assertNotIn("efs.diag.log.fallback", self.keys(events))

    def test_waits_for_the_modem_port(self):
        """처음 연결한 PC에서는 모뎀의 포트가 다른 칩의 포트보다 늦게 나온다. 그사이 모두 사라져 보일 수도 있다."""
        looks = [[], [MDM], [MDM, CNSS], [], [MDM, CNSS, PORT]]

        def look():
            return looks.pop(0) if len(looks) > 1 else looks[0]

        self.tools.answers[STANDARD] = ""
        with mock.patch.object(winapi, "serial_ports", look), mock.patch.object(diag, "_MODEM_LIMIT", 5):
            events, result = self.open("--wait", "--variant=standard", "--timeout=5")
        self.assert_result(result, 0)
        self.assertEqual(result["data"]["portName"], "COM5")
        self.assertEqual(self.keys(events).count("efs.diag.log.found"), 1)

    def test_only_other_chips(self):
        """끝까지 모뎀의 포트가 없으면 있는 포트를 쓴다."""
        self.tools.answers[STANDARD] = lambda: setattr(self, "ports", [CNSS, MDM]) or ""
        _, result = self.open("--wait", "--variant=standard", "--timeout=5")
        self.assert_result(result, 0)
        self.assertEqual(result["data"]["portName"], "COM3")

    def test_cancel_while_waiting_for_the_modem_port(self):
        def answer():
            self.ports = [MDM]
            threading.Timer(0.2, self.cancel).start()
            return ""

        self.tools.answers[STANDARD] = answer
        with mock.patch.object(diag, "_MODEM_LIMIT", 60):
            _, result = self.open("--wait", "--variant=standard", "--timeout=5")
        self.assert_result(result, 4)

    def test_disconnection_by_the_command_is_not_a_failure(self):
        def answer():
            self.open_port()
            self.tools.answers["adb devices -l"] = GONE
            return failed()

        self.tools.answers[STANDARD] = answer
        _, result = self.open("--wait", "--variant=standard", "--timeout=5")
        self.assert_result(result, 0)

    def test_command_was_not_sent(self):
        """기기에 연결하지 못해 보내지 못한 명령을 받은 것으로 보지 않는다."""

        def answer(output):
            self.tools.answers["adb devices -l"] = GONE
            return output

        texts = (
            f"adb.exe: device '{SERIAL}' not found",
            "adb.exe: no devices/emulators found",
            "error: device offline",
            "error: device still connecting",
            "error: device still authorizing",
            "error: device unauthorized.",
            "adb.exe: cannot connect to daemon at tcp:5037",
            "* failed to check server version: protocol fault",
        )
        outputs = [Completed(1, *pair) for text in texts for pair in ((text, ""), ("", text))]
        for output in outputs:
            with self.subTest(output):
                self.tools.answers |= {"adb devices -l": ON, STANDARD: lambda output=output: answer(output)}
                events, result = self.open("--variant=standard")
                self.assert_result(result, 1, "device-lost")
                self.assertEqual(self.steps(events, "end"), [("open", "unknown")])

    def test_short_disconnection(self):
        """제한 시간 안에 돌아왔으면 연결 끊김이 아니다."""

        def leave(answer, *more):
            def act():
                self.tools.answers["adb devices -l"] = list(BACK)
                self.tools.answers[STANDARD] = more[0] if more else self.open_port
                return answer

            return act

        cases = (
            # 보내지 못했으면 다시 보낸다.
            ("XQ-EC72", leave(NOT_FOUND), 0, None, [STANDARD, STANDARD]),
            ("XQ-CT72", leave(NOT_FOUND, NOT_FOUND), 0, None, None),
            ("XQ-CT72", leave(""), 0, None, [STANDARD, MARK4]),
            ("XQ-EC72", leave(""), 1, "diag-not-found", [STANDARD]),
        )
        getprop = self.tools.answers[f"adb -s {SERIAL} shell getprop"]
        for model, answer, code, reason, sent in cases:
            with self.subTest(model, sent=sent):
                self.ports = []
                self.tools.calls.clear()
                self.tools.answers |= {
                    "adb devices -l": ON,
                    STANDARD: answer,
                    f"adb -s {SERIAL} shell getprop": getprop.replace("XQ-EC72", model),
                }
                _, result = self.open("--wait", "--timeout=1")
                self.assert_result(result, code, reason)
                if sent:
                    self.assertEqual(self.sent(), sent)
                self.assertFalse(self.read_record(result["historyId"])["steps"][-1]["connectionLost"])

    def test_device_leaves_while_waiting(self):
        def answer():
            self.tools.answers["adb devices -l"] = GONE
            return ""

        self.tools.answers[STANDARD] = answer
        events, result = self.open("--wait", "--variant=standard", "--timeout=1")
        # ADB도 돌아오지 않았지만 할 일은 USB 연결 모드 바꾸기다.
        self.assert_result(result, 1, "diag-not-found")
        self.assertEqual(self.steps(events, "end"), [("open", "failed")])
        self.assertTrue(self.read_record(result["historyId"])["steps"][-1]["connectionLost"])

    def test_caller_is_gone(self):
        self.tools.answers[STANDARD] = ""
        with mock.patch.object(connection.winapi, "ParentProcess") as parent:
            parent.return_value.has_exited = True
            self.assert_result(self.open("--wait", "--timeout=0")[1], 4)
            self.tools.answers[SU_ID] = ToolTimeout()
            self.assert_result(self.open("--wait", "--wait-root=0")[1], 4)

    def test_failures(self):
        cases = (
            (DENIED, "root-denied"),
            (failed("bad"), "command-failed"),
            (ToolTimeout(), "timeout"),
            ("", "diag-not-found"),
        )
        for answer, reason in cases:
            with self.subTest(reason):
                self.tools.answers[STANDARD] = answer
                events, result = self.open("--wait", "--variant=standard", "--timeout=1")
                self.assert_result(result, 1, reason)
                self.assertEqual(self.steps(events, "end"), [("open", "unknown" if reason == "timeout" else "failed")])
                self.assertEqual(result["data"], {"variant": "standard", "portName": None})

    def test_only_mark4_models_fall_back(self):
        self.tools.answers[STANDARD] = ""
        _, result = self.open("--timeout=1")
        self.assert_result(result, 1, "diag-not-found")
        self.assertEqual(self.sent(), [STANDARD])
        self.use_mark4()
        for answer in ("", failed("bad"), ToolTimeout()):
            with self.subTest(answer):
                self.tools.calls.clear()
                self.ports = []
                self.tools.answers[STANDARD] = answer
                events, result = self.open("--timeout=5")
                self.assert_result(result, 0)
                self.assertEqual(result["data"]["variant"], "mark4")
                self.assertEqual(self.sent(), [STANDARD, MARK4])
                self.assertIn("efs.diag.log.fallback", self.keys(events))

    def test_no_fallback_without_the_device_or_root(self):
        self.use_mark4()
        self.tools.answers[STANDARD] = DENIED
        self.assert_result(self.open()[1], 1, "root-denied")

        def leave():
            self.tools.answers["adb devices -l"] = GONE
            return ""

        self.tools.answers[STANDARD] = leave
        _, result = self.open()
        self.assert_result(result, 1, "diag-not-found")
        self.assertNotIn(MARK4, self.sent())
        self.assertTrue(self.read_record(result["historyId"])["steps"][-1]["connectionLost"])

    def test_no_fallback_after_the_limit(self):
        """제한 시간 안에 돌아오지 않았으면 그 뒤에 돌아와도 다음 명령어를 보내지 않는다."""
        self.use_mark4()
        since = []

        def devices():
            since.append(time.monotonic())
            return ON if since[-1] - since[0] > 0.3 else GONE

        def leave():
            self.tools.answers["adb devices -l"] = devices
            return NOT_FOUND

        self.tools.answers[STANDARD] = leave
        with mock.patch.object(diag, "RECONNECT_LIMIT", 0.05):
            result = self.open()[1]
        self.assert_result(result, 1, "device-lost")
        self.assertEqual(self.sent(), [STANDARD])

    def test_dropped_while_still_listed(self):
        """adb가 끊긴 것을 알렸으면 기기 목록에 아직 있어도 보낸 것이다."""

        def drop():
            self.tools.answers["adb devices -l"] = [ON, *BACK]
            self.ports = [PORT]
            return Completed(1, "", "error: closed")

        self.tools.answers[STANDARD] = drop
        self.assert_result(self.open("--variant=standard", "--wait")[1], 0)

    def test_connection_is_judged_once_per_command(self):
        """실패를 본 바로 뒤에 끊긴 것은 명령의 결과를 바꾸지 않는다."""

        def fail():
            self.tools.answers["adb devices -l"] = [ON, *BACK]
            return failed("bad")

        self.tools.answers[STANDARD] = fail
        _, result = self.open("--variant=standard")
        self.assert_result(result, 1, "command-failed")
        self.assertFalse(self.read_record(result["historyId"])["steps"][-1]["connectionLost"])

    def test_two_devices(self):
        def answer():
            self.ports = [PORT, OTHER_PORT]
            return ""

        self.tools.answers[STANDARD] = answer
        self.assert_result(self.open("--wait")[1], 1, "diag-multiple")

    def test_cancel_while_waiting(self):
        def answer():
            self.cancel()
            return ""

        self.tools.answers[STANDARD] = answer
        events, result = self.open("--wait", "--timeout=0")
        self.assert_result(result, 4)
        # 명령은 이미 보냈다.
        self.assertEqual(self.steps(events, "end"), [("open", "failed")])


class CloseDiagTest(DeviceTest):
    def close(self, *options):
        return self.run_events("efs", "close-diag", f"--serial={SERIAL}", "--yes", *options)

    def test_nothing_to_restore(self):
        for value in ("0\n", "\n"):
            self.tools.answers[SETTING] = value
            events, result = self.close()
            self.assert_result(result, 0)
            self.assertEqual(result["data"], {"diagReset": "unchanged"})
            self.assertEqual(self.steps(events), ["root", "close"])
        self.assertEqual(self.sent(), [])

    def test_reset(self):
        self.tools.answers[SETTING] = "1\n"
        events, result = self.close()
        self.assert_result(result, 0)
        self.assertEqual(result["data"], {"diagReset": "reset"})
        self.assertEqual(self.sent(), [RESET])
        self.assertEqual(self.keys(events, "check"), ["efs.diag.log.reset"])
        self.assertEqual(self.read_record(result["historyId"])["diagReset"], "reset")

    def test_waits_for_the_device_to_return(self):
        def answer():
            self.turn_off()
            self.tools.answers["adb devices -l"] = [GONE, GONE, adb_devices((SERIAL, "device", 7))]
            return ""

        self.tools.answers |= {SETTING: "1\n", RESET: answer}
        _, result = self.close("--timeout=5")
        self.assert_result(result, 0)
        self.assertEqual(result["data"], {"diagReset": "reset"})

    def test_failures(self):
        def leave():
            self.tools.answers["adb devices -l"] = GONE
            return ""

        cases = (
            ("1\n", failed("bad"), "command-failed", "failed", "failed"),
            ("1\n", DENIED, "root-denied", "failed", "failed"),
            ("1\n", ToolTimeout(), "timeout", "failed", "unknown"),
            ("1\n", "", "not-applied", "failed", "failed"),
            (failed(), "", "command-failed", "unknown", "failed"),
            (ToolTimeout(), "", "command-failed", "unknown", "failed"),
            ("1\n", leave, "device-lost", "failed", "unknown"),
        )
        for setting, answer, reason, reset, status in cases:
            with self.subTest(reason, reset=reset):
                self.tools.answers |= {SETTING: setting, RESET: answer, "adb devices -l": ON}
                events, result = self.close()
                self.assert_result(result, 1, reason)
                self.assertEqual(result["data"], {"diagReset": reset})
                self.assertEqual(self.statuses(result), [("close", status)])
                self.assertIn("efs.diag.log.resetfailed", self.keys(events, "check"))

    def test_value_is_unreadable_afterwards(self):
        def leave():
            self.tools.answers["adb devices -l"] = GONE
            return NOT_FOUND

        def blink():
            self.tools.answers["adb devices -l"] = list(BACK)
            return NOT_FOUND

        cases = (
            ([failed("bad"), "0\n"], 0, None, "reset", "done"),
            ([ToolTimeout(), "1\n"], 1, "not-applied", "failed", "failed"),
            ([failed("bad"), failed("bad")], 1, "command-failed", "failed", "failed"),
            ([leave], 1, "device-lost", "failed", "unknown"),
            ([blink, "0\n"], 0, None, "reset", "done"),
        )
        for answers, code, reason, reset, status in cases:
            with self.subTest(reason):
                self.tools.answers |= {SETTING: ["1\n", *answers], RESET: "", "adb devices -l": ON}
                _, result = self.close()
                self.assert_result(result, code, reason)
                self.assertEqual((result["data"], self.statuses(result)), ({"diagReset": reset}, [("close", status)]))
                step = self.read_record(result["historyId"])["steps"][-1]
                self.assertEqual(step["connectionLost"], reason == "device-lost")

    def test_disconnected_at_the_first_value(self):
        def act(devices):
            self.tools.answers["adb devices -l"] = devices
            return NOT_FOUND

        self.tools.answers[SETTING] = lambda: act(GONE)
        _, result = self.close()
        self.assert_result(result, 1, "device-lost")
        self.assertEqual(result["data"], {"diagReset": "unknown"})
        self.tools.answers |= {"adb devices -l": ON, SETTING: [lambda: act(list(BACK)), "1\n", "0\n"]}
        _, result = self.close()
        self.assert_result(result, 0)
        self.assertEqual((result["data"], self.sent()), ({"diagReset": "reset"}, [RESET]))

    def test_disconnected_at_the_second_value(self):
        def leave():
            self.tools.answers["adb devices -l"] = GONE
            return NOT_FOUND

        self.tools.answers[SETTING] = [failed("bad"), leave]
        _, result = self.close()
        self.assert_result(result, 1, "device-lost")
        self.assertTrue(self.read_record(result["historyId"])["steps"][-1]["connectionLost"])

    def test_command_is_sent_again(self):
        def blink():
            self.tools.answers["adb devices -l"] = list(BACK)
            self.tools.answers[RESET] = self.turn_off
            return NOT_FOUND

        self.tools.answers |= {SETTING: "1\n", RESET: blink}
        _, result = self.close()
        self.assert_result(result, 0)
        self.assertEqual((result["data"], self.sent()), ({"diagReset": "reset"}, [RESET, RESET]))

    def test_caller_is_gone(self):
        def leave():
            self.tools.answers["adb devices -l"] = GONE
            return ""

        self.tools.answers |= {SETTING: "1\n", RESET: leave}
        with mock.patch.object(connection.winapi, "ParentProcess") as parent:
            parent.return_value.has_exited = True
            self.assert_result(self.close("--timeout=0")[1], 1, "device-lost")

    def test_cancel_without_a_limit(self):
        """제한 없이 기다리다 취소하면 정해진 시간만 더 기다린다."""

        def leave():
            self.tools.answers["adb devices -l"] = GONE
            threading.Timer(0.3, self.cancel).start()
            return ""

        self.tools.answers |= {SETTING: "1\n", RESET: leave}
        _, result = self.close("--timeout=0")
        self.assert_result(result, 1, "device-lost")
        self.assertTrue(result["cancelRequested"])

    def test_root(self):
        self.tools.answers |= {SETTING: "1\n", SU_ID: failed("Permission denied")}
        self.assert_result(self.close()[1], 1, "root-denied")
        self.tools.answers[SU_ID] = ToolTimeout()
        result = self.run_json("efs", "close-diag", "--yes")
        self.assert_result(result, 3, "user-action")
        self.assertEqual(result["args"], {"action": "root-consent"})
        self.assertEqual(self.read_record(result["historyId"])["error"]["messageKey"], "adv.error.root")
        self.assertEqual(self.sent(), [])

    def test_plan(self):
        result = self.run_json("plan", "efs", "close-diag")
        self.assertEqual(result["data"]["commands"], ["adb shell su -c setprop persist.usb.eng 0"])
        self.assertEqual(self.sent(), [])


class SerialPortsTest(unittest.TestCase):
    def test_reads_this_pc(self):
        for port in winapi.serial_ports():
            self.assertTrue(port.parent)
        self.assertIn(diag.find_ports().state, ("open", "closed", "unknown"))


if __name__ == "__main__":
    unittest.main()
