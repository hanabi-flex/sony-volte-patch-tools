"""run efs, efs upload과 모뎀 데이터 백업. 실제 기기 대신 예시 출력만 쓴다."""

import dataclasses
import json
import sys
import threading
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from efs_support import (
    BACK,
    GONE,
    MARK4,
    MDM,
    NOT_FOUND,
    ON,
    OTHER_PORT,
    PORT,
    RESET,
    SETTING,
    STANDARD,
    SU_ID,
    DeviceTest,
    digest,
)
from support import CACHE_COMMIT, OTHER_SERIAL, SERIAL, adb_devices, failed

from sonyvolte import backup, diag, files, process, upload, winapi
from sonyvolte.control import Control
from sonyvolte.history import STEP_ROUND, serial_hash
from sonyvolte.process import Completed, ToolTimeout

EXIT_CODE = "common.log.verdict.exitcode"
PARTITIONS = ("fsc", "fsg", "modemst1", "modemst2")
CONTENTS = {name: f"{name}\xff\r\n\0" * 400 for name in PARTITIONS}
OPTIONS = ("-o", "/", "-v", "--verify")
UPLOADED = "Upload /nv/item_files/ims/error_table\nDone\n"
DIFFERENT = "File '/nv/item_files/ims/a' differs after upload. Expected 1 bytes, read 2 bytes, first difference at 1"


def size_call(name):
    return f'adb -s {SERIAL} shell su -c "blockdev --getsize64 /dev/block/by-name/{name}"'


def sha_call(name):
    return f'adb -s {SERIAL} shell su -c "sha256sum /dev/block/by-name/{name}"'


def cat_call(name):
    return f'adb -s {SERIAL} exec-out su -c "cat /dev/block/by-name/{name}"'


class EfsTest(DeviceTest):
    def setUp(self):
        super().setUp()
        self.files["SKT/sim1/nv/item_files/ims/a"] = b"a"
        self.write_cache()
        for name, content in CONTENTS.items():
            self.tools.answers[size_call(name)] = f"{len(content)}\n"
            self.tools.answers[sha_call(name)] = f"{digest(content)}  /dev/block/by-name/{name}\n"
            self.tools.answers[cat_call(name)] = content
        # SIM마다 올릴 때의 답. 모자라면 마지막 답을 되풀이한다.
        self.uploads = {1: [UPLOADED], 2: [UPLOADED]}
        self.uploaded = []
        self.used_ports = []
        self.trees = {}
        run = self.tools.run

        def run_tool(executable, arguments, timeout):
            if executable.stem != "EfsTools":
                return run(executable, arguments, timeout)
            self.assertEqual((arguments[:2], arguments[3:]), (("uploadDirectory", "-i"), OPTIONS + self.port_options()))
            self.used_ports.append(self.port_options()[1:])
            folder = Path(arguments[2])
            slot = int(folder.name[-1])
            self.uploaded.append(slot)
            self.tools.calls.append(f"EfsTools uploadDirectory sim{slot}")
            self.trees[slot] = {
                path.relative_to(folder).as_posix(): path.read_bytes() for path in folder.rglob("*") if path.is_file()
            }
            answers = self.uploads[slot]
            answer = answers.pop(0) if len(answers) > 1 else answers[0]
            if callable(answer):
                answer = answer()
            if isinstance(answer, Exception):
                raise answer
            return answer if isinstance(answer, Completed) else Completed(0, answer, "")

        self.tools.run = run_tool

    def port_options(self):
        """엔진이 고른 포트를 EfsTools에 넘긴다."""
        name = diag.find_ports().name
        return ("--serialPort", name) if name else ()

    def run_efs(self, *options, sims=("--sim1=SKT", "--sim2=KT")):
        self.uploaded.clear()
        return self.run_events("run", "efs", f"--serial={SERIAL}", f"--commit={CACHE_COMMIT}", "--yes", *sims, *options)

    def sims(self, result):
        return [(sim["carrier"], sim["status"]) for sim in result["data"]["sims"]]

    def backups(self):
        folder = self.app / "data" / "backup"
        return sorted(folder.iterdir()) if folder.is_dir() else []

    def work(self):
        folder = self.app / "data" / "work"
        return list(folder.iterdir()) if folder.is_dir() else []


class RunEfsTest(EfsTest):
    def test_everything(self):
        self.tools.answers[SETTING] = "1\n"
        events, result = self.run_efs("--wait-root=5")
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["recheck", "root", "backup", "open", "sim1", "sim2", "close"])
        self.assertEqual(self.uploaded, [1, 2])
        self.assertEqual({status for _, status in self.steps(events, "end")}, {"done"})
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "done")])
        data = result["data"]
        self.assertEqual((data["variant"], data["diagReset"], data["connectionLost"]), ("standard", "reset", False))
        self.assertEqual(self.statuses(result), [("sim1", "done"), ("sim2", "done")])
        self.assertEqual(self.sent()[0], STANDARD)
        self.assertEqual(self.sent()[-1], RESET)
        self.assertEqual(self.keys(events)[-1], "common.efs.backup.log.location")
        commands = [event["text"] for event in events if event.get("line") == "command"]
        self.assertIn('EfsTools uploadDirectory -i "SKT/sim1" -o / -v --verify', commands)
        self.assertEqual(self.work(), [])

        record = self.read_record(result["historyId"])
        self.assertEqual(record["inputs"]["sim1"], "SKT/sim1/")
        self.assertEqual(record["inputs"]["source"], "Xperia_KR_EFS_REPO · 261111-1425 · aaaaaaa")
        self.assertEqual((record["diagReset"], record["backup"]["state"]), ("reset", "saved"))
        self.assertNotIn("rounds", {**record["inputs"], **record["uploads"][0]})
        self.assertNotIn(SERIAL, json.dumps(record))

    def test_one_sim_with_an_open_port(self):
        self.ports = [PORT]
        events, result = self.run_efs("--no-backup", sims=("--sim2=LGU",))
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["recheck", "sim2", "close"])
        self.assertEqual(self.sims(result), [(None, "skipped"), ("LGU", "done")])
        self.assertEqual(result["data"]["backup"], {"state": "off", "path": None, "files": []})
        self.assertEqual((result["data"]["variant"], result["data"]["diagReset"]), (None, "unchanged"))
        self.assertEqual(self.sent(), ["EfsTools uploadDirectory sim2"])

    def test_options_change_only_the_copy(self):
        _, result = self.run_efs("--no-backup", "--bandset=global", "--fixed=1,2")
        self.assert_result(result, 0)
        self.assertEqual(
            self.trees[1],
            {
                "nv/item_files/ims/a": b"a",
                "policyman/band_set_01.xml": b"global",
                "nv/item_files/mcfg/mcfg_autoselect_by_uim": b"",
            },
        )
        self.assertEqual(
            self.trees[2],
            {
                "policyman/band_set_01.xml": b"global",
                "nv/item_files/mcfg/mcfg_autoselect_by_uim_Subscription01": b"",
            },
        )
        original = self.cache / CACHE_COMMIT / "files" / "KT/sim2/policyman/band_set_01.xml"
        self.assertEqual(original.read_bytes(), b"kt")

    def test_recheck(self):
        path = self.cache / CACHE_COMMIT / "files" / "SKT" / "sim1" / "nv" / "item_files" / "ims" / "a"
        path.write_bytes(b"b")
        _, result = self.run_efs()
        self.assert_result(result, 1, "recheck")
        self.assertEqual(result["data"]["mismatch"], "file")
        self.assertEqual(self.sims(result), [("SKT", "waiting"), ("KT", "waiting")])
        self.assertIsNone(result["data"]["backup"])
        path.write_bytes(b"a")
        _, result = self.run_events("run", "efs", "--yes", "--sim1=SKT", f"--commit={'b' * 40}")
        self.assertEqual((result["reason"], result["data"]["mismatch"]), ("recheck", "commit"))
        self.tools.answers["adb devices -l"] = adb_devices((OTHER_SERIAL, "device"))
        _, result = self.run_efs()
        self.assertEqual((result["reason"], result["data"]["mismatch"]), ("recheck", "serial"))
        self.assertEqual(self.sent(), [])

    def test_missing_tool_or_folder(self):
        with mock.patch.object(upload.files, "copy", side_effect=OSError):
            self.assert_result(self.run_efs()[1], 1, "save-failed")
        (self.app / "util" / "EfsTools" / "EfsTools.exe").unlink()
        self.assert_result(self.run_efs()[1], 1, "tool-missing")
        self.assertEqual((self.sent(), self.backups(), self.work()), ([], [], []))

    def test_never_open(self):
        _, result = self.run_efs("--open-diag=never")
        self.assert_result(result, 1, "diag-not-found")
        self.assertIsNone(result["data"]["backup"])
        self.assertEqual((self.sent(), self.backups()), ([], []))

    def test_port_is_not_found(self):
        self.tools.answers |= {STANDARD: "", SETTING: "1\n"}
        events, result = self.run_efs("--diag-timeout=1")
        self.assert_result(result, 1, "diag-not-found")
        self.assertEqual(self.steps(events, "end")[-2:], [("open", "failed"), ("close", "done")])
        self.assertEqual(self.sims(result), [("SKT", "waiting"), ("KT", "waiting")])
        self.assertEqual(self.uploaded, [])
        steps = self.read_record(result["historyId"])["steps"]
        self.assertEqual([step["id"] for step in steps if step["status"] == "skipped"], ["sim1", "sim2"])

    def test_neither_the_port_nor_adb_returns(self):
        """USB 연결 모드를 바꾸라고 알리고, 끊긴 것은 언루팅 전에 경고할 수 있게 남긴다."""

        def leave():
            self.tools.answers["adb devices -l"] = GONE
            return ""

        self.tools.answers[STANDARD] = leave
        events, result = self.run_efs("--no-backup", "--diag-timeout=0.1")
        self.assert_result(result, 1, "diag-not-found")
        self.assertTrue(result["data"]["connectionLost"])
        self.assertEqual(self.steps(events, "end")[1:], [("open", "failed"), ("close", "unknown")])
        found = self.run_json("history", "efs-status", f"--serial={SERIAL}")["data"]["record"]
        self.assertEqual(found["reason"], "disconnected")

    def test_mark4(self):
        self.use_mark4()
        self.tools.answers[STANDARD] = ""
        _, result = self.run_efs("--no-backup")
        self.assert_result(result, 0)
        self.assertEqual(result["data"]["variant"], "mark4")
        self.assertIn(MARK4, self.sent())

    def test_device_does_not_return_after_opening(self):
        def answer():
            self.open_port()
            self.tools.answers["adb devices -l"] = GONE
            return ""

        self.tools.answers[STANDARD] = answer
        events, result = self.run_efs("--no-backup")
        self.assert_result(result, 1, "device-lost")
        self.assertTrue(result["data"]["connectionLost"])
        self.assertEqual(result["data"]["diagReset"], "unknown")
        self.assertEqual(self.steps(events, "end")[1:], [("open", "unknown"), ("close", "unknown")])
        found = self.run_json("history", "efs-status", f"--serial={SERIAL}")["data"]["record"]
        self.assertEqual(found["reason"], "disconnected")

    def test_failures(self):
        verified = Completed(1, "Error on verify file '/nv/item_files/ims/a'. Timeout\n", "")
        # 이전 EfsTools는 모르는 인수를 받으면 도움말만 내고 0으로 끝난다.
        old = "EfsTools 0.14.0.14\n\nERROR(S):\n  Option 'verify' is unknown.\n\n  -i, --inComputerPath    Required.\n"
        cases = (
            (Completed(1, "Critical error. Serial port is not open\n", ""), "command-failed", "failed", EXIT_CODE),
            (verified, "command-failed", "failed", EXIT_CODE),
            (failed("bad", 3), "diag-open-failed", "failed", EXIT_CODE),
            ("Error: Can't open port COM5\n", "output-error", "failed", "efs.upload.log.outputerror"),
            (old, "output-error", "failed", "efs.upload.log.outputerror"),
            (Completed(2, "Error on upload file 'x'. y\n", ""), "output-error", "failed", "efs.upload.log.outputerror"),
            (ToolTimeout(), "timeout", "unknown", "common.log.verdict.timeout"),
        )
        for answer, reason, status, verdict in cases:
            with self.subTest(answer):
                self.uploads = {1: [answer], 2: [UPLOADED]}
                events, result = self.run_efs("--no-backup")
                self.assert_result(result, 1, reason)
                self.assertEqual(self.sims(result), [("SKT", status), ("KT", "waiting")])
                self.assertEqual(self.uploaded, [1])
                items = [(item["status"], item["reason"]) for item in result["items"]]
                self.assertEqual(items, [(status, reason), ("skipped", None)])
                self.assertIn(verdict, self.keys(events, "verdict"))
                self.assertEqual(self.steps(events)[-1], "close")
                self.uploads = {1: [UPLOADED], 2: [answer]}
                _, result = self.run_efs("--no-backup")
                self.assert_result(result, 2, reason)
                self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", status)])
                self.assertEqual([item["reason"] for item in result["items"]], [None, reason])

    def test_port_is_not_opened(self):
        """올리다 실패한 것과 이유가 다르다. 원문은 로그에 남긴다."""
        line = "Critical error. Unknown error 0xAA: COM5"
        self.uploads[1] = [Completed(3, f"{line}\n", "")]
        events, result = self.run_efs("--no-backup")
        self.assert_result(result, 1, "diag-open-failed")
        self.assertEqual((result["args"], result["data"]["connectionLost"]), ({}, False))
        self.assertEqual([event["level"] for event in events if event.get("text") == line], ["error"])
        [code] = [event["args"]["code"] for event in events if event.get("key") == "common.log.exitcode"]
        self.assertEqual(code, 3)
        record = self.read_record(result["historyId"])
        self.assertEqual((record["outcome"], record["error"]["stepId"]), ("failed", "sim1"))
        code, _ = self.run_text("run", "efs", "--sim1=SKT", f"--commit={CACHE_COMMIT}", "--no-backup", "--yes")
        self.assertEqual(code, 1)
        self.assertIn("진단 포트를 열지 못해", self.stderr)

    def test_busy_port_that_opens_later(self):
        """EfsTools가 포트를 다시 열고 있다고 알린 줄은 오류가 아니다."""
        line = "Serial port 'COM4' is busy. Trying again for up to 10 seconds ..."
        self.uploads[1] = [f"{line}\n{UPLOADED}"]
        events, result = self.run_efs("--no-backup")
        self.assert_result(result, 0)
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "done")])
        self.assertEqual([event["level"] for event in events if event.get("text") == line], ["normal"])

    def test_port_that_opens_on_another_try(self):
        """드라이버를 막 설치한 포트는 여는 것이 거부될 수 있다. 보낸 것이 없으므로 같은 SIM을 다시 올린다."""
        denied = Completed(3, "Critical error. Access Denied: COM5\n", "")
        self.uploads[1] = [denied, denied, UPLOADED]
        with mock.patch.object(upload, "_OPEN_LIMIT", 30):
            events, result = self.run_efs("--no-backup")
        self.assert_result(result, 0)
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "done")])
        self.assertEqual(self.uploaded, [1, 1, 1, 2])
        self.assertEqual(self.steps(events).count("sim1"), 1)

    def test_port_is_lost_before_another_try(self):
        def deny():
            self.ports = []
            return Completed(3, "Critical error. Access Denied: COM5\n", "")

        self.uploads[1] = [deny]
        with mock.patch.object(upload, "_OPEN_LIMIT", 30):
            _, result = self.run_efs("--no-backup")
        self.assert_result(result, 1, "device-lost")
        self.assertEqual(self.uploaded, [1])

    def test_stop_before_another_try(self):
        def deny():
            self.cancel()
            return Completed(3, "Critical error. Access Denied: COM5\n", "")

        self.uploads[1] = [deny]
        with mock.patch.object(upload, "_OPEN_LIMIT", 30):
            _, result = self.run_efs("--no-backup")
        self.assert_result(result, 1, "diag-open-failed")
        self.assertEqual(self.uploaded, [1])

    def test_different_files(self):
        """모뎀이 바로 바꾸는 파일이 있어 다시 읽은 내용이 달라도 완료다. 로그와 기록에만 남긴다."""
        self.uploads[1] = [Completed(2, f"{UPLOADED}{DIFFERENT}\n", "")]
        events, result = self.run_efs("--no-backup")
        self.assert_result(result, 0)
        self.assertEqual((self.sims(result), self.uploaded), ([("SKT", "done"), ("KT", "done")], [1, 2]))
        self.assertEqual(result["warnings"], [])
        record = self.read_record(result["historyId"])
        for entries in ([event for event in events if event["type"] == "log"], record["log"]):
            levels = {entry.get("text") or entry["key"]: entry["level"] for entry in entries}
            self.assertEqual((levels[DIFFERENT], levels["efs.upload.log.different"]), ("warning", "warning"))
            self.assertNotIn("error", levels.values())
            codes = [entry["args"]["code"] for entry in entries if entry.get("key") == "common.log.exitcode"]
            self.assertEqual(codes, [2, 0])
        text = self.run_text("history", "show", record["id"])[1]
        self.assertNotIn(DIFFERENT, text)
        _, exported = self.run_text("history", "export", record["id"], "--output", str(self.app / "log.txt"))
        self.assertIn(DIFFERENT, (self.app / "log.txt").read_text(encoding="utf-8"), exported)

    def test_nv_warnings(self):
        line = "NV item 14 was not written. Error in the answer"
        self.uploads[1] = [f"{UPLOADED}{line}\n"]
        events, result = self.run_efs("--no-backup")
        self.assert_result(result, 0)
        self.assertEqual([event["level"] for event in events if event.get("text") == line], ["warning"])
        self.assertNotIn("efs.upload.log.different", self.keys(events))

    def test_error_is_kept_after_the_reset(self):
        self.uploads[1] = [Completed(3, "Upload failed\n", "")]
        for setting in ("0\n", failed("bad")):
            with self.subTest(setting):
                self.tools.answers[SETTING] = setting
                events, result = self.run_efs("--no-backup")
                self.assertEqual(self.steps(events)[-1], "close")
                error = self.read_record(result["historyId"])["error"]
                self.assertEqual((error["stepId"], error["output"]), ("sim1", ["Upload failed"]))
                self.assertIn("uploadDirectory", error["command"])

    def test_disconnected_tool_does_not_finish(self):
        """제한 시간을 넘긴 것이 연결이 끊겨서이면 언루팅 전에 경고할 수 있게 남긴다."""

        def unplug():
            self.ports = []
            raise ToolTimeout

        self.uploads[1] = [unplug]
        _, result = self.run_efs("--no-backup")
        self.assert_result(result, 1, "timeout")
        self.assertTrue(result["data"]["connectionLost"])
        found = self.run_json("history", "efs-status", f"--serial={SERIAL}")["data"]["record"]
        self.assertEqual(found["reason"], "disconnected")

    def test_cancel_before_the_first_upload(self):
        """아무것도 올리지 않았으면 완료가 아니라 취소다."""
        self.ports = [PORT]
        find = upload.find_efs_tools
        calls = []

        def cancel(context):
            calls.append(context)
            if len(calls) == 2:
                self.cancel()
            return find(context)

        with mock.patch.object(upload, "find_efs_tools", cancel):
            _, result = self.run_efs("--no-backup")
        self.assert_result(result, 4)
        self.assertEqual(self.sims(result), [("SKT", "waiting"), ("KT", "waiting")])
        self.assertEqual((self.uploaded, self.read_record(result["historyId"])["outcome"]), ([], "cancelled"))

    def test_connection_is_lost(self):
        def unplug():
            self.ports = []
            self.tools.answers["adb devices -l"] = GONE
            return UPLOADED

        def close_port():
            self.ports = []
            return UPLOADED

        def close_adb():
            self.tools.answers["adb devices -l"] = GONE
            return UPLOADED

        def fail_to_open():
            unplug()
            return Completed(3, "Critical error. Port not found\n", "")

        for answer in (unplug, close_port, close_adb, fail_to_open):
            with self.subTest(answer.__name__):
                self.tools.answers["adb devices -l"] = ON
                self.ports = []
                self.uploads[1] = [answer]
                _, result = self.run_efs("--no-backup")
                self.assert_result(result, 1, "device-lost")
                self.assertEqual(self.sims(result)[0], ("SKT", "unknown"))
                self.assertTrue(result["data"]["connectionLost"])

    def test_disconnected_while_resetting(self):
        """업로드는 마쳤으므로 종료 코드는 그대로이고 끊긴 것만 알린다."""

        def leave(answer):
            self.tools.answers["adb devices -l"] = GONE
            return answer

        for answer in ("", NOT_FOUND):
            with self.subTest(answer):
                self.tools.answers |= {
                    "adb devices -l": ON,
                    SETTING: "1\n",
                    RESET: lambda answer=answer: leave(answer),
                }
                _, result = self.run_efs("--no-backup")
                self.assert_result(result, 0)
                self.assertEqual((result["data"]["connectionLost"], result["data"]["diagReset"]), (True, "failed"))

    def test_short_disconnection(self):
        """포트를 열 때 잠깐 끊겼다 돌아온 것은 연결 끊김이 아니다."""

        def blink():
            self.tools.answers["adb devices -l"] = list(BACK)
            self.tools.answers[STANDARD] = NOT_FOUND
            return NOT_FOUND

        def open_port():
            self.tools.answers["adb devices -l"] = list(BACK)
            return self.open_port()

        self.tools.answers[STANDARD] = open_port
        _, result = self.run_efs("--no-backup")
        self.assert_result(result, 0)
        self.assertFalse(result["data"]["connectionLost"])
        self.use_mark4()
        self.ports = []
        self.uploads[1] = [failed("bad")]
        self.tools.answers |= {"adb devices -l": ON, STANDARD: blink}
        _, result = self.run_efs("--no-backup")
        self.assert_result(result, 1, "command-failed")
        self.assertFalse(result["data"]["connectionLost"])
        self.assertIsNone(self.run_json("history", "efs-status", f"--serial={SERIAL}")["data"]["record"])

    def test_disconnected_at_the_root_check(self):
        """이미 열린 포트에서는 되돌릴 때 루트를 처음 확인한다."""

        def leave(devices):
            self.tools.answers["adb devices -l"] = devices
            self.tools.answers[SU_ID] = "uid=0(root) gid=0(root)"
            return NOT_FOUND

        for devices, reset, is_lost in ((list(BACK), "reset", False), (GONE, "failed", True)):
            with self.subTest(reset):
                self.ports = [PORT]
                self.tools.answers |= {
                    "adb devices -l": ON,
                    SETTING: "1\n",
                    SU_ID: lambda devices=devices: leave(devices),
                }
                _, result = self.run_efs("--no-backup")
                self.assert_result(result, 0)
                self.assertEqual((result["data"]["diagReset"], result["data"]["connectionLost"]), (reset, is_lost))

    def test_first_step_is_not_saved(self):
        """시작을 남기지 못한 단계는 하지 않은 것이다."""
        write = files.write_json
        failures = []

        def fail_once(path, value, *more, **options):
            steps = value.get("steps") if isinstance(value, dict) else None
            if steps and steps[-1]["kind"] == "write" and not failures:
                failures.append(path)
                raise PermissionError
            return write(path, value, *more, **options)

        self.ports = [PORT]
        history = ("--source=wizard", "--task=efs", "--no-backup")
        with mock.patch.object(files, "write_json", fail_once):
            _, result = self.run_efs("--history=new", *history)
        self.assert_result(result, 1, "history-unwritable")
        record = self.read_record(result["historyId"])
        self.assertEqual(([step["id"] for step in record["steps"]], record["uploads"]), (["recheck"], []))
        self.assertEqual(self.uploaded, [])
        # 올린 적이 없는 SIM은 빼고 이어 할 수 있다.
        _, result = self.run_efs(f"--history={result['historyId']}", *history, sims=("--sim2=KT",))
        self.assert_result(result, 0)

    def test_only_other_chips(self):
        """끝까지 모뎀의 포트가 없으면 있는 포트로 올리고, 다음 SIM에서는 다시 기다리지 않는다."""
        self.ports = [MDM]
        waits = []

        def wait(control, seconds):
            waits.append(seconds)

        clock = SimpleNamespace(monotonic=lambda: float(len(waits)))
        with (
            mock.patch.object(diag, "time", clock),
            mock.patch.object(diag, "_MODEM_LIMIT", 3),
            mock.patch.object(Control, "wait", wait),
        ):
            _, result = self.run_efs("--no-backup")
        self.assert_result(result, 0)
        self.assertEqual(self.uploaded, [1, 2])
        self.assertEqual(self.used_ports, [("COM3",), ("COM3",)])
        self.assertEqual(waits.count(diag._MODEM_INTERVAL), 3)

    def test_port_without_a_name(self):
        """포트의 이름을 읽지 못하면 EfsTools가 찾게 둔다."""
        self.ports = [dataclasses.replace(PORT, name=None)]
        _, result = self.run_efs("--no-backup")
        self.assert_result(result, 0)
        self.assertEqual(self.used_ports, [(), ()])

    def test_stop_while_waiting_for_the_modem_port(self):
        """아직 아무것도 보내지 않았으므로 기다리는 동안 중지하면 올리지 않는다."""
        self.ports = [MDM]
        find = diag.ModemPortFinder.find

        def stop(finder, control):
            threading.Timer(0.1, self.cancel).start()
            return find(finder, control)

        with mock.patch.object(diag, "_MODEM_LIMIT", 30), mock.patch.object(diag.ModemPortFinder, "find", stop):
            _, result = self.run_efs("--no-backup")
        self.assert_result(result, 4)
        self.assertEqual(self.sims(result), [("SKT", "waiting"), ("KT", "waiting")])
        self.assertEqual(self.uploaded, [])

    def test_waits_for_the_modem_port(self):
        """포트가 이미 보여도 모뎀이 아닌 칩의 포트뿐이면 업로드하기 전에 더 기다린다."""
        self.ports = [MDM]
        ready = []

        def appear():
            self.ports = [MDM, PORT]
            ready.append(len(self.uploaded))

        threading.Timer(0.5, appear).start()
        with mock.patch.object(diag, "_MODEM_LIMIT", 30):
            _, result = self.run_efs("--no-backup")
        self.assert_result(result, 0)
        self.assertEqual(ready, [0])
        self.assertEqual(self.uploaded, [1, 2])
        self.assertEqual(self.used_ports, [("COM5",), ("COM5",)])

    def test_other_devices(self):
        """SIM을 올리기 직전에 다른 기기가 보이면 그 SIM을 올리지 않는다."""

        def plug():
            self.tools.answers["adb devices -l"] = adb_devices((SERIAL, "device"), (OTHER_SERIAL, "device", 2))
            return UPLOADED

        def add_port():
            self.ports = [PORT, OTHER_PORT]
            return UPLOADED

        for answer in (plug, add_port):
            with self.subTest(answer.__name__):
                self.tools.answers["adb devices -l"] = ON
                self.ports = []
                self.uploads[1] = [answer]
                _, result = self.run_efs("--no-backup")
                self.assert_result(result, 2, "diag-multiple")
                self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "failed")])
                self.assertEqual(self.uploaded, [1])

    def test_stop(self):
        def stop():
            self.cancel()
            return UPLOADED

        cases = (
            ({1: [stop], 2: [UPLOADED]}, 4, [("SKT", "done"), ("KT", "waiting")]),
            ({1: [UPLOADED], 2: [stop]}, 0, [("SKT", "done"), ("KT", "done")]),
        )
        for answers, code, sims in cases:
            with self.subTest(sims):
                self.uploads = answers
                self.tools.answers[SETTING] = "1\n"
                events, result = self.run_efs("--no-backup")
                self.assert_result(result, code)
                self.assertEqual(self.sims(result), sims)
                self.assertEqual(self.steps(events)[-1], "close")
                self.assertEqual(result["data"]["diagReset"], "reset")

    def test_root(self):
        self.tools.answers[SU_ID] = failed("Permission denied")
        for options, state in (((), "failed"), (("--wait-root=5",), None), (("--no-backup",), "off")):
            _, result = self.run_efs(*options)
            self.assert_result(result, 1, "root-denied")
            self.assertEqual((result["data"]["backup"] or {}).get("state"), state)
        self.tools.answers[SU_ID] = ToolTimeout()
        result = self.run_json("run", "efs", "--sim1=SKT", f"--commit={CACHE_COMMIT}", "--yes")
        self.assert_result(result, 3, "user-action")
        self.assertIsNone(result["data"]["backup"])
        self.assertEqual((self.sent(), self.backups()), ([], []))

    def test_plan_and_confirmation(self):
        arguments = ("run", "efs", "--sim1=SKT", f"--commit={CACHE_COMMIT}")
        planned = self.run_json("plan", *arguments)["data"]
        self.assertEqual(len(planned["commands"]), 7)
        result = self.run_json(*arguments)
        self.assert_result(result, 3, "confirm-needed")
        self.assertEqual(result["data"]["plan"], planned)
        self.assert_result(self.run_json("run", "efs", f"--commit={CACHE_COMMIT}", "--yes"), 5, "invalid-args")
        self.assert_result(self.run_json(*arguments, "--fixed=2", "--yes"), 5, "invalid-args")
        self.assertEqual((self.sent(), self.record_ids()), ([], []))


class ContinueTest(EfsTest):
    """같은 기록에 이어 하는 run efs."""

    def start(self):
        self.uploads = {1: [UPLOADED], 2: [failed("bad")]}
        _, result = self.run_efs("--history=new", "--source=wizard", "--task=efs")
        self.assert_result(result, 2, "command-failed")
        self.uploads[2] = [UPLOADED]
        self.tools.calls.clear()
        return f"--history={result['historyId']}"

    def again(self, history, *options, sims):
        return self.run_efs(history, "--source=wizard", "--task=efs", *options, sims=sims)

    def test_remaining_sim(self):
        events, result = self.again(self.start(), sims=("--sim2=KT",))
        self.assert_result(result, 0)
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "done")])
        self.assertEqual(self.uploaded, [2])
        # 백업은 다시 만들지 않는다.
        self.assertNotIn("backup", self.steps(events))
        self.assertEqual(result["data"]["backup"]["state"], "reused")
        self.assertEqual(len(self.backups()), 1)

    def test_ends_before_writing(self):
        history = self.start()
        self.tools.answers["adb devices -l"] = GONE
        _, result = self.again(history, sims=("--sim2=KT",))
        self.assert_result(result, 1, "device-not-found")
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "failed")])
        record = self.read_record(result["historyId"])
        self.assertEqual((record["backup"]["state"], record["diagReset"]), ("saved", "unchanged"))
        _, result = self.again(history, "--restart", sims=("--sim1=SKT", "--sim2=KT"))
        self.assertEqual(self.sims(result), [("SKT", "waiting"), ("KT", "waiting")])
        self.tools.answers["adb devices -l"] = ON
        _, result = self.again(history, sims=("--sim2=KT",))
        self.assert_result(result, 0)

    def test_failing_again_keeps_the_finished_sim(self):
        history = self.start()
        self.uploads[2] = [failed("bad")]
        _, result = self.again(history, sims=("--sim2=KT",))
        self.assert_result(result, 2, "command-failed")
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "failed")])

    def test_unfinished_sim_that_was_not_chosen(self):
        _, result = self.again(self.start(), sims=("--sim1=LGU",))
        self.assert_result(result, 2)
        self.assertEqual(self.sims(result), [("LGU", "done"), ("KT", "failed")])

    def test_stop_that_leaves_nothing(self):
        """이번에 고른 SIM을 모두 마쳤으면 중지를 받았어도 실제 결과다."""

        def stop():
            self.cancel()
            return UPLOADED

        history = self.start()
        self.uploads[1] = [stop]
        _, result = self.again(history, sims=("--sim1=SKT",))
        self.assert_result(result, 2)
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "failed")])
        self.assertEqual(self.read_record(result["historyId"])["error"]["stepId"], "sim2")

    def test_record_with_rounds(self):
        """v0.29까지의 기록에서 회차를 마치고 중지한 SIM은 기다리는 것으로 보고 이어 한다."""
        history = self.start()
        record = self.read_record(self.record_ids()[0])
        record["inputs"]["rounds"] = record["uploads"][0]["rounds"] = 2
        steps = []
        for step in record["steps"]:
            steps.append(step)
            if step["nameKey"] == upload.STEP:
                name, is_stopped = step["id"], step["id"] == "sim2"
                step["status"] = "skipped" if is_stopped else "done"
                for number in (1,) if is_stopped else (1, 2):
                    fields = {"nameKey": STEP_ROUND, "args": {"current": number, "total": 2}, "status": "done"}
                    steps.append(step | fields | {"id": f"{name}-{number}"})
        record["steps"] = steps
        path = self.app / "data" / "history" / f"{record['id']}.json"
        path.write_text(json.dumps(record), encoding="utf-8")
        self.assertIn("1/2회차", self.run_text("history", "show", record["id"])[1])
        # 일부 올린 SIM은 이번에 고르지 않아도 완료로 가리지 않는다.
        _, result = self.again(history, sims=("--sim1=SKT",))
        self.assert_result(result, 2)
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "waiting")])
        self.tools.answers["adb devices -l"] = GONE
        _, result = self.again(history, sims=("--sim2=KT",))
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "waiting")])
        self.tools.answers["adb devices -l"] = ON
        _, result = self.again(history, sims=("--sim2=KT",))
        self.assert_result(result, 0)
        self.assertEqual((self.sims(result), self.uploaded), ([("SKT", "done"), ("KT", "done")], [2]))

    def test_engine_ended_before_the_other_sim(self):
        """그 실행에서 고른 SIM은 시작하지 못했어도 앞의 결과로 돌아가지 않는다."""

        def keep():
            snapshots.append(self.read_record(self.record_ids()[0]))
            return UPLOADED

        snapshots = []
        history = self.start()
        self.again(history, sims=("--sim2=KT",))
        self.uploads[1] = [keep, UPLOADED]
        self.again(history, "--restart", sims=("--sim1=SKT", "--sim2=LGU"))
        record = snapshots[0]
        record["owner"] = record["engine"] = {"pid": 999999, "startedAt": "1"}
        path = self.app / "data" / "history" / f"{record['id']}.json"
        path.write_text(json.dumps(record), encoding="utf-8")
        self.tools.answers["adb devices -l"] = GONE
        _, result = self.again(history, sims=("--sim1=SKT",))
        self.assertEqual(self.sims(result), [("SKT", "unknown"), ("LGU", "waiting")])
        self.tools.answers["adb devices -l"] = ON
        self.uploads[1] = [UPLOADED]
        _, result = self.again(history, sims=("--sim1=SKT",))
        self.assert_result(result, 2)

    def test_sim_chosen_after_the_disconnection(self):
        """해결한 연결 끊김을 그 뒤에 처음 고른 SIM 때문에 다시 경고하지 않는다."""

        def unplug():
            self.ports = []
            return UPLOADED

        def problem():
            return self.run_json("history", "efs-status", f"--serial={SERIAL}")["data"]["record"]

        self.uploads = {1: [unplug], 2: [failed("bad")]}
        _, result = self.run_efs("--history=new", "--source=wizard", "--task=efs", sims=("--sim1=SKT",))
        history = f"--history={result['historyId']}"
        self.assertEqual(problem()["reason"], "disconnected")
        self.uploads[1] = [UPLOADED]
        self.again(history, sims=("--sim1=SKT", "--sim2=KT"))
        self.assertIsNone(problem())
        self.tools.answers["adb devices -l"] = GONE
        self.again(history, sims=("--sim2=KT",))
        self.assertIsNone(problem())

    def test_sim_that_was_left_out_and_chosen_again(self):
        """올리지 않고 뺀 SIM을 다시 고르면 처음 고른 것과 같다."""

        def unplug():
            self.ports = []
            return UPLOADED

        def problem():
            return self.run_json("history", "efs-status", f"--serial={SERIAL}")["data"]["record"]

        self.uploads = {1: [failed("bad")], 2: [failed("bad")]}
        _, result = self.run_efs("--history=new", "--source=wizard", "--task=efs")
        history = f"--history={result['historyId']}"
        self.uploads[1] = [unplug]
        self.again(history, sims=("--sim1=SKT",))
        self.assertEqual(problem()["reason"], "disconnected")
        # 기록을 시작하지 못한 실행에서 다른 통신사로 다시 골랐다.
        self.tools.answers["adb devices -l"] = GONE
        self.again(history, sims=("--sim1=SKT", "--sim2=LGU"))
        _, result = self.again(history, sims=("--sim1=SKT",))
        self.assertEqual(self.sims(result)[1], ("LGU", "waiting"))
        self.tools.answers["adb devices -l"] = ON
        self.uploads[1] = [UPLOADED]
        self.again(history, sims=("--sim1=SKT", "--sim2=LGU"))
        self.assertIsNone(problem())

    def test_error_of_the_unfinished_sim_is_kept(self):
        self.uploads = {1: [UPLOADED], 2: [Completed(3, "Upload failed\n", "")]}
        _, result = self.run_efs("--history=new", "--source=wizard", "--task=efs")
        error = self.read_record(result["historyId"])["error"]
        _, result = self.again(f"--history={result['historyId']}", sims=("--sim1=LGU",))
        self.assert_result(result, 2)
        self.assertEqual(self.read_record(result["historyId"])["error"], error)
        self.assertEqual((error["stepId"], error["output"]), ("sim2", ["Upload failed"]))

    def test_started_sim_is_still_counted_after_being_skipped(self):
        """다시 시도한 실행이 건너뛰었어도 기기에는 앞에서 올린 것이 남아 있다."""
        history = self.start()
        self.ports, self.tools.answers[STANDARD] = [], ""
        _, result = self.again(history, "--diag-timeout=1", sims=("--sim2=KT",))
        self.assert_result(result, 2, "diag-not-found")
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "waiting")])
        self.tools.answers[STANDARD] = self.open_port
        _, result = self.again(history, sims=("--sim1=LGU",))
        self.assert_result(result, 2)
        self.assertEqual(self.sims(result), [("LGU", "done"), ("KT", "waiting")])

    def test_finished_sim_that_waits_again(self):
        history = self.start()
        self.again(history, sims=("--sim2=KT",))
        self.ports, self.tools.answers[STANDARD] = [], ""
        _, result = self.again(history, "--diag-timeout=1", sims=("--sim1=SKT",))
        self.assert_result(result, 2, "diag-not-found")
        self.assertEqual(self.sims(result), [("SKT", "waiting"), ("KT", "done")])

    def test_cancel_before_writing_changes_nothing(self):
        find = upload.find_efs_tools

        def cancel(context):
            calls.append(context)
            if len(calls) == 2:
                self.cancel()
            return find(context)

        history = self.start()
        calls = []
        with mock.patch.object(upload, "find_efs_tools", cancel):
            _, result = self.again(history, sims=("--sim2=KT",))
        self.assert_result(result, 4)
        self.assertEqual(self.sims(result), [("SKT", "done"), ("KT", "failed")])
        # 고르지 않은 SIM도 기록을 시작하기 전에는 빼지 않는다.
        self.uploads[1] = [failed("bad")]
        _, result = self.run_efs("--history=new", "--source=wizard", "--task=efs")
        calls = []
        with mock.patch.object(upload, "find_efs_tools", cancel):
            _, result = self.again(f"--history={result['historyId']}", sims=("--sim1=SKT",))
        self.assertEqual(self.sims(result), [("SKT", "failed"), ("KT", "waiting")])
        self.assertEqual(self.read_record(result["historyId"])["inputs"]["sim2"], "KT/sim2/")

    def test_other_carrier_before_writing(self):
        self.tools.answers["adb devices -l"] = GONE
        _, result = self.run_efs("--history=new", "--source=wizard", "--task=efs", sims=("--sim1=SKT",))
        _, result = self.again(f"--history={result['historyId']}", sims=("--sim1=LGU",))
        self.assertEqual(self.sims(result)[0], ("LGU", "waiting"))
        self.assertEqual(result["items"][0]["args"]["carrier"], "LGU")

    def test_disconnection_is_solved_without_the_waiting_sim(self):
        def unplug():
            self.ports = []
            return UPLOADED

        self.uploads[1] = [unplug]
        _, result = self.run_efs("--history=new", "--source=wizard", "--task=efs")
        self.assert_result(result, 1, "device-lost")
        self.uploads[1] = [UPLOADED]
        _, result = self.again(f"--history={result['historyId']}", sims=("--sim1=SKT",))
        self.assert_result(result, 0)
        self.assertIsNone(self.run_json("history", "efs-status", f"--serial={SERIAL}")["data"]["record"])

    def test_waiting_sim_that_is_no_longer_chosen(self):
        """올리기 전에 '패치 안 함'으로 바꾼 SIM은 세지 않는다."""

        def unread():
            self.tools.answers[size_call("fsc")] = failed("bad")

        def fail_first():
            self.uploads[1] = [failed("bad")]

        for prepare in (unread, fail_first):
            with self.subTest(prepare.__name__):
                size = self.tools.answers[size_call("fsc")]
                prepare()
                _, result = self.run_efs("--history=new", "--source=wizard", "--task=efs")
                self.assertEqual(self.sims(result)[1], ("KT", "waiting"))
                self.tools.answers[size_call("fsc")] = size
                self.uploads[1] = [failed("bad")]
                history = f"--history={result['historyId']}"
                _, result = self.again(history, sims=("--sim1=SKT",))
                self.assert_result(result, 1, "command-failed")
                self.assertEqual(self.sims(result), [("SKT", "failed"), (None, "skipped")])
                self.tools.answers["adb devices -l"] = GONE
                _, result = self.again(history, sims=("--sim1=SKT",))
                self.assertEqual(self.sims(result), [("SKT", "failed"), (None, "skipped")])
                self.tools.answers["adb devices -l"] = ON
                self.uploads[1] = [UPLOADED]
                _, result = self.again(history, sims=("--sim1=SKT",))
                self.assert_result(result, 0)
                self.assertIsNone(self.read_record(result["historyId"])["inputs"]["sim2"])

    def test_changed_backup_is_made_again(self):
        history = self.start()
        (self.backups()[0] / "fsg.img").write_bytes(b"changed")
        events, result = self.again(history, sims=("--sim2=KT",))
        self.assert_result(result, 0)
        self.assertIn("backup", self.steps(events))
        self.assertEqual(result["data"]["backup"]["state"], "saved")
        self.assertEqual(len(self.backups()), 2)


class UploadSimTest(EfsTest):
    def upload(self, *options):
        return self.run_events(
            "efs", "upload", "--sim=2", "--carrier=KT", f"--commit={CACHE_COMMIT}", "--yes", *options
        )

    def test_upload(self):
        self.ports = [PORT]
        self.tools.answers[SETTING] = "1\n"
        events, result = self.upload("--fixed")
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["recheck", "backup", "sim2"])
        self.assertEqual(self.sent(), ["EfsTools uploadDirectory sim2"])
        self.assertEqual(list(result["data"]), ["backup"])
        self.assertIn("nv/item_files/mcfg/mcfg_autoselect_by_uim_Subscription01", self.trees[2])

    def test_port_must_be_open(self):
        _, result = self.upload()
        self.assert_result(result, 1, "diag-not-found")
        self.assertEqual(self.backups(), [])

    def test_failure(self):
        self.ports = [PORT]
        self.uploads[2] = [failed("bad")]
        _, result = self.upload("--no-backup")
        self.assert_result(result, 1, "command-failed")
        self.assertEqual(self.statuses(result), [("sim2", "failed")])


class BackupTest(EfsTest):
    def setUp(self):
        super().setUp()
        self.ports = [PORT]

    def back_up(self, *options):
        return self.run_efs(*options, sims=("--sim1=SKT",))

    def test_saved_files(self):
        events, result = self.back_up()
        self.assert_result(result, 0)
        (folder,) = self.backups()
        self.assertRegex(folder.name, r"^XQ-EC72_QV71xxxxA2_\d{8}-\d{6}$")
        saved = result["data"]["backup"]
        self.assertEqual((saved["state"], Path(saved["path"])), ("saved", folder))
        for item, (name, content) in zip(saved["files"], CONTENTS.items(), strict=True):
            self.assertEqual((folder / f"{name}.img").read_bytes(), content.encode("latin-1"))
            self.assertEqual(item, {"name": f"{name}.img", "size": len(content), "sha256": digest(content)})
        listed = json.loads((folder / "backup.json").read_text(encoding="utf-8"))
        self.assertEqual((listed["historyId"], listed["serialHash"]), (result["historyId"], serial_hash(SERIAL)))
        self.assertNotIn(SERIAL, json.dumps(listed))
        progress = [event for event in events if event["type"] == "progress" and event["id"] == "backup"]
        shown = [(event["value"], event["current"], event["total"]) for event in progress]
        self.assertEqual(shown, [(0, 1, 4), (0.25, 2, 4), (0.5, 3, 4), (0.75, 4, 4), (1, 4, 4)])
        shown = next(event for event in events if event.get("key") == "common.efs.backup.log.folder")
        self.assertEqual(shown["args"]["path"], rf"data\backup\{folder.name}")
        self.assertFalse(any("\xff" in event.get("text", "") for event in events))

    def test_reads_again_once(self):
        good = CONTENTS["fsg"]
        self.tools.answers[cat_call("fsg")] = [good[:-1], good]
        self.assert_result(self.back_up()[1], 0)
        self.assertEqual(self.tools.calls.count(cat_call("fsg")), 2)

    def test_causes(self):
        def unplug():
            self.tools.answers["adb devices -l"] = GONE
            return failed()

        def hang():
            self.tools.answers["adb devices -l"] = GONE
            raise ToolTimeout

        missing = failed("blockdev: /dev/block/by-name/fsg: No such file or directory")
        cases = (
            ({size_call("fsg"): missing}, "partition"),
            ({size_call("fsg"): failed("bad")}, "read"),
            ({sha_call("fsg"): "oops"}, "read"),
            ({cat_call("fsg"): CONTENTS["fsg"][:-1]}, "mismatch"),
            ({cat_call("fsg"): CONTENTS["fsg"] + "x"}, "mismatch"),
            ({sha_call("fsg"): f"{'0' * 64}  x"}, "mismatch"),
            ({cat_call("fsg"): ToolTimeout()}, "timeout"),
            ({size_call("fsg"): unplug}, "device-lost"),
            ({cat_call("fsg"): hang}, "device-lost"),
        )
        for answers, cause in cases:
            with self.subTest(cause, answers=list(answers)):
                before = dict(self.tools.answers)
                self.tools.answers |= answers
                events, result = self.back_up()
                self.tools.answers = before | {"adb devices -l": ON}
                self.assert_result(result, 1, "backup-failed")
                self.assertEqual((result["data"]["cause"], result["data"]["backup"]["state"]), (cause, "failed"))
                self.assertFalse(result["data"]["connectionLost"])
                self.assertEqual(self.sims(result)[0], ("SKT", "waiting"))
                verdict = [event for event in events if event.get("line") == "verdict"][-1]
                self.assertEqual(verdict["args"]["partition"], "fsg")
                key = f"common.efs.backup.cause.{cause.replace('-', '')}"
                self.assertEqual(verdict["args"]["cause"], {"key": key, "args": {}})
                self.assertEqual(self.backups(), [])
        self.assertEqual(self.uploaded, [])
        self.assertIsNone(self.run_json("history", "efs-status", f"--serial={SERIAL}")["data"]["record"])

    def test_disk(self):
        with mock.patch.object(backup, "capture", side_effect=OSError):
            _, result = self.back_up()
        self.assert_result(result, 1, "backup-failed")
        self.assertEqual((result["data"]["cause"], self.backups()), ("disk", []))

    def test_root_is_refused_midway(self):
        self.tools.answers[size_call("fsg")] = failed("su: Permission denied")
        _, result = self.back_up()
        self.assert_result(result, 1, "root-denied")
        self.assertEqual((result["data"]["backup"]["state"], self.backups()), ("failed", []))

    def test_disconnected_while_asking_for_root(self):
        def unplug():
            self.tools.answers["adb devices -l"] = GONE
            return NOT_FOUND

        self.tools.answers[SU_ID] = unplug
        _, result = self.back_up()
        self.assert_result(result, 1, "backup-failed")
        self.assertEqual(result["data"]["cause"], "device-lost")

    def test_cancel(self):
        def cancel():
            self.cancel()
            return CONTENTS["modemst1"]

        self.tools.answers[cat_call("modemst1")] = cancel
        events, result = self.back_up()
        self.assert_result(result, 4)
        self.assertIsNone(result["data"]["backup"])
        self.assertEqual(self.steps(events, "end")[-1], ("backup", "skipped"))
        self.assertEqual(self.backups(), [])

    def test_unfinished_folders(self):
        folder = self.app / "data" / "backup"
        for name in ("half/fsc.img", "mine/fsc.img", "mine/note.txt", "whole/backup.json"):
            path = folder / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("{}", encoding="utf-8")
        running = [(4242, 1, "sonyvolte.exe")]
        cli, app = str(self.app / "cli" / "sonyvolte.exe"), str(self.app / "SonyVoLTE.exe")
        for path, is_kept in ((cli, True), (None, True), (app, False)):
            with (
                self.subTest(path),
                mock.patch.object(winapi, "processes", lambda: running),
                mock.patch.object(winapi, "process_path", lambda pid, path=path: path),
            ):
                self.assert_result(self.back_up()[1], 0)
                self.assertEqual((folder / "half").exists(), is_kept)
        self.assertTrue((folder / "mine" / "note.txt").exists())
        self.assertTrue((folder / "whole").exists())


class ErrorLineTest(unittest.TestCase):
    def test_words(self):
        for line in ("Error: Can't open port COM5", "Unhandled exception.", "Port is not opened", "cannot write item"):
            self.assertTrue(upload.is_error_line(line), line)
        self.assertTrue(upload.is_error_line("Error on upload file '/nv/x'. Can't write"))
        names = ("Upload /nv/item_files/error", 'Upload "my error file"', r"Upload C:\error\a")
        folders = (r"Processing 'D:\my error folder\sim1\' ...", r"Processing 'D:\my error folder\sim1\nv\error' ...")
        for line in (*names, *folders, "Uploading 3 files", "terrors"):
            self.assertFalse(upload.is_error_line(line) or upload.is_warning_line(line), line)

    def test_warnings(self):
        for line in (
            "NV item 14 was not written. Error 5",
            "NV item 14 differs after upload",
            "NV item 14 could not be read back",
            "File '/nv/item_files/error_table' differs after upload. Expected 1 bytes, read 2 bytes",
        ):
            self.assertTrue(upload.is_warning_line(line), line)
            self.assertFalse(upload.is_error_line(line), line)


class CaptureTest(unittest.TestCase):
    """실제 프로세스의 출력을 파일로 받는다."""

    def capture(self, code, timeout=20.0, sink=None, control=None):
        chunks = []
        completed = process.capture(
            control or Control(), Path(sys.executable), ("-c", code), sink or chunks.append, timeout
        )
        return completed, b"".join(chunks)

    def test_binary(self):
        code = "import sys; sys.stdout.buffer.write(bytes(range(256)) * 4096); sys.stderr.write('e'); sys.exit(3)"
        completed, content = self.capture(code)
        self.assertEqual((completed.exit_code, completed.stderr), (3, "e"))
        self.assertEqual(content, bytes(range(256)) * 4096)

    def test_stops(self):
        with self.assertRaises(ToolTimeout):
            self.capture("import time; time.sleep(30)", timeout=0.3)

        def fail(chunk):
            raise OSError

        with self.assertRaises(OSError):
            self.capture("import time; print('x', flush=True); time.sleep(30)", sink=fail)


if __name__ == "__main__":
    unittest.main()
