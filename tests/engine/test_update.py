"""update check와 update install, 앱이 닫힌 뒤의 교체. GitHub 대신 127.0.0.1의 임시 서버를 쓰고 프로세스는 띄우지 않는다."""

import hashlib
import io
import json
import os
import shutil
import unittest
import zipfile
from unittest import mock

from support import EngineTest, exclusive
from test_patches_update import Answer, Server

from sonyvolte import files, github, locks, update, updater, winapi
from sonyvolte.commands import update as commands
from sonyvolte.paths import AppFolder

CURRENT, NEXT = "1.0-dev5", "1.0-dev6"
OLD_FILES = {
    "SonyVoLTE.exe": b"app 5",
    "bin/SonyVoLTE.dll": b"dll 5",
    "bin/old/gone.dll": b"gone",
    "bin/same.dll": b"same",
    "cli/sonyvolte.exe": b"cli 5",
    "cli/runtime/engine.zip": b"engine 5",
    "lang/ko-KR.json": b"{}",
    "lang/old.json": b"old",
}
NEW_FILES = {
    "SonyVoLTE.exe": b"app 6",
    "bin/SonyVoLTE.dll": b"dll 6",
    "bin/added/new.dll": b"added",
    "bin/same.dll": b"same",
    "cli/sonyvolte.exe": b"cli 6",
    "cli/runtime/engine.zip": b"engine 6",
    "lang/ko-KR.json": b'{"new": 1}',
}


def file_list(version, contents):
    listed = {path: hashlib.sha256(data).hexdigest() for path, data in contents.items()}
    return json.dumps({"formatVersion": 1, "version": version, "files": listed}).encode()


def pack(entries):
    content = io.BytesIO()
    with zipfile.ZipFile(content, "w", zipfile.ZIP_DEFLATED) as archive:
        for path, data in entries.items():
            archive.writestr(f"SonyVoLTE/{path}", data)
    return content.getvalue()


class OrderTest(unittest.TestCase):
    def test_order(self):
        versions = ["1.0-dev1", "1.0-dev2", "1.0-dev10", "1.0", "1.0-hotfix1", "1.0-hotfix2", "1.1-dev1", "1.1", "1.10", "2.0"]
        self.assertEqual(sorted(reversed(versions), key=update.version_order), versions)

    def test_other_formats(self):
        for version in ("", "v1.0", "1", "1.0.0", "1.0-dev", "1.0-dev0", "1.0-beta1", "1.0 ", "１.0", "1.0-dev1\n", "1.0-LAB"):
            with self.subTest(version):
                self.assertIsNone(update.version_order(version))


class ReleasesTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.server = Server()
        self.addCleanup(self.server.close)
        self.started = []
        for patch in (
            mock.patch.object(github, "_API", f"{self.server.url}/api"),
            mock.patch.object(github, "_SECURE", "http://"),
            mock.patch.object(github, "RETRY_DELAY", 0.01),
            mock.patch.dict(os.environ, {"no_proxy": "*"}),
            mock.patch.object(commands, "__version__", CURRENT),
            mock.patch.object(updater, "_launch", lambda command, flags=0: self.started.append(command)),
            mock.patch.object(winapi, "processes", lambda: []),
        ):
            patch.start()
            self.addCleanup(patch.stop)
        self.folder = AppFolder(self.app)
        shutil.rmtree(self.app / "lang")
        self.write(OLD_FILES | {"bin/release.json": file_list(CURRENT, OLD_FILES)})
        self.entries = NEW_FILES | {"bin/release.json": file_list(NEXT, NEW_FILES)}
        self.publish(self.release(NEXT, pack(self.entries)))

    def write(self, contents):
        for path, data in contents.items():
            target = self.app / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)

    def read(self):
        """data 밖의 파일과 내용."""
        return {
            path.relative_to(self.app).as_posix(): path.read_bytes()
            for path in self.app.rglob("*")
            if path.is_file() and path.relative_to(self.app).parts[0] != "data" and path.name != "defaults.json"
        }

    def release(self, version, content=b"zip", **more):
        name = f"SonyVoLTE-{version}.zip"
        self.server.pages[f"/file/{name}"] = content
        asset = {
            "name": name,
            "state": "uploaded",
            "size": len(content),
            "digest": f"sha256:{hashlib.sha256(content).hexdigest()}",
            "browser_download_url": f"{self.server.url}/file/{name}",
        }
        return {
            "tag_name": version,
            "draft": False,
            "prerelease": "-dev" in version,
            "published_at": "2027-01-02T00:00:00Z",
            "assets": [{"name": "ko-KR.json"}, asset],
        } | more

    def publish(self, *releases):
        self.server.pages["/api/repos/hanabi-flex/sony-volte-patch-tools/releases?per_page=100&page=1"] = list(releases)

    def latest(self, current, *releases):
        self.publish(*releases)
        with mock.patch.object(commands, "__version__", current):
            data = self.run_json("update", "check")["data"]
        return data["latest"], data["isAvailable"]


class CheckTest(ReleasesTest):
    def test_available(self):
        self.assertEqual(
            self.run_json("update", "check")["data"],
            {
                "current": CURRENT,
                "latest": NEXT,
                "isAvailable": True,
                "publishedAt": "2027-01-02T00:00:00Z",
                "url": f"https://github.com/hanabi-flex/sony-volte-patch-tools/releases/tag/{NEXT}",
                "bytes": len(pack(self.entries)),
                "canInstall": True,
                "isReplacing": False,
            },
        )

    def test_dev_versions_are_for_dev_users(self):
        releases = [self.release(version) for version in ("1.1-dev1", "1.0-hotfix1", "1.0", "1.0-dev9")]
        self.assertEqual(self.latest("1.0-dev5", *releases), ("1.1-dev1", True))
        self.assertEqual(self.latest("1.0", *releases), ("1.0-hotfix1", True))
        self.assertEqual(self.latest("1.0-hotfix1", *releases), ("1.0-hotfix1", False))
        self.assertEqual(self.latest("1.0", self.release("1.1", prerelease=True)), (None, False))

    def test_skipped_releases(self):
        uploading = self.release("1.9")
        uploading["assets"][1]["state"] = "starter"
        releases = [
            self.release("2.0", draft=True, published_at=None),
            self.release("v1.5"),
            self.release("1.8", assets=[]),
            uploading,
            self.release("1.0-dev4"),
        ]
        self.assertEqual(self.latest("1.0-dev5", *releases), ("1.0-dev4", False))
        self.assertEqual(self.latest("1.0-dev5"), (None, False))

    def test_cannot_install(self):
        without_digest = self.release(NEXT)
        without_digest["assets"][1]["digest"] = None
        self.publish(without_digest)
        self.assertFalse(self.run_json("update", "check")["data"]["canInstall"])
        self.publish(self.release(NEXT))
        self.assertTrue(self.run_json("update", "check")["data"]["canInstall"])
        (self.app / "bin/release.json").unlink()
        self.assertFalse(self.run_json("update", "check")["data"]["canInstall"])
        self.assertEqual(self.run_json("update", "install", "--yes")["reason"], "update-unsupported")

    def test_errors(self):
        path = "/api/repos/hanabi-flex/sony-volte-patch-tools/releases?per_page=100&page=1"
        self.server.pages[path] = Answer(status=403, x_ratelimit_remaining="0")
        self.assertEqual(self.run_json("update", "check")["reason"], "ratelimit")
        self.server.pages[path] = b"<html>"
        self.assertEqual(self.run_json("update", "check")["reason"], "http")


class InstallTest(ReleasesTest):
    def install(self, *options):
        return self.run_json("update", "install", "--yes", *options)

    def assert_untouched(self, result, reason):
        self.assertEqual((result["reason"], result["data"].get("isReplacing")), (reason, None))
        self.assertEqual(self.read(), OLD_FILES | {"bin/release.json": file_list(CURRENT, OLD_FILES)})
        self.assertEqual(self.started, [])
        self.assertFalse(self.folder.update.exists())

    def finish(self):
        with mock.patch.object(updater, "CLOSE_LIMIT", 0.0), mock.patch.object(updater, "MOVE_LIMIT", 0.0):
            return updater.finish(self.folder, self.started.append)

    def test_install(self):
        events, result = self.run_events("update", "install", "--yes", "--restart")
        self.assertTrue(result["data"]["isReplacing"])
        steps = [event["nameKey"] for event in events if event["type"] == "step" and event["phase"] == "start"]
        self.assertEqual(steps, ["common.step.update.download", "common.step.update.prepare"])
        self.assertEqual([event for event in events if event["type"] == "progress"][-1]["value"], 1.0)
        # 준비만 했다. 잠금은 풀려 있고 기록은 남기지 않는다.
        self.assertEqual(self.read(), OLD_FILES | {"bin/release.json": file_list(CURRENT, OLD_FILES)})
        self.assertEqual(self.started, [[str(self.folder.update / "runner" / "sonyvolte.exe"), "--apply-update"]])
        self.assertEqual((self.folder.update / "runner/runtime/engine.zip").read_bytes(), b"engine 5")
        self.assertFalse((self.folder.update / "new/bin/same.dll").exists())
        self.assertEqual(locks.active_locks(self.folder), [])
        self.assertEqual(self.record_ids(), [])

        # 사용자의 파일은 남는다.
        mine = {"lang/fr-FR.json": b"mine"}
        self.write(mine | {"data/settings.json": b"{}", "data/backup/efs.img": b"backup"})
        self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read(), self.entries | mine)
        self.assertFalse((self.app / "bin/old").exists())
        self.assertEqual((self.app / "data/backup/efs.img").read_bytes(), b"backup")
        self.assertEqual(self.started[1:], [[str(self.folder.executable), "--update=done"]])
        self.assertEqual({path.name for path in self.folder.update.iterdir()}, {"runner"})
        self.assertIn("update apply\t0", self.read_log())
        self.assertIsNone(self.finish())

        # 사용자가 그사이 앱을 실행해 기다리던 엔진은 앱만 다시 실행한다.
        self.assertIsNone(updater.finish(self.folder, self.started.append, restarts=True))
        self.assertEqual(self.started[2:], [[str(self.folder.executable), "--update=none"]])

    def test_cli_does_not_start_the_app(self):
        self.install()
        self.assertEqual(self.finish(), "done")
        self.assertEqual(len(self.started), 1)

    def test_needs_confirmation(self):
        result = self.run_json("update", "install")
        self.assertEqual((result["exitCode"], result["reason"]), (3, "confirm-needed"))
        self.assertEqual(result["data"]["plan"]["version"], NEXT)
        self.assertEqual(self.run_json("plan", "update", "install")["data"]["outputs"], [{"path": str(self.app), "exists": True}])

    def test_already_latest(self):
        self.publish(self.release(CURRENT))
        result = self.install()
        self.assertEqual((result["exitCode"], result["data"]["isReplacing"]), (0, False))
        self.assertEqual(self.started, [])

    def test_app_is_running(self):
        with mock.patch.object(updater, "is_app_running", lambda folder: True):
            self.assert_untouched(self.install(), "app-running")
            self.assertEqual(self.install("--restart")["exitCode"], 0)

    def test_running_processes(self):
        found = [(4, 0, "SonyVoLTE.exe"), (5, 0, "sonyvolte.exe"), (6, 0, "sonyvolte.exe"), (os.getpid(), 0, "sonyvolte.exe")]
        paths = {4: self.app / "SonyVoLTE.exe", 5: self.app / "cli/sonyvolte.exe", 6: self.app / "data/update/runner/sonyvolte.exe"}
        with (
            mock.patch.object(winapi, "processes", lambda: found),
            mock.patch.object(winapi, "process_path", lambda pid: str(paths.get(pid, ""))),
        ):
            self.assertTrue(updater.is_app_running(self.folder))
            self.assertEqual(updater._find_running(self.folder, (self.folder.executable, self.folder.cli)), [4, 5])

    def test_locked(self):
        with locks.hold(self.folder, locks.DEVICE, "run flash", "serial"):
            self.assert_untouched(self.install(), "locked")
        with locks.hold(self.folder, locks.UPDATE, "update install"):
            self.assertEqual(self.run_json("patches", "cache", "clear", "--yes")["reason"], "locked")

    def test_damaged_download(self):
        release = self.release(NEXT, pack(self.entries))
        release["assets"][1]["digest"] = f"sha256:{'0' * 64}"
        self.publish(release)
        self.assert_untouched(self.install(), "integrity")
        release["assets"][1]["size"] -= 1
        self.publish(release)
        self.assert_untouched(self.install(), "integrity")

    def test_wrong_archives(self):
        listed = file_list(NEXT, NEW_FILES)
        outside = NEW_FILES | {"../outside.txt": b"x"}
        data = NEW_FILES | {"data/settings.json": b"x"}
        without_cli = {path: content for path, content in NEW_FILES.items() if path != "cli/sonyvolte.exe"}
        for name, entries in {
            "no list": NEW_FILES,
            "other version": NEW_FILES | {"bin/release.json": file_list("1.0", NEW_FILES)},
            "extra file": NEW_FILES | {"bin/release.json": listed, "bin/extra.dll": b"x"},
            "missing file": without_cli | {"bin/release.json": listed},
            "other content": NEW_FILES | {"bin/release.json": listed, "bin/SonyVoLTE.dll": b"x"},
            "outside": outside | {"bin/release.json": file_list(NEXT, outside)},
            "data": data | {"bin/release.json": file_list(NEXT, data)},
            "no cli": without_cli | {"bin/release.json": file_list(NEXT, without_cli)},
            "not json": NEW_FILES | {"bin/release.json": b"["},
        }.items():
            with self.subTest(name):
                self.publish(self.release(NEXT, pack(entries)))
                self.assert_untouched(self.install(), "integrity")
        self.publish(self.release(NEXT, b"not a zip"))
        self.assert_untouched(self.install(), "integrity")

    def test_cannot_start_the_helper(self):
        with mock.patch.object(updater, "_launch", side_effect=FileNotFoundError):
            self.assert_untouched(self.install(), "command-failed")

    def test_cannot_save(self):
        with mock.patch.object(shutil, "copytree", side_effect=OSError(28, "full")):
            self.assert_untouched(self.install(), "save-failed")

    def test_edited_files(self):
        """새 버전에도 있는 파일은 바꾸고, 새 버전에 없는 파일은 사용자가 고쳤으면 남긴다."""
        self.write({"lang/ko-KR.json": b"edited", "lang/old.json": b"edited"})
        self.install()
        self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read(), self.entries | {"lang/old.json": b"edited"})
        self.assertEqual(self.read_replaced(), {"lang/ko-KR.json": b"edited"})

    def test_added_file_with_the_name_of_a_new_file(self):
        self.write({"bin/added/new.dll": b"mine"})
        self.install()
        self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read(), self.entries)
        self.assertEqual(self.read_replaced(), {"bin/added/new.dll": b"mine"})

    def read_replaced(self):
        root = self.app / "data/replaced" / NEXT
        return {path.relative_to(root).as_posix(): path.read_bytes() for path in root.rglob("*") if path.is_file()}

    def interrupt(self, count, is_reverting=False):
        """파일을 count번 옮긴 뒤 PC가 꺼졌다."""
        move, done = os.replace, 0

        def stop(source, target):
            nonlocal done
            if "apply.json" in str(source) or "locks" in str(source):
                return move(source, target)
            if is_reverting and done == 2:
                done = 100
                raise OSError
            if done - (100 if is_reverting else 0) >= count:
                raise KeyboardInterrupt
            done += 1
            return move(source, target)

        with mock.patch.object(os, "replace", stop), self.assertRaises(KeyboardInterrupt):
            self.finish()

    def test_data_copied_to_another_folder(self):
        """멈춘 교체가 든 data를 새로 푼 앱 폴더로 복사해도 그 폴더의 파일을 바꾸지 않는다."""
        other = {path: data + b" other" for path, data in NEW_FILES.items()}
        new = self.entries
        old = OLD_FILES | {"bin/release.json": file_list(CURRENT, OLD_FILES)}
        later = other | {"bin/release.json": file_list("1.0", other)}
        for name, count, is_reverting, contents in (
            ("prepared", None, False, later),
            ("later version", 5, False, later),
            ("same version", 5, False, new),
            ("reverting", 1, True, new),
        ):
            with self.subTest(name):
                self.reset()
                self.install("--restart")
                if count is not None:
                    self.interrupt(count, is_reverting)
                for path in self.read():
                    (self.app / path).unlink()
                self.write(contents)
                self.started.clear()
                self.assertEqual(self.finish(), "foreign")
                self.assertEqual(self.read(), contents)
                self.assertEqual(self.started, [[str(self.folder.executable), "--update=none"]])
                self.assertIsNone(updater.read_plan(self.folder))

    def test_data_copied_to_the_previous_version(self):
        """옮긴 파일이 모두 이전 파일로 돌아가 있으면 되돌린 것으로 본다."""
        old = self.read()
        self.install("--restart")
        self.interrupt(5)
        for path in self.read():
            (self.app / path).unlink()
        self.write(old)
        self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), old)

    def test_file_edited_after_an_interruption(self):
        """멈춘 뒤에 사용자가 고친 파일이 있어도 마치거나 되돌리고, 고친 파일은 복사해 둔다."""
        before = self.read()
        for count in range(1, 11):
            for path in ("lang/ko-KR.json", "SonyVoLTE.exe"):
                for is_missing in (False, True):
                    with self.subTest(count=count, path=path, is_missing=is_missing):
                        self.reset()
                        shutil.rmtree(self.app / "data/replaced", ignore_errors=True)
                        self.install()
                        self.interrupt(count)
                        self.write({path: b"edited"})
                        if is_missing:
                            (self.folder.update / "new/bin/release.json").unlink()
                        status = self.finish()
                        files = self.read()
                        self.assertEqual(status, "failed" if is_missing else "done")
                        wanted = before if is_missing else self.entries
                        self.assertEqual({name for name in files if files[name] != wanted.get(name)} - {path}, set())
                        self.assertEqual(files.keys(), wanted.keys())
                        self.assertTrue(files[path] == b"edited" or self.read_replaced().get(path) == b"edited")

    def test_removed_file_edited_after_preparing(self):
        self.install()
        self.write({"lang/old.json": b"edited"})
        self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read(), self.entries | {"lang/old.json": b"edited"})

    def test_every_edit_is_kept(self):
        """바뀐 뒤에 또 고쳐도 앞서 고친 파일의 복사본을 덮어쓰지 않는다."""
        self.write({"lang/ko-KR.json": b"first"})
        self.install()
        self.interrupt(13)
        self.assertEqual(self.read()["lang/ko-KR.json"], NEW_FILES["lang/ko-KR.json"])
        self.write({"lang/ko-KR.json": b"second"})
        self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read_replaced(), {"lang/ko-KR.json": b"first", "lang/ko-KR (2).json": b"second"})

    def test_file_added_in_place_of_a_removed_one(self):
        before = self.read()
        self.install()
        self.interrupt(3)
        self.assertNotIn("lang/old.json", self.read())
        self.write({"lang/old.json": b"mine"})
        with exclusive(self.app / "cli/runtime/engine.zip"):
            self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), before)
        self.assertEqual(self.read_replaced(), {"lang/old.json": b"mine"})

    def test_held_list(self):
        """목록을 읽지 못하면 어느 앱 폴더인지 모르므로 아무것도 바꾸지 않는다."""
        before = self.read()
        self.install()
        with exclusive(self.app / "bin/release.json"):
            self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), before)
        self.reset()
        self.install()
        self.interrupt(5)
        other = {path: data + b" other" for path, data in NEW_FILES.items()}
        contents = other | {"bin/release.json": file_list("1.0", other)}
        for path in self.read():
            (self.app / path).unlink()
        self.write(contents)
        with exclusive(self.app / "bin/release.json"):
            self.assertEqual(self.finish(), "incomplete")
        self.assertEqual(self.read(), contents)
        self.assertEqual(self.finish(), "foreign")
        self.assertEqual(self.read(), contents)

    def test_file_and_folder_swap_names(self):
        for old, new in (("skills/x", "skills/x/y.md"), ("skills/x/y.md", "skills/x")):
            newest = NEW_FILES | {new: b"new"}
            entries = newest | {"bin/release.json": file_list(NEXT, newest)}
            self.publish(self.release(NEXT, pack(entries)))
            for fails in (True, False):
                with self.subTest(old=old, fails=fails):
                    self.reset()
                    shutil.rmtree(self.app / "skills", ignore_errors=True)
                    self.write({old: b"old", "bin/release.json": file_list(CURRENT, OLD_FILES | {old: b"old"})})
                    before = self.read()
                    self.install()
                    if fails:
                        self.interrupt(len(NEW_FILES) + 6)
                        (self.folder.update / "new/bin/release.json").unlink()
                    self.assertEqual(self.finish(), "failed" if fails else "done")
                    self.assertEqual(self.read(), before if fails else entries)

    def test_folder_renamed_in_case_only(self):
        self.write({"skills/Old/x.md": b"x"})
        files = OLD_FILES | {"skills/Old/x.md": b"x"}
        self.write({"bin/release.json": file_list(CURRENT, files)})
        newest = NEW_FILES | {"skills/old/y.md": b"y"}
        entries = newest | {"bin/release.json": file_list(NEXT, newest)}
        self.publish(self.release(NEXT, pack(entries)))
        self.install()
        self.assertEqual(self.finish(), "done")
        self.assertEqual({path.casefold(): data for path, data in self.read().items()}, {p.casefold(): d for p, d in entries.items()})

    def test_missing_new_file_and_a_held_old_file(self):
        before = self.read()
        self.install()
        (self.folder.update / "new/cli/sonyvolte.exe").unlink()
        with exclusive(self.app / "cli/sonyvolte.exe"):
            self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), before)

    def test_missing_new_file_restores_everything(self):
        """백신이 풀어 둔 새 파일을 지웠다."""
        before = self.read()
        self.install()
        (self.folder.update / "new/cli/sonyvolte.exe").unlink()
        self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), before)
        self.reset()
        self.install()
        self.interrupt(3)
        (self.folder.update / "new/cli/sonyvolte.exe").unlink()
        self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), before)

    def test_edit_that_cannot_be_copied(self):
        """고친 파일을 복사하지 못하면 지우지 않고, 바꾸기 시작했으면 다음에 되돌린다."""
        before = self.read()
        self.write({"lang/ko-KR.json": b"mine"})
        self.install()
        with mock.patch.object(updater, "_copy", side_effect=OSError(28, "full")):
            self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), before | {"lang/ko-KR.json": b"mine"})
        self.install()
        self.interrupt(13)
        self.write({"SonyVoLTE.exe": b"edited"})
        with mock.patch.object(updater, "_copy", side_effect=OSError(28, "full")):
            self.assertEqual(self.finish(), "incomplete")
        self.assertEqual(self.read()["SonyVoLTE.exe"], b"edited")
        self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read_replaced(), {"lang/ko-KR.json": b"mine", "SonyVoLTE.exe": b"edited"})

    def test_edit_held_while_checking(self):
        self.install()
        self.write({"lang/ko-KR.json": b"mine"})
        find = updater._find_problem

        def hold(*args):
            with exclusive(self.app / "lang/ko-KR.json"):
                return find(*args)

        with mock.patch.object(updater, "_find_problem", hold):
            self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read(), self.entries)
        self.assertEqual(self.read_replaced(), {"lang/ko-KR.json": b"mine"})

    def test_missing_previous_file(self):
        """옮겨 둔 이전 파일이 없어졌으면 되돌리지 않고 새 버전으로 마친다."""
        self.install()
        self.interrupt(13)
        shutil.rmtree(self.folder.update / "old/lang")
        with mock.patch.object(updater, "_advance", side_effect=OSError):
            self.assertEqual(self.finish(), "incomplete")
        self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read(), self.entries)

    def test_new_file_removed_right_after_moving(self):
        """백신이 옮긴 새 파일을 바로 격리했다."""
        before = self.read()
        self.install()
        require = updater._require

        def remove(folder, paths):
            if "bin/added/new.dll" in paths:
                (self.app / "SonyVoLTE.exe").unlink()
            require(folder, paths)

        with mock.patch.object(updater, "_require", side_effect=remove):
            self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), before)

    def test_edited_file_whose_new_file_is_missing(self):
        before = self.read()
        self.install()
        self.write({"cli/sonyvolte.exe": b"mine"})
        (self.folder.update / "new/cli/sonyvolte.exe").unlink()
        self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), before | {"cli/sonyvolte.exe": b"mine"})

    def test_user_folder_in_the_way(self):
        before = self.read()
        self.install()
        self.interrupt(len(self.entries) + 4)
        self.assertNotIn("lang/old.json", self.read())
        self.write({"lang/old.json/mine.txt": b"mine"})
        (self.folder.update / "new/bin/release.json").unlink(missing_ok=True)
        (self.folder.update / "new/SonyVoLTE.exe").unlink(missing_ok=True)
        with mock.patch.object(updater, "_advance", side_effect=OSError):
            self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), before)
        self.assertEqual(self.read_replaced(), {"lang/old.json/mine.txt": b"mine"})

    def test_user_file_and_folder_share_a_name(self):
        """남겨 둔 파일의 이름이 폴더가 되어야 해도 둘 다 남긴다."""
        self.write({"bin/added/new.dll/mine.txt": b"folder"})
        self.install()
        self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read(), self.entries)
        self.reset()
        self.write({"bin/added/new.dll": b"file"})
        (self.app / "data/replaced" / NEXT / "bin/added/new.dll/mine.txt").unlink()
        (self.app / "data/replaced" / NEXT / "bin/added/new.dll").rmdir()
        (self.app / "data/replaced" / NEXT / "bin/added").rmdir()
        (self.app / "data/replaced" / NEXT / "bin/added").write_bytes(b"earlier")
        self.install()
        self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read_replaced(), {"bin/added": b"earlier", "bin/added (2)/new.dll": b"file"})

    def test_discarded_by_the_app(self):
        before = self.read()
        self.install("--restart")

        def discard(*_):
            (self.folder.update / "apply.json").unlink(missing_ok=True)
            return [4]

        with mock.patch.object(updater, "_find_running", discard), mock.patch.object(updater, "CLOSE_LIMIT", 5.0):
            self.assertIsNone(updater.finish(self.folder, self.started.append))
        self.assertEqual(self.read(), before)
        self.assertEqual(len(self.started), 1)

    def test_unfinished_replacement(self):
        """두 버전이 섞인 동안에는 다른 작업을 막고, 새 버전을 찾지 않고 이어서 한다."""
        self.install()
        self.interrupt(9)
        self.assertEqual(self.run_json("patches", "cache", "clear", "--yes")["reason"], "locked")
        with mock.patch.object(updater, "_find_running", lambda *_: [4]):
            self.assertEqual(self.finish(), "incomplete")
        self.server.pages.clear()
        with mock.patch.object(commands, "__version__", NEXT):
            self.assertEqual(self.run_json("plan", "update", "install")["data"]["version"], NEXT)
            # 백신이 막으면 되돌릴 파일을 남긴다.
            shutil.rmtree(self.folder.update / "runner")
            with mock.patch.object(updater, "_launch", side_effect=FileNotFoundError):
                self.assertEqual(self.install()["reason"], "command-failed")
            self.assertTrue(updater.has_started(self.folder))
            result = self.install("--restart")
        self.assertEqual((result["data"]["latest"], result["data"]["isReplacing"]), (NEXT, True))
        self.assertTrue((self.folder.update / "runner/sonyvolte.exe").exists())
        self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read(), self.entries)

    def test_newer_version_replaces_a_prepared_one(self):
        self.install()
        newest = NEW_FILES | {"SonyVoLTE.exe": b"app 7"}
        entries = newest | {"bin/release.json": file_list("1.0-dev7", newest)}
        self.publish(self.release("1.0-dev7", pack(entries)))
        self.install()
        self.assertEqual(self.finish(), "done")
        self.assertEqual(self.read(), entries)

    def test_read_only_files(self):
        """앞선 업데이트가 남긴 읽기 전용 파일을 지우고, 지우지 못하면 시작하지 않는다."""
        left = self.folder.update / "old/SonyVoLTE.exe"
        left.parent.mkdir(parents=True)
        left.write_bytes(b"app 4")
        left.chmod(0o444)
        with exclusive(left), mock.patch.object(update, "_CLEAR_LIMIT", 0.0):
            self.assertEqual(self.install()["reason"], "save-failed")
        for path in self.read():
            (self.app / path).chmod(0o444)
        self.install()
        self.assertEqual(self.finish(), "done")
        self.assertEqual({path.name for path in self.folder.update.iterdir()}, {"runner"})
        for path in self.read():
            (self.app / path).chmod(0o666)

    def test_data_on_another_drive(self):
        stat = os.stat

        def other_drive(path, *arguments, **options):
            found = stat(path, *arguments, **options)
            return mock.Mock(st_dev=1) if str(path).endswith("update") else found

        with mock.patch.object(update.os, "stat", other_drive):
            self.assertEqual(self.install()["reason"], "update-unsupported")

    def test_held_file_restores_everything(self):
        before = self.read()
        self.install("--restart")
        with exclusive(self.app / "cli/runtime/engine.zip"):
            self.assertEqual(self.finish(), "failed")
        self.assertEqual(self.read(), before)
        self.assertFalse((self.app / "bin/added").exists())
        self.assertEqual(self.started[1:], [[str(self.folder.executable), "--update=failed"]])
        self.assertIsNone(updater.read_plan(self.folder))

    def test_app_stays_open(self):
        before = self.read()
        self.install("--restart")
        with mock.patch.object(updater, "_find_running", lambda *_: [4]):
            self.assertEqual(self.finish(), "inuse")
        # 앱이 열려 있으면 다시 실행하지 않는다.
        self.assertEqual(len(self.started), 1)
        self.assertEqual(self.read(), before)
        self.assertIsNone(updater.read_plan(self.folder))

    def test_other_task_started(self):
        before = self.read()
        self.install()
        with locks.hold(self.folder, locks.PATCHES, "patches update"):
            self.assertEqual(self.finish(), "inuse")
        self.assertEqual(self.read(), before)

    def test_resumes_after_any_interruption(self):
        """파일을 옮기다 PC가 꺼져도 다시 실행하면 이어서 마친다. 되돌리던 중이면 끝까지 되돌린다."""
        before, held = self.read(), self.app / "SonyVoLTE.exe"
        move = os.replace
        for is_reverting in (False, True):
            for count in range(40):
                with self.subTest(is_reverting=is_reverting, count=count):
                    self.reset()
                    self.install()
                    done = 0

                    def stop(source, target):
                        nonlocal done
                        if "apply.json" in str(source):
                            return move(source, target)
                        if is_reverting and str(target).endswith("SonyVoLTE.dll") and "new" in str(source) and done < 100:
                            done += 100
                            raise OSError
                        if (done - 100 if is_reverting else done) >= count:
                            raise KeyboardInterrupt
                        if done >= (100 if is_reverting else 0):
                            done += 1
                        return move(source, target)

                    was_stopped = False
                    with mock.patch.object(os, "replace", stop):
                        try:
                            self.finish()
                        except KeyboardInterrupt:
                            was_stopped = True
                    if was_stopped:
                        self.assertEqual(self.finish(), "failed" if is_reverting and done >= 100 else "done")
                    self.assertEqual(self.read(), before if is_reverting and done >= 100 else self.entries)
                if not was_stopped:
                    break
            self.assertGreater(count, 3)
            self.assertFalse(was_stopped)

    def reset(self):
        for path in self.read():
            (self.app / path).unlink()
        self.write(OLD_FILES | {"bin/release.json": file_list(CURRENT, OLD_FILES)})
        shutil.rmtree(self.folder.update, ignore_errors=True)

    def test_unfinished_replacement_is_resumed(self):
        """바꾸다 만 폴더에서 다시 설치하면 새로 받지 않고 이어서 마친다."""
        self.install()
        self.server.requests.clear()
        self.install("--restart")
        self.assertTrue(updater.read_plan(self.folder).restarts)
        self.assertTrue(self.install()["data"]["isReplacing"])
        self.assertEqual([path for path in self.server.requests if path.startswith("/file/")], [])
        self.assertEqual(self.finish(), "done")
        self.assertEqual(len(self.started), 3)

    def test_plan_outside_the_folder(self):
        for path in ("../x", "data/settings.json", "C:/x", "bin//x", 1):
            with self.subTest(path):
                files.write_json(
                    self.folder.update / "apply.json",
                    {"formatVersion": 1, "version": NEXT, "restarts": True, "changed": {"a": [None, "0"]}, "removed": [path], "kept": [], "isReverting": False},
                )
                self.assertIsNone(updater.read_plan(self.folder))


if __name__ == "__main__":
    unittest.main()
