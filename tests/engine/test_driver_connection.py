"""
드라이버 자동 연결. 이 PC의 장치와 UAC를 쓰지 않는다. 보조 프로세스는 일반 권한으로 띄우고 그 안의 usbdriver.connect를
정해 둔 결과를 내는 함수로 바꾼다.
"""

import _winapi
import contextlib
import hashlib
import json
import subprocess
import threading
import time
import unittest
from unittest import mock

from support import ENGINE, OTHER_SERIAL, SERIAL
from test_bootloader import BOOTLOADER, CODE, FASTBOOTD, LOCKED, MESSAGE, NONE, OKAY, ON, FastbootTest

from sonyvolte import driver_connection, elevation, locks, usbdriver, winapi
from sonyvolte.commands import device as device_command
from sonyvolte.control import Control
from sonyvolte.paths import AppFolder
from sonyvolte.process import Completed

BARE = usbdriver.UsbDevice(SERIAL, "bootloader", 28)
# 다른 제조사의 Bootloader도 이 번호를 쓴다.
BARE_FASTBOOT = usbdriver.UsbDevice(SERIAL, "fastbootd", 28)
CONSENT = "admin-consent"

HELPER_PATCH = """
import sys; sys.path.insert(0, {engine!r})
import json, time
from pathlib import Path
from sonyvolte import usbdriver
def connect(serial, mode):
    folder = Path({folder!r})
    scenario = json.loads((folder / "scenario.json").read_text(encoding="utf-8"))
    (folder / "calls.txt").open("a", encoding="utf-8").write(f"{{serial}} {{mode}}\\n")
    time.sleep(scenario.get("sleep", 0))
    if scenario.get("dies"):
        import os; os._exit(7)
    if "error" in scenario:
        raise OSError(0, "", None, scenario["error"])
    if scenario["problem"] == 0:
        (folder / "connected.txt").touch()
    return usbdriver.Result(scenario["problem"], scenario.get("reboot", False))
usbdriver.connect = connect
"""


class DriverTest(FastbootTest):
    def setUp(self):
        super().setUp()
        self.fake = self.app / "fake"
        self.fake.mkdir()
        self.play()
        self.launches = []
        self.unlock_call = f"fastboot -s {SERIAL} oem unlock 0x{CODE}"
        self.tools.answers |= {
            self.unlock_call: OKAY,
            f"fastboot -s {SERIAL} flashing unlock": OKAY,
            f"fastboot -s {SERIAL} reboot bootloader": "",
            f"fastboot -s {SERIAL} reboot fastboot": OKAY,
        }
        self.bare = [BARE]
        self.driverless = [BARE]
        for patch in (
            mock.patch.object(winapi, "is_admin", lambda: False),
            mock.patch.object(winapi, "run_as_admin", self.launch),
            mock.patch.object(usbdriver, "find_missing", self.missing),
            mock.patch.object(device_command, "_driver_limit", 0.3),
            mock.patch.object(driver_connection, "_LEFT_AFTER", 0.5),
        ):
            patch.start()
            self.addCleanup(patch.stop)

    def missing(self):
        """연결을 마친 기기는 더 나오지 않는다."""
        return [] if self.is_connected() else list(self.driverless)

    def is_connected(self):
        return (self.fake / "connected.txt").exists()

    def play(self, problem=0, **scenario):
        (self.fake / "scenario.json").write_text(json.dumps({"problem": problem, **scenario}), encoding="utf-8")

    def appear(self, output=BOOTLOADER):
        """드라이버를 연결한 뒤에만 fastboot에 보이는 기기."""
        self.connect(lambda: output if self.is_connected() else NONE)

    def launch(self, executable, arguments, folder):
        """보조 프로세스를 실제와 같은 인수로 띄우되 UAC를 요청하지 않는다."""
        index = arguments.index("-c") + 1
        patch = HELPER_PATCH.format(engine=str(ENGINE), folder=str(self.fake))
        arguments = [*arguments[:index], patch + arguments[index], *arguments[index + 1 :]]
        process = subprocess.Popen(
            [executable, *arguments],
            cwd=folder,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
        self.launches.append(process)
        self.addCleanup(self.finish, process)
        return _winapi.OpenProcess(0x00100000 | 0x1000, False, process.pid)

    def finish(self, process):
        if process.poll() is None:
            process.kill()
        process.wait()

    def connections(self):
        path = self.fake / "calls.txt"
        return path.read_text(encoding="utf-8").splitlines() if path.exists() else []

    def unlock(self, *options, serial=SERIAL):
        named = (f"--serial={serial}",) if serial else ()
        return self.run_events("run", "unlock", *named, "--yes", *(options or ("--code-stdin",)))

    def reboot(self, target="system", *options):
        return self.run_events("device", "reboot", f"--to={target}", f"--serial={SERIAL}", "--yes", *options)

    def actions(self, events):
        return [event["action"] for event in events if event["type"] == "action"]

    def driver_logs(self, events):
        """드라이버를 알리는 로그의 종류, 키, 색과 인자."""
        return [
            (event["line"], event["key"].removeprefix("common.driver.log."), event["level"], event["args"])
            for event in events
            if event["type"] == "log" and event.get("key", "").startswith("common.driver.")
        ]


class UnlockTest(DriverTest):
    def test_connects_and_unlocks(self):
        self.appear()
        events, result = self.unlock()
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["wait", "recheck", "unlock"])
        self.assertEqual(self.actions(events), [CONSENT])
        self.assertEqual(
            self.driver_logs(events), [("check", "found", "normal", {"mode": "Bootloader"}), ("verdict", "ok", "ok", {})]
        )
        # 승인을 기다리는 동안에는 다른 이벤트가 없다.
        index = next(i for i, event in enumerate(events) if event["type"] == "action")
        self.assertEqual(events[index + 1]["key"], "common.driver.log.found")
        self.assertEqual(self.connections(), [f"{SERIAL} bootloader"])
        self.assertEqual(self.sent(), [self.unlock_call])
        # 드라이버가 없는 기기에는 아무 명령도 보내지 않았다.
        self.assertLess(
            self.tools.calls.index("fastboot devices"),
            self.tools.calls.index(f"fastboot -s {SERIAL} getvar is-userspace"),
        )
        self.assertEqual(locks.active_locks(AppFolder(self.app)), [])

    def test_serial_is_masked_everywhere(self):
        self.appear()
        events, _ = self.unlock()
        logs = json.dumps([event for event in events if event["type"] == "log"])
        self.assertNotIn(SERIAL, logs + self.everything_written())
        self.assertTrue(any("no-driver" in event.get("text", "") for event in events))

    def test_asks_only_when_it_stays(self):
        """처음 꽂은 직후에는 Windows가 드라이버를 찾는 중일 수 있다."""
        answers = [[BARE], [BARE], [], [BARE], [BARE], []]
        self.connect(*[NONE] * 6, BOOTLOADER)
        with mock.patch.object(usbdriver, "find_missing", lambda: answers.pop(0) if answers else []):
            events, result = self.unlock()
        self.assert_result(result, 0)
        self.assertEqual((self.actions(events), self.launches), ([], []))

    def test_only_the_wanted_device(self):
        self.driverless = [usbdriver.UsbDevice(OTHER_SERIAL, "bootloader", 28)]
        self.connect(NONE)
        events, result = self.unlock()
        self.assert_result(result, 1, "device-other-serial")
        self.driverless = [BARE_FASTBOOT]
        events, result = self.unlock()
        self.assert_result(result, 1, "device-not-found")
        self.assertEqual((self.actions(events), self.launches), ([], []))

    def test_serial_in_another_case(self):
        self.driverless = [usbdriver.UsbDevice(SERIAL.lower(), "bootloader", 28)]
        self.appear()
        _, result = self.unlock()
        self.assert_result(result, 0)
        self.assertEqual(self.connections(), [f"{SERIAL} bootloader"])

    def test_refused(self):
        self.connect(NONE)
        with mock.patch.object(winapi, "run_as_admin", side_effect=OSError(0, "", None, winapi.ERROR_CANCELLED)):
            events, result = self.unlock("--code-stdin", "--reboot-after")
        self.assert_result(result, 1, "uac")
        self.assertEqual(self.statuses(result), [("unlock", "skipped"), ("reboot", "skipped")])
        self.assertEqual(self.driver_logs(events), [("verdict", "denied", "error", {})])
        self.assertEqual(self.sent(), [])

    def test_no_answer_to_the_consent(self):
        self.connect(NONE)
        approve, launched = threading.Event(), threading.Event()

        def wait_for_user(*launch):
            approve.wait(20)
            handle = self.launch(*launch)
            launched.set()
            return handle

        with (
            mock.patch.object(driver_connection, "_CONSENT_LIMIT", 0.5),
            mock.patch.object(winapi, "run_as_admin", wait_for_user),
        ):
            events, result = self.unlock()
            approve.set()
            self.assertTrue(launched.wait(20))
        self.assert_result(result, 1, "uac")
        self.assertEqual(self.driver_logs(events), [("verdict", "denied", "error", {})])
        # 늦게 승인해도 아무것도 하지 않는다.
        self.assertEqual(self.launches[0].wait(20), 1)
        self.assertEqual(self.connections(), [])

    def test_failures(self):
        cases = {
            "windows error": ({"error": -536870317}, "0xE0000253"),
            "small error": ({"error": 5}, 5),
            "still not working": ({"problem": 10}, 10),
            "still no driver": ({"problem": 28}, 28),
            "no matching entry": ({"problem": None}, None),
            "helper died": ({"dies": True}, 7),
            "pc must restart": ({"reboot": True}, 3010),
        }
        for name, (scenario, code) in cases.items():
            with self.subTest(name):
                (self.fake / "connected.txt").unlink(missing_ok=True)
                self.play(**scenario)
                self.connect(NONE)
                events, result = self.unlock()
                self.assert_result(result, 1, "driver-failed")
                args = {} if code is None else {"code": code}
                self.assertEqual(result["args"], args)
                key = "failed" if code is None else "failed.code"
                self.assertEqual(self.driver_logs(events)[1:], [("verdict", key, "error", args)])
                self.assertEqual(self.statuses(result), [("unlock", "skipped")])
                self.assertEqual(self.sent(), [])

    def test_connection_that_does_not_finish(self):
        self.play(sleep=20)
        self.connect(NONE)
        with mock.patch.object(driver_connection, "_CONNECT_LIMIT", 0.5):
            events, result = self.unlock()
        self.assert_result(result, 1, "driver-failed")
        self.assertEqual(self.driver_logs(events)[1:], [("verdict", "failed", "error", {})])

    def test_helper_cannot_start(self):
        self.connect(NONE)
        with mock.patch.object(winapi, "run_as_admin", side_effect=OSError(0, "", None, 2)):
            events, result = self.unlock()
        self.assert_result(result, 1, "driver-failed")
        self.assertEqual(self.driver_logs(events), [("verdict", "failed.code", "error", {"code": 2})])

    def test_driver_that_is_lost_again_is_not_asked_twice(self):
        self.connect(NONE)
        with mock.patch.object(usbdriver, "find_missing", lambda: [BARE]):
            events, result = self.unlock()
        self.assert_result(result, 1, "driver-failed")
        self.assertEqual(self.actions(events), [CONSENT])

    def test_time_for_the_consent_is_not_counted(self):
        self.play(sleep=1)
        self.appear()
        with mock.patch.object(driver_connection, "_LEFT_AFTER", 5):
            _, result = self.unlock()
        self.assert_result(result, 0)

    def test_already_admin(self):
        self.appear()
        with mock.patch.object(winapi, "is_admin", lambda: True):
            events, result = self.unlock()
        self.assert_result(result, 0)
        self.assertEqual(self.actions(events), [])
        self.assertEqual([log[1] for log in self.driver_logs(events)], ["found", "ok"])

    def test_without_a_serial(self):
        self.connect(NONE)
        events, result = self.unlock(serial=None)
        self.assert_result(result, 1, "driver-missing")
        self.assertEqual((self.actions(events), self.launches), ([], []))

    def test_json_does_not_wait(self):
        self.connect(NONE)
        argv = ("run", "unlock", f"--serial={SERIAL}", "--yes", "--code-stdin")
        result = self.run_json(*argv)
        self.assert_result(result, 3, "user-action")
        self.assertEqual(result["args"], {"action": CONSENT})
        self.assertEqual(self.statuses(result), [("unlock", "skipped")])
        # 이미 재부팅했으면 3이 아니다.
        self.driverless = []
        self.connect(NONE, adb=([ON], [ON], []))
        self.tools.answers[f"adb -s {SERIAL} reboot bootloader"] = lambda: self.driverless.append(BARE) or ""
        result = self.run_json(*argv, "--reboot-first")
        self.assert_result(result, 1, "driver-missing")
        self.assertEqual(self.statuses(result), [("reboot-first", "done"), ("unlock", "skipped")])
        self.assertEqual(self.launches, [])

    def test_reboot_first(self):
        self.driverless = []
        self.connect(
            lambda: BOOTLOADER if self.is_connected() else NONE, adb=([ON], [ON], [])
        )
        self.tools.answers[f"adb -s {SERIAL} reboot bootloader"] = lambda: self.driverless.append(BARE) or ""
        events, result = self.unlock("--code-stdin", "--reboot-first")
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["reboot-first", "wait", "recheck", "unlock"])

    def test_appears_at_the_last_moment(self):
        """제한 시간이 끝나기 직전에 나타나도 조회를 마저 하고 묻는다."""
        self.appear()
        # 네 번째 조회(1.8초)에 나타나고 다음 조회는 제한 시간 뒤다.
        scans = iter(range(3))
        with (
            mock.patch.object(usbdriver, "find_missing", lambda: self.missing() if next(scans, None) is None else []),
            mock.patch("sonyvolte.fastboot_work._wait_limit", 2),
            mock.patch.object(driver_connection, "_LEFT_AFTER", 5),
            mock.patch("sonyvolte.connection._INTERVAL", 0.6),
        ):
            events, result = self.unlock()
        self.assert_result(result, 0)
        self.assertEqual(self.actions(events), [CONSENT])

    def test_locked_dependencies(self):
        self.connect(NONE)
        with locks.hold(AppFolder(self.app), locks.DEPENDENCIES, "dependencies install"):
            events, result = self.unlock()
        self.assert_result(result, 1, "locked")
        self.assertEqual(self.statuses(result), [("unlock", "skipped")])
        self.assertEqual((self.actions(events), self.driver_logs(events)), ([], []))

    def test_installation_ends_in_time(self):
        self.appear()
        held = contextlib.ExitStack()
        held.enter_context(locks.hold(AppFolder(self.app), locks.DEPENDENCIES, "dependencies install"))
        timer = threading.Timer(0.3, held.close)
        with mock.patch.object(device_command, "_driver_limit", 5), mock.patch("sonyvolte.fastboot_work._wait_limit", 5):
            timer.start()
            _, result = self.unlock()
        timer.join()
        self.assert_result(result, 0)


class FlashingTest(DriverTest):
    def test_other_maker_in_bootloader(self):
        self.driverless = [BARE_FASTBOOT]
        self.appear()
        self.tools.answers[f"fastboot -s {SERIAL} getvar unlocked"] = [LOCKED, Completed(0, "", "unlocked: yes\n")]
        self.messages = []
        events, result = self.unlock("--method=flashing")
        self.assert_result(result, 0)
        self.assertEqual(self.connections(), [f"{SERIAL} fastbootd"])
        self.assertEqual(self.driver_logs(events)[0][3], {"mode": "Fastboot"})

    def test_really_fastboot(self):
        self.driverless = [BARE_FASTBOOT]
        self.appear(FASTBOOTD)
        self.messages = []
        _, result = self.unlock("--method=flashing")
        self.assert_result(result, 1, "device-not-found")
        self.assertEqual(self.connections(), [f"{SERIAL} fastbootd"])
        self.assertEqual(self.sent(), [])


class StopTest(DriverTest):
    def stop_while_asked(self, stop, *options):
        """UAC 창이 떠 있는 동안 stop을 하고, 명령이 끝난 뒤에 승인한다."""
        approve, launched = threading.Event(), threading.Event()

        def wait_for_user(*launch):
            stop()
            approve.wait(20)
            handle = self.launch(*launch)
            launched.set()
            return handle

        self.connect(NONE)
        with mock.patch.object(winapi, "run_as_admin", wait_for_user):
            found = self.unlock("--code-stdin", *options)
            approve.set()
            self.assertTrue(launched.wait(20))
        self.assertEqual(self.launches[-1].wait(20), 1)
        self.assertEqual((self.connections(), self.sent()), ([], []))
        return found

    def test_cancel(self):
        events, result = self.stop_while_asked(lambda: self.cancel())
        self.assert_result(result, 4)
        self.assertEqual(self.driver_logs(events), [])
        self.assertEqual(self.statuses(result), [("unlock", "skipped")])

    def _listen(self, inbox):
        if not getattr(self, "keeps_input", False):
            return super()._listen(inbox)
        self.inbox, self.cancel = inbox, lambda: inbox.receive({"type": "cancel"})
        for message in self.messages:
            inbox.receive(message)

    def test_app_is_gone_while_asked(self):
        self.keeps_input = True
        _, result = self.stop_while_asked(lambda: self.inbox.close(), "--source=wizard")
        self.assert_result(result, 4)

    def test_app_is_gone_before(self):
        self.connect(NONE)
        events, result = self.unlock("--code-stdin", "--source=wizard")
        self.assert_result(result, 4)
        self.assertEqual((self.actions(events), self.launches), ([], []))

    def test_app_is_gone_while_connecting(self):
        self.keeps_input = True
        self.stop_while_connecting(lambda: self.inbox.close(), "--source=wizard")

    def test_cancel_while_connecting(self):
        self.stop_while_connecting(lambda: self.cancel())

    def test_stop_while_a_connection_fails(self):
        """연결하지 못했어도 취소로 끝난다."""
        self.connect(NONE)
        self.play(problem=10, sleep=0.5)
        self.assert_failed_stop(lambda: self.cancel())
        self.keeps_input = True
        self.assert_failed_stop(lambda: self.inbox.close(), "--source=wizard")
        self.play(sleep=20)
        with mock.patch.object(driver_connection, "_CONNECT_LIMIT", 0.7):
            self.assert_failed_stop(lambda: self.inbox.close(), "--source=wizard")

    def assert_failed_stop(self, stop, *options):
        before = len(self.connections())
        thread = self.stop_when_connecting(stop, before)
        events, result = self.unlock("--code-stdin", *options)
        thread.join()
        self.assert_result(result, 4)
        self.assertEqual(self.statuses(result), [("unlock", "skipped")])
        self.assertEqual(self.driver_logs(events)[-1][2], "error")
        self.assertEqual(self.sent(), [])

    def test_cancel_while_a_connection_fails_after_the_reboot(self):
        self.play(problem=10, sleep=0.5)
        self.driverless = []
        self.connect(NONE, adb=([ON], [ON], []))
        self.tools.answers[f"adb -s {SERIAL} reboot bootloader"] = lambda: self.driverless.append(BARE) or ""
        thread = self.stop_when_connecting(lambda: self.cancel())
        _, result = self.reboot("bootloader", "--wait=5")
        thread.join()
        self.assert_result(result, 4)
        self.assertEqual(self.statuses(result), [("reboot", "done"), ("wait", "skipped")])

    def stop_when_connecting(self, stop, before=0):
        def watch():
            until = time.monotonic() + 20
            while len(self.connections()) == before and time.monotonic() < until:
                time.sleep(0.01)
            stop()

        thread = threading.Thread(target=watch)
        thread.start()
        return thread

    def stop_while_connecting(self, stop, *options):
        self.play(sleep=0.5)
        self.appear()
        thread = self.stop_when_connecting(stop)
        events, result = self.unlock("--code-stdin", *options)
        thread.join()
        self.assert_result(result, 4)
        # 연결은 끝까지 하고 언락 명령은 보내지 않는다.
        self.assertTrue(self.is_connected())
        self.assertEqual([log[1] for log in self.driver_logs(events)], ["found", "ok"])
        self.assertEqual(self.sent(), [])


class HoldTest(DriverTest):
    def setUp(self):
        super().setUp()
        self.messages = [MESSAGE, {"type": "hold"}]

    def _listen(self, inbox):
        self.inbox, self.cancel = inbox, lambda: inbox.receive({"type": "cancel"})
        for message in self.messages:
            inbox.receive(message)

    def hold(self, then):
        self.appear()

        def act():
            # 연결을 기다리는 제한 시간보다 오래 미룬다.
            time.sleep(1)
            self.asked_before = len(self.launches)
            then()

        thread = threading.Thread(target=act)
        thread.start()
        events, result = self.unlock()
        thread.join()
        self.assertEqual(self.asked_before, 0)
        return events, result

    def test_asks_after_resume(self):
        events, result = self.hold(lambda: self.inbox.receive({"type": "resume"}))
        self.assert_result(result, 0)
        self.assertEqual(self.actions(events), [CONSENT])

    def test_never_asks_when_the_app_is_gone(self):
        events, result = self.hold(lambda: self.inbox.close())
        self.assert_result(result, 4)
        self.assertEqual(self.actions(events), [])

    def test_hold_while_asked(self):
        """이미 묻고 있었으면 연결까지만 하고 언락을 미룬다."""
        self.messages = [MESSAGE]
        self.appear()

        def launch(*arguments):
            self.inbox.receive({"type": "hold"})
            threading.Timer(1.5, resume).start()
            return self.launch(*arguments)

        def resume():
            self.sent_before = (self.is_connected(), self.sent())
            self.inbox.receive({"type": "resume"})

        with mock.patch.object(winapi, "run_as_admin", launch):
            _, result = self.unlock()
        self.assert_result(result, 0)
        self.assertEqual(self.sent_before, (True, []))


class RebootTest(DriverTest):
    def test_connects_before_the_command(self):
        self.appear()
        events, result = self.reboot()
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["wait", "reboot"])
        self.assertEqual(events[0]["args"], {"mode": "Bootloader"})
        self.assertEqual((events[0]["kind"], events[0]["historyId"]), ("read", result["historyId"]))
        self.assertEqual(self.sent(), [f"fastboot -s {SERIAL} reboot"])
        self.assertEqual(self.statuses(result), [("reboot", "done")])

    def test_refused_before_the_command(self):
        self.connect(NONE)
        with mock.patch.object(winapi, "run_as_admin", side_effect=OSError(0, "", None, winapi.ERROR_CANCELLED)):
            events, result = self.reboot("system", "--wait=5")
        self.assert_result(result, 1, "uac")
        self.assertEqual(self.statuses(result), [("reboot", "skipped"), ("wait", "skipped")])
        self.assertEqual(self.sent(), [])
        self.assertEqual([step["status"] for step in self.read_record(result["historyId"])["steps"]][0], "failed")

    def test_without_a_serial(self):
        self.connect(NONE)
        events, result = self.run_events("device", "reboot", "--to=system", "--yes")
        self.assert_result(result, 1, "driver-missing")
        self.assertEqual(self.launches, [])

    def test_json(self):
        self.connect(NONE)
        result = self.run_json("device", "reboot", "--to=system", f"--serial={SERIAL}", "--yes")
        self.assert_result(result, 3, "user-action")
        self.assertEqual(self.statuses(result), [("reboot", "skipped")])

    def after_the_reboot(self, *options, run=None):
        self.driverless = []
        self.connect(lambda: BOOTLOADER if self.is_connected() else NONE, adb=([ON], [ON], []))
        self.tools.answers[f"adb -s {SERIAL} reboot bootloader"] = lambda: self.driverless.append(BARE) or ""
        return (run or self.reboot)(*options)

    def test_connects_after_the_reboot(self):
        events, result = self.after_the_reboot("bootloader", "--wait=5")
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["reboot", "wait"])
        self.assertEqual([log[1] for log in self.driver_logs(events)], ["found", "ok"])

    def test_no_limit(self):
        self.assert_result(self.after_the_reboot("bootloader", "--wait=0")[1], 0)

    def test_failure_after_the_reboot_is_partial(self):
        refused = mock.patch.object(winapi, "run_as_admin", side_effect=OSError(0, "", None, winapi.ERROR_CANCELLED))
        with refused:
            _, result = self.after_the_reboot("bootloader", "--wait=5")
        self.assert_result(result, 2, "uac")
        self.assertEqual(self.statuses(result), [("reboot", "done"), ("wait", "failed")])
        with refused:
            code, _ = self.after_the_reboot(
                *("device", "reboot", "--to=bootloader", f"--serial={SERIAL}", "--yes", "--wait=5"), run=self.run_text
            )
        self.assertEqual(code, 2)
        self.assertIn("관리자 권한 승인 대기 중", self.stderr)
        self.assertIn("재부팅했지만 기기에 드라이버를 연결하지 못했습니다.", self.stderr)

        self.play(problem=10)
        _, result = self.after_the_reboot("bootloader", "--wait=5")
        self.assert_result(result, 2, "driver-failed")
        self.assertEqual(result["args"], {"code": 10})

    def test_json_after_the_reboot(self):
        argv = ("device", "reboot", "--to=bootloader", f"--serial={SERIAL}", "--yes", "--wait=5")
        result = self.after_the_reboot(*argv, run=self.run_json)
        self.assert_result(result, 2, "driver-missing")

    def test_locked_after_the_reboot(self):
        with locks.hold(AppFolder(self.app), locks.DEPENDENCIES, "dependencies install"):
            _, result = self.after_the_reboot("bootloader", "--wait=0.5")
        self.assert_result(result, 2, "locked")


class FlashTest(DriverTest):
    def test_connects_and_flashes(self):
        image = self.app / "boot.img"
        image.write_bytes(b"ANDROID!" + b"\0" * 4088)
        digest = hashlib.sha256(image.read_bytes()).hexdigest()
        self.driverless = [BARE_FASTBOOT]
        self.appear(FASTBOOTD)
        size = Completed(0, "", "partition-size:boot_a: 0x10000\n")
        self.tools.answers[f"fastboot -s {SERIAL} getvar partition-size:boot_a"] = size
        call = f"fastboot -s {SERIAL} flash boot_a"
        run = self.tools.run

        def flash(executable, arguments, timeout):
            # 기록하는 동안 붙잡은 파일의 경로는 실행할 때마다 다르다.
            return Completed(0, OKAY, "") if " ".join([executable.stem, *arguments]).startswith(call) else run(
                executable, arguments, timeout
            )

        with mock.patch.object(self.tools, "run", flash):
            events, result = self.run_events(
                *("run", "flash", f"--serial={SERIAL}", "--yes", "--partition=boot", "--slots=a"),
                *(f"--file={image}", f"--expect-sha256={digest}"),
            )
        self.assert_result(result, 0)
        self.assertEqual(self.actions(events), [CONSENT])
        self.assertEqual(self.steps(events)[:2], ["wait", "recheck"])


class NeverAsksTest(DriverTest):
    """조회, 계획과 이미 그 모드인 기기에 바로 기록하는 명령은 묻지도 연결하지도 않는다."""

    def tearDown(self):
        self.assertEqual(self.launches, [])
        self.assertFalse(any("getvar" in call for call in self.tools.calls))

    def test_list(self):
        self.driverless = [BARE, usbdriver.UsbDevice(OTHER_SERIAL, "fastbootd", 28)]
        self.connect(NONE)
        found = self.run_json("devices", "list")["data"]["devices"]
        self.assertEqual(
            [(item["serial"], item["mode"], item["state"], item["modelCode"]) for item in found],
            [(SERIAL, "bootloader", "no-driver", None), (OTHER_SERIAL, "fastbootd", "no-driver", None)],
        )

    def test_device_that_a_tool_already_shows(self):
        self.connect(NONE, adb=([(SERIAL, "unauthorized")],))
        found = self.run_json("devices", "list")["data"]["devices"]
        self.assertEqual([item["state"] for item in found], ["unauthorized"])

    def test_unreadable_devices(self):
        self.connect(NONE)
        with mock.patch.object(usbdriver, "find_missing", side_effect=OSError(5)):
            self.assertEqual(self.run_json("devices", "list")["data"]["devices"], [])

    def test_wait(self):
        self.connect(NONE)
        events, result = self.run_events("devices", "wait", "--mode=bootloader")
        self.assertEqual((result["exitCode"], result["data"]["device"]["state"]), (0, "no-driver"))
        events, result = self.run_events("devices", "wait", "--mode=adb,fastbootd", "--fail-on-other-mode")
        self.assertEqual((result["reason"], result["data"]["otherMode"]), ("device-other-mode", "bootloader"))
        self.assertEqual(self.actions(events), [])

    def test_plans(self):
        self.connect(NONE)
        for argv in (("run", "unlock"), ("run", "lock"), ("device", "reboot", "--to=system")):
            with self.subTest(argv):
                result = self.run_json("plan", *argv)
                self.assert_result(result, 0)
                self.assertEqual(result["data"]["targets"][0]["state"], "no-driver")
        self.assert_result(self.run_json("plan", "bootloader", "unlock"), 1, "driver-missing")
        self.driverless = [BARE_FASTBOOT]
        self.assert_result(self.run_json("plan", "run", "unlock"), 1, "device-other-mode")
        self.assert_result(self.run_json("plan", "run", "unlock", "--method=flashing"), 0)

    def test_commands_that_do_not_connect(self):
        self.connect(NONE)
        for argv in (("bootloader", "lock", "--allow-unverified"), ("bootloader", "unlock", "--code-stdin")):
            with self.subTest(argv):
                events, result = self.run_events(*argv, f"--serial={SERIAL}", "--yes")
                self.assert_result(result, 1, "driver-missing")
                self.assertEqual(self.actions(events), [])
        code, _ = self.run_text("bootloader", "lock", "--allow-unverified", "--yes")
        self.assertEqual(code, 1)
        self.assertIn("기기에 드라이버가 없어 실행하지 않았습니다.", self.stderr)

    def test_reasons(self):
        for driverless, adb, reason in (
            ([BARE], [], "driver-missing"),
            ([BARE_FASTBOOT], [], "device-other-mode"),
            ([BARE, usbdriver.UsbDevice(OTHER_SERIAL, "fastbootd", 28)], [], "device-other-mode"),
            ([BARE], [(OTHER_SERIAL, "offline")], "driver-missing"),
            ([BARE], [(OTHER_SERIAL, "unauthorized")], "unauthorized"),
        ):
            with self.subTest(reason, adb=adb):
                self.driverless = driverless
                self.connect(NONE, adb=(adb,))
                self.assert_result(self.run_json("plan", "bootloader", "lock"), 1, reason)

    def test_other_devices_count(self):
        """대상을 정하지 않았으면 드라이버가 없는 기기도 한 대로 센다."""
        self.connect(NONE, adb=([(OTHER_SERIAL, "device")],))
        self.assert_result(self.run_json("plan", "run", "lock"), 5, "device-multiple")


class MessageTest(DriverTest):
    def test_terminal(self):
        self.connect(NONE)
        argv = ("run", "lock", f"--serial={SERIAL}", "--allow-unverified", "--yes")
        with mock.patch.object(winapi, "run_as_admin", side_effect=OSError(0, "", None, winapi.ERROR_CANCELLED)):
            self.assertEqual(self.run_text(*argv)[0], 1)
        self.assertIn("UAC 창에서 예를 선택해 주세요.", self.stderr)
        self.assertIn("관리자 권한 승인이 필요해 실행하지 않았습니다.", self.stderr)
        self.play(problem=10)
        self.assertEqual(self.run_text(*argv)[0], 1)
        self.assertIn("드라이버 연결 실패 (10)", self.stderr)
        self.assertIn("기기에 드라이버를 연결하지 못했습니다.", self.stderr)


class HelperTest(unittest.TestCase):
    """관리자 권한으로 실행하는 쪽."""

    def test_answers(self):
        task = {"task": elevation.CONNECT_DRIVER, "serial": SERIAL, "mode": "bootloader"}
        with mock.patch.object(usbdriver, "connect", return_value=usbdriver.Result(0, True)) as connect:
            self.assertEqual(elevation._perform(task, print), {"deviceProblem": 0, "needsReboot": True})
        connect.assert_called_once_with(SERIAL, "bootloader")
        with mock.patch.object(usbdriver, "connect", side_effect=OSError(0, "", None, -536870317)):
            self.assertEqual(elevation._perform(task, print), {"code": 0xE0000253})


class UsbTest(unittest.TestCase):
    """장치 목록만 가짜로 두고 고르는 규칙을 본다."""

    def find(self, *found):
        return mock.patch.multiple(
            usbdriver,
            _usb_devices=lambda: contextlib.nullcontext(1),
            _find=lambda _: iter([(device, object()) for device in found]),
            _choose_driver=mock.DEFAULT,
            _install=mock.DEFAULT,
        )

    def test_only_missing_drivers(self):
        working = usbdriver.UsbDevice(OTHER_SERIAL, "bootloader", 0)
        with self.find(BARE, working, usbdriver.UsbDevice("X", "fastbootd", None)):
            self.assertEqual(usbdriver.find_missing(), [BARE])

    def test_connect(self):
        other = usbdriver.UsbDevice(OTHER_SERIAL, "bootloader", 28)
        with self.find(other, BARE) as fakes:
            fakes["_install"].return_value = usbdriver.Result(0)
            self.assertTrue(usbdriver.connect(SERIAL.lower(), "bootloader").is_connected)
            self.assertEqual(fakes["_install"].call_count, 1)
            # 모드가 다르거나 없는 기기에는 연결하지 않는다.
            self.assertEqual(usbdriver.connect(SERIAL, "fastbootd"), usbdriver.Result(None))
            self.assertEqual(usbdriver.connect("NONE", "bootloader"), usbdriver.Result(None))
            fakes["_choose_driver"].return_value = None
            self.assertEqual(usbdriver.connect(SERIAL, "bootloader"), usbdriver.Result(None))
            self.assertEqual(fakes["_install"].call_count, 1)

    def test_device_with_a_driver_is_left_alone(self):
        for problem in (0, 10, None):
            with self.subTest(problem), self.find(usbdriver.UsbDevice(SERIAL, "bootloader", problem)) as fakes:
                self.assertEqual(usbdriver.connect(SERIAL, "bootloader"), usbdriver.Result(problem))
                fakes["_choose_driver"].assert_not_called()

    def test_serial(self):
        for instance, serial in {
            f"USB\\VID_0FCE&PID_0DDE\\{SERIAL}": SERIAL,
            "USB\\VID_0FCE&PID_0DDE\\6&1a2b3c&0&4": None,
            "": None,
        }.items():
            self.assertEqual(usbdriver.serial_in(instance), serial)

    def test_reads_this_pc(self):
        """장치를 바꾸지 않고 목록만 읽는다."""
        self.assertIsInstance(usbdriver.find_missing(), list)


class ControlTest(unittest.TestCase):
    def test_time_left(self):
        control = Control(0.2)
        with control.paused(at_least=5):
            time.sleep(0.3)
            control.check()
        self.assertGreater(control.remaining(), 4)
        with control.paused():
            pass
        self.assertGreater(control.remaining(), 4)
        unlimited = Control()
        with unlimited.paused(at_least=5):
            pass
        self.assertIsNone(unlimited.remaining())


if __name__ == "__main__":
    unittest.main()
