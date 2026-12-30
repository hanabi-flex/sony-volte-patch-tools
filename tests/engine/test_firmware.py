import hashlib
import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from support import EngineTest

from sonyvolte import winapi


def junction(link: Path, target: Path) -> None:
    """관리자 권한 없이 만들 수 있는 링크."""
    subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(target)], check=True, capture_output=True)


class FirmwareTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.folder = Path(tempfile.mkdtemp(prefix="sonyvolte-fw-"))
        self.addCleanup(shutil.rmtree, self.folder, ignore_errors=True)

    def add(self, *names, size=3):
        for name in names:
            path = self.folder / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"x" * size)

    def snapshot(self):
        return sorted(
            (str(path.relative_to(self.folder)), path.read_bytes() if path.is_file() else None)
            for path in self.folder.rglob("*")
        )

    def inspect(self, folder=None):
        return self.run_json("firmware", "inspect-folder", "--folder", str(folder or self.folder))

    def check(self, folder=None):
        return self.inspect(folder)["data"]["check"]

    def plan(self, *options):
        """계획만 세우고 폴더를 바꾸지 않았는지도 본다."""
        before = self.snapshot()
        result = self.run_json("plan", "firmware", "prepare-update", "--folder", str(self.folder), *options)
        self.assertEqual(self.snapshot(), before)
        return result


class InspectTest(FirmwareTest):
    def test_counts_only_files_directly_below(self):
        self.add("system.sin", "Modem_1.SIN", "modem_2.sin", "dsp_x.sin", "boot/modem_3.sin", "readme.txt")
        before = self.snapshot()
        result = self.inspect()
        self.assertEqual(
            (result["exitCode"], result["data"]),
            (0, {"check": "ok", "sinCount": 4, "modemCount": 2, "dspCount": 1, "hasTaDump": False}),
        )
        self.assertEqual(self.snapshot(), before)

    def test_ta_dump_is_found_at_any_depth(self):
        self.add("system.sin", "old/TaDump/2/1.ta")
        self.assertTrue(self.inspect()["data"]["hasTaDump"])

    def test_folder_without_sin_files(self):
        self.add("boot/modem_3.sin")
        self.assertEqual(self.check(), "nosin")
        self.assertIn(".sin", self.run_text("firmware", "inspect-folder", "--folder", str(self.folder))[1])

    def test_missing_folder_and_file(self):
        self.add("system.sin")
        for path in (self.folder / "none", self.folder / "system.sin"):
            result = self.inspect(path)
            self.assertEqual((result["exitCode"], result["reason"]), (5, "folder-unusable"))
        self.assertEqual(self.run_json("firmware", "inspect-folder")["args"], {"name": "--folder"})

    def test_folder_or_file_without_permission_is_read_only(self):
        self.add("system.sin")
        for access in (winapi.FILE_ADD_FILE, winapi.DELETE):
            with mock.patch.object(winapi, "is_denied", lambda path, wanted, access=access: wanted == access):
                self.assertEqual(self.check(), "readonly")

    def test_permission_check_does_not_write(self):
        self.add("system.sin")
        self.assertFalse(winapi.is_denied(str(self.folder), winapi.FILE_ADD_FILE))
        self.assertFalse(winapi.is_denied(str(self.folder / "system.sin"), winapi.DELETE))
        user = os.environ["USERNAME"]
        subprocess.run(["icacls", str(self.folder), "/deny", f"{user}:(WD)"], check=True, capture_output=True)
        try:
            self.assertEqual(self.check(), "readonly")
        finally:
            subprocess.run(["icacls", str(self.folder), "/remove:d", user], check=True, capture_output=True)

    def test_unsafe_folders(self):
        windows, profile = winapi.known_folder(winapi.WINDOWS), winapi.known_folder(winapi.PROFILE)
        inside_app = self.app / "data" / "work"
        inside_app.mkdir(parents=True)
        for path in (
            Path(windows).anchor,
            windows,
            f"\\\\?\\{windows}",
            f"{windows}\\System32",
            f"{windows}\\System32\\..",
            winapi.known_folder(winapi.PROGRAM_FILES),
            profile,
            os.path.dirname(profile),
            profile.upper(),
            winapi.known_folder(winapi.LOCAL_APP_DATA),
            self.app,
            inside_app,
        ):
            data = self.inspect(path)["data"]
            self.assertEqual((data["check"], data["sinCount"]), ("unsafe", 0), path)

    def test_default_folders_and_their_parents_are_unsafe_but_new_folders_inside_are_not(self):
        documents = self.folder / "home" / "Documents"
        inside = documents / "firmware"
        inside.mkdir(parents=True)
        (inside / "system.sin").write_bytes(b"x")
        actual = winapi.known_folder

        def known_folder(folder_id):
            return str(documents) if folder_id == winapi.DOCUMENTS else actual(folder_id)

        with mock.patch.object(winapi, "known_folder", known_folder):
            checks = [self.check(path) for path in (documents, documents.parent, inside)]
        self.assertEqual(checks, ["unsafe", "unsafe", "ok"])

    def test_network_paths_to_protected_folders_are_unsafe(self):
        def network(path):
            drive, rest = os.path.splitdrive(os.path.realpath(path))
            return f"\\\\localhost\\{drive[0]}${rest}"

        if not os.path.isdir(network(self.folder)):
            self.skipTest("이 PC의 관리 공유를 열 수 없다")
        self.add("home/Documents/system.sin", "home/Documents/firmware/system.sin", "home/other/system.sin")
        documents = self.folder / "home" / "Documents"
        inside_app = self.app / "data" / "fw"
        inside_app.mkdir(parents=True)
        actual = winapi.known_folder
        # 기본 폴더가 네트워크에 있어도 같다.
        for location, chosen in ((str(documents), network), (network(documents), os.path.realpath)):

            def known_folder(folder_id, location=location):
                return location if folder_id == winapi.DOCUMENTS else actual(folder_id)

            with mock.patch.object(winapi, "known_folder", known_folder):
                for path in (documents, documents.parent, self.app, inside_app):
                    self.assertEqual(self.check(chosen(path)), "unsafe", chosen(path))
                for path in (documents / "firmware", documents.parent / "other"):
                    self.assertEqual(self.check(chosen(path)), "ok", chosen(path))
        for folder_id, inside in ((winapi.WINDOWS, "INF"), (winapi.PROGRAM_FILES, "Common Files")):
            system = network(winapi.known_folder(folder_id))
            for path in (system, f"{system}\\{inside}"):
                self.assertEqual(self.check(path), "unsafe", path)

    def test_link_to_a_folder_is_unsafe(self):
        self.add("real/system.sin")
        junction(self.folder / "link", self.folder / "real")
        self.assertEqual((self.check(self.folder / "link"), self.check(self.folder / "real")), ("unsafe", "ok"))
        # 링크를 거친 경로도 실제 폴더로 판단한다.
        junction(self.folder / "app", self.app)
        self.assertEqual(self.check(self.folder / "app" / "lang"), "unsafe")


class PlanTest(FirmwareTest):
    def add_firmware(self):
        self.add("system.sin", "userdata_1.sin", "modem_1.sin", "dsp_1.sin", "a.TA", "update.xml")
        self.add("sub/b.ta", "sub/userdata_2.sin", "sub/modem_2.sin", "partition/deep/c.img", size=5)

    def test_options_choose_the_files(self):
        self.add_firmware()
        data = self.plan("--keep-data", "--exclude", "dsp,modem")["data"]
        self.assertEqual(
            [(item["path"], item["pattern"], item["bytes"]) for item in data["deletes"]],
            [
                ("a.TA", "*.ta", 3),
                ("sub\\b.ta", "*.ta", 5),
                ("userdata_1.sin", "userdata*.sin", 3),
                ("modem_1.sin", "modem*.sin", 3),
                ("dsp_1.sin", "dsp*.sin", 3),
            ],
        )
        self.assertEqual((data["deleteFiles"], data["deleteDirs"], data["keeps"]), (5, 0, []))
        lines = "a.TA\t3\nsub\\b.ta\t5\nuserdata_1.sin\t3\nmodem_1.sin\t3\ndsp_1.sin\t3\n"
        self.assertEqual(data["planHash"], hashlib.sha256(lines.encode()).hexdigest())
        only_modem = self.plan("--exclude=modem")["data"]["deletes"]
        self.assertEqual([item["path"] for item in only_modem], ["modem_1.sin"])
        self.assertEqual(self.plan("--newflasher")["data"]["deletes"], [])

    def test_keep_only_deletes_everything_else(self):
        self.add_firmware()
        self.add("newflasher.exe", "NewFlasher.log")
        data = self.plan("--keep-only", "modem,dsp")["data"]
        self.assertEqual(
            [(item["path"], item["bytes"]) for item in data["deletes"]],
            [
                ("a.TA", 3),
                ("partition\\deep\\c.img", 5),
                ("sub\\b.ta", 5),
                ("sub\\modem_2.sin", 5),
                ("sub\\userdata_2.sin", 5),
                ("system.sin", 3),
                ("update.xml", 3),
                ("userdata_1.sin", 3),
                ("partition\\deep", None),
                ("partition", None),
                ("sub", None),
            ],
        )
        self.assertEqual((data["deleteFiles"], data["deleteDirs"]), (8, 3))
        self.assertEqual(
            data["keeps"],
            [
                {"pattern": "modem*.sin", "count": 1},
                {"pattern": "dsp*.sin", "count": 1},
                {"pattern": "newflasher*", "count": 2},
            ],
        )
        code, text = self.run_text(
            "plan", "firmware", "prepare-update", "--folder", str(self.folder), "--keep-only=modem,dsp"
        )
        self.assertEqual(code, 0)
        self.assertIn("파일 8개, 폴더 3개", text)
        self.assertIn("modem*.sin 1개", text)

    def test_ta_dump_is_never_deleted(self):
        self.add_firmware()
        self.add("tadump/1.ta", "sub/TADUMP/2.ta")
        paths = [item["path"] for item in self.plan("--keep-data")["data"]["deletes"]]
        self.assertEqual(paths, ["a.TA", "sub\\b.ta", "userdata_1.sin"])
        result = self.plan("--keep-only", "modem,dsp")
        self.assertEqual((result["exitCode"], result["reason"]), (5, "folder-unusable"))
        self.assertEqual(result["args"], {"cause": "tadump"})

    def test_links_are_not_followed(self):
        self.add_firmware()
        outside = Path(tempfile.mkdtemp(prefix="sonyvolte-out-"))
        self.addCleanup(shutil.rmtree, outside, ignore_errors=True)
        (outside / "keep.ta").write_bytes(b"x")
        junction(self.folder / "linked", outside)
        self.assertNotIn("keep.ta", str(self.plan("--keep-data")["data"]["deletes"]))
        deletes = self.plan("--keep-only", "modem,dsp")["data"]["deletes"]
        self.assertIn({"path": "linked", "bytes": None, "pattern": None}, deletes)
        self.assertNotIn("keep.ta", str(deletes))

    def test_keep_only_needs_both_images(self):
        self.add("modem_1.sin", "sub/dsp_1.sin")
        result = self.plan("--keep-only", "modem,dsp")
        self.assertEqual((result["exitCode"], result["reason"], result["data"]), (5, "folder-unusable", {}))

    def test_unusable_folder_is_rejected_whatever_the_options_are(self):
        self.add("readme.txt")
        self.assertEqual(self.plan("--newflasher")["reason"], "folder-unusable")
        code, _ = self.run_text("plan", "firmware", "prepare-update", "--folder", str(self.app), "--keep-data")
        self.assertEqual(code, 5)
        self.assertIn("정리할 수 없습니다", self.stderr)

    def test_wrong_options(self):
        self.add_firmware()
        for name, *options in (
            ("--keep-only", "--keep-only", "modem,dsp", "--keep-data"),
            ("--keep-only", "--keep-only", "modem,dsp", "--exclude", "modem"),
            ("--keep-only", "--keep-only", "modem"),
            ("--exclude", "--exclude", "boot"),
            ("--exclude", "--exclude", "modem,modem"),
            ("--expect-plan", "--expect-plan", "12"),
        ):
            result = self.plan(*options)
            self.assertEqual((result["exitCode"], result["args"]), (5, {"name": name}), options)

    def test_changed_folder_does_not_match_the_expected_plan(self):
        self.add_firmware()
        digest = self.plan("--keep-data")["data"]["planHash"]
        self.assertEqual(self.plan("--keep-data", "--expect-plan", digest.upper())["exitCode"], 0)
        # 지울 목록에 없는 파일은 바뀌어도 된다.
        self.add("other.txt")
        self.assertEqual(self.plan("--keep-data", "--expect-plan", digest)["exitCode"], 0)
        self.add("a.TA", size=4)
        result = self.plan("--keep-data", "--expect-plan", digest)
        self.assertEqual((result["exitCode"], result["reason"], result["data"]), (5, "plan-changed", {}))


if __name__ == "__main__":
    unittest.main()
