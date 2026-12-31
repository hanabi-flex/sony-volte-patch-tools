import time
import unittest
from unittest import mock

from support import GETPROP, OTHER_SERIAL, SERIAL, EngineTest, adb_devices, failed

from sonyvolte import connection, control, devices, models, usbdriver, winapi
from sonyvolte.devices import parse_adb_devices, parse_fastboot_devices
from sonyvolte.process import Completed, ToolTimeout

ON = (SERIAL, "device")
WAITING = (SERIAL, "unauthorized")


class DeviceTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.install_adb()
        self.tools.answers[f"adb -s {SERIAL} shell getprop"] = GETPROP
        self.tools.answers[f"adb -s {OTHER_SERIAL} shell getprop"] = failed()
        for name in ("_INTERVAL", "_DEPARTURE_INTERVAL"):
            patch = mock.patch.object(connection, name, 0.01)
            patch.start()
            self.addCleanup(patch.stop)

    def connect(self, *polls):
        """조회할 때마다 보일 ADB 기기."""
        self.tools.answers["adb devices -l"] = [adb_devices(*rows) for rows in polls]

    def fastboot(self, serial, answer):
        self.tools.answers["fastboot devices"] = f"{serial}\t fastboot\n"
        self.tools.answers[f"fastboot -s {serial} getvar is-userspace"] = answer
        self.tools.answers.setdefault(f"fastboot -s {serial} getvar current-slot", failed())


class ListTest(DeviceTest):
    def test_no_device(self):
        self.assertEqual(self.run_json("devices", "list")["data"], {"devices": []})

    def test_every_state(self):
        self.connect([ON, (OTHER_SERIAL, "unauthorized"), ("AAAA", "offline"), ("BBBB", "sideload")])
        self.fastboot("CCCC", Completed(0, "", "is-userspace: yes\nFinished.\n"))
        found = self.run_json("devices", "list")["data"]["devices"]
        self.assertEqual(
            [(device["mode"], device["state"]) for device in found],
            [("adb", "device"), ("adb", "unauthorized"), ("adb", "offline"), ("recovery", "device")]
            + [("fastbootd", "device")],
        )
        self.assertEqual(
            found[0],
            {
                "serial": SERIAL,
                "maskedSerial": "QV71••••A2",
                "mode": "adb",
                "state": "device",
                "modelCode": "XQ-EC72",
                "modelName": "Xperia 1 VI",
                "build": "69.1.A.2.78",
                "expectedPartition": "init_boot",
                "modelTraits": [],
                "slot": None,
            },
        )
        self.assertIsNone(found[1]["modelCode"])
        # 승인되지 않은 기기에는 명령을 보내지 않는다.
        self.assertNotIn(f"adb -s {OTHER_SERIAL} shell getprop", self.tools.calls)

    def test_bootloader(self):
        for answer in (Completed(0, "", "is-userspace: no\n"), failed("unknown variable"), ToolTimeout()):
            self.fastboot(SERIAL, answer)
            [device] = self.run_json("devices", "list")["data"]["devices"]
            self.assertEqual((device["mode"], device["state"]), ("bootloader", "device"))

    def test_bootloader_model(self):
        """모델 표에 있는 값만 모델로 쓴다."""
        product = f"fastboot -s {SERIAL} getvar product"
        self.fastboot(SERIAL, Completed(0, "", "is-userspace: no\n"))
        known = {
            **{"modelCode": "XQ-EC72", "modelName": "Xperia 1 VI"},
            **{"expectedPartition": "init_boot", "modelTraits": [], "build": None},
        }
        unknown = dict.fromkeys(known)
        for answer, expected in (
            (Completed(0, "", "product: XQ-EC72\nFinished. Total time: 0.001s\n"), known),
            (Completed(0, "", "(bootloader) product: XQ-EC72\n"), known),
            (Completed(0, "", "product: pdx000\nFinished.\n"), unknown),
            (Completed(0, "", "product: \nFinished.\n"), unknown),
            (failed("getvar:product FAILED (remote: 'unknown variable')"), unknown),
            (ToolTimeout(), unknown),
        ):
            with self.subTest(answer=answer):
                self.tools.answers[product] = answer
                [device] = self.run_json("devices", "list")["data"]["devices"]
                self.assertEqual({name: device[name] for name in known}, expected)
                waited = self.run_json("devices", "wait", "--mode=bootloader")
                self.assertEqual(waited["data"]["device"], device)
        # Fastboot 모드는 내부 이름을 알리고, 모드를 답하지 않은 기기는 어느 쪽인지 모른다.
        self.tools.calls.clear()
        for answer in (Completed(0, "", "is-userspace: yes\n"), ToolTimeout()):
            self.fastboot(SERIAL, answer)
            [device] = self.run_json("devices", "list")["data"]["devices"]
            self.assertIsNone(device["modelCode"])
        self.assertNotIn(product, self.tools.calls)

    def test_wait_for_a_mode_other_than_android(self):
        self.connect([ON])
        code, _ = self.run_text("devices", "wait", "--mode", "bootloader", "--fail-on-other-mode")
        self.assertEqual(code, 1)
        self.assertIn("기기가 다른 모드로 연결되어 있습니다.", self.stderr)
        self.assertNotIn("Android로 재부팅", self.stderr)
        # Fastboot만 기다리면 다시 연결된 것을 가리지 못한다.
        argv = ("devices", "wait", "--mode", "bootloader", "--serial", SERIAL, "--reconnect")
        self.assertEqual(self.run_json(*argv)["reason"], "invalid-args")

    def test_a_silent_fastboot_device(self):
        """모드를 답하지 않아도 두 Fastboot 모드에서 결과가 같으면 기다리지 않는다."""
        self.fastboot(OTHER_SERIAL, ToolTimeout())
        self.connect([ON])
        result = self.run_json("devices", "wait")
        self.assertEqual((result["exitCode"], result["reason"]), (5, "device-multiple"))
        self.connect([WAITING])
        self.assertEqual(self.run_json("devices", "wait")["reason"], "user-action")
        self.connect([])
        result = self.run_json("devices", "wait", "--fail-on-other-mode")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "device-other-mode"))
        result = self.run_json("devices", "wait", "--serial", SERIAL, "--timeout", "0.1")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "device-other-serial"))
        # 하나만 기다릴 때는 답할 때까지 정하지 않는다.
        result = self.run_json("devices", "wait", "--mode=adb,fastbootd", "--fail-on-other-mode", "--timeout=0.1")
        self.assertEqual((result["reason"], result["data"]["device"]), ("device-not-found", None))

    def test_failures(self):
        self.tools.answers["adb devices -l"] = failed("cannot connect to daemon")
        self.assertEqual(self.run_json("devices", "list")["reason"], "command-failed")
        self.tools.answers["adb devices -l"] = ToolTimeout()
        self.assertEqual(self.run_json("devices", "list")["reason"], "timeout")
        (self.app / "data" / "tools" / "platform-tools" / "fastboot.exe").unlink()
        self.assertEqual(self.run_json("devices", "list")["reason"], "tool-missing")

    def test_terminal_shows_whole_serial_and_log_does_not(self):
        self.connect([ON])
        code, text = self.run_text("devices", "list")
        self.assertEqual(code, 0)
        self.assertIn(SERIAL, text)
        self.assertIn("Xperia 1 VI (XQ-EC72)", text)
        self.assertNotIn(SERIAL, self.read_log())

    def test_adb_output(self):
        output = (
            "* daemon not running; starting now at tcp:5037\n* daemon started successfully\n"
            "List of devices attached\n"
            f"{SERIAL}           device product:XQ-EC72 model:XQ_EC72 device:XQ-EC72 transport_id:3\n"
            "192.168.0.2:5555       authorizing transport_id:4\n"
            "(no serial number)     no permissions; see [http://developer.android.com]\n\n"
        )
        found = [(device.serial, device.state, device.transport) for device in parse_adb_devices(output)]
        self.assertEqual(
            found,
            [(SERIAL, "device", "3"), ("192.168.0.2:5555", "unauthorized", "4")]
            + [("(no serial number)", "offline", None)],
        )

    def test_fastboot_output(self):
        self.assertEqual(
            parse_fastboot_devices("AAAA\tfastboot\nBBBB\t fastbootd\n\n"), [("AAAA", None), ("BBBB", "fastbootd")]
        )


class SlotTest(DeviceTest):
    """gui-planning '부팅 슬롯 읽기'."""

    QUERY = f"fastboot -s {SERIAL} getvar current-slot"
    PRODUCT = f"fastboot -s {SERIAL} getvar product"
    OTHER_QUERY = f"fastboot -s {OTHER_SERIAL} getvar current-slot"

    def slots(self, *options):
        result = self.run_json("devices", "list", *options)
        self.assertEqual(result["exitCode"], 0)
        return [device["slot"] for device in result["data"]["devices"]]

    def connect_two(self):
        self.tools.answers["fastboot devices"] = f"{SERIAL}\t fastboot\n{OTHER_SERIAL}\t fastboot\n"
        for serial in (SERIAL, OTHER_SERIAL):
            self.tools.answers[f"fastboot -s {serial} getvar is-userspace"] = "is-userspace: no\n"

    def test_android(self):
        """이미 읽은 속성에서 얻고 명령을 더 보내지 않는다."""
        self.connect([ON])
        for value, expected in (("_a", "a"), ("_b", "b"), ("", None), ("a", None), ("_c", None), ("_a_b", None)):
            with self.subTest(value):
                self.tools.answers[f"adb -s {SERIAL} shell getprop"] = f"{GETPROP}[ro.boot.slot_suffix]: [{value}]\n"
                self.tools.calls.clear()
                self.assertEqual(self.slots(), [expected])
                asked = [call for call in self.tools.calls if "shell" in call or "getvar" in call]
                self.assertEqual(asked, [f"adb -s {SERIAL} shell getprop"])
                # 기기 필드를 돌려주는 다른 명령도 같다.
                self.assertEqual(self.run_json("devices", "info")["data"]["slot"], expected)
                self.assertEqual(self.run_json("devices", "wait")["data"]["device"]["slot"], expected)

    def test_fastboot(self):
        for userspace in ("no", "yes"):
            self.fastboot(SERIAL, Completed(0, "", f"is-userspace: {userspace}\n"))
            for answer, expected in (
                (Completed(0, "", "current-slot: a\nFinished. Total time: 0.001s\n"), "a"),
                (Completed(0, "", "current-slot: _b\r\nFinished.\r\n"), "b"),
                (Completed(0, "", "(bootloader) current-slot: b\n"), "b"),
                (Completed(0, "", "current-slot: \n"), None),
                (Completed(0, "", "current-slot: c\n"), None),
                (failed("getvar:current-slot FAILED (remote: 'unknown variable')"), None),
                (ToolTimeout(), None),
            ):
                with self.subTest(userspace, answer=answer):
                    self.tools.answers[self.QUERY] = answer
                    self.assertEqual(self.slots(), [expected])
        self.tools.calls.clear()
        self.assertEqual(self.slots("--no-slot"), [None])
        # 다른 명령은 묻지 않는다.
        self.assertEqual(self.run_json("devices", "wait", "--mode=fastbootd")["data"]["device"]["slot"], None)
        self.assertNotIn(self.QUERY, self.tools.calls)
        self.assertFalse([call for call in self.tools.calls if "getvar all" in call or "set_active" in call])

    def test_devices_that_are_not_asked(self):
        """모드나 모델을 묻는 데 답하지 않은 기기와 드라이버가 없는 기기."""
        no = Completed(0, "", "is-userspace: no\n")
        self.tools.answers[self.QUERY] = AssertionError("묻지 않는다")
        for userspace, product in (
            (ToolTimeout(), "product: XQ-EC72\n"),
            (no, ToolTimeout()),
            (no, failed("FAILED (Status read failed (Too many links))")),
        ):
            with self.subTest(userspace=userspace, product=product):
                self.fastboot(SERIAL, userspace)
                self.tools.answers[self.PRODUCT] = product
                self.assertEqual(self.slots(), [None])
        self.tools.answers["fastboot devices"] = ""
        self.driverless = [usbdriver.UsbDevice(SERIAL, "bootloader", usbdriver.NO_DRIVER)]
        self.assertEqual(self.slots(), [None])
        self.driverless = []
        for state in ("unauthorized", "offline", "recovery"):
            self.connect([(SERIAL, state)])
            self.assertEqual(self.slots(), [None])
        self.assertNotIn(self.QUERY, self.tools.calls)

    def test_the_time_is_shared(self):
        """모든 기기를 합쳐 정한 시간까지만 묻는다."""
        self.connect_two()
        self.tools.answers[self.QUERY] = lambda: time.sleep(0.05) or "current-slot: a\n"
        self.tools.answers[self.OTHER_QUERY] = "current-slot: b\n"
        self.assertEqual(self.slots(), ["a", "b"])
        self.tools.calls.clear()
        with mock.patch.object(devices, "_SLOT_TIMEOUT", 0.03):
            self.assertEqual(self.slots(), ["a", None])
        self.assertNotIn(self.OTHER_QUERY, self.tools.calls)
        limits, run = [], self.tools.run

        def watch(executable, arguments, timeout):
            if arguments[-1] == "current-slot":
                limits.append(timeout)
            return run(executable, arguments, timeout)

        with mock.patch.object(self.tools, "run", watch):
            self.slots()
        self.assertLessEqual(limits[0], 2.0)
        self.assertLess(limits[1], limits[0] - 0.04)

    def test_not_enough_time_left(self):
        self.connect_two()
        self.assertEqual(self.slots("--timeout=1.9"), [None, None])
        self.assertNotIn(self.QUERY, self.tools.calls)
        # 묻는 동안 명령의 제한 시간이 지나도 읽은 목록을 돌려준다.
        self.tools.answers[self.QUERY] = control.TimedOut()
        self.tools.answers[self.OTHER_QUERY] = "current-slot: b\n"
        self.assertEqual(self.slots(), [None, "b"])


class InfoTest(DeviceTest):
    def info(self, *options):
        result = self.run_json("devices", "info", *options)
        return result["exitCode"], result["reason"], result["data"]

    def test_values(self):
        self.connect([ON])
        code, _, data = self.info()
        self.assertEqual(code, 0)
        self.assertEqual(
            (data["securityPatch"], data["bootloaderLocked"], data["oemUnlockAllowed"]), ("2026-10-01", True, False)
        )

    def test_unreadable_values_are_null(self):
        self.connect([ON])
        self.tools.answers[f"adb -s {SERIAL} shell getprop"] = "[ro.boot.flash.locked]: []\n"
        code, _, data = self.info()
        self.assertEqual(code, 0)
        self.assertTrue(all(data[name] is None for name in ("modelCode", "bootloaderLocked", "oemUnlockAllowed")))

    def test_reasons(self):
        for rows, options, expected in (
            ([], (), (1, "device-not-found")),
            ([(SERIAL, "offline")], (), (1, "device-not-found")),
            ([WAITING], (), (1, "unauthorized")),
            ([(SERIAL, "recovery")], (), (1, "device-other-mode")),
            ([(OTHER_SERIAL, "device")], ("--serial", SERIAL), (1, "device-other-serial")),
            ([ON, (OTHER_SERIAL, "offline")], (), (5, "device-multiple")),
            ([(SERIAL, "recovery"), (OTHER_SERIAL, "unauthorized")], (), (1, "unauthorized")),
        ):
            self.connect(rows)
            self.assertEqual(self.info(*options)[:2], expected, rows)
        self.connect([ON, (OTHER_SERIAL, "device")])
        self.assertEqual(self.info("--serial", SERIAL)[0], 0)

    def test_works_without_fastboot(self):
        self.connect([ON])
        (self.app / "data" / "tools" / "platform-tools" / "fastboot.exe").unlink()
        self.assertEqual(self.info()[0], 0)


class WaitTest(DeviceTest):
    def wait(self, *options, timeout="0.3"):
        return self.run_events("devices", "wait", "--timeout", timeout, *options)

    def actions(self, events):
        return [(event["action"], event["args"].get("state")) for event in events if event["type"] == "action"]

    def steps(self, events):
        return [(event["phase"], event.get("status")) for event in events if event["type"] == "step"]


class ConnectTest(WaitTest):
    def test_device_appears(self):
        self.connect([], [], [ON])
        events, result = self.wait()
        self.assertEqual((result["exitCode"], result["data"]["device"]["modelName"]), (0, "Xperia 1 VI"))
        self.assertEqual(self.steps(events), [("start", None), ("end", "done")])
        self.assertEqual(events[0]["args"], {"mode": "ADB"})
        logs = [event["text"] for event in events if event["type"] == "log"]
        self.assertEqual(logs, ["adb devices -l", "QV71••••A2 adb device"])

    def test_consent_is_requested_once_per_change(self):
        self.connect([WAITING], [WAITING], [], [WAITING], [ON])
        events, result = self.wait()
        self.assertEqual(result["exitCode"], 0)
        self.assertEqual(self.actions(events), [("usb-debugging-consent", None)] * 2)

    def test_consent_never_given(self):
        self.connect([WAITING])
        events, result = self.wait()
        self.assertEqual((result["exitCode"], result["reason"]), (1, "unauthorized"))
        self.assertEqual(self.steps(events)[-1], ("end", "failed"))

    def test_json_does_not_wait_for_consent(self):
        self.connect([WAITING])
        result = self.run_json("devices", "wait")
        self.assertEqual((result["exitCode"], result["reason"]), (3, "user-action"))
        self.assertEqual(result["args"], {"action": "usb-debugging-consent"})

    def test_reasons_after_waiting(self):
        self.assertEqual(self.wait()[1]["reason"], "device-not-found")
        self.connect([(OTHER_SERIAL, "device")])
        self.assertEqual(self.wait("--serial", SERIAL)[1]["reason"], "device-other-serial")
        self.connect([(SERIAL, "recovery")])
        result = self.wait()[1]
        self.assertEqual((result["reason"], result["data"]["otherMode"]), ("device-other-mode", "recovery"))

    def test_other_mode_ends_at_once(self):
        self.fastboot(SERIAL, Completed(0, "", "is-userspace: no\n"))
        result = self.wait("--fail-on-other-mode", timeout="60")[1]
        self.assertEqual((result["exitCode"], result["reason"]), (1, "device-other-mode"))
        self.assertEqual(result["data"]["otherMode"], "bootloader")
        self.assertEqual(result["data"]["device"]["serial"], SERIAL)

    def test_several_devices_in_another_mode(self):
        self.connect([(SERIAL, "recovery"), (OTHER_SERIAL, "recovery")])
        result = self.wait("--fail-on-other-mode")[1]
        data = result["data"]
        self.assertEqual((result["reason"], data["device"], data["otherMode"]), ("device-other-mode", None, "recovery"))
        self.assertEqual([device["serial"] for device in data["devices"]], [SERIAL, OTHER_SERIAL])

    def test_offline_device_is_reported(self):
        self.connect([(SERIAL, "offline")])
        result = self.wait()[1]
        self.assertEqual((result["reason"], result["data"]["device"]["state"]), ("device-not-found", "offline"))

    def test_authorizing_is_not_a_request(self):
        authorizing = (SERIAL, "authorizing")
        self.connect([authorizing], [ON])
        self.assertEqual(self.run_json("devices", "wait")["exitCode"], 0)
        self.connect([authorizing], [ON])
        self.assertEqual(self.actions(self.wait()[0]), [])
        self.connect([authorizing], [authorizing])
        self.assertEqual(self.run_json("devices", "wait")["reason"], "user-action")

    def test_multiple(self):
        self.connect([ON, (OTHER_SERIAL, "unauthorized")])
        result = self.wait(timeout="60")[1]
        self.assertEqual((result["exitCode"], result["reason"]), (5, "device-multiple"))
        self.assertEqual([device["state"] for device in result["data"]["devices"]], ["device", "unauthorized"])
        self.assertEqual(self.wait("--serial", SERIAL, timeout="60")[1]["exitCode"], 0)

    def test_cancel(self):
        self.tools.answers["adb devices -l"] = lambda: self.cancel() or adb_devices()
        events, result = self.wait(timeout="0")
        self.assertEqual((result["exitCode"], result["reason"], result["cancelRequested"]), (4, None, True))
        self.assertEqual(self.steps(events)[-1], ("end", "skipped"))

    def test_cancel_after_the_result_is_known(self):
        self.connect([ON])
        self.tools.answers[f"adb -s {SERIAL} shell getprop"] = lambda: self.cancel() or GETPROP
        result = self.wait()[1]
        self.assertEqual((result["exitCode"], result["cancelRequested"]), (0, True))

    def test_parent_exit_ends_an_unlimited_wait(self):
        with mock.patch.object(winapi, "ParentProcess") as parent:
            parent.return_value.has_exited = True
            self.assertEqual(self.wait(timeout="0")[1]["exitCode"], 4)

    def test_failure_reports_step_end(self):
        self.tools.answers["adb devices -l"] = ToolTimeout()
        events, result = self.wait()
        self.assertEqual((result["reason"], self.steps(events)[-1]), ("timeout", ("end", "failed")))


class ReconnectTest(WaitTest):
    def reconnect(self, *polls):
        self.connect(*polls)
        events, result = self.wait("--reconnect", "--serial", SERIAL)
        return [state for _, state in self.actions(events)], result

    def test_unplug_and_plug(self):
        states, result = self.reconnect([ON], [ON], [], [ON])
        self.assertEqual((states, result["exitCode"]), (["waiting-detach", "detached"], 0))

    def test_never_unplugged_in_other_states(self):
        for state in ("unauthorized", "offline"):
            states, result = self.reconnect([(SERIAL, state)])
            self.assertEqual(states, ["waiting-detach"])
            self.assertEqual((result["reason"], result["args"]), ("device-not-found", {"state": "waiting-detach"}))

    def test_terminal_does_not_ask_for_a_cable_that_is_back(self):
        self.connect([(*ON, 1)], [(OTHER_SERIAL, "device")], [(*ON, 2)])
        self.assertEqual(self.run_text("devices", "wait", "--reconnect", "--serial", SERIAL, "--timeout", "1")[0], 0)
        self.assertIn("다른 기기가 연결되었습니다", self.stderr)
        self.assertNotIn("USB 케이블을 다시 연결해 주세요", self.stderr)

    def test_already_detached(self):
        states, result = self.reconnect([], [ON])
        self.assertEqual((states, result["exitCode"]), (["detached"], 0))

    def test_quick_reconnect_changes_the_transport(self):
        states, result = self.reconnect([(*ON, 1)], [(*ON, 2)])
        self.assertEqual((states, result["exitCode"]), (["waiting-detach", "detached"], 0))

    def test_never_unplugged(self):
        states, result = self.reconnect([ON])
        self.assertEqual((states, result["exitCode"]), (["waiting-detach"], 1))
        self.assertEqual((result["reason"], result["args"]), ("device-not-found", {"state": "waiting-detach"}))

    def test_other_device(self):
        other = (OTHER_SERIAL, "device")
        states, result = self.reconnect([ON, other], [other], [], [other], [WAITING], [(*ON, 2)])
        self.assertEqual(result["exitCode"], 0)
        # 마지막 값은 다시 연결한 기기의 USB 디버깅 승인 요청이다.
        self.assertEqual(states, ["waiting-detach", "other-device", "detached", "other-device", "detached", None])


class ModelTest(unittest.TestCase):
    def test_codes(self):
        for code, name, partition in (
            ("XQ-CT54", "Xperia 1 IV", "boot"),
            ("A204SO", "Xperia 5 IV", "boot"),
            ("XQ-BT44", "Xperia 10 III Lite", "boot"),
            ("XQ-BT52", "Xperia 10 III", "boot"),
            ("SO-51D", "Xperia 1 V", "init_boot"),
            ("XQ-DC72", "Xperia 10 V", "boot"),
            ("XQ-FE54", "Xperia 10 VII", None),
        ):
            model = models.find(code)
            self.assertEqual((model.name, model.partition), (name, partition), code)
        for code in (None, "", "XQ-ZZ54", "XQ-CT", "XQ-BT99", "Pixel 9"):
            self.assertIsNone(models.find(code), code)

    def test_every_code_belongs_to_one_model(self):
        codes = [code for model in models._MODELS for code in (*model.codes, *([model.series] if model.series else []))]
        self.assertEqual(len(codes), len(set(codes)))


if __name__ == "__main__":
    unittest.main()
