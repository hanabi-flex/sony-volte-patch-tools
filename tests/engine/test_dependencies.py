import json
import re
import time
import unittest
from datetime import datetime, timedelta, timezone
from unittest import mock

from support import REPOSITORY, EngineTest, damage_apk, failed, write_apk, write_executable, write_newflasher

import sonyvolte
from sonyvolte import dependencies, drivers, tools
from sonyvolte.process import ToolTimeout

# 앱이 등록한 드라이버의 기록.
RECORDED = [{"inf": "oem1.inf", "originalInf": "android_winusb.inf"}]


class ToolTest(EngineTest):
    def install_all(self):
        self.install_adb()
        write_executable(self.app / "util" / "EfsTools" / "EfsTools.exe")
        write_apk(self.app / "util" / "Magisk-30.7(30700).apk")


class DependenciesTest(ToolTest):
    def check(self, *options):
        result = self.run_json("dependencies", "check", *options)
        self.assertEqual(result["exitCode"], 0)
        return {item["id"]: item for item in result["items"]}

    def test_nothing_installed(self):
        items = self.check()
        self.assertEqual(list(items), ["driver", "adb", "efstools", "magisk"])
        self.assertEqual({item["state"] for item in items.values()}, {"missing"})
        self.assertEqual({item["required"] for item in items.values()}, {None})

    def test_everything_installed(self):
        self.install_all()
        with (
            mock.patch.object(drivers, "registered", lambda driver: {"oem1.inf"}),
            mock.patch.object(drivers, "original_name", lambda name: "other.inf"),
        ):
            items = self.check()
        self.assertEqual({item["state"] for item in items.values()}, {"installed"})
        self.assertEqual(items["magisk"]["version"], "30.7")
        self.assertEqual({name for name, item in items.items() if item["removable"]}, {"adb"})
        self.assertFalse((self.app / "data" / "dependencies.json").exists())

    def test_required(self):
        for stage, expected in {
            "unlock": {"adb"},
            "root": {"adb", "magisk"},
            "efs": {"driver", "adb", "efstools"},
            "unroot": {"adb"},
            "lock": {"adb"},
            "adv": {"driver", "adb", "efstools"},
            "tools": {"adb"},
        }.items():
            required = {name for name, item in self.check("--for", stage).items() if item["required"]}
            self.assertEqual(required, expected, stage)

    def test_one_failure_does_not_hide_the_others(self):
        self.install_all()
        with mock.patch.object(drivers, "registered", side_effect=ToolTimeout):
            self.tools.answers["adb version"] = failed()
            items = self.check()
        self.assertEqual((items["driver"]["state"], items["driver"]["reason"]), ("error", "timeout"))
        self.assertEqual((items["adb"]["state"], items["adb"]["status"]), ("error", "failed"))
        self.assertEqual(items["magisk"]["state"], "installed")

    def test_stuck_files_do_not_hide_the_others(self):
        self.install_all()
        with (
            mock.patch.object(dependencies, "_COMMAND_TIMEOUT", 0.5),
            mock.patch.object(tools, "_inspect_file", lambda tool, path: time.sleep(5)),
            mock.patch.object(drivers, "registered", lambda driver: {"oem1.inf"}),
        ):
            started = time.monotonic()
            items = self.check()
        self.assertLess(time.monotonic() - started, 1.5)
        self.assertEqual(items["driver"]["state"], "installed")
        for tool in ("adb", "efstools", "magisk"):
            self.assertEqual((items[tool]["state"], items[tool]["reason"]), ("error", "timeout"))

    def test_adb_without_fastboot(self):
        self.install_adb().with_name("fastboot.exe").unlink()
        adb = self.check()["adb"]
        self.assertEqual((adb["state"], adb["reason"]), ("missing", "fastboot-missing"))

    def test_custom_path(self):
        self.install_all()
        custom = self.app / "mine" / "EfsTools.exe"
        write_executable(custom)
        self.run_json("config", "set", "tools.efstools", str(custom))
        efstools = self.check()["efstools"]
        self.assertEqual((efstools["source"], efstools["path"]), ("custom", str(custom)))

    def test_installation_records(self):
        self.install_all()
        now = datetime.now(timezone.utc)
        for pending, expected in ((now, True), (now - timedelta(days=3650), False)):
            record = {"installedAt": now.isoformat(), "rebootPendingAt": pending.isoformat(), "drivers": RECORDED}
            self.write_records({"formatVersion": 1, "items": {"driver": record}})
            with mock.patch.object(drivers, "removable", lambda: list(RECORDED)):
                driver = self.check()["driver"]
            self.assertEqual((driver["removable"], driver["rebootPending"]), (True, expected))
            self.assertFalse(driver["unrecorded"])
        for broken in ("{", {"formatVersion": 1, "items": {"driver": {"rebootPendingAt": 3}}}):
            self.write_records(broken)
            self.assertFalse(self.check()["driver"]["rebootPending"])

    def test_record_of_a_removed_program(self):
        """v0.29까지 설치한 .NET SDK의 기록이 있어도 점검에 넣지 않는다."""
        now = datetime.now(timezone.utc).isoformat()
        self.write_records({"formatVersion": 1, "items": {"dotnet": {"installedAt": now, "rebootPendingAt": now}}})
        items = self.check()
        self.assertNotIn("dotnet", items)
        self.assertEqual({item["rebootPending"] for item in items.values()}, {False})

    def test_events(self):
        events, _ = self.run_events("dependencies", "check")
        self.assertEqual([event["phase"] for event in events], ["start"] * 4)
        self.assertEqual(events[2]["args"], {"kind": "bundled"})

    def test_terminal_shows_only_what_the_stage_needs(self):
        self.install_all()
        lines = self.run_text("dependencies", "check", "--for", "tools")[1].splitlines()
        self.assertEqual(len(lines), 1)
        self.assertIn("설치됨", lines[0])

    def write_records(self, content):
        path = self.app / "data" / "dependencies.json"
        path.parent.mkdir(exist_ok=True)
        path.write_text(content if isinstance(content, str) else json.dumps(content), encoding="utf-8")


class VersionTest(ToolTest):
    def test_missing_tools(self):
        data = self.run_json("version")["data"]
        self.assertEqual((data["app"], data["compatible"]), (None, False))
        states = {tool["id"]: tool["state"] for tool in data["tools"]}
        self.assertEqual(states, {"adb": "missing", "efstools": "missing", "newflasher": "none", "magisk": "missing"})
        self.assertEqual((data["cliPath"], data["skillPath"]), (None, None))

    def test_tools(self):
        self.install_all()
        self.install_adb().with_name("fastboot.exe").unlink()
        write_executable(self.app / "cli" / "sonyvolte.exe")
        with mock.patch("sonyvolte.winapi.file_version", return_value="1.0-dev4+abc"):
            data = self.run_json("version")["data"]
        self.assertEqual((data["app"], data["compatible"]), ("1.0-dev4", True))
        tools = {tool["id"]: tool for tool in data["tools"]}
        self.assertEqual((tools["adb"]["state"], tools["adb"]["reason"]), ("invalid", "fastboot-missing"))
        self.assertEqual((tools["magisk"]["state"], tools["magisk"]["version"]), ("ok", "30.7 (30700)"))
        self.assertEqual(data["cliPath"], str(self.app / "cli" / "sonyvolte.exe"))

    def choose_newflasher(self):
        path = self.app / "newflasher.zip"
        write_newflasher(path)
        self.assertEqual(self.run_json("config", "set", "tools.newflasher", str(path))["exitCode"], 0)
        return path

    def test_newflasher(self):
        def shown():
            tool = next(tool for tool in self.run_json("version")["data"]["tools"] if tool["id"] == "newflasher")
            return tuple(tool[name] for name in ("path", "version", "state", "reason"))

        self.assertEqual(shown(), (None, None, "none", None))
        self.assertRegex(self.run_text("version")[1], r"(?m)^newflasher \(zip 파일\) +없음\r?$")
        path = self.choose_newflasher()
        self.assertEqual(shown(), (str(path), None, "ok", None))
        path.write_bytes(b"MZ")
        self.assertEqual(shown(), (str(path), None, "invalid", "tool-invalid"))
        path.unlink()
        self.assertEqual(shown(), (str(path), None, "missing", "file-missing"))

    def test_damaged_apk_does_not_hide_the_others(self):
        self.install_all()
        damage_apk(self.app / "util" / "Magisk-30.7(30700).apk")
        states = {tool["id"]: tool["state"] for tool in self.run_json("version")["data"]["tools"]}
        self.assertEqual(states, {"adb": "ok", "efstools": "ok", "newflasher": "none", "magisk": "missing"})
        self.assertEqual(self.run_json("dependencies", "check")["items"][1]["state"], "installed")

    def test_tool_that_does_not_answer_in_time_is_not_reported_as_invalid_file(self):
        self.install_all()
        self.choose_newflasher()
        with (
            mock.patch("sonyvolte.commands.version._TOOL_TIMEOUT", 0.2),
            mock.patch.object(tools, "_inspect_file", lambda tool, path: time.sleep(1)),
        ):
            found = self.run_json("version")["data"]["tools"]
        self.assertEqual({(tool["state"], tool["reason"]) for tool in found}, {("invalid", "timeout")})

    def test_tool_without_access(self):
        # 접근이 거부된 폴더에서는 Path.is_file()이 예외를 내고 파일을 열 수도 없다.
        self.install_all()
        with (
            mock.patch.object(tools.Path, "is_file", side_effect=PermissionError),
            mock.patch.object(tools, "open", side_effect=PermissionError, create=True),
        ):
            result = self.run_json("dependencies", "check")
            self.assertEqual(self.run_json("devices", "list")["exitCode"], 0)
        self.assertEqual((result["exitCode"], result["items"][1]["reason"]), (0, "tool-invalid"))

    def test_newest_bundled_magisk(self):
        write_apk(self.app / "util" / "Magisk-29.0(29000).apk", name="29.0", code=29000)
        write_apk(self.app / "util" / "Magisk-30.7(30700).apk")
        write_apk(self.app / "util" / "z.apk", package="com.example", code=99999)
        magisk = self.run_json("version")["data"]["tools"][3]
        self.assertEqual(magisk["version"], "30.7 (30700)")

    def test_app_version_matches_the_project(self):
        project = (REPOSITORY / "src/app/Directory.Build.props").read_text(encoding="utf-8")
        self.assertEqual(re.search(r"<Version>(.*)</Version>", project)[1], sonyvolte.__version__)


if __name__ == "__main__":
    unittest.main()
