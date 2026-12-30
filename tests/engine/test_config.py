import hashlib
import json
import os
import struct
import threading
import time
import unittest
import zipfile
from datetime import datetime, timezone
from unittest import mock

from support import EngineTest, damage_apk, exclusive, write_apk, write_executable, write_newflasher

from sonyvolte import files, locks, settings, tools, winapi
from sonyvolte.contract import EngineError
from sonyvolte.paths import AppFolder

COMMIT = "0123456789abcdef0123456789abcdef01234567"


class ConfigTest(EngineTest):
    def values(self, result):
        return {item["key"]: item for item in result["data"]["values"]}

    def set(self, *words):
        return self.run_json("config", "set", *words)

    def assert_rejected(self, reason, key, *words, code=5):
        result = self.set(*words)
        self.assertEqual((result["exitCode"], result["reason"], result["args"].get("key")), (code, reason, key), words)

    def test_defaults_file_has_every_key(self):
        content = json.loads((self.app / "defaults.json").read_text(encoding="utf-8"))
        self.assertEqual(tuple(content["settings"]), settings.KEYS)

    def test_show(self):
        result = self.run_json("config", "show")
        self.assertEqual(tuple(self.values(result)), settings.KEYS)
        self.assertTrue(all(item["isDefault"] for item in result["data"]["values"]))
        self.assertEqual(result["data"]["locks"], [])

    def test_set_keeps_only_changed_values(self):
        result = self.set("language", "ja-jp", "agreement.version", "1")
        self.assertEqual(self.values(result)["language"], {"key": "language", "value": "ja-JP", "isDefault": False})
        self.assertEqual(self.read_settings()["settings"], {"language": "ja-JP", "agreement.version": "1"})
        self.set("language", "system")
        self.set("agreement.version", "")
        self.assertEqual(self.read_settings(), {"formatVersion": 1, "settings": {}})

    def test_one_wrong_pair_changes_nothing(self):
        self.assert_rejected("invalid-args", "patches.channel", "language", "ja-JP", "patches.channel", "beta")
        self.assertFalse((self.app / "data" / "settings.json").exists())

    def test_rejected_values(self):
        for key, value in (
            ("bogus", "1"),
            ("urls.guide", "https://example.com"),
            ("bundled.magiskVersion", "1"),
            ("apps.shizuku.url", "https://example.com"),
            ("language", "xx"),
            ("agreement.acceptedAt", "2026-12-24T00:00:00"),
            ("patches.repository", "https://github.com/a/b"),
            ("patches.repository", "a/b/c"),
            ("agreement.version", " "),
            ("pathWarning.dismissedPath", "a\nb"),
        ):
            self.assert_rejected("invalid-args", key, key, value)
        self.assert_rejected("invalid-args", "language", "language", "ko-KR", "language", "ja-JP")
        self.assert_rejected("invalid-args", "language", "language")
        self.assert_rejected("invalid-args", None)

    def test_lab_channel_needs_tag_and_commit(self):
        self.assert_rejected("invalid-args", "patches.labTag", "patches.channel", "lab")
        self.assert_rejected("invalid-args", "patches.labCommit", "patches.labTag", "261206-0159-LAB")
        self.assert_rejected(
            "invalid-args", "patches.labTag", "patches.labTag", "261111-1425", "patches.labCommit", COMMIT
        )
        selection = ("patches.labTag", "261206-0159-LAB", "patches.labCommit", COMMIT.upper())
        self.assertEqual(self.set(*selection, "patches.channel", "lab")["exitCode"], 0)
        self.assertEqual(self.read_settings()["settings"]["patches.labCommit"], COMMIT)
        self.assert_rejected("invalid-args", "patches.labTag", "patches.labTag", "", "patches.labCommit", "")
        self.assertEqual(self.set("patches.channel", "stable")["exitCode"], 0)
        self.assertEqual(self.set("patches.channel", "lab")["exitCode"], 0)

    def test_tool_paths_are_inspected(self):
        adb = self.install_adb()
        result = self.set("tools.adb", str(adb))
        self.assertEqual(self.values(result)["tools.adb"]["version"], "1.0.41")
        efstools = self.app / "EfsTools.exe"
        self.assert_rejected("file-missing", "tools.efstools", "tools.efstools", str(efstools))
        self.assert_rejected("tool-invalid", "tools.efstools", "tools.efstools", str(adb))
        efstools.write_text("text")
        self.assert_rejected("tool-invalid", "tools.efstools", "tools.efstools", str(efstools))
        write_executable(efstools)
        self.assertIsNone(self.values(self.set("tools.efstools", str(efstools)))["tools.efstools"]["version"])
        write_apk(self.app / "other.apk", package="com.example")
        self.assert_rejected("tool-invalid", "tools.magisk", "tools.magisk", str(self.app / "other.apk"))
        write_apk(self.app / "magisk.apk")
        result = self.set("tools.magisk", str(self.app / "magisk.apk"))
        self.assertEqual(self.values(result)["tools.magisk"]["version"], "30.7 (30700)")

    def test_old_efstools(self):
        """--serialPort가 없는 이전 버전은 고르지 못한다. 버전을 알 수 없는 파일은 받는다."""
        path = self.app / "EfsTools.exe"
        write_executable(path)
        for version, is_old in (
            ("0.14.0.14", True),
            ("0.14", True),
            ("0.13.9", True),
            ("0.14.2", True),
            ("0.14.3", False),
            ("0.14.3.0", False),
            ("0.14.3+0123abcd", False),
            ("0.15", False),
            ("1.0.0", False),
            ("local", False),
            (None, False),
        ):
            with self.subTest(version), mock.patch.object(winapi, "file_version", return_value=version):
                if is_old:
                    self.assert_rejected("tool-invalid", "tools.efstools", "tools.efstools", str(path))
                else:
                    result = self.set("tools.efstools", str(path))
                    self.assertEqual(self.values(result)["tools.efstools"]["version"], version)

    def test_newflasher(self):
        path = self.app / "받은 파일.zip"
        self.assert_rejected("file-missing", "tools.newflasher", "tools.newflasher", str(path))
        write_newflasher(path)
        self.assertIsNone(self.values(self.set("tools.newflasher", str(path)))["tools.newflasher"]["version"])
        known = {hashlib.sha256(b"MZ newflasher").hexdigest(): "58"}
        with mock.patch.object(tools, "_NEWFLASHER_VERSIONS", known):
            self.assertEqual(self.values(self.set("tools.newflasher", str(path)))["tools.newflasher"]["version"], "58")
        value = self.values(self.set("tools.newflasher", ""))["tools.newflasher"]
        self.assertEqual((value["value"], value["isDefault"], value["version"]), ("", True, None))

    def test_unusable_newflasher(self):
        path = self.app / "newflasher.zip"
        rejected = ("tool-invalid", "tools.newflasher", "tools.newflasher", str(path))
        write_newflasher(path)
        good = path.read_bytes()
        listed = good.index(b"PK\x01\x02", good.index(b"PK\x01\x02") + 1)
        data = good.index(b"newflasher.exe") + len("newflasher.exe")

        def changed(offset, value):
            return good[:offset] + value + good[offset + len(value) :]

        for name, content in {
            "exe": b"MZ newflasher",
            "잘린 zip": good[:-30],
            "암호": changed(listed + 8, b"\x01"),
            "손상된 내용": changed(data, b"\xff\xff\xff"),
            "크게 적은 크기": changed(listed + 24, struct.pack("<I", 60_000_000)),
            "작게 적은 크기": changed(listed + 24, struct.pack("<I", 3)),
            "모르는 압축 방식": changed(listed + 10, struct.pack("<H", 14)),
        }.items():
            with self.subTest(name):
                path.write_bytes(content)
                self.assert_rejected(*rejected)
        for names in ((), ("newflasher.x64",), ("newflasher.exe", "win/NEWFLASHER.exe"), ("newflasher.exe/readme",)):
            with self.subTest(names):
                with zipfile.ZipFile(path, "w") as archive:
                    for name in names:
                        archive.writestr(name, b"MZ")
                self.assert_rejected(*rejected)
        with mock.patch.object(tools, "_MAX_NEWFLASHER", 12):
            write_newflasher(path)
            self.assert_rejected(*rejected)
        with zipfile.ZipFile(path, "w") as archive:
            archive.writestr("win/NewFlasher.EXE", b"MZ")
        self.assertEqual(self.set("tools.newflasher", str(path))["exitCode"], 0)
        self.run_text("config", "set", "tools.newflasher", str(self.app / "defaults.json"))
        self.assertEqual(self.stderr.strip(), "newflasher.exe가 들어 있는 zip 파일을 선택하세요.")

    def test_damaged_apk(self):
        write_apk(self.app / "magisk.apk")
        damage_apk(self.app / "magisk.apk")
        self.assert_rejected("tool-invalid", "tools.magisk", "tools.magisk", str(self.app / "magisk.apk"))

    def test_inspection_shares_one_time_limit(self):
        adb = self.install_adb()
        given = []
        control = mock.Mock(run_blocking=lambda work, timeout: time.sleep(0.3) or work())
        with mock.patch.object(tools.Runner, "run", lambda runner, path, arguments, timeout: given.append(timeout)):
            with self.assertRaises(AttributeError):
                tools.inspect("adb", adb, control, 1.0)
        self.assertLess(given[0], 0.75)

    def test_adb_needs_fastboot_and_a_version(self):
        adb = self.install_adb()
        self.tools.answers["adb version"] = "something else"
        self.assert_rejected("tool-invalid", "tools.adb", "tools.adb", str(adb))
        adb.with_name("fastboot.exe").unlink()
        self.assert_rejected("fastboot-missing", "tools.adb", "tools.adb", str(adb))

    def test_lock_blocks_only_tool_paths(self):
        with locks.hold(AppFolder(self.app), locks.DEVICE, "root", "QV71TEST00A2"):
            self.assert_rejected("locked", "tools.adb", "tools.adb", "", code=1)
            self.assertEqual(self.set("language", "ja-JP")["exitCode"], 0)
            [lock] = self.run_json("config", "show")["data"]["locks"]
            self.assertEqual((lock["target"], lock["task"]), ("device", "root"))
            self.assertNotIn("QV71TEST00A2", str(list((self.app / "data" / "locks").iterdir())))
            with self.assertRaises(EngineError), locks.hold(AppFolder(self.app), locks.DEVICE, "efs", "QV71TEST00A2"):
                pass
            with locks.hold(AppFolder(self.app), locks.DEVICE, "efs", "HQ63TEST00K9"):
                pass
        self.assertEqual(self.run_json("config", "show")["data"]["locks"], [])

    def test_lock_taken_during_inspection(self):
        adb = self.install_adb()
        with locks.hold(AppFolder(self.app), locks.PATCHES, "patches.update"):
            held = locks.active_locks(AppFolder(self.app))
        with mock.patch.object(locks, "active_locks", side_effect=[[], held]):
            self.assert_rejected("locked", "tools.adb", "tools.adb", str(adb), code=1)
        self.assertFalse((self.app / "data" / "settings.json").exists())

    def test_lock_of_finished_process_is_ignored(self):
        folder = AppFolder(self.app)
        with locks.hold(folder, locks.PATCHES, "patches.update"):
            path = folder.locks / "patches.json"
            content = json.loads(path.read_text(encoding="utf-8"))
            # 같은 PID를 다른 프로세스가 다시 쓰는 경우.
            path.write_text(json.dumps(content | {"processStart": "1"}), encoding="utf-8")
            self.assertEqual(locks.active_locks(folder), [])
            path.write_text("{", encoding="utf-8")
            self.assertEqual(locks.active_locks(folder), [])

    def test_lock_left_before_reboot_is_ignored(self):
        folder = AppFolder(self.app)
        lock = {"formatVersion": 1, "target": "device", "task": "root", "pid": os.getpid(), "processStart": "1"}
        # 시작 시각을 읽을 수 없는 시스템 프로세스가 같은 PID를 쓰는 경우.
        with mock.patch.object(winapi, "process_start_id", return_value=""):
            for started, expected in (("2020-01-01T00:00:00Z", 0), (datetime.now(timezone.utc).isoformat(), 1)):
                files.write_json(folder.locks / "device.json", lock | {"startedAt": started})
                self.assertEqual(len(locks.active_locks(folder)), expected, started)

    def test_unreadable_lock_is_held(self):
        folder = AppFolder(self.app)
        with locks.hold(folder, locks.PATCHES, "patches.update"):
            with exclusive(folder.locks / "patches.json"):
                [lock] = locks.active_locks(folder)
                self.assertEqual((lock["target"], lock["task"]), ("patches", ""))
                datetime.fromisoformat(lock["startedAt"])
                with self.assertRaises(EngineError) as caught, locks.hold(folder, locks.PATCHES, "patches.update"):
                    pass
                self.assertEqual(caught.exception.reason, "locked")

    def test_lock_release_does_not_change_the_result(self):
        folder = AppFolder(self.app)
        path = folder.locks / "patches.json"
        with locks.hold(folder, locks.PATCHES, "patches.update"):
            reader = open(path, "rb")
            threading.Timer(0.2, reader.close).start()
        self.assertFalse(path.exists())
        with mock.patch.object(files, "remove", side_effect=PermissionError):
            with locks.hold(folder, locks.PATCHES, "patches.update"):
                pass

    def test_settings_are_read_again_while_another_engine_saves(self):
        self.set("patches.repository", "someone/fork")
        path = self.app / "data" / "settings.json"
        holder = exclusive(path)
        holder.__enter__()
        threading.Timer(0.2, holder.__exit__, (None, None, None)).start()
        values = self.values(self.run_json("config", "show"))
        self.assertEqual(values["patches.repository"]["value"], "someone/fork")
        with exclusive(path):
            self.assertTrue(self.values(self.run_json("config", "show"))["patches.repository"]["isDefault"])
        self.assertIn('"unreadable": ["settings.json"]', self.read_log())

    def test_unknown_keys_are_kept(self):
        self.write_settings({"formatVersion": 1, "settings": {"future.key": 1, "language": "ja-JP"}})
        self.set("agreement.version", "1")
        self.assertEqual(
            self.read_settings()["settings"], {"future.key": 1, "language": "ja-JP", "agreement.version": "1"}
        )

    def test_a_tool_that_is_not_used_any_more(self):
        """v0.36까지 저장한 UnSIN의 경로."""
        self.write_settings({"formatVersion": 1, "settings": {"tools.unsin": "C:\\unsin.exe", "language": "ja-JP"}})
        values = self.values(self.run_json("config", "show"))
        self.assertEqual((values["language"]["value"], "tools.unsin" in values), ("ja-JP", False))
        self.assertEqual(self.run_json("version")["exitCode"], 0)
        self.assertEqual(self.set("language", "ko-KR")["exitCode"], 0)
        self.assert_rejected("invalid-args", "tools.unsin", "tools.unsin", "")

    def test_newer_format_is_not_overwritten(self):
        newer = {"formatVersion": 2, "settings": {"language": "ja-JP"}}
        self.write_settings(newer)
        self.assertEqual(self.values(self.run_json("config", "show"))["language"]["value"], "system")
        self.assert_rejected("save-failed", "language", "language", "ko-KR", code=1)
        self.assertEqual(self.read_settings(), newer)

    def test_wrong_shape_is_set_aside(self):
        wrong = {"formatVersion": 1, "settings": ["patches.channel", "lab"]}
        self.write_settings(wrong)
        self.assertEqual(self.set("language", "ja-JP")["exitCode"], 0)
        kept = (self.app / "data" / "settings.damaged.json").read_text(encoding="utf-8")
        self.assertEqual(json.loads(kept), wrong)

    def test_damaged_file_is_set_aside(self):
        self.write_settings(None)
        self.assertEqual(self.set("language", "ja-JP")["exitCode"], 0)
        self.assertEqual(self.read_settings()["settings"], {"language": "ja-JP"})
        self.assertTrue((self.app / "data" / "settings.damaged.json").exists())

    def test_unwritable_folder(self):
        # data 자리에 파일이 있으면 폴더를 만들 수 없다. 조회는 계속된다.
        (self.app / "data").write_text("")
        self.assert_rejected("save-failed", "language", "language", "ja-JP", code=1)
        self.assertEqual(self.run_json("config", "show")["exitCode"], 0)
        self.assertEqual(self.run_json("patches", "status")["data"]["integrity"], "none")

    def test_busy_settings_file(self):
        path = AppFolder(self.app).locks / "settings.lock"
        with mock.patch.object(settings, "_LOCK_TIMEOUT", 0.1), files.file_lock(path, 1):
            self.assert_rejected("save-failed", "language", "language", "ja-JP", code=1)

    def test_cancel_before_saving(self):
        adb = self.install_adb()
        self.tools.answers["adb version"] = lambda: self.cancel() or "Android Debug Bridge version 1.0.41\n"
        result = self.set("tools.adb", str(adb))
        self.assertEqual((result["exitCode"], result["cancelRequested"]), (4, True))
        self.assertFalse((self.app / "data" / "settings.json").exists())

    def test_human_errors(self):
        code, text = self.run_text("config", "set", "tools.adb", str(self.app / "adb.exe"))
        self.assertEqual((code, text), (5, ""))
        self.assertEqual(self.stderr.strip(), "파일을 찾을 수 없습니다.")

    def write_settings(self, content):
        path = self.app / "data" / "settings.json"
        path.parent.mkdir(exist_ok=True)
        path.write_text("{" if content is None else json.dumps(content), encoding="utf-8")


if __name__ == "__main__":
    unittest.main()
