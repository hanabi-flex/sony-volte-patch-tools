import json
import unittest

from support import REPOSITORY, SERIAL, EngineTest

from sonyvolte import cli, human
from sonyvolte.contract import Outcome


class CommandLineTest(EngineTest):
    def assert_invalid(self, name, *argv):
        result = self.run_json(*argv)
        self.assertEqual((result["exitCode"], result["reason"]), (5, "invalid-args"), argv)
        self.assertEqual(result["args"]["name"], name, argv)
        self.assertEqual(result["items"], [])

    def test_wrong_input_still_returns_one_result(self):
        self.assert_invalid("command")
        self.assert_invalid("command", "bootloader", "format")
        self.assert_invalid("--bogus", "version", "--bogus")
        self.assert_invalid("--serial", "version", "--serial", SERIAL)
        self.assert_invalid("extra", "version", "extra")
        self.assert_invalid("--timeout", "version", "--timeout", "-1")
        self.assert_invalid("--timeout", "version", "--timeout", "nan")
        self.assert_invalid("--timeout", "version", "--timeout=1", "--timeout=2")
        self.assert_invalid("--lang", "version", "--lang", "xx")
        self.assert_invalid("--mode", "devices", "wait", "--mode", "recovery")
        self.assert_invalid("--mode", "devices", "wait", "--mode", "adb,adb")

    def test_a_value_before_the_command(self):
        """--wait은 efs open-diag에서 스위치이고 device reboot에서 값을 받는다."""
        for argv in (("--wait", "5", "device", "reboot", "--to", "edl"), ("device", "reboot", "--to=edl", "--wait=5")):
            # 직접 입력에는 --wait을 쓸 수 없다.
            self.assert_invalid("--wait", *argv)
        self.assertEqual(self.run_json("--wait", "plan", "efs", "open-diag")["exitCode"], 0)
        self.assert_invalid("--serial", "devices", "wait", "--reconnect")
        self.assert_invalid("--for", "dependencies", "check", "--for", "all")
        self.assert_invalid("--channel", "patches", "list", "--channel", "LAB")

    def test_missing_option_value(self):
        code, text = self.run_text("version", "--json", "--timeout")
        self.assertEqual((code, json.loads(text)["args"]["name"]), (5, "--timeout"))

    def test_next_option_is_not_a_value(self):
        code, text = self.run_text("devices", "info", "--serial", "--json")
        self.assertEqual((code, json.loads(text)["args"]["name"]), (5, "--serial"))
        self.assertEqual(self.run_json("devices", "info", "--serial=--x")["reason"], "tool-missing")

    def test_json_and_events_together(self):
        code, text = self.run_text("version", "--json", "--events")
        self.assertEqual((code, json.loads(text)["reason"]), (5, "invalid-args"))

    def test_result_names_the_command(self):
        self.assertEqual(self.run_json("--timeout", "5", "config", "show")["command"], "config show")
        self.assertEqual(self.run_json("config", "show", "--bogus")["command"], "config show")

    def test_double_dash_ends_options(self):
        # '--' 뒤의 --json은 값이므로 사람이 읽는 출력이다.
        code, text = self.run_text("version", "--", "--json")
        self.assertEqual((code, text), (5, ""))

    def test_help_lists_every_command_in_every_language(self):
        for locale in ("ko-KR", "en-US", "ja-JP"):
            code, text = self.run_text("--help", "--lang", locale)
            self.assertEqual(code, 0)
            self.assertNotIn("cli.", text)
            for name in cli.COMMANDS:
                self.assertIn(name, text)

    def test_help_for_a_command_or_its_first_word(self):
        for argv in (("devices",), ("config",), ("devices", "wait", "--reconnect"), ("config", "set", "language")):
            code, text = self.run_text(*argv, "--help")
            self.assertEqual((code, "devices wait" in text), (0, True), argv)
        self.assertEqual(self.run_text("wait", "--help")[0], 5)

    def test_help_for_the_first_words_of_a_command(self):
        for argv in (("plan",), ("plan", "run"), ("plan", "run", "flash"), ("plan", "efs", "upload", "--sim", "1")):
            code, text = self.run_text(*argv, "--help")
            self.assertEqual((code, "plan run flash" in text), (0, True), argv)
        self.assertEqual(self.run_text("plan", "flash", "--help")[0], 5)

    def test_three_word_commands(self):
        result = self.run_json("--timeout", "5", "plan", "efs", "--variant", "mark4", "open-diag")
        self.assertEqual((result["exitCode"], result["command"]), (0, "plan efs open-diag"))
        for argv, command in (
            (("plan",), "plan"),
            (("plan", "run"), "plan run"),
            (("plan", "bogus", "x", "y"), "plan bogus x"),
            (("history", "clear", "x"), "history clear"),
        ):
            result = self.run_json(*argv)
            self.assertEqual((result["exitCode"], result["args"]), (5, {"name": "command", "command": command}))

    def test_problem_messages_that_depend_on_the_command(self):
        cases = {
            ("save-failed", "config set"): "settings.error.save",
            ("save-failed", "firmware convert-sin"): "common.run.savefailed.body",
            ("integrity", "patches update"): "common.profile.error.integrity.download",
            ("integrity", "patches verify"): "adv.efs.error.cache",
            ("tool-missing", "firmware prepare-update"): "tools.update.error.newflasher.missing",
            ("recheck", "dependencies remove"): "cli.error.notremovable",
            ("recheck", "plan run flash"): "adv.flash.error.file",
            ("user-action", "dependencies install"): "cli.error.consent",
            ("boot-modified", "run lock"): "common.run.bootmodified.body",
            ("boot-unverified", "bootloader lock"): "cli.error.bootunverified",
            ("diag-open-failed", "run efs"): "common.efs.diagopen.body",
            ("diag-open-failed", "efs upload"): "common.efs.diagopen.body",
        }
        for (reason, command), key in cases.items():
            with self.subTest(reason=reason, command=command):
                self.assertEqual(human.problem_message(Outcome(1, reason), command)[0], key)

    def test_same_option_with_and_without_a_value(self):
        commit = "a" * 40
        whole = ("plan", "run", "efs", "--sim1", "SKT", "--commit", commit, "--fixed")
        single = ("plan", "efs", "upload", "--sim", "1", "--carrier", "SKT", "--commit", commit)
        for argv in ((*whole, "1"), (*single, "--fixed")):
            self.assertEqual(self.run_json(*argv)["reason"], "recheck", argv)
        for argv in (whole, (*single, "--fixed=1")):
            self.assertEqual(self.run_json(*argv)["args"], {"name": "--fixed"}, argv)

    def test_unexpected_error_is_engine_exit(self):
        self.install_adb()
        self.tools.answers["adb devices -l"] = RuntimeError(f"broken {SERIAL}")
        result = self.run_json("devices", "info", "--serial", SERIAL)
        self.assertEqual((result["exitCode"], result["reason"]), (1, "engine-exit"))
        self.assertIn("RuntimeError", self.read_log())
        self.assertNotIn(SERIAL, self.stderr + self.read_log())

    def test_wrong_value_is_not_logged(self):
        self.run_json("config", "set", "0123456789ABCDEF", "x")
        self.assertIn("invalid-args", self.read_log())
        self.assertNotIn("0123456789ABCDEF", self.read_log())

    def test_path_warning(self):
        self.assertEqual(self.run_json("config", "show")["warnings"], [])
        folder = self.app / "한글 폴더"
        folder.mkdir()
        with self.app_folder(folder):
            self.assertEqual(self.run_json("config", "show")["warnings"], ["path-chars"])
            self.run_text("config", "show")
            self.assertEqual(len(self.stderr.splitlines()), 1)

    def app_folder(self, folder):
        import os
        from unittest import mock

        return mock.patch.dict(os.environ, {"SONYVOLTE_APP_DIR": str(folder)})


class LanguageFileTest(unittest.TestCase):
    def test_files_have_the_same_keys_and_placeholders(self):
        from sonyvolte.language import _names

        loaded = {
            path.stem: json.loads(path.read_text(encoding="utf-8"))["strings"]
            for path in (REPOSITORY / "src" / "lang").glob("*.json")
        }
        base = loaded["en-US"]
        for locale, strings in loaded.items():
            self.assertEqual(strings.keys(), base.keys(), locale)
            for key, text in strings.items():
                self.assertEqual(_names(text), _names(base[key]), f"{locale} {key}")

    def test_engine_uses_only_existing_keys(self):
        import re

        base = json.loads((REPOSITORY / "src" / "lang" / "en-US.json").read_text(encoding="utf-8"))["strings"]
        pages = "adv|cli|common|deps|efs|history|lock|root|settings|tools|unlock|unroot|wizard"
        pattern = re.compile(rf'"((?:{pages})\.[a-z0-9.]+)"')
        folder = REPOSITORY / "src" / "engine" / "sonyvolte"
        found = {key for path in folder.rglob("*.py") for key in pattern.findall(path.read_text(encoding="utf-8"))}
        # tools.adb처럼 두 마디인 것은 설정의 키다.
        settings = {key for key in found if key.startswith("tools.") and key.count(".") == 1}
        keys = {key for key in found - settings if not key.endswith((".json", ".lock"))}
        self.assertGreater(len(keys), 40)
        self.assertEqual(keys - base.keys(), set())


if __name__ == "__main__":
    unittest.main()
