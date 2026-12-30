"""firmware prepare-update. 임시 폴더와 가짜 도구만 쓴다."""

import _winapi
import contextlib
import os
import shutil
import stat
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest import mock

from support import EngineTest, exclusive, write_newflasher

from sonyvolte import firmware, jobs, winapi

NEWFLASHER = b"MZ newflasher"


def logs(events, level=None):
    found = [event for event in events if event["type"] == "log" and level in (None, event["level"])]
    return [event.get("text") or event["key"] for event in found]


class PrepareTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.folder = self.new_folder()
        self.outside = self.new_folder()
        self.zip = self.app / "newflasher_v58.zip"
        write_newflasher(self.zip, NEWFLASHER)
        self.assertEqual(self.run_json("config", "set", "tools.newflasher", str(self.zip))["exitCode"], 0)

    def new_folder(self):
        folder = Path(tempfile.mkdtemp(prefix="sonyvolte-fw-"))
        self.addCleanup(shutil.rmtree, folder, ignore_errors=True)
        return Path(os.path.realpath(folder))

    def add(self, *names, folder=None, content=b"xxx"):
        for name in names:
            path = (folder or self.folder) / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)

    def add_firmware(self):
        self.add("system.sin", "USERDATA_1.SIN", "Modem_1.sin", "dsp_1.sin", "a.TA", "update.xml")
        self.add("sub/b.ta", "sub/userdata_2.sin", "partition/deep/c.img")

    def names(self, folder=None):
        """폴더 안의 파일과 폴더. 링크 안으로는 들어가지 않는다."""
        root, found = folder or self.folder, []
        for parent, folders, names in os.walk(root):
            found += [os.path.relpath(os.path.join(parent, name), root).replace("\\", "/") for name in folders + names]
        return sorted(found)

    def argv(self, *options):
        return ("firmware", "prepare-update", "--folder", str(self.folder), *options)

    def prepare(self, *options):
        return self.run_events(*self.argv(*options), "--yes")

    def digest(self, *options):
        return self.run_json("plan", *self.argv(*options))["data"]["planHash"]

    def statuses(self, result):
        return {item["id"]: item["status"] for item in result["items"]}

    def before_delete(self, action, number=1):
        """number번째 항목을 지우기 직전에 action을 한 번 한다."""
        delete, calls = firmware.delete, []

        def hooked(root, item):
            calls.append(item.path)
            if len(calls) == number:
                action()
            return delete(root, item)

        return mock.patch.object(firmware, "delete", hooked)


class OptionTest(PrepareTest):
    def test_all_options(self):
        self.add_firmware()
        options = ("--keep-data", "--exclude=modem,dsp", "--newflasher")
        events, result = self.prepare(*options, "--expect-plan", self.digest(*options))
        self.assertEqual((result["exitCode"], result["reason"]), (0, None))
        self.assertEqual(
            self.names(),
            ["newflasher.exe", "partition", "partition/deep", "partition/deep/c.img", "sub", "sub/userdata_2.sin"]
            + ["system.sin", "update.xml"],
        )
        self.assertEqual(
            result["data"],
            {
                "deleted": [
                    {"pattern": "*.ta", "count": 2},
                    {"pattern": "userdata*.sin", "count": 1},
                    {"pattern": "modem*.sin", "count": 1},
                    {"pattern": "dsp*.sin", "count": 1},
                ],
                "kept": [],
                "deletedFiles": 5,
                "deletedDirs": 0,
                "remaining": 0,
            },
        )
        self.assertEqual(
            [(item["id"], item["nameKey"], item["args"], item["status"]) for item in result["items"]],
            [
                ("keep-data", "common.step.prepare.delete", {"pattern": "*.ta, userdata*.sin"}, "done"),
                ("modem", "common.step.prepare.delete", {"pattern": "modem*.sin"}, "done"),
                ("dsp", "common.step.prepare.delete", {"pattern": "dsp*.sin"}, "done"),
                ("newflasher", "common.step.prepare.newflasher", {}, "done"),
            ],
        )
        steps = [event for event in events if event["type"] == "step"]
        self.assertEqual({step["kind"] for step in steps}, {"write"})
        self.assertEqual([step["id"] for step in steps[::2]], ["keep-data", "modem", "dsp", "newflasher"])
        self.assertEqual(
            [(event["id"], event["value"]) for event in events if event["type"] == "progress"],
            [("keep-data", 0.25), ("modem", 0.5), ("dsp", 0.75), ("newflasher", 1)],
        )
        deleted = ["a.TA", "sub\\b.ta", "USERDATA_1.SIN", "Modem_1.sin", "dsp_1.sin"]
        self.assertEqual(logs(events), [*deleted, "newflasher.exe"])
        self.assertEqual({event["line"] for event in events if event["type"] == "log"}, {"output"})
        record = self.read_record(result["historyId"])
        self.assertEqual(record["inputs"]["options"], ["--keep-data", "--exclude modem,dsp", "--newflasher"])
        self.assertEqual([step["status"] for step in record["steps"]], ["done"] * 4)

    def test_a_file_name_that_is_not_valid_unicode(self):
        self.add("a.sin", "x\ud800.ta")
        _, result = self.prepare("--keep-data")
        self.assertEqual((result["exitCode"], result["warnings"], self.names()), (0, [], ["a.sin"]))
        record = self.read_record(result["historyId"])
        self.assertEqual((record["outcome"], record["log"][-1]["text"]), ("done", "x?.ta"))

    def test_an_option_without_matching_files(self):
        self.add("system.sin")
        _, result = self.prepare("--exclude=dsp")
        self.assertEqual((result["exitCode"], result["data"]["deleted"]), (0, [{"pattern": "dsp*.sin", "count": 0}]))
        self.assertEqual(self.names(), ["system.sin"])

    def test_input_errors_leave_no_record(self):
        self.add_firmware()
        before = self.names()
        cases = (
            ((), "invalid-args"),
            (("--keep-only=modem,dsp", "--keep-data"), "invalid-args"),
            (("--keep-data", "--expect-plan", "0" * 64), "plan-changed"),
        )
        for options, reason in cases:
            _, result = self.prepare(*options)
            self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (5, reason, None), options)
        self.assertEqual(self.names(), before)
        self.folder = self.app
        self.assertEqual(self.prepare("--keep-data")[1]["reason"], "folder-unusable")
        self.assertEqual(self.record_ids(), [])

    def test_confirmation(self):
        self.add_firmware()
        before = self.names()
        result = self.run_json(*self.argv("--keep-data"))
        self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (3, "confirm-needed", None))
        self.assertEqual(result["data"]["plan"]["planHash"], self.digest("--keep-data"))
        with mock.patch.object(sys, "stdin") as stdin:
            stdin.isatty.return_value = False
            self.assertEqual(self.run_text(*self.argv("--keep-data"))[0], 3)
            stdin.isatty.return_value = True
            stdin.readline.return_value = "n\n"
            self.assertEqual(self.run_text(*self.argv("--keep-data"))[0], 4)
            self.assertEqual(self.names(), before)
            stdin.readline.return_value = "y\n"
            code, text = self.run_text(*self.argv("--keep-data"))
        self.assertEqual(code, 0)
        self.assertIn("*.ta 2개 삭제", text)
        self.assertNotIn("a.TA", self.names())

    def test_the_folder_changes_after_the_confirmation(self):
        self.add_firmware()
        plan_from, calls = firmware.plan_from, []

        def changing(*args):
            calls.append(1)
            if len(calls) == 2:
                # 물어본 뒤 실행 직전에 파일이 늘었다.
                self.add("new.ta")
            return plan_from(*args)

        for options in (("--keep-data",), ("--keep-only=modem,dsp",)):
            with self.subTest(options), mock.patch.object(firmware, "plan_from", changing):
                calls.clear()
                (self.folder / "new.ta").unlink(missing_ok=True)
                before = self.names()
                _, result = self.prepare(*options)
                self.assertEqual((result["exitCode"], result["reason"]), (5, "plan-changed"))
                self.assertIsNotNone(result["historyId"])
                self.assertEqual(self.names(), sorted([*before, "new.ta"]))

    def test_the_folder_becomes_unusable_after_the_confirmation(self):
        self.add_firmware()
        plan_from, calls = firmware.plan_from, []

        def changing(*args):
            calls.append(1)
            if len(calls) == 2:
                self.add("sub/TaDump/1.ta")
            return plan_from(*args)

        with mock.patch.object(firmware, "plan_from", changing):
            _, result = self.prepare("--keep-only=modem,dsp")
        self.assertEqual((result["exitCode"], result["reason"]), (5, "folder-unusable"))
        self.assertEqual(result["args"], {"cause": "tadump"})
        self.assertIn("system.sin", self.names())

    def test_ta_dump_is_kept(self):
        self.add_firmware()
        self.add("TADUMP/1.ta", "sub/TaDump/deep/2.ta")
        self.assertEqual(self.prepare("--keep-data")[1]["data"]["deleted"][0], {"pattern": "*.ta", "count": 2})
        self.assertTrue({"TADUMP/1.ta", "sub/TaDump/deep/2.ta"} <= set(self.names()))

    def test_a_file_in_use_is_skipped(self):
        self.add_firmware()
        with exclusive(self.folder / "a.TA"):
            events, result = self.prepare("--keep-data", "--exclude=modem", "--newflasher")
        self.assertEqual((result["exitCode"], result["reason"]), (2, "command-failed"))
        self.assertEqual(self.statuses(result), {"keep-data": "failed", "modem": "done", "newflasher": "done"})
        self.assertEqual((result["data"]["deletedFiles"], result["data"]["remaining"]), (3, 1))
        self.assertTrue(logs(events, "error")[0].startswith("a.TA: "))
        self.assertIn("a.TA", self.names())

    def test_nothing_could_be_deleted(self):
        self.add("system.sin", "modem_1.sin")
        with exclusive(self.folder / "modem_1.sin"):
            _, result = self.prepare("--exclude=modem")
        self.assertEqual((result["exitCode"], result["items"][0]["reason"]), (1, "command-failed"))

    def test_cancel_finishes_the_current_option(self):
        self.add_firmware()
        with self.before_delete(lambda: self.cancel()):
            _, result = self.prepare("--keep-data", "--exclude=modem", "--newflasher")
        self.assertEqual((result["exitCode"], result["reason"], result["cancelRequested"]), (4, None, True))
        self.assertEqual(self.statuses(result), {"keep-data": "done", "modem": "skipped", "newflasher": "skipped"})
        self.assertEqual([row["count"] for row in result["data"]["deleted"]], [2, 1])
        self.assertIn("Modem_1.sin", self.names())
        steps = self.read_record(result["historyId"])["steps"]
        self.assertEqual([step["status"] for step in steps], ["done", "skipped", "skipped"])

    def test_cancel_during_the_last_option_is_done(self):
        self.add_firmware()
        with self.before_delete(lambda: self.cancel()):
            _, result = self.prepare("--keep-data")
        self.assertEqual((result["exitCode"], result["cancelRequested"]), (0, True))

    def test_timeout(self):
        self.add_firmware()
        limits, now = [], [0.0]
        timer = jobs.IdleTimer

        def make(seconds):
            limits.append(seconds)
            return timer(seconds)

        with mock.patch.object(jobs, "IdleTimer", make), mock.patch.object(jobs, "time") as clock:
            clock.monotonic.side_effect = lambda: now[0]
            # 첫 파일은 지웠고 둘째를 지우지 못한 채 시간이 지났다.
            with self.before_delete(lambda: now.__setitem__(0, 200.0), 2), exclusive(self.folder / "sub" / "b.ta"):
                events, result = self.prepare("--keep-data", "--exclude=modem", "--newflasher")
        self.assertEqual(limits, [120.0])
        self.assertEqual((result["exitCode"], result["reason"]), (2, "timeout"))
        self.assertEqual(self.statuses(result), {"keep-data": "unknown", "modem": "skipped", "newflasher": "skipped"})
        self.assertEqual((result["data"]["deletedFiles"], result["data"]["remaining"]), (1, 3))
        self.assertIn("common.log.verdict.timeout", logs(events))

    def test_read_only_files(self):
        self.add("system.sin", "modem_1.sin", "dsp_1.sin")
        for name in ("modem_1.sin", "dsp_1.sin"):
            os.chmod(self.folder / name, stat.S_IREAD)
        self.assertEqual(self.prepare("--exclude=modem")[1]["exitCode"], 0)
        self.assertEqual(self.names(), ["dsp_1.sin", "system.sin"])
        os.chmod(self.folder / "dsp_1.sin", stat.S_IWRITE)

    def test_a_file_system_without_the_new_deletion(self):
        self.add("system.sin", "modem_1.sin")
        # Windows가 모르는 요청이라 지원하지 않는 파일 시스템과 같은 오류를 낸다.
        with mock.patch.object(winapi, "_DISPOSITION_INFO_EX", 999):
            self.assertEqual(self.prepare("--exclude=modem")[1]["exitCode"], 0)
        self.assertEqual(self.names(), ["system.sin"])


class SwapTest(PrepareTest):
    """검사와 삭제 사이에 폴더의 내용이 바뀐 경우."""

    def test_a_folder_replaced_by_a_junction(self):
        self.add_firmware()
        self.add("b.ta", "userdata_2.sin", folder=self.outside)

        def swap():
            os.rename(self.folder / "sub", self.folder / "moved")
            _winapi.CreateJunction(str(self.outside), str(self.folder / "sub"))

        with self.before_delete(swap):
            events, result = self.prepare("--keep-data")
        self.assertEqual(self.names(self.outside), ["b.ta", "userdata_2.sin"])
        self.assertIn("moved/b.ta", self.names())
        self.assertEqual((result["exitCode"], result["data"]["deletedFiles"]), (2, 2))
        self.assertTrue(logs(events, "error")[0].startswith("sub\\b.ta: "))

    def test_the_chosen_folder_replaced_by_a_junction(self):
        self.add_firmware()
        self.add("a.TA", "sub/b.ta", "USERDATA_1.SIN", folder=self.outside)
        moved = self.folder.with_name(f"{self.folder.name}-moved")
        self.addCleanup(shutil.rmtree, moved, ignore_errors=True)

        def swap():
            os.rename(self.folder, moved)
            _winapi.CreateJunction(str(self.outside), str(self.folder))

        with self.before_delete(swap):
            _, result = self.prepare("--keep-data", "--newflasher")
        self.assertEqual(self.names(self.outside), ["USERDATA_1.SIN", "a.TA", "sub", "sub/b.ta"])
        self.assertEqual((result["exitCode"], result["data"]["deletedFiles"]), (1, 0))
        self.assertEqual(self.statuses(result), {"keep-data": "failed", "newflasher": "failed"})
        os.rmdir(self.folder)

    def test_a_changed_or_vanished_file(self):
        self.add_firmware()

        def swap():
            self.add("a.TA", content=b"longer than before")
            (self.folder / "sub" / "b.ta").unlink()
            (self.folder / "USERDATA_1.SIN").unlink()
            (self.folder / "USERDATA_1.SIN").mkdir()

        with self.before_delete(swap):
            _, result = self.prepare("--keep-data")
        self.assertTrue({"a.TA", "USERDATA_1.SIN"} <= set(self.names()))
        # 그사이 없어진 파일은 남은 것도 지운 것도 아니다.
        self.assertEqual((result["data"]["deletedFiles"], result["data"]["remaining"]), (0, 2))

    def test_a_file_whose_name_ends_with_a_dot(self):
        self.add("system.sin", "x.txt")
        with open(f"\\\\?\\{self.folder}\\x.txt.", "wb") as stream:
            stream.write(b"xxx")
        item = firmware.Item("x.txt.", False, False, 3)
        firmware.delete(str(self.folder), item)
        self.assertEqual(self.names(), ["system.sin", "x.txt"])


class KeepOnlyTest(PrepareTest):
    def keep_only(self, *options):
        return self.prepare("--keep-only=modem,dsp", *options)

    def test_everything_else_is_deleted(self):
        self.add_firmware()
        self.add("NewFlasher.log")
        events, result = self.keep_only("--newflasher")
        self.assertEqual((result["exitCode"], self.statuses(result)), (0, {"delete": "done", "newflasher": "done"}))
        self.assertEqual(self.names(), ["Modem_1.sin", "NewFlasher.log", "dsp_1.sin", "newflasher.exe"])
        self.assertEqual(
            result["data"],
            {
                "deleted": [],
                "kept": [
                    {"pattern": "modem*.sin", "count": 1},
                    {"pattern": "dsp*.sin", "count": 1},
                    {"pattern": "newflasher*", "count": 1},
                ],
                "deletedFiles": 7,
                "deletedDirs": 3,
                "remaining": 0,
            },
        )
        self.assertEqual((result["items"][0]["nameKey"], result["items"][0]["args"]), ("common.step.prepare", {}))
        progress = [(event["current"], event["total"]) for event in events if event["type"] == "progress"]
        self.assertEqual(progress, [(number, 8) for number in range(1, 9)])
        self.assertEqual(logs(events)[-4:], ["partition\\deep", "partition", "sub", "newflasher.exe"])

    def test_reading_the_zip_slowly_is_not_a_timeout(self):
        self.add_firmware()
        now, read = [0.0], firmware.read_newflasher

        def slow(*args):
            now[0] += 200.0
            return read(*args)

        with mock.patch.object(jobs, "time") as clock, mock.patch.object(firmware, "read_newflasher", slow):
            clock.monotonic.side_effect = lambda: now[0]
            _, result = self.keep_only("--newflasher")
        self.assertEqual((result["exitCode"], self.statuses(result)), (0, {"delete": "done", "newflasher": "done"}))

    def choose(self, path):
        self.assertEqual(self.run_json("config", "set", "tools.newflasher", str(path))["exitCode"], 0)

    def test_the_chosen_zip_is_kept(self):
        """이름이나 위치와 관계없이 설정에서 고른 zip과 그 zip이 든 폴더는 남긴다."""
        for name, holders in (("nf_v58.zip", []), ("tools/deep/newflasher_v58.zip", ["tools", "tools/deep"])):
            for options, extra in (((), []), (("--newflasher",), ["newflasher.exe"])):
                with self.subTest(name, options=options):
                    shutil.rmtree(self.folder)
                    self.folder.mkdir()
                    self.add_firmware()
                    self.add("other.zip", "tools/other.zip", "tools/empty/x.txt")
                    path = self.folder / name
                    path.parent.mkdir(parents=True, exist_ok=True)
                    write_newflasher(path, NEWFLASHER)
                    self.choose(str(path).upper())
                    _, result = self.keep_only(*options)
                    self.assertEqual((result["exitCode"], result["data"]["remaining"]), (0, 0), result)
                    self.assertEqual(self.names(), sorted(["Modem_1.sin", "dsp_1.sin", name, *holders, *extra]))
                    kept = {"pattern": name.replace("/", "\\"), "count": 1}
                    self.assertEqual(result["data"]["kept"][2:], [kept])
                    state = next(
                        tool["state"] for tool in self.run_json("version")["data"]["tools"] if tool["id"] == "newflasher"
                    )
                    self.assertEqual(state, "ok")

    def test_the_chosen_zip_named_newflasher_is_counted_once(self):
        self.add_firmware()
        write_newflasher(self.folder / "newflasher_v58.zip", NEWFLASHER)
        self.choose(self.folder / "newflasher_v58.zip")
        _, result = self.keep_only()
        self.assertEqual(result["data"]["kept"][2:], [{"pattern": "newflasher*", "count": 1}])

    def test_a_zip_chosen_through_another_path_is_kept(self):
        """정션을 거친 경로로 골라도 같은 파일이다."""
        self.add_firmware()
        self.add("tools/x.txt")
        write_newflasher(self.folder / "tools" / "nf.zip", NEWFLASHER)
        link = self.outside / "link"
        _winapi.CreateJunction(str(self.folder), str(link))
        self.addCleanup(os.rmdir, link)
        self.choose(link / "tools" / "nf.zip")
        for has_numbers in (True, False):
            with self.subTest(has_numbers=has_numbers):
                hidden = mock.patch.object(firmware, "_identities", return_value=set())
                with contextlib.nullcontext() if has_numbers else hidden:
                    plan = self.run_json("plan", *self.argv("--keep-only=modem,dsp"))["data"]
                self.assertIn({"pattern": "tools\\nf.zip", "count": 1}, plan["keeps"])
                paths = [item["path"] for item in plan["deletes"]]
                self.assertIn("tools\\x.txt", paths)
                self.assertFalse({"tools", "tools\\nf.zip"} & set(paths))

    def test_a_junction_on_the_chosen_path_is_kept(self):
        """고른 경로가 폴더 안의 정션을 지나면 정션도 남겨 설정의 경로를 계속 쓸 수 있다."""
        for target, kept in ((self.outside, ["sub\\j"]), (self.folder / "tools", ["sub\\j", "tools\\nf.zip"])):
            with self.subTest(target):
                self.add_firmware()
                target.mkdir(exist_ok=True)
                write_newflasher(target / "nf.zip", NEWFLASHER)
                link = self.folder / "sub" / "j"
                _winapi.CreateJunction(str(target), str(link))
                self.choose(link / "nf.zip")
                _, result = self.keep_only()
                self.assertEqual((result["exitCode"], result["data"]["remaining"]), (0, 0), result)
                self.assertEqual([row["pattern"] for row in result["data"]["kept"][2:]], kept)
                self.assertTrue((link / "nf.zip").is_file())
                self.assertFalse((self.folder / "sub" / "b.ta").exists())
                os.rmdir(link)

    def test_a_chosen_link_is_kept_without_file_numbers(self):
        """심볼릭 링크는 관리자 권한이 있어야 만들 수 있어 검사 결과를 꾸민다."""
        items = tuple(firmware.Item(name, False, name == "l.zip", 0) for name in ("dsp_1.sin", "l.zip", "modem_1.sin"))
        found = firmware.Inspection(firmware.OK, items, root=str(self.folder))
        chosen, real = self.folder / "l.zip", os.path.realpath

        def realpath(path, **options):
            return str(self.zip) if Path(path) == chosen else real(path, **options)

        with (
            mock.patch.object(firmware, "_identities", return_value=set()),
            mock.patch.object(firmware.os.path, "realpath", realpath),
        ):
            settings = {"tools.newflasher": str(chosen)}
            self.assertEqual(firmware._find_chosen(found, settings, mock.Mock(root=self.app)), {"l.zip"})

    def test_choosing_another_zip_after_the_confirmation(self):
        """확인한 뒤 고른 zip이 바뀌면 지울 목록이 달라지므로 지우지 않는다."""
        self.add_firmware()
        write_newflasher(self.folder / "nf.zip", NEWFLASHER)
        self.choose(self.folder / "nf.zip")
        digest = self.digest("--keep-only=modem,dsp")
        self.choose(self.zip)
        before = self.names()
        _, result = self.keep_only(f"--expect-plan={digest}")
        self.assertEqual((result["exitCode"], result["reason"], self.names()), (5, "plan-changed", before))

    def test_links_are_deleted_but_not_followed(self):
        self.add_firmware()
        self.add("keep.sin", "deep/keep.ta", folder=self.outside)
        _winapi.CreateJunction(str(self.outside), str(self.folder / "linked"))
        _winapi.CreateJunction(str(self.outside / "deep"), str(self.folder / "sub" / "linked"))
        gone = self.new_folder()
        _winapi.CreateJunction(str(gone), str(self.folder / "broken"))
        gone.rmdir()
        _, result = self.keep_only()
        self.assertEqual((result["exitCode"], result["data"]["remaining"]), (0, 0))
        self.assertEqual(self.names(), ["Modem_1.sin", "dsp_1.sin"])
        self.assertEqual(self.names(self.outside), ["deep", "deep/keep.ta", "keep.sin"])

    def test_leftovers_stop_newflasher(self):
        self.add_firmware()
        with exclusive(self.folder / "sub" / "b.ta"):
            events, result = self.keep_only("--newflasher")
        self.assertEqual((result["exitCode"], result["reason"]), (2, "command-failed"))
        self.assertEqual(self.statuses(result), {"delete": "failed", "newflasher": "skipped"})
        self.assertEqual(self.names(), ["Modem_1.sin", "dsp_1.sin", "sub", "sub/b.ta"])
        data = result["data"]
        self.assertEqual((data["deletedFiles"], data["deletedDirs"], data["remaining"]), (6, 2, 1))

    def test_a_folder_that_is_not_empty_any_more(self):
        self.add_firmware()
        # 파일 일곱 개를 지운 뒤 폴더를 지우기 직전에 새 파일이 생겼다.
        with self.before_delete(lambda: self.add("sub/new.sin"), 8):
            _, result = self.keep_only("--newflasher")
        self.assertEqual((result["exitCode"], result["data"]["remaining"]), (2, 1))
        self.assertEqual(self.statuses(result)["newflasher"], "skipped")
        self.assertIn("sub/new.sin", self.names())

    def test_cancel_stops_after_the_current_file(self):
        self.add_firmware()
        with self.before_delete(lambda: self.cancel(), 2):
            events, result = self.keep_only("--newflasher")
        self.assertEqual((result["exitCode"], result["reason"]), (4, None))
        self.assertEqual(self.statuses(result), {"delete": "skipped", "newflasher": "skipped"})
        self.assertEqual((result["data"]["deletedFiles"], result["data"]["remaining"]), (2, 5))

    def test_cancel_after_a_failure_is_not_a_cancellation(self):
        self.add_firmware()
        # 마지막 폴더를 지울 때 취소해도 더 남긴 일이 없다. newflasher는 남은 파일 때문에 건너뛴다.
        with exclusive(self.folder / "sub" / "b.ta"), self.before_delete(lambda: self.cancel(), 10):
            _, result = self.keep_only("--newflasher")
        self.assertEqual((result["exitCode"], result["cancelRequested"]), (2, True))


class NewflasherTest(PrepareTest):
    def setUp(self):
        super().setUp()
        self.add("system.sin")
        self.target = self.folder / "newflasher.exe"

    def test_only_newflasher(self):
        _, result = self.prepare("--newflasher", "--expect-plan", self.digest("--newflasher"))
        self.assertEqual((result["exitCode"], result["data"]["deleted"]), (0, []))
        self.assertEqual(self.target.read_bytes(), NEWFLASHER)
        self.assertEqual(self.names(), ["newflasher.exe", "system.sin"])
        # 이미 같은 파일이면 그대로 둔다.
        before = self.target.stat()
        self.assertEqual(self.prepare("--newflasher")[1]["exitCode"], 0)
        self.assertEqual(self.target.stat().st_ino, before.st_ino)

    def test_another_version_is_replaced(self):
        self.target.write_bytes(b"old")
        self.assertEqual(self.prepare("--newflasher")[1]["exitCode"], 0)
        self.assertEqual(self.target.read_bytes(), NEWFLASHER)

    def test_a_link_is_replaced_and_its_target_is_not(self):
        other = self.outside / "mine.exe"
        other.write_bytes(b"mine")
        try:
            os.symlink(other, self.target)
        except OSError:
            self.skipTest("심볼릭 링크를 만들 권한이 없다")
        self.assertEqual(self.prepare("--newflasher")[1]["exitCode"], 0)
        self.assertEqual((other.read_bytes(), self.target.read_bytes()), (b"mine", NEWFLASHER))
        self.assertFalse(self.target.is_symlink())

    def test_a_junction_in_the_way(self):
        _winapi.CreateJunction(str(self.outside), str(self.target))
        _, result = self.prepare("--newflasher")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "command-failed"))
        self.assertEqual((self.names(self.outside), self.names()), ([], ["newflasher.exe", "system.sin"]))

    def test_the_chosen_file_is_changed_or_missing(self):
        self.add("a.ta")
        for change in (
            lambda: self.zip.write_bytes(b"other"),
            self.zip.unlink,
            lambda: self.run_json("config", "set", "tools.newflasher", ""),
        ):
            change()
            events, result = self.prepare("--newflasher")
            self.assertEqual((result["exitCode"], result["reason"]), (1, "tool-missing"))
            self.assertEqual(result["items"][0]["reason"], "tool-missing")
            self.assertEqual(logs(events), ["tools.update.error.newflasher.missing"])
        _, result = self.prepare("--keep-data", "--newflasher")
        self.assertEqual((result["exitCode"], result["reason"]), (2, "tool-missing"))
        self.assertEqual(self.statuses(result), {"keep-data": "done", "newflasher": "failed"})
        self.assertEqual(self.names(), ["system.sin"])
        # 맞는 파일이 없던 옵션만 마쳤으면 바뀐 것이 없다.
        self.assertEqual(self.prepare("--keep-data", "--newflasher")[1]["exitCode"], 1)

    def test_paths_in_the_zip_are_not_used(self):
        with zipfile.ZipFile(self.zip, "w") as archive:
            archive.writestr("../../outside/NewFlasher.EXE", b"MZ other")
        self.assertEqual(self.prepare("--newflasher")[1]["exitCode"], 0)
        self.assertEqual((self.target.read_bytes(), self.names()), (b"MZ other", ["newflasher.exe", "system.sin"]))

    def test_newflasher_in_use(self):
        self.target.write_bytes(b"old")
        with exclusive(self.target):
            events, result = self.prepare("--newflasher")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "command-failed"))
        self.assertTrue(logs(events, "error")[0].startswith("newflasher.exe: "))
        self.assertEqual((self.target.read_bytes(), self.names()), (b"old", ["newflasher.exe", "system.sin"]))


if __name__ == "__main__":
    unittest.main()
