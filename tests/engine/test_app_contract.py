"""앱(src/app)이 만드는 인수 그대로 엔진을 실행해, 앱이 읽는 이벤트와 결과의 필드를 확인한다."""

import contextlib
import hashlib
import json
import os
import re
import tempfile
import time
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

import test_boot as boot
import test_bootloader as bootloader
import test_devices as devices
import test_efs as efs
import test_flash as flash
import test_patches_update as patches_update
import test_pixelims as pixelims
import test_volte as volte
from efs_support import GONE, PORT, SETTING
from support import (
    CACHE_COMMIT,
    OTHER_SERIAL,
    SERIAL,
    EngineTest,
    adb_devices,
    failed,
    write_apk,
    write_executable,
    write_newflasher,
    write_sin,
)

from sonyvolte import control, dependencies, winapi
from sonyvolte.commands import shizuku
from sonyvolte.process import Completed, ToolTimeout

GROUP = "0123456789abcdef0123456789abcdef"


class ContractTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.texts = self.read_texts("ko-KR")
        patch = mock.patch.object(winapi, "run_as_admin", side_effect=AssertionError("UAC를 요청하지 않는다"))
        patch.start()
        self.addCleanup(patch.stop)

    def read_texts(self, locale):
        content = json.loads((self.app / "lang" / f"{locale}.json").read_text(encoding="utf-8"))
        return content.get("strings", content)

    def app_run(self, name, *arguments, task, source, history="new", group=None):
        """EngineCommand.Run. 인수의 순서는 EngineCommand.ToArguments와 같다."""
        options = [f"--task={task}", f"--source={source}", f"--history={history}"]
        options += [f"--group={group}"] if group else []
        return self.answer(name, "--events", *options, *arguments)

    def app_query(self, name, *arguments):
        """EngineCommand.Query."""
        return self.answer(name, "--json", *arguments)[1]

    def answer(self, name, *arguments):
        # 앱은 앱 폴더에서 엔진을 시작한다. 마법사는 상대 경로를 넘긴다.
        with contextlib.chdir(self.app):
            code, text = self.run_text(*name.split(), *arguments)
        *events, result = [json.loads(line) for line in text.splitlines()]
        self.check_result(result, code)
        for event in (*events, *result["items"]):
            for field in ("nameKey", "key"):
                if event.get(field):
                    self.assertIn(event[field], self.texts)
        return events, result

    def finish(self, result, outcome, *arguments):
        """EngineClient.FinishHistoryAsync. 작업을 연 앱이 기록을 닫는다."""
        self.assertIsNone(self.read_record(result["historyId"])["outcome"])
        closed = self.app_query("history finish", result["historyId"], f"--outcome={outcome}", *arguments)
        self.assertEqual(closed["exitCode"], 0, closed)
        return self.shown(result["historyId"])

    def shown(self, record_id):
        """HistoryEntry.FromJson이 읽는 필드."""
        listed = self.app_query("history list")["data"]["records"]
        self.assertIn(record_id, [record["id"] for record in listed])
        data = self.app_query("history show", record_id)["data"]
        self.assertEqual((data["formatVersion"], data["id"]), (1, record_id))
        self.assertIn(f"common.task.{data['task']}", self.texts)
        self.assertTrue({"taskArgs", "startedAt", "endedAt", "source", "exitCode", "versions", "error"} <= set(data))
        return data

    def steps(self, events):
        return [event for event in events if event["type"] == "step"]


class PatchesTest(patches_update.UpdateTest, ContractTest):
    """ProfileCardViewModel과 SettingsPageViewModel."""

    def app_update(self, tag, *options, source="home", group=None):
        arguments = (f"--tag={tag}", "--yes", *options)
        return self.app_run("patches update", *arguments, task="patches.update", source=source, group=group)

    def test_update(self):
        events, result = self.app_update(patches_update.STABLE)
        self.assertEqual((result["exitCode"], result["status"]), (0, "done"))
        # 첫 단계부터 기록의 ID를 알려야 결과를 받지 못해도 앱이 닫을 수 있다.
        self.assertEqual(self.steps(events)[0]["historyId"], result["historyId"])
        data = result["data"]
        self.assertEqual((data["tag"], data["commit"]), (patches_update.STABLE, patches_update.COMMIT))
        self.assertEqual(data["integrity"], "ok")
        self.assertTrue({"displayVersion", "updatedAt", "bandsetSame"} <= set(data))
        self.assertTrue(all({"carrier", "sim", "same"} <= set(row) for row in data["bandsetSame"]))
        record = self.finish(result, "done", "--message-key=common.profile.status.updated")
        self.assertEqual((record["outcome"], record["source"]), ("done", "home"))

    def test_lab_update_in_the_wizard(self):
        tag, commit = patches_update.LAB, patches_update.LAB_COMMIT
        _, result = self.app_update(tag, f"--expect-commit={commit}", source="wizard", group=GROUP)
        self.assertEqual((result["exitCode"], result["data"]["commit"]), (0, commit))
        self.assertEqual(self.read_record(result["historyId"])["group"], GROUP)
        _, result = self.app_update(tag, f"--expect-commit={'0' * 40}", source="wizard", group=GROUP)
        self.assertEqual((result["exitCode"], result["reason"]), (1, "tag-moved"))

    def test_failed_update(self):
        self.pages.clear()
        _, result = self.app_update(patches_update.STABLE)
        self.assertEqual((result["exitCode"], result["reason"]), (1, "http"))
        record = self.finish(result, "failed", "--message-key=common.profile.error.download")
        self.assertEqual(record["error"]["messageKey"], "common.profile.error.download")

    def test_clear(self):
        self.write_cache()
        self.assertEqual(self.app_query("patches cache clear", "--yes")["exitCode"], 0)
        self.assertEqual(self.app_query("patches status")["data"]["integrity"], "none")


class ConvertTest(ContractTest):
    """SinFeature와 루팅·언루팅 단계."""

    def setUp(self):
        super().setUp()
        self.source = self.app / "펌웨어 폴더" / "init_boot_X.sin"
        self.source.parent.mkdir()
        write_sin(self.source, b"image")

    def check_image(self, result, folder):
        data = result["data"]
        path = Path(data["path"])
        self.assertTrue(path.is_absolute())
        self.assertTrue(path.samefile(folder / "init_boot_X.img"))
        self.assertEqual((data["sha256"], data["bytes"]), (hashlib.sha256(b"image").hexdigest(), 5))

    def test_advanced(self):
        folder = self.app / "data" / "output"
        arguments = (f"--input={self.source}", f"--output={folder}")
        for exists, options in ((False, ()), (True, ("--overwrite",))):
            plan = self.app_query("plan firmware convert-sin", *arguments)
            self.assertEqual([item["exists"] for item in plan["data"]["outputs"]], [exists])
            events, result = self.app_run("firmware convert-sin", *arguments, *options, task="adv.unsin", source="adv")
            self.assertEqual(result["exitCode"], 0, result)
            self.check_image(result, folder)
            self.assertEqual(self.steps(events)[0]["historyId"], result["historyId"])
            self.finish(result, "done")
        _, result = self.app_run("firmware convert-sin", *arguments, task="adv.unsin", source="adv")
        self.assertEqual(result["reason"], "output-exists")

    def test_wizard_uses_a_relative_folder(self):
        for task in ("root", "unroot"):
            arguments = (f"--input={self.source}", "--output=data\\work", "--overwrite")
            _, result = self.app_run("firmware convert-sin", *arguments, task=task, source="wizard", group=GROUP)
            self.assertEqual(result["exitCode"], 0, result)
            self.check_image(result, self.app / "data" / "work")
            # 다시 시도하면 같은 기록에 잇는다.
            again = self.app_run(
                "firmware convert-sin", *arguments, task=task, source="wizard", history=result["historyId"], group=GROUP
            )[1]
            self.assertEqual((again["exitCode"], again["historyId"]), (0, result["historyId"]))
            self.finish(again, "cancelled")


class PrepareTest(ContractTest):
    """ToolsPageViewModel의 수동 업데이트 준비."""

    # PrepareOptions.ToArguments가 만드는 조합과 ToolResult가 찾는 항목.
    OPTIONS = (
        (("--keep-data", "--exclude=modem,dsp", "--newflasher"), ["keep-data", "modem", "dsp", "newflasher"]),
        (("--exclude=dsp",), ["dsp"]),
        (("--keep-only=modem,dsp", "--newflasher"), ["delete", "newflasher"]),
        (("--newflasher",), ["newflasher"]),
    )

    def setUp(self):
        super().setUp()
        write_newflasher(self.app / "newflasher.zip")
        self.app_query("config set", "tools.newflasher", str(self.app / "newflasher.zip"))

    def new_folder(self):
        # 앱 폴더 안은 정리할 수 없는 폴더다.
        holder = tempfile.TemporaryDirectory(prefix="sonyvolte-fw-")
        self.addCleanup(holder.cleanup)
        folder = Path(os.path.realpath(holder.name))
        for name in ("system.sin", "userdata.sin", "modem.sin", "dsp.sin", "a.ta"):
            (folder / name).write_bytes(b"x")
        return folder

    def test_prepare(self):
        for options, ids in self.OPTIONS:
            with self.subTest(options):
                folder = self.new_folder()
                data = self.app_query("firmware inspect-folder", f"--folder={folder}")["data"]
                self.assertEqual(
                    [data[name] for name in ("check", "sinCount", "modemCount", "dspCount", "hasTaDump")],
                    ["ok", 4, 1, 1, False],
                )
                arguments = (f"--folder={folder}", *options)
                plan = self.app_query("plan firmware prepare-update", *arguments)["data"]
                # 앱은 정리하지 않고 newflasher만 넣을 때도 목록의 해시를 넘긴다.
                self.assertIsInstance(plan["planHash"], str)
                self.assertTrue({"deleteFiles", "deleteDirs", "deletes", "keeps"} <= set(plan))
                arguments = (*arguments, f"--expect-plan={plan['planHash']}", "--yes")
                events, result = self.app_run(
                    "firmware prepare-update", *arguments, task="tools.prepare", source="tools"
                )
                self.assertEqual(result["exitCode"], 0, result)
                self.assertEqual([item["id"] for item in result["items"]], ids)
                self.assertEqual({step["id"] for step in self.steps(events)}, set(ids))
                self.assertTrue(
                    {"deleted", "kept", "deletedFiles", "deletedDirs", "remaining"} <= set(result["data"])
                )
                self.finish(result, "done")


class DependenciesTest(ContractTest):
    """DependenciesPageViewModel. 권한 상승이 필요 없는 ADB만 실행한다."""

    def test_names(self):
        """작업 기록에 남기는 설치 항목의 이름에 문구가 있다."""
        for item in dependencies.CATALOG:
            self.assertIn(item.name_key, self.texts)

    def test_install_and_remove(self):
        for name in ("adb.exe", "fastboot.exe"):
            write_executable(self.app / "필수 프로그램" / "platform-tools" / name)
        self.tools.answers["adb kill-server"] = ""
        for action, verdict in (("install", "deps.reason.ok"), ("remove", "deps.reason.remove.ok")):
            events, result = self.app_run(
                f"dependencies {action}", "--yes", "adb", task=f"deps.{action}", source="deps"
            )
            self.assertEqual(result["exitCode"], 0, result)
            item = result["items"][0]
            self.assertEqual((item["id"], item["status"], item["rebootPending"]), ("adb", "done", False))
            start = self.steps(events)[0]
            self.assertEqual((start["id"], start["historyId"]), ("adb", result["historyId"]))
            verdicts = [event for event in events if event["type"] == "log" and event["line"] == "verdict"]
            self.assertEqual([event["key"] for event in verdicts], [verdict])
            record = self.finish(
                result, "done", "--message-key=deps.done.status", '--message-args={"count":"1","total":"1"}'
            )
            # 앱은 문자열을 문구 키로 보고 이름을 보인다.
            self.assertEqual(record["inputs"], {"items": ["deps.item.adb.name"]})


class ExportTest(ContractTest):
    """HistoryPageViewModel의 로그 내보내기."""

    def test_export_in_every_language(self):
        source = self.app / "none.sin"
        source.write_bytes(b"sin")
        _, result = self.app_run(
            "firmware convert-sin", f"--input={source}", f"--output={self.app}", task="adv.unsin", source="adv"
        )
        self.assertEqual((result["exitCode"], result["reason"]), (1, "command-failed"))
        record = self.finish(
            result, "failed", "--message-key=common.run.engine.finished", '--message-args={"code":"1"}'
        )
        self.assertEqual(record["error"]["messageKey"], "common.run.engine.finished")
        for locale in ("ko-KR", "en-US", "ja-JP"):
            output = self.app / "data" / "work" / f"export-{GROUP}.txt"
            arguments = (result["historyId"], f"--output={output}", "--include-env", f"--lang={locale}")
            exported = self.app_query("history export", *arguments)
            self.assertEqual(exported["exitCode"], 0, self.read_log())
            self.assertIn(self.read_texts(locale)["common.task.adv.unsin"], output.read_text(encoding="utf-8-sig"))
            output.unlink()


class DeviceContractTest(devices.DeviceTest, ContractTest):
    """기기를 다루는 명령. 앱은 대상을 정한 뒤에는 항상 --serial을 넘긴다."""

    TARGET = f"--serial={SERIAL}"

    def setUp(self):
        super().setUp()
        self.connect([devices.ON])

    def answer(self, name, *arguments):
        events, result = super().answer(name, *arguments)
        for shown in (*events, *result["items"]):
            self.check_message(shown.get("nameKey") or shown.get("key"), shown.get("args") or {})
        return events, result

    def check_message(self, key, args):
        """EngineMessage.Args. 자리 표시자의 값이 모두 있고, 값이 문구이면 key와 args로 온다."""
        self.assertLessEqual(set(re.findall(r"{(\w+)}", self.texts.get(key, ""))), set(args), key)
        for value in args.values():
            if isinstance(value, dict):
                self.check_message(value["key"], value["args"])

    def wizard_run(self, name, *arguments, task, history="new"):
        """RootStepPageViewModel.WriteCommand."""
        arguments = (self.TARGET, *arguments, "--yes")
        return self.app_run(name, *arguments, task=task, source="wizard", history=history, group=GROUP)

    def restart(self, command, mode, transport=2):
        """command를 받은 기기가 mode로 다시 연결된다."""

        def answer():
            self.connect([(SERIAL, "device", transport)] if mode in ("adb", "recovery") else [])
            self.tools.answers["fastboot devices"] = ""
            if mode in ("bootloader", "fastbootd"):
                self.fastboot(SERIAL, f"is-userspace: {'yes' if mode == 'fastbootd' else 'no'}\n")
            return ""

        self.tools.answers[command] = answer

    def speed_up(self):
        """앱이 넘긴 제한 시간을 그대로 두고 시계만 1000배로 돌린다."""
        clock = SimpleNamespace(monotonic=lambda: time.monotonic() * 1000)
        patch = mock.patch.object(control, "time", clock)
        patch.start()
        self.addCleanup(patch.stop)

    def items(self, result):
        return [(item["id"], item["nameKey"], item["status"]) for item in result["items"]]

    def statuses(self, result):
        """ToolResult.StatusOf. 항목은 id로 찾는다."""
        return {item["id"]: item["status"] for item in result["items"]}

    def starts(self, events):
        return [(event["id"], event["kind"]) for event in self.steps(events) if event["phase"] == "start"]


class RebootTest(DeviceContractTest):
    """RebootFeature와 RebootResult."""

    SENT = ("reboot", "common.step.reboot.system", "done")

    def reboot(self, target, *options):
        arguments = (self.TARGET, f"--to={target}", "--yes", *options)
        return self.app_run("device reboot", *arguments, task="adv.reboot", source="adv")

    def test_targets_with_a_wait(self):
        for target, seconds, mode, label in (
            ("system", 180, "adb", "ADB"),
            ("bootloader", 60, "bootloader", "Bootloader"),
            ("fastboot", 60, "fastbootd", "Fastboot"),
        ):
            with self.subTest(target):
                self.connect([devices.ON])
                self.tools.answers["fastboot devices"] = ""
                command = "reboot" if target == "system" else f"reboot {target}"
                self.restart(f"adb -s {SERIAL} {command}", mode)
                events, result = self.reboot(target, f"--wait={seconds}")
                self.assertEqual((result["exitCode"], result["reason"]), (0, None))
                names = [f"common.step.reboot.{target}", "common.step.wait"]
                self.assertEqual(self.items(result), [("reboot", names[0], "done"), ("wait", names[1], "done")])
                self.assertEqual(result["items"][1]["args"], {"mode": label})
                # 대기는 read라서 앱이 확인 없이 멈출 수 있다.
                self.assertEqual(self.starts(events), [("reboot", "write"), ("wait", "read")])
                self.assertEqual(self.steps(events)[0]["historyId"], result["historyId"])
                record = self.finish(result, "done", "--message-key=adv.reboot.result.sent")
                self.assertEqual([step["nameKey"] for step in record["steps"]], names)

    def test_targets_without_a_wait(self):
        for target, name in (("recovery", "recovery"), ("edl", "custom")):
            self.tools.answers[f"adb -s {SERIAL} reboot {target}"] = ""
            _, result = self.reboot(target)
            self.assertEqual(result["exitCode"], 0)
            self.assertEqual(self.items(result), [("reboot", f"common.step.reboot.{name}", "done")])

    def test_custom_value_is_never_an_option(self):
        """fastboot reboot -w는 데이터를 지운다."""
        _, result = self.reboot("-w")
        self.assertEqual((result["exitCode"], result["reason"], self.tools.calls), (5, "invalid-args", []))

    def test_from_fastboot(self):
        self.connect([])
        self.fastboot(SERIAL, "is-userspace: yes\n")
        self.restart(f"fastboot -s {SERIAL} reboot", "adb")
        self.assertEqual(self.reboot("system", "--wait=180")[1]["exitCode"], 0)

    def test_not_reconnected(self):
        self.speed_up()
        self.tools.answers[f"adb -s {SERIAL} reboot"] = lambda: self.connect([]) or ""
        _, result = self.reboot("system", "--wait=180")
        self.assertEqual((result["exitCode"], result["reason"]), (2, "device-not-found"))
        self.assertEqual(self.items(result), [self.SENT, ("wait", "common.step.wait", "failed")])

    def test_stop(self):
        def stop():
            self.cancel()
            return adb_devices()

        def stop_while_sending():
            self.cancel()
            return ""

        def stop_while_waiting():
            self.tools.answers["adb devices -l"] = stop
            return ""

        for answer in (stop_while_sending, stop_while_waiting):
            with self.subTest(answer.__name__):
                self.connect([devices.ON])
                self.tools.answers[f"adb -s {SERIAL} reboot"] = answer
                _, result = self.reboot("system", "--wait=180")
                self.assertEqual((result["exitCode"], result["reason"], result["cancelRequested"]), (4, None, True))
                self.assertEqual(self.items(result), [self.SENT, ("wait", "common.step.wait", "skipped")])

    def test_command_fails(self):
        self.tools.answers[f"adb -s {SERIAL} reboot"] = failed()
        _, result = self.reboot("system", "--wait=180")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "command-failed"))
        self.assertEqual(self.statuses(result), {"reboot": "failed", "wait": "skipped"})

    def test_missing_tool(self):
        """AdvancedTools.FromFileName이 파일 이름으로 필수 프로그램을 찾는다."""
        for name in ("fastboot.exe", "adb.exe"):
            (self.app / "data" / "tools" / "platform-tools" / name).unlink()
            _, result = self.reboot("system", "--wait=180")
            self.assertEqual((result["reason"], result["args"]["name"]), ("tool-missing", name))


class ConnectionTest(DeviceContractTest):
    """DeviceConnection과 USB 재연결(V03-04-022)."""

    FIND = ("--mode=adb", "--fail-on-other-mode", "--timeout=60")
    FIND_FASTBOOT = ("--mode=adb,fastbootd", *FIND[1:])

    def find(self, *arguments):
        return self.answer("devices wait", "--events", *arguments)

    def reboot_to_android(self, history="none", task="root"):
        return self.wizard_run("device reboot", "--to=system", "--wait=180", task=task, history=history)[1]

    def test_find(self):
        events, result = self.find(*self.FIND)
        self.assertEqual((result["exitCode"], result["historyId"]), (0, None))
        self.assertEqual(self.starts(events), [("wait", "read")])
        # DeviceInfo.FromJson이 읽는 필드.
        fields = ("serial", "mode", "state", "modelName", "modelCode", "expectedPartition", "modelTraits", "build")
        self.assertEqual(
            [result["data"]["device"][name] for name in fields],
            [SERIAL, "adb", "device", "Xperia 1 VI", "XQ-EC72", "init_boot", [], "69.1.A.2.78"],
        )

    def test_choose_one_of_several(self):
        self.connect([devices.ON, (OTHER_SERIAL, "device")])
        _, result = self.find(*self.FIND)
        self.assertEqual(result["reason"], "device-multiple")
        self.assertEqual([device["serial"] for device in result["data"]["devices"]], [SERIAL, OTHER_SERIAL])
        self.assertEqual(self.find(*self.FIND, self.TARGET)[1]["data"]["device"]["serial"], SERIAL)

    def test_other_mode_and_reboot_to_android(self):
        for mode, command in (("bootloader", "fastboot"), ("recovery", "adb")):
            with self.subTest(mode):
                self.connect([(SERIAL, "recovery")] if mode == "recovery" else [])
                if mode == "bootloader":
                    self.fastboot(SERIAL, "is-userspace: no\n")
                _, result = self.find(*self.FIND)
                device = result["data"]["device"]
                self.assertEqual((result["reason"], device["mode"]), ("device-other-mode", mode))
                self.restart(f"{command} -s {SERIAL} reboot", "adb")
                # 이 재부팅만으로는 작업 기록을 만들지 않는다.
                result = self.reboot_to_android()
                self.assertEqual((result["exitCode"], result["historyId"], self.record_ids()), (0, None, []))
                self.assertEqual(self.items(result)[0], ("reboot", "common.step.reboot.system", "done"))
                self.assertEqual(self.find(*self.FIND, self.TARGET)[1]["exitCode"], 0)

    def test_several_in_another_mode(self):
        self.connect([(SERIAL, "recovery"), (OTHER_SERIAL, "recovery")])
        self.speed_up()
        _, result = self.find(*self.FIND)
        self.assertEqual((result["reason"], result["data"]["device"]), ("device-other-mode", None))

    def test_other_serial(self):
        self.connect([(OTHER_SERIAL, "device")])
        self.speed_up()
        self.assertEqual(self.find(*self.FIND, self.TARGET)[1]["reason"], "device-other-serial")

    def test_reboot_to_android_fails(self):
        self.tools.answers[f"adb -s {SERIAL} reboot"] = ToolTimeout()
        result = self.reboot_to_android()
        self.assertEqual((result["exitCode"], result["reason"]), (1, "timeout"))
        self.assertEqual(self.statuses(result), {"reboot": "unknown", "wait": "skipped"})

    def test_missing_adb(self):
        (self.app / "data" / "tools" / "platform-tools" / "adb.exe").unlink()
        self.assertEqual(self.find(*self.FIND)[1]["reason"], "tool-missing")

    def test_reconnect_after_a_reboot_to_fastboot(self):
        """언루팅(V03-05-003). 끊기기 직전의 ADB 연결을 확인됨으로 보지 않는다."""

        def leave():
            self.connect([])
            self.fastboot(SERIAL, "is-userspace: yes\n")
            return adb_devices()

        self.tools.answers["adb devices -l"] = [adb_devices(devices.ON), leave]
        _, result = self.find(*self.FIND_FASTBOOT, self.TARGET, "--reconnect")
        self.assertEqual((result["exitCode"], result["data"]["device"]["mode"]), (0, "fastbootd"))

    def test_usb_reconnect(self):
        other = (OTHER_SERIAL, "device")
        self.connect([devices.ON], [other], [], [(SERIAL, "device", 2)])
        events, result = self.find("--mode=adb", "--reconnect", self.TARGET, "--timeout=0")
        self.assertEqual(result["exitCode"], 0)
        states = [event["args"]["state"] for event in events if event["type"] == "action"]
        self.assertEqual(states, ["waiting-detach", "other-device", "detached"])


class WizardTest(DeviceContractTest):
    """VoLTE 패치의 재부팅, 파일 복사와 Magisk 설치."""

    def setUp(self):
        super().setUp()
        self.image = self.app / "data" / "work" / "init_boot_X.img"
        self.image.parent.mkdir(parents=True, exist_ok=True)
        self.image.write_bytes(b"image")
        self.magisk = self.app / "util" / "Magisk-30.7(30700).apk"
        write_apk(self.magisk)

    def install(self):
        return self.wizard_run("apk install", f"--file={self.magisk}", task="root")[1]

    def test_reboot_to_bootloader(self):
        """부트로더 언락과 락. 락은 부팅 이미지를 확인한 결과를 함께 남긴다."""
        stock, accepted = ("--note=common.boot.stock",), ("--note=common.lock.unverified.log.accepted",)
        for task, options in (("unlock", ()), ("lock", stock), ("lock", accepted)):
            with self.subTest(task, options=options):
                self.tools.answers[f"adb -s {SERIAL} reboot bootloader"] = ""
                events, result = self.wizard_run("device reboot", "--to=bootloader", *options, task=task)
                self.assertEqual(self.items(result), [("reboot", "common.step.reboot.bootloader", "done")])
                checks = [event["key"] for event in events if event.get("line") == "check"]
                self.assertEqual([f"--note={key}" for key in checks], list(options))
                self.finish(result, "cancelled")

    def test_root_keeps_one_record(self):
        found = self.app_query("dependencies check", "--for=root")["items"]
        path = next(item["path"] for item in found if item["id"] == "magisk")
        self.assertTrue(Path(path).samefile(self.magisk))
        self.tools.answers[f"adb -s {SERIAL} push {self.image} /sdcard/{self.image.name}"] = "1 file pushed\n"
        self.tools.answers[f"adb -s {SERIAL} install {path}"] = "Performing Streamed Install\nSuccess\n"
        self.tools.answers[f"adb -s {SERIAL} reboot fastboot"] = ""
        history, names = "new", ["common.step.push", "common.step.install", "common.step.reboot.fastboot"]
        for name, arguments in (
            ("files push", (f"--file={self.image}", "--to=/sdcard")),
            ("apk install", (f"--file={path}",)),
            ("device reboot", ("--to=fastboot",)),
        ):
            events, result = self.wizard_run(name, *arguments, task="root", history=history)
            self.assertEqual(result["exitCode"], 0, result)
            self.assertEqual(self.steps(events)[0]["historyId"], result["historyId"])
            history = result["historyId"]
        self.assertEqual(self.record_ids(), [history])
        record = self.finish(result, "done")
        self.assertEqual([step["nameKey"] for step in record["steps"]], names)
        self.assertEqual([record["device"][name] for name in ("maskedSerial", "build")], ["QV71••••A2", "69.1.A.2.78"])

    def test_push_loses_the_device(self):
        command = f"adb -s {SERIAL} push {self.image} /sdcard/{self.image.name}"
        self.tools.answers[command] = lambda: self.connect([]) or failed()
        _, result = self.wizard_run("files push", f"--file={self.image}", "--to=/sdcard", task="root")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "device-lost"))

    def test_newer_magisk_is_installed(self):
        output = f"adb: failed to install {self.magisk}: Failure [INSTALL_FAILED_VERSION_DOWNGRADE: Downgrade]\n"
        self.tools.answers[f"adb -s {SERIAL} install {self.magisk}"] = Completed(1, output, "")
        result = self.install()
        self.assertEqual((result["exitCode"], result["reason"]), (1, "command-failed"))
        self.assertIn("INSTALL_FAILED_VERSION_DOWNGRADE", result["items"][0]["args"].values())

    def test_chosen_magisk_is_gone(self):
        self.magisk = self.app / "내 Magisk.apk"
        write_apk(self.magisk)
        self.assertEqual(self.app_query("config set", "tools.magisk", str(self.magisk))["exitCode"], 0)
        self.magisk.unlink()
        self.assertEqual(self.install()["reason"], "tool-missing")

    def test_bundled_magisk_is_gone(self):
        """단계에 들어올 때 읽은 경로를 쓰므로 그사이 파일이 없어질 수 있다."""
        self.magisk.unlink()
        self.assertEqual(self.install()["reason"], "tool-missing")


class ToolsTest(DeviceContractTest):
    """ToolsPageViewModel의 업데이트 후 최적화와 APK 설치."""

    OPTIMIZE = f"adb -s {SERIAL} shell cmd package"
    COMPILE = f"{OPTIMIZE} compile -m everything -f -a"

    def tool_run(self, name, *arguments, task):
        return self.app_run(name, self.TARGET, *arguments, "--yes", task=task, source="tools")

    def install(self, *answers):
        files = [self.app / f"앱 {number}.apk" for number in range(1, len(answers) + 1)]
        for file, answer in zip(files, answers, strict=True):
            file.write_bytes(b"apk")
            self.tools.answers[f"adb -s {SERIAL} install {file}"] = answer
        return self.tool_run("apk install", *(f"--file={file}" for file in files), task="tools.apk")

    def optimize(self, first, second="Success\n"):
        self.tools.answers |= {f"{self.OPTIMIZE} bg-dexopt-job": first, self.COMPILE: second}
        return self.tool_run("tools optimize-apps", task="tools.optimize")

    def test_optimize(self):
        events, result = self.optimize("Success\n")
        self.assertEqual((result["exitCode"], self.statuses(result)), (0, {"bg-dexopt-job": "done", "compile": "done"}))
        # 앱은 이 이름의 단계가 시작할 때마다 경과 시간을 낭독한다.
        names = [event["nameKey"] for event in self.steps(events) if event["phase"] == "start"]
        self.assertEqual(names, ["common.step.optimize"] * 2)
        self.finish(result, "done", "--message-key=tools.optimize.result.ok", '--message-args={"time":"12:34"}')

    def test_optimize_is_not_finished(self):
        def stop():
            self.cancel()
            return "Success\n"

        for first, second, code, reason, statuses in (
            ("Success\n", failed(), 2, "command-failed", ("done", "failed")),
            ("Success\n", ToolTimeout(), 2, "timeout", ("done", "unknown")),
            (ToolTimeout(), "Success\n", 1, "timeout", ("unknown", "skipped")),
            (stop, "Success\n", 4, None, ("done", "skipped")),
        ):
            with self.subTest(statuses):
                _, result = self.optimize(first, second)
                self.assertEqual((result["exitCode"], result["reason"]), (code, reason))
                self.assertEqual(self.statuses(result), dict(zip(("bg-dexopt-job", "compile"), statuses, strict=True)))

    def test_install(self):
        events, result = self.install("Success\n", "Success\n")
        self.assertEqual((result["exitCode"], self.statuses(result)), (0, {"apk1": "done", "apk2": "done"}))
        self.assertEqual(self.starts(events), [("apk1", "write"), ("apk2", "write")])
        self.assertEqual([event["value"] for event in events if event["type"] == "progress"], [0.5, 1.0])
        record = self.finish(result, "done", "--message-key=tools.apk.result.ok")
        self.assertIsInstance(record["inputs"]["file"], str)

    def test_install_is_not_finished(self):
        def lose():
            self.connect([])
            return failed()

        def stop():
            self.cancel()
            return "Success\n"

        for answers, code, reason, statuses in (
            ((failed(), "Success\n"), 2, "command-failed", ["failed", "done"]),
            ((failed(), failed()), 1, "command-failed", ["failed", "failed"]),
            (("Success\n", lose, "Success\n"), 2, "device-lost", ["done", "unknown", "skipped"]),
            ((stop, "Success\n"), 4, None, ["done", "skipped"]),
        ):
            with self.subTest(statuses):
                self.connect([devices.ON])
                _, result = self.install(*answers)
                self.assertEqual((result["exitCode"], result["reason"]), (code, reason))
                # 앱은 파일을 준 순서대로 apk1부터 찾는다.
                expected = {f"apk{number}": status for number, status in enumerate(statuses, 1)}
                self.assertEqual(self.statuses(result), expected)

    def test_device_is_not_ready(self):
        for rows, reason in (
            ([], "device-not-found"),
            ([(SERIAL, "unauthorized")], "unauthorized"),
            ([(SERIAL, "recovery")], "device-other-mode"),
            ([(OTHER_SERIAL, "device")], "device-other-serial"),
        ):
            self.connect(rows)
            _, result = self.optimize("Success\n")
            self.assertEqual((result["exitCode"], result["reason"], result["items"]), (1, reason, []))
            self.assertIsNone(result["historyId"])


class ShizukuTest(DeviceContractTest):
    """ToolsPageViewModel.Shizuku."""

    FOLDER = "/data/app/~~a==/moe.shizuku.privileged.api-b=="
    LIBRARY = f"{FOLDER}/lib/arm64/libshizuku.so"
    START = f"adb -s {SERIAL} shell '{LIBRARY}'"
    SCRIPT = "sh /storage/emulated/0/Android/data/moe.shizuku.privileged.api/start.sh"

    class Answers(dict):
        """상태를 조회하는 셸 명령은 길어서 내용으로 찾는다."""

        def __missing__(self, call):
            if "pm path moe.shizuku" not in call:
                raise KeyError(call)
            return self["state"]

    def setUp(self):
        super().setUp()
        self.tools.answers = self.Answers(self.tools.answers)
        patch = mock.patch.object(shizuku, "_CHECK_INTERVAL", 0.01)
        patch.start()
        self.addCleanup(patch.stop)

    def state(self, version="13.6.0.r1086", pid=""):
        path = f"{self.FOLDER}/base.apk" if version else ""
        library, name = (self.LIBRARY, f"versionName={version}") if version else ("", "")
        lines = ["ready=package:/system/framework/framework-res.apk", f"path={path}", f"version={name}"]
        return "\n".join([*lines, f"library={library}", f"pid={pid}", "end=", ""])

    def start(self):
        arguments = (self.TARGET, "--timeout=30", "--yes")
        return self.app_run("tools shizuku-start", *arguments, task="tools.shizuku", source="tools")

    def test_status(self):
        for answer, installed, running in (
            (self.state(pid="1234"), True, True),
            (self.state(), True, False),
            (self.state(version=None), False, False),
        ):
            self.tools.answers["state"] = answer
            data = self.app_query("tools shizuku-status", self.TARGET)["data"]
            self.assertEqual((data["installed"], data["running"]), (installed, running))
        self.tools.answers["state"] = failed()
        self.assertEqual(self.app_query("tools shizuku-status", self.TARGET)["exitCode"], 1)

    def test_start(self):
        for version, command, call in (
            ("13.6.0.r1086", self.LIBRARY, self.START),
            ("13.5.4.r1049", self.SCRIPT, f"adb -s {SERIAL} shell {self.SCRIPT}"),
        ):
            with self.subTest(version):
                self.tools.answers["state"] = self.state(version)
                plan = self.app_query("plan tools shizuku-start", self.TARGET)
                self.assertEqual(plan["data"]["commands"], [f"adb shell {command}"])
                self.tools.answers["state"] = [self.state(version), self.state(version), self.state(version, "1234")]
                self.tools.answers[call] = "info: shizuku_starter exit with 0\n"
                events, result = self.start()
                self.assertEqual((result["exitCode"], self.statuses(result)), (0, {"shizuku": "done"}))
                self.assertEqual(self.starts(events), [("shizuku", "read")])
                commands = [event["text"] for event in events if event.get("line") == "command"]
                self.assertEqual(commands, plan["data"]["commands"])
                self.finish(result, "done", "--message-key=tools.shizuku.result.ok")

    def test_not_started(self):
        self.tools.answers["state"] = self.state()
        self.tools.answers[self.START] = ""
        _, result = self.start()
        self.assertEqual((result["exitCode"], result["reason"], result["items"]), (1, "not-applied", []))
        self.finish(result, "failed", "--message-key=tools.shizuku.error.start")

    def test_app_is_removed_before_the_start(self):
        self.tools.answers["state"] = self.state(version=None)
        self.assertEqual(self.start()[1]["reason"], "not-applied")

    def test_stop(self):
        self.tools.answers["state"] = self.state()
        self.tools.answers[self.START] = lambda: self.cancel() or ""
        _, result = self.start()
        self.assertEqual((result["exitCode"], result["reason"]), (4, None))
        self.finish(result, "cancelled")


class PixelImsTest(ContractTest, pixelims.SetupFixture):
    """PixelImsPanelViewModel."""

    TARGET = f"--serial={SERIAL}"

    def setup(self, task, source, group=None):
        return self.app_run("tools pixelims-setup", self.TARGET, "--yes", task=task, source=source, group=group)

    def assert_data(self, data):
        """ShowData가 읽는 필드."""
        self.assertTrue({"installed", "running"} <= set(data["shizuku"]))
        self.assertTrue({"installed", "version", "expected", "state"} <= set(data["pixelIms"]))

    def test_status(self):
        data = self.app_query("tools pixelims-status", self.TARGET)["data"]
        self.assert_data(data)
        self.assertEqual(data["device"]["modelTraits"], [])

    def test_setup(self):
        for task, source, group in (("efs.pixelims", "wizard", GROUP), ("tools.pixelims", "tools", None)):
            with self.subTest(task):
                self.have(service=pixelims.MISSING, version=None)
                events, result = self.setup(task, source, group)
                self.assertEqual((result["exitCode"], [item["id"] for item in result["items"]]), (0, pixelims.STEPS))
                steps = [event for event in events if event["type"] == "step"]
                starts = [(step["id"], step["kind"]) for step in steps if step["phase"] == "start"]
                self.assertEqual(starts, [(step, "write") for step in pixelims.STEPS])
                self.assertEqual(steps[0]["historyId"], result["historyId"])
                progress = {event["id"] for event in events if event["type"] == "progress"}
                self.assertEqual(progress, set(pixelims.STEPS[:2]))
                self.assert_data(result["data"])
                self.finish(result, "done")

    def test_failure(self):
        self.answers["install pixelims"] = pixelims.apps.refusal("INSTALL_FAILED_INSUFFICIENT_STORAGE")
        _, result = self.setup("tools.pixelims", "tools")
        [item] = [item for item in result["items"] if item["status"] == "failed"]
        self.assertEqual((result["exitCode"], result["reason"]), (2, "command-failed"))
        self.assertEqual(item["args"], {"name": "Pixel IMS", "code": "INSTALL_FAILED_INSUFFICIENT_STORAGE"})
        self.assert_data(result["data"])
        self.finish(result, "partial", "--message-key=tools.apk.error.refused")


class BootloaderContractTest(ContractTest, bootloader.FastbootTest):
    """UnlockStepPageViewModel, LockStepPageViewModel과 BootloaderFeature. 언락 코드는 표준 입력으로 보낸다."""

    TARGET = f"--serial={SERIAL}"

    def setUp(self):
        super().setUp()
        self.connect(bootloader.BOOTLOADER)
        for command in (f"oem unlock 0x{bootloader.CODE}", "oem lock", "flashing unlock"):
            self.tools.answers[f"fastboot -s {SERIAL} {command}"] = bootloader.OKAY

    def test_wizard(self):
        for action, options in (("unlock", ("--code-stdin",)), ("lock", ())):
            with self.subTest(action):
                allowed = ("--allow-unverified",) if action == "lock" else ()
                arguments = (self.TARGET, *options, "--reboot-after", *allowed, "--yes")
                events, result = self.app_run(f"run {action}", *arguments, task=action, source="wizard", group=GROUP)
                self.assertEqual(result["exitCode"], 0, result)
                self.assertEqual(self.steps(events)[0]["historyId"], result["historyId"])
                self.assertIn((action, "done"), self.statuses(result))
                self.finish(result, "done")
        self.assertNotIn(bootloader.CODE, self.everything_written())

    def test_already_unlocked(self):
        """V03-02-013과 V04-01-009는 data.alreadyUnlocked로 이미 언락된 기기인지 안다."""
        self.tools.answers[bootloader.STATE] = bootloader.UNLOCKED
        arguments = (self.TARGET, "--code-stdin", "--reboot-after", "--yes")
        _, result = self.app_run("run unlock", *arguments, task="unlock", source="wizard", group=GROUP)
        self.assertEqual((result["exitCode"], result["data"]), (0, {"alreadyUnlocked": True}))
        self.assertEqual(dict(self.statuses(result)), {"unlock": "skipped", "reboot": "done"})
        self.finish(result, "done", "--message-key=unlock.connect.unlocked.body")

    def test_advanced(self):
        self.tools.answers[bootloader.STATE] = [bootloader.LOCKED, bootloader.UNLOCKED]
        arguments = (self.TARGET, "--method=flashing", "--reboot-first", "--yes")
        events, result = self.app_run("run unlock", *arguments, task="adv.unlock", source="adv", history="new")
        self.assertEqual(result["exitCode"], 0, result)
        # 기기 화면에서 승인하라는 안내는 action으로 안다.
        self.assertEqual([event["action"] for event in events if event["type"] == "action"], ["device-confirm"])
        planned = self.app_query("plan run unlock", self.TARGET, "--method=flashing", "--reboot-first")
        self.assertTrue(planned["data"]["wipesData"])

    def test_advanced_lock(self):
        """확인하지 못한 채 체크를 받은 락이다."""
        note = "common.lock.unverified.log.accepted"
        arguments = (self.TARGET, "--reboot-first", "--allow-unverified", "--yes", f"--note={note}")
        events, result = self.app_run("run lock", *arguments, task="adv.lock", source="adv")
        self.assertEqual((result["exitCode"], events[0]["key"]), (0, note), result)

    def test_modified_device_is_not_locked(self):
        """화면에서 확인한 뒤 바뀌었다. RunFailure는 이유 코드로 문구를 고른다."""
        self.connect(bootloader.NONE, adb=((bootloader.ON,),))
        self.tools.answers[boot.CHECK] = "yes\n"
        arguments = (self.TARGET, "--reboot-first", "--allow-unverified", "--yes")
        _, result = self.app_run("run lock", *arguments, task="adv.lock", source="adv")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "boot-modified"))
        self.assertEqual(result["args"], {"cause": "rooted", "partitions": []})
        self.assertEqual((self.sent(), self.record_ids()), ([], []))


class BootContractTest(ContractTest, boot.InspectCase):
    """BootCheck.FromResult와 BootInspection.FromResult가 읽는 필드."""

    TARGET = f"--serial={SERIAL}"

    def test_check(self):
        """락 단계와 고급 모드의 락. 언루팅한 뒤에는 기기가 부팅되기를 기다린다(V03-05-005)."""
        self.save(reference=boot.REFERENCE, modified=boot.MODIFIED, unrooted=boot.UNROOTED)
        for options in ((), ("--wait=180",)):
            self.phone[boot.CHECK] = "no\n" + boot.properties(boot.ROOTED_DIGESTS)
            result = self.app_query("boot check", self.TARGET, *options)
            self.assertEqual(result["exitCode"], 0)
            self.assertEqual(
                result["data"],
                {
                    "state": "modified",
                    "cause": "digest",
                    "partitions": ["init_boot"],
                    "left": ["init_boot"],
                    "unrooted": {"partition": "init_boot", "at": boot.UNROOTED["at"]},
                },
            )
            self.phone[boot.CHECK] = "no\n" + boot.properties(boot.STOCK_DIGESTS)
            data = self.app_query("boot check", self.TARGET, *options)["data"]
            self.assertEqual((data["state"], data["cause"], data["left"]), ("stock", None, []))

    def test_inspect(self):
        events, result = self.answer("boot inspect", "--events", self.TARGET)
        self.assertEqual((result["exitCode"], result["data"]["denial"]), (0, None))
        self.assertEqual([event["type"] for event in events], ["step"] * 4)
        fields = ("build", "securityPatch", "slot", "referenceSaved")
        self.assertEqual([result["data"][name] for name in fields], [boot.BUILD, "2026-11-01", "a", True])
        found = {item["partition"]: (item["state"], item["expected"]) for item in result["data"]["partitions"]}
        self.assertEqual(found["init_boot"], ("stock", boot.digest_of("init_boot")))
        self.phone[boot.GRANT] = failed("Permission denied", 13)
        _, result = self.answer("boot inspect", "--events", self.TARGET)
        self.assertEqual((result["reason"], result["data"]["denial"]), ("root-denied", "denied"))
        self.assertEqual(result["data"]["build"], boot.BUILD)


class FlashContractTest(ContractTest, flash.FlashCase):
    """UnrootStepPageViewModel, RootStepPageViewModel과 FlashFeature."""

    def test_unroot(self):
        arguments = (
            *(f"--serial={SERIAL}", "--partition=init_boot", "--slots=a,b", f"--file={self.file}"),
            *(f"--expect-sha256={flash.SHA256}", "--reboot-first", "--reboot-after", "--yes"),
        )
        notes = ("unroot.precheck.log.unknown", "unroot.others.log.accepted")
        arguments += tuple(f"--note={key}" for key in notes)
        events, result = self.app_run("run flash", *arguments, task="unroot", source="wizard", group=GROUP)
        self.assertEqual(result["exitCode"], 0, result)
        self.assertEqual(tuple(event["key"] for event in events if event.get("line") == "check"), notes)
        self.assertEqual(dict(self.statuses(result))["unrootcheck"], "usercheck")
        names = [item["args"].get("partition") for item in result["items"][:2]]
        self.assertEqual(names, ["init_boot_a", "init_boot_b"])


class EfsContractTest(ContractTest, efs.EfsTest):
    """EfsStepPageViewModel, EfsFeature와 DiagFeature."""

    TARGET = f"--serial={SERIAL}"

    def upload(self, *options, sims=("--sim1=SKT", "--sim2=KT"), history="new"):
        arguments = (
            *(self.TARGET, *sims, f"--commit={CACHE_COMMIT}", *options),
            *("--open-diag=auto", "--diag-timeout=180", "--yes"),
        )
        return self.app_run("run efs", *arguments, task="efs", source="wizard", history=history, group=GROUP)

    def test_wizard(self):
        events, result = self.upload("--bandset=global", "--fixed=1,2")
        self.assertEqual(result["exitCode"], 0, result)
        backup = next(event for event in self.steps(events) if event["nameKey"] == "common.step.efs.backup")
        self.assertEqual(backup["kind"], "read")
        written = [event for event in self.steps(events) if event["kind"] == "write" and event["phase"] == "start"]
        self.assertEqual(written[0]["nameKey"], "common.step.diag.open")
        upload = next(event for event in written if event["nameKey"] == "common.step.efs.upload")
        self.assertEqual(upload["args"], {"slot": 1, "carrier": "SKT"})
        sim = {"slot": 2, "carrier": "KT", "status": "done"}
        self.assertEqual(result["data"]["sims"][1], sim)
        self.assertTrue(Path(result["data"]["backup"]["path"]).is_dir())
        record = self.finish(result, "done")
        self.assertEqual((record["inputs"]["sim1"], record["inputs"]["sim2"]), ("SKT/sim1/", "KT/sim2/"))

    def test_wizard_tries_again(self):
        self.uploads[2] = [failed("bad")]
        _, result = self.upload()
        self.assertEqual((result["exitCode"], result["reason"]), (2, "command-failed"))
        self.uploads[2] = [efs.UPLOADED]
        _, result = self.upload(sims=("--sim2=KT",), history=result["historyId"])
        self.assertEqual((result["exitCode"], len(self.record_ids())), (0, 1))
        self.assertEqual([sim["status"] for sim in result["data"]["sims"]], ["done", "done"])
        # HistoryRecord.ReadSteps는 다시 쓴 백업을 결과의 상태로 안다.
        self.assertEqual(self.finish(result, "done")["backup"]["state"], "reused")

    def test_backup_fails(self):
        self.tools.answers[efs.size_call("fsc")] = failed("bad")
        events, result = self.upload()
        self.assertEqual((result["reason"], result["data"]["cause"]), ("backup-failed", "read"))
        self.assertFalse([event for event in self.steps(events) if event["kind"] == "write"])
        self.assertEqual(self.finish(result, "failed")["cause"], "read")

    def test_advanced(self):
        arguments = (
            *(self.TARGET, "--sim1=LGU", f"--commit={CACHE_COMMIT}", "--open-diag=never"),
            *("--diag-timeout=180", "--wait-root=60", "--yes"),
        )
        _, result = self.app_run("run efs", *arguments, task="adv.efs", source="adv")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "diag-not-found"))
        self.ports = [PORT]
        _, result = self.app_run("run efs", *arguments, task="adv.efs", source="adv")
        self.assertEqual((result["exitCode"], result["data"]["backup"]["state"]), (0, "saved"))

    def test_diag(self):
        for variant in ("standard", "mark4"):
            planned = self.app_query("plan efs open-diag", f"--variant={variant}")["data"]["commands"]
            self.ports = []
            self.assertEqual(self.app_query("efs diag-status")["data"], {"port": "closed", "portName": None})
            options = (self.TARGET, "--wait", f"--variant={variant}", "--timeout=180", "--wait-root=60", "--yes")
            events, result = self.app_run("efs open-diag", *options, task="adv.diag", source="adv")
            self.assertEqual((result["exitCode"], result["data"]["portName"]), (0, "COM5"))
            self.assertLessEqual(set(planned), {event.get("text") for event in events})
            self.assertEqual(self.app_query("efs diag-status")["data"]["port"], "open")
        self.tools.answers[SETTING] = "1\n"
        self.assertEqual(self.app_query("efs diag-setting", self.TARGET)["data"], {"setting": "on"})


class VolteContractTest(ContractTest, volte.VolteCase):
    """EfsStepPageViewModel의 VoLTE 설정과 VolteFeature."""

    def test_wizard(self):
        arguments = (f"--serial={SERIAL}", "--close-diag", "--reboot-after", "--reconnect-timeout=180", "--yes")
        _, result = self.app_run("run volte", *arguments, task="efs", source="wizard", group=GROUP)
        self.assertEqual((result["exitCode"], result["data"]), (0, {"diagReset": "unchanged"}))
        self.assertEqual([item["nameKey"] for item in result["items"]][1], "common.step.volte")
        self.tools.answers["adb devices -l"] = GONE
        _, result = self.app_run("run volte", *arguments, task="efs", source="wizard", group=GROUP)
        self.assertEqual((result["exitCode"], result["reason"]), (1, "device-not-found"))

    def test_advanced(self):
        arguments = (f"--serial={SERIAL}", "--wait-root=60", "--yes")
        events, result = self.app_run("run volte", *arguments, task="adv.volte", source="adv")
        self.assertEqual(result["exitCode"], 0, result)
        names = [event["id"] for event in self.steps(events) if event["phase"] == "start"]
        self.assertEqual(names, ["recheck", "root", "volte"])


if __name__ == "__main__":
    unittest.main()
