"""run flash와 image flash. 실제 기기 대신 예시 출력만 쓴다."""

import hashlib
import unittest
from unittest import mock

from support import SERIAL, failed
from test_bootloader import BOOTLOADER, FASTBOOTD, NONE, OKAY, ON, FastbootTest

from sonyvolte import standard_input
from sonyvolte.process import Completed, ToolTimeout

IMAGE = b"ANDROID!" + b"\0" * 1016
SHA256 = hashlib.sha256(IMAGE).hexdigest()

# 다른 파일의 시험을 여기에서 다시 실행하지 않는다.
__all__ = ["FlashTest", "ImageFlashTest"]


class FlashCase(FastbootTest):
    def setUp(self):
        super().setUp()
        self.file = self.app / "한글 폴더" / "magisk_patched.img"
        self.file.parent.mkdir()
        self.file.write_bytes(IMAGE)
        for name in ("init_boot_a", "init_boot_b", "boot_a", "boot_b", "vbmeta_a"):
            self.set_size(name, "0x800000")
            self.tools.answers[self.call(name)] = OKAY
        self.connect(FASTBOOTD)

    def set_size(self, name, value):
        shown = Completed(0, "", f"partition-size:{name}: {value}\nFinished.\n")
        answer = value if isinstance(value, Exception) else shown
        self.tools.answers[f"fastboot -s {SERIAL} getvar partition-size:{name}"] = answer

    def call(self, name):
        return f"fastboot -s {SERIAL} flash {name} {self.file}"


class FlashTest(FlashCase):
    def flash(self, *options, partition="init_boot_a,init_boot_b", sha256=SHA256):
        return self.run_events(
            "run", "flash", f"--serial={SERIAL}", f"--partition={partition}", f"--file={self.file}",
            f"--expect-sha256={sha256}", "--yes", *options,
        )  # fmt: skip

    def test_in_order(self):
        events, result = self.flash()
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["wait", "recheck", "init_boot_a", "init_boot_b"])
        self.assertEqual(self.sent(), [self.call("init_boot_a"), self.call("init_boot_b")])
        names = [item["args"]["partition"] for item in result["items"]]
        self.assertEqual(names, ["init_boot_a", "init_boot_b"])
        progress = [(event["current"], event["total"]) for event in events if event["type"] == "progress"]
        self.assertEqual(progress, [(1, 2), (2, 2)])
        verdicts = [event["key"] for event in events if event.get("line") == "verdict"]
        self.assertEqual(verdicts, ["common.flash.log.ok"] * 2)
        commands = [event["text"] for event in events if event.get("line") == "command"]
        self.assertIn('fastboot flash init_boot_a "magisk_patched.img"', commands)
        inputs = self.read_record(result["historyId"])["inputs"]
        self.assertEqual(
            inputs, {"partition": "init_boot_a, init_boot_b", "slots": [], "file": self.file.name, "sha256": SHA256}
        )

    def test_hold_is_ignored(self):
        """hold는 언락과 락만 미룬다."""
        self.messages = [{"type": "hold"}]
        with mock.patch.object(standard_input.Inbox, "close"):
            _, result = self.flash()
        self.assert_result(result, 0)
        self.assertEqual(len(self.sent()), 2)

    def test_changed_or_missing_file(self):
        _, result = self.flash(sha256="0" * 64)
        self.assert_result(result, 1, "recheck")
        self.assertEqual(result["data"], {"mismatch": "file"})
        self.assertEqual(self.statuses(result), [("init_boot_a", "skipped"), ("init_boot_b", "skipped")])
        self.file.unlink()
        _, result = self.flash()
        self.assert_result(result, 1, "recheck")
        self.assertEqual(self.sent(), [])

    def test_file_is_held_while_flashing(self):
        def answer():
            with self.assertRaises(PermissionError):
                self.file.write_bytes(b"other")
            return OKAY

        self.tools.answers[self.call("init_boot_a")] = answer
        _, result = self.flash(partition="init_boot_a")
        self.assert_result(result, 0)
        self.file.write_bytes(b"other")

    def test_partitions_are_checked_first(self):
        cases = (
            {"init_boot_b": "0x3ff"},
            {"init_boot_a": ToolTimeout(), "init_boot_b": "oops"},
        )
        for sizes in cases:
            with self.subTest(sizes):
                for name, size in sizes.items():
                    self.set_size(name, size)
                _, result = self.flash()
                self.assert_result(result, 1, "partition-check")
                self.assertEqual(result["args"], {"partition": ", ".join(sizes)})
                self.assertEqual(self.sent(), [])

    def test_exact_size_fits(self):
        self.set_size("init_boot_a", "0x400")
        _, result = self.flash(partition="init_boot_a")
        self.assert_result(result, 0)

    def test_name_without_a_slot(self):
        self.tools.answers |= {
            f"fastboot -s {SERIAL} getvar partition-size:boot": failed("getvar:partition-size:boot FAILED"),
            f"fastboot -s {SERIAL} getvar current-slot": Completed(0, "", "current-slot: b\n"),
            self.call("boot"): OKAY,
        }
        _, result = self.flash(partition="boot")
        self.assert_result(result, 0)
        self.assertIn(f"fastboot -s {SERIAL} getvar partition-size:boot_b", self.tools.calls)

    def test_stops_at_the_first_failure(self):
        names = "init_boot_a,init_boot_b,boot_a"
        cases = (
            ("init_boot_a", failed("FAILED (remote: 'x')"), 1, "command-failed", ["failed", "skipped", "skipped"]),
            ("init_boot_b", failed("FAILED (remote: 'x')"), 2, "command-failed", ["done", "failed", "skipped"]),
            ("init_boot_b", "FAILED (remote: 'x')\n", 2, "output-error", ["done", "failed", "skipped"]),
            ("init_boot_b", ToolTimeout(), 2, "timeout", ["done", "unknown", "skipped"]),
        )
        for name, answer, code, reason, statuses in cases:
            with self.subTest(name, reason=reason):
                self.tools.answers[self.call("init_boot_a")] = OKAY
                self.tools.answers[self.call(name)] = answer
                events, result = self.flash("--reboot-after", partition=names)
                self.assert_result(result, code, reason)
                self.assertEqual([item["status"] for item in result["items"]], [*statuses, "skipped"])
                last = [event["key"] for event in events if event.get("key", "").startswith("common.flash.log")][-1]
                self.assertEqual(last, f"common.flash.log.{'unknown' if reason == 'timeout' else 'failed'}")

    def test_stop(self):
        def answer():
            self.cancel()
            return OKAY

        self.tools.answers[self.call("init_boot_a")] = answer
        _, result = self.flash()
        self.assert_result(result, 4)
        self.assertEqual(self.statuses(result), [("init_boot_a", "done"), ("init_boot_b", "skipped")])
        _, result = self.flash(partition="init_boot_a")
        self.assert_result(result, 0)

    def test_unroot(self):
        _, result = self.flash("--slots=a,b", "--task=unroot", "--reboot-after", partition="init_boot")
        self.assert_result(result, 0)
        self.assertEqual(
            self.statuses(result),
            [("init_boot_a", "done"), ("init_boot_b", "done"), ("unrootcheck", "usercheck"), ("reboot", "done")],
        )
        _, result = self.flash("--slots=a", "--task=unroot", partition="init_boot")
        self.assertEqual(self.statuses(result), [("init_boot_a", "done")])

    def test_reboot_first(self):
        self.connect(NONE, NONE, NONE, FASTBOOTD, adb=((ON,), (ON,), (), ()))
        _, result = self.flash("--reboot-first", partition="boot_a")
        self.assert_result(result, 0)
        self.assertEqual(self.sent(), [f"adb -s {SERIAL} reboot fastboot", self.call("boot_a")])

    def test_other_mode(self):
        self.connect(BOOTLOADER)
        _, result = self.flash()
        self.assert_result(result, 1, "device-not-found")


class ImageFlashTest(FlashCase):
    def flash(self, *options):
        return self.run_events("image", "flash", f"--file={self.file}", "--yes", *options)

    def test_flash(self):
        events, result = self.flash("--partition=boot", "--slots=a,b")
        self.assert_result(result, 0)
        self.assertEqual(self.steps(events), ["recheck", "boot_a", "boot_b"])
        self.assertEqual(self.read_record(result["historyId"])["inputs"]["sha256"], SHA256)

    def test_checks(self):
        self.set_size("boot_a", "0x1")
        _, result = self.flash("--partition=boot_a")
        self.assert_result(result, 1, "partition-check")
        self.file.unlink()
        _, result = self.flash("--partition=boot_a")
        self.assert_result(result, 5, "file-missing")
        self.assertEqual(self.sent(), [])

    def test_plan(self):
        result = self.run_json("plan", "image", "flash", "--partition=vbmeta_a", f"--file={self.file}")
        self.assert_result(result, 0)
        self.assertEqual(result["warnings"][-1], "partition-risk")


def load_tests(loader, tests, pattern):
    return unittest.TestSuite(loader.loadTestsFromTestCase(case) for case in (FlashTest, ImageFlashTest))


if __name__ == "__main__":
    unittest.main()
