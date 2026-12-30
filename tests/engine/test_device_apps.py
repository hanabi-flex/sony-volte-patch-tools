"""apk, tools optimize-apps와 tools shizuku. 실제 도구의 예시 출력만 쓴다."""

import json
import unittest
from unittest import mock

from support import GETPROP, OTHER_SERIAL, SERIAL, EngineTest, adb_devices, failed, write_apk

from sonyvolte.commands import shizuku as shizuku_commands
from sonyvolte.process import Completed, ToolTimeout

ON = [(SERIAL, "device")]
ADB = f"adb -s {SERIAL}"
LOST = Completed(1, f"adb: device '{SERIAL}' not found", "")

INSTALLED = "Performing Streamed Install\nSuccess\n"

BG_DEXOPT = f"{ADB} shell cmd package bg-dexopt-job"
COMPILE = f"{ADB} shell cmd package compile -m everything -f -a"
SHOWN_OPTIMIZE = ["adb shell cmd package bg-dexopt-job", "adb shell cmd package compile -m everything -f -a"]
# Android 13은 앱마다 순서만 보이고 끝에 결과를 한 번 낸다.
ANDROID_13 = ("Success\n", "1/2: com.android.settings\n2/2: com.sonymobile.home\nSuccess\n")
ANDROID_14 = (
    "Job running...  To cancel the job, run 'pm bg-dexopt-job --cancel' in a separate shell.\n"
    "Job finished. See logs for details\n",
    "[com.android.settings] Success\n[com.sonymobile.home] Failure\n",
)

SHIZUKU = "moe.shizuku.privileged.api"
SHIZUKU_FOLDER = f"/data/app/~~Zm9vYmFyMTIzNDU2Nzg5MA==/{SHIZUKU}-YmFyZm9vMTIzNDU2Nzg5MA=="
LIBRARY = f"{SHIZUKU_FOLDER}/lib/arm64/libshizuku.so"
SCRIPT = f"/storage/emulated/0/Android/data/{SHIZUKU}/start.sh"
RUN_SCRIPT = f"{ADB} shell sh {SCRIPT}"
RUN_LIBRARY = f"{ADB} shell '{LIBRARY}'"
OLD, NEW = "13.5.4.r1049.0e53409", "13.6.0.r1086.2650830c"
STARTED = "info: starter begin\ninfo: starting server...\ninfo: shizuku_starter exit with 0\n"


def refusal(code, action="install"):
    """adb 35의 실패 출력. 도구의 두 출력은 하나로 합쳐 받는다."""
    text = "Performing Streamed Install\nadb: failed to install app.apk: " if action == "install" else ""
    return Completed(1, f"{text}Failure [{code}]\n", "")


def package(version=None, folder="/data/app/~~x==/app-y==", **more):
    """설치된 앱을 조회한 답. version이 없으면 설치되지 않은 앱이다."""
    answers = {
        "ready": "package:/system/framework/framework-res.apk",
        "path": f"{folder}/base.apk" if version else "",
        "version": f"versionName={version}" if version else "",
        **more,
        "end": "",
    }
    return "".join(f"{key}={value}\n" for key, value in answers.items())


def shizuku(version=OLD, pid="", library=LIBRARY):
    return package(version, SHIZUKU_FOLDER, library=library if version else "", pid=pid)


STOPPED, RUNNING = shizuku(), shizuku(pid="4321")


class Answers(dict):
    """앱을 조회하는 긴 셸 명령은 앞부분만 보고 답한다."""

    def __missing__(self, call):
        for start in self:
            if start.endswith(" ") and call.startswith(start):
                return self[start]
        raise KeyError(call)


class AppTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.install_adb()
        self.answers = self.tools.answers = Answers(self.tools.answers)
        self.answers[f"{ADB} shell getprop"] = GETPROP
        self.connect(ON)
        self.limits = {}
        run = self.tools.run

        def record(executable, arguments, timeout):
            self.limits[" ".join([executable.stem, *arguments])] = timeout
            return run(executable, arguments, timeout)

        self.tools.run = record

    def connect(self, *polls):
        """조회할 때마다 보일 ADB 기기."""
        self.answers["adb devices -l"] = [adb_devices(*rows) for rows in polls]

    def answer_package(self, name, answer):
        self.answers[f"{ADB} shell p=$(pm path {name} "] = answer

    def cancelling(self, answer):
        """실행하는 동안 취소를 받는다."""

        def run():
            self.cancel()
            return answer

        return run

    def sent(self, *starts):
        return [call for call in self.tools.calls if call.startswith(starts)]

    def assert_result(self, result, code, reason, statuses):
        """종료 코드, 이유와 항목마다의 상태."""
        found = (result["exitCode"], result["reason"], [item["status"] for item in result["items"]])
        self.assertEqual(found, (code, reason, statuses))


class InstallTest(AppTest):
    def setUp(self):
        super().setUp()
        self.files = [self.app / "apk" / name for name in ("one.apk", "두 번째 앱.apk", "three.apk")]
        for path in self.files:
            write_apk(path, "com.example.app")
            self.answer(path, INSTALLED)

    def answer(self, path, answer):
        self.answers[f"{ADB} install {path}"] = answer

    def install(self, *options, files=None, yes=("--yes",)):
        chosen = [f"--file={path}" for path in files or self.files]
        return self.run_events("apk", "install", *chosen, *options, *yes)

    def installs(self):
        return self.sent(f"{ADB} install")

    def test_files_in_order(self):
        events, result = self.install("--task=tools.apk", "--source=tools", "--history=new")
        self.assert_result(result, 0, None, ["done"] * 3)
        self.assertEqual(self.installs(), [f"{ADB} install {path}" for path in self.files])
        self.assertEqual(
            result["items"][1],
            {
                "id": "apk2",
                "nameKey": "common.step.install",
                "args": {"name": "두 번째 앱.apk"},
                "status": "done",
                "reason": None,
            },
        )
        starts = [event for event in events if event.get("phase") == "start"]
        self.assertEqual([(step["id"], step["kind"]) for step in starts], [(f"apk{n}", "write") for n in (1, 2, 3)])
        progress = [event for event in events if event["type"] == "progress"]
        self.assertEqual(
            [(event["id"], event["current"], event["total"]) for event in progress],
            [("apk1", 1, 3), ("apk2", 2, 3), ("apk3", 3, 3)],
        )
        self.assertEqual(progress[-1]["value"], 1)
        commands = [event["text"] for event in events if event.get("line") == "command"]
        self.assertEqual(commands[1], 'adb install "두 번째 앱.apk"')
        self.assertEqual(self.limits[self.installs()[0]], 120)

        record = self.read_record(result["historyId"])
        self.assertEqual(record["inputs"], {"file": "one.apk, 두 번째 앱.apk, three.apk"})
        self.assertNotIn(SERIAL, json.dumps(record))

    def test_one_file_has_no_known_progress(self):
        events, _ = self.install(files=self.files[:1])
        self.assertIsNone(next(event for event in events if event["type"] == "progress")["value"])

    def test_timeout_option(self):
        _, result = self.install("--timeout=5", files=self.files[:1])
        self.assert_result(result, 0, None, ["done"])
        self.assertEqual(self.limits[f"{ADB} install {self.files[0]}"], 5)

    def test_there_is_no_replace_option(self):
        for command in (("apk", "install", "--yes"), ("plan", "apk", "install")):
            result = self.run_json(*command, f"--file={self.files[0]}", "--replace")
            self.assertEqual((result["exitCode"], result["reason"]), (5, "invalid-args"))
        self.assertEqual((self.tools.calls, self.record_ids()), ([], []))

    def test_failure_codes(self):
        cases = (
            (refusal("INSTALL_FAILED_VERSION_DOWNGRADE: Downgrade detected: Update version code 30600 is older"),)
            + ("INSTALL_FAILED_VERSION_DOWNGRADE",),
            (refusal("INSTALL_PARSE_FAILED_NO_CERTIFICATES: Failed to collect certificates from /data/app/vmdl1.tmp"),)
            + ("INSTALL_PARSE_FAILED_NO_CERTIFICATES",),
            # 오래된 adb는 실패해도 0으로 끝난다.
            (Completed(0, "\tpkg: /data/local/tmp/one.apk\nFailure [INSTALL_FAILED_ALREADY_EXISTS]\n", ""),)
            + ("INSTALL_FAILED_ALREADY_EXISTS",),
            (Completed(1, "adb: failed to stat one.apk: Permission denied\n", ""), 1),
        )
        for answer, code in cases:
            with self.subTest(code):
                self.answer(self.files[0], answer)
                events, result = self.install(files=self.files[:1])
                self.assert_result(result, 1, "command-failed", ["failed"])
                self.assertEqual(result["args"], {"command": "adb install", "code": code})
                self.assertEqual(result["items"][0]["args"], {"name": "one.apk", "code": code})
                self.assertEqual([event["status"] for event in events if event.get("phase") == "end"], ["failed"])

    def test_the_failure_code_is_an_error_line(self):
        """V05-01-006: 실패 사유는 로그 상자의 오류 색 줄로 보인다. 색은 level로 정한다."""
        self.answer(self.files[0], refusal("INSTALL_FAILED_UPDATE_INCOMPATIBLE"))
        events, _ = self.install(files=self.files[:1])
        [line] = [event for event in events if "INSTALL_FAILED" in event.get("text", "")]
        self.assertEqual(line["level"], "error")

    def test_the_next_file_follows_a_failure(self):
        self.answer(self.files[0], refusal("INSTALL_FAILED_INSUFFICIENT_STORAGE"))
        self.files[1].unlink()
        _, result = self.install()
        self.assert_result(result, 2, "command-failed", ["failed", "failed", "done"])
        self.assertEqual([item["reason"] for item in result["items"]], ["command-failed", "file-missing", None])
        # 없는 파일로는 adb를 부르지 않는다.
        self.assertEqual(len(self.installs()), 2)

    def test_missing_magisk_is_a_missing_tool(self):
        magisk = self.app / "util" / "Magisk.apk"
        _, result = self.install(files=[magisk])
        self.assert_result(result, 1, "tool-missing", ["failed"])
        self.assertEqual((result["args"], self.installs()), ({"name": "Magisk.apk"}, []))

    def test_timeout_stops_the_rest(self):
        self.answer(self.files[1], ToolTimeout())
        events, result = self.install()
        self.assert_result(result, 2, "timeout", ["done", "unknown", "skipped"])
        self.assertEqual(len(self.installs()), 2)
        [verdict] = [event for event in events if event.get("line") == "verdict"]
        self.assertEqual((verdict["key"], verdict["args"]["seconds"]), ("common.log.verdict.timeout", 120))
        steps = self.read_record(result["historyId"])["steps"]
        self.assertEqual([step["status"] for step in steps], ["done", "unknown", "skipped"])

        # 먼저 실패한 파일이 있어도 적용됐는지 알 수 없는 이유를 알린다.
        self.answer(self.files[0], refusal("INSTALL_FAILED_INVALID_APK"))
        self.assert_result(self.install()[1], 1, "timeout", ["failed", "unknown", "skipped"])

    def test_lost_device(self):
        self.answer(self.files[0], LOST)
        # 끊김, 다시 부팅하는 중, 다시 연결됨(연결 번호가 바뀜).
        for rows in ([], [(SERIAL, "offline")], [(SERIAL, "device", 2)]):
            with self.subTest(rows):
                self.connect(ON, rows)
                events, result = self.install()
                self.assert_result(result, 1, "device-lost", ["unknown", "skipped", "skipped"])
                self.assertIn("common.log.verdict.devicelost", [event.get("key") for event in events])
                self.assertNotIn(SERIAL, json.dumps(events))

    def test_stop(self):
        self.answer(self.files[0], self.cancelling(INSTALLED))
        self.assert_result(self.install()[1], 4, None, ["done", "skipped", "skipped"])
        self.assertEqual(len(self.installs()), 1)
        # 남긴 파일이 없으면 실제 결과다.
        _, result = self.install(files=self.files[:1])
        self.assert_result(result, 0, None, ["done"])
        self.assertTrue(result["cancelRequested"])
        # 적용됐는지 알 수 없게 끝난 것은 취소가 아니다.
        self.answer(self.files[0], self.cancelling(ToolTimeout()))
        self.assert_result(self.install()[1], 1, "timeout", ["unknown", "skipped", "skipped"])

    def test_confirmation_and_plan(self):
        _, result = self.install(yes=())
        self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (3, "confirm-needed", None))
        planned = self.run_json("plan", "apk", "install", *(f"--file={path}" for path in self.files))
        self.assertEqual(result["data"]["plan"], planned["data"])
        names = ("one.apk", "두 번째 앱.apk", "three.apk")
        self.assertEqual(planned["data"]["commands"], [f'adb install "{name}"' for name in names])
        self.assertEqual([target["serial"] for target in planned["data"]["targets"]], [SERIAL])
        self.assertEqual((self.installs(), self.record_ids()), ([], []))

    def test_target_device(self):
        both = [*ON, (OTHER_SERIAL, "device")]
        for rows, code, reason in (([(SERIAL, "recovery")], 1, "device-other-mode"), (both, 5, "device-multiple")):
            self.connect(rows)
            _, result = self.install()
            self.assert_result(result, code, reason, [])
            self.assertIsNone(result["historyId"])
        self.assert_result(self.install(f"--serial={SERIAL}")[1], 0, None, ["done"] * 3)

    def test_file_is_required(self):
        result = self.run_json("apk", "install", "--yes")
        self.assertEqual((result["exitCode"], result["args"]), (5, {"name": "--file"}))

    def test_text(self):
        code, text = self.install_text()
        self.assertEqual((code, text.split()), (0, ["one.apk", "설치", "완료"]))
        self.answer(self.files[0], LOST)
        self.connect(ON, [])
        self.assertEqual(self.install_text()[0], 1)
        self.assertIn("기기에 적용되었는지 알 수 없습니다", self.stderr)

    def test_text_shows_every_file_after_a_failure(self):
        """어느 파일이 실패했는지 터미널에도 보인다."""
        self.answer(self.files[0], refusal("INSTALL_FAILED_OLDER_SDK"))
        _, text = self.install_text(self.files[2])
        self.assertEqual([line.split()[-1] for line in text.splitlines()], ["실패", "완료"])

    def install_text(self, *more):
        return self.run_text("apk", "install", *(f"--file={path}" for path in (self.files[0], *more)), "--yes")


class PackageTest(AppTest):
    NAME = "com.example.app_1"

    def uninstall(self, answer, *options):
        self.answers[f"{ADB} uninstall {self.NAME}"] = answer
        return self.run_events("apk", "uninstall", f"--package={self.NAME}", "--yes", *options)[1]

    def test_uninstall(self):
        result = self.uninstall("Success\n")
        self.assert_result(result, 0, None, ["done"])
        [item] = result["items"]
        self.assertEqual((item["nameKey"], item["args"]), ("common.step.remove", {"name": self.NAME}))
        self.assertEqual(self.read_record(result["historyId"])["inputs"], {"package": self.NAME})

    def test_uninstall_fails(self):
        for code in ("DELETE_FAILED_INTERNAL_ERROR", "DELETE_FAILED_DEVICE_POLICY_MANAGER"):
            result = self.uninstall(refusal(code, "uninstall"))
            self.assert_result(result, 1, "command-failed", ["failed"])
            self.assertEqual(result["items"][0]["args"]["code"], code)
        self.connect(ON, [])
        self.assert_result(self.uninstall(LOST), 1, "device-lost", ["unknown"])

    def test_plan_uninstall(self):
        data = self.run_json("plan", "apk", "uninstall", f"--package={self.NAME}")["data"]
        self.assertEqual(data["commands"], [f"adb uninstall {self.NAME}"])
        self.assertEqual(self.sent(f"{ADB} uninstall"), [])

    def test_status(self):
        for answer, expected in (
            (package("30.7"), {"installed": True, "version": "30.7"}),
            # 버전 이름이 없는 앱.
            (package("30.7").replace("versionName=30.7", ""), {"installed": True, "version": None}),
            (package("null"), {"installed": True, "version": None}),
            (package("1.2 beta (34)"), {"installed": True, "version": "1.2 beta (34)"}),
            (package("30.7").replace("30.7", ""), {"installed": True, "version": None}),
            (package(), {"installed": False, "version": None}),
        ):
            self.answer_package(self.NAME, answer)
            result = self.run_json("apk", "status", f"--package={self.NAME}")
            self.assertEqual((result["exitCode"], result["data"], result["historyId"]), (0, expected, None))

    def test_unreadable_status_is_not_a_missing_app(self):
        for answer, reason in (
            (failed("error: device offline"), "command-failed"),
            # 부팅하는 중이라 패키지 서비스가 없다.
            (package(ready=""), "command-failed"),
            (package("1").replace("end=\n", ""), "command-failed"),
            (ToolTimeout(), "timeout"),
        ):
            self.answer_package(self.NAME, answer)
            result = self.run_json("apk", "status", f"--package={self.NAME}")
            self.assertEqual((result["exitCode"], result["reason"], result["data"]), (1, reason, {}))

    def test_status_text(self):
        self.answer_package(self.NAME, package("30.7"))
        code, text = self.run_text("apk", "status", f"--package={self.NAME}")
        self.assertEqual((code, text.split()), (0, [self.NAME, "설치됨", "30.7"]))

    def test_wrong_names(self):
        for command in (("apk", "uninstall"), ("apk", "status"), ("plan", "apk", "uninstall")):
            for name in ("example", "com.a;reboot", "com.a b", "com..a", "-k.a", "com.a\n"):
                result = self.run_json(*command, f"--package={name}")
                self.assertEqual((result["exitCode"], result["args"]), (5, {"name": "--package"}), name)
        self.assertEqual(self.tools.calls, [])


NOTHING_COMPILED = Completed(
    1, "1/2: com.a.b\n2/2: com.c.d\nFailure: the following packages could not be compiled: com.a.b, com.c.d\n", ""
)


NAME = "com.example.app"
DUMP = f"{ADB} shell dumpsys package {NAME}"
UNREADABLE = Completed(1, f"Error: Unable to get package {NAME}\n", "")
# 1 VIII(Android 16)에서 본 형식이다. 패키지와 이름은 예시로 바꿨다.
ARCHIVED = f"""Packages:
  Package [{NAME}] (a1b2c3):
    versionName=1.0
    User 0: ceDataInode=0 installed=false hidden=false
      archiveTime=2026-12-01 10:20:30
      unarchiveInstallerTitle=Google Play 스토어
        archiveActivityInfo=ArchiveActivityInfo {{ title = 예시 앱, originalComponentName = ComponentInfo{{{NAME}/{NAME}.Main}}, iconBitmap = /data/system_ce/0/package_archiver/{NAME}/0.png, monochromeIconBitmap = null }}
      uninstallReason=0
"""


class OptimizeTest(AppTest):
    def optimize(self, answers, *options):
        self.answers[BG_DEXOPT], self.answers[COMPILE] = answers
        return self.run_events("tools", "optimize-apps", "--yes", *options)

    def test_done(self):
        for answers in (ANDROID_13, ANDROID_14):
            with self.subTest(answers):
                events, result = self.optimize(answers)
                self.assert_result(result, 0, None, ["done", "done"])
        self.assertEqual(self.sent(f"{ADB} shell cmd")[-2:], [BG_DEXOPT, COMPILE])
        self.assertEqual(
            [(item["id"], item["nameKey"], item["args"]) for item in result["items"]],
            [
                ("bg-dexopt-job", "common.step.optimize", {"current": 1, "total": 2}),
                ("compile", "common.step.optimize", {"current": 2, "total": 2}),
            ],
        )
        # 진행률을 알 수 없다.
        self.assertNotIn("progress", [event["type"] for event in events])
        self.assertEqual((self.limits[BG_DEXOPT], self.limits[COMPILE]), (3600, 600))
        self.assertEqual(self.read_record(result["historyId"])["inputs"], {})

    def test_failed_job(self):
        for answer, reason in (
            (Completed(255, "Failure\n", ""), "command-failed"),
            ("Failure\n", "output-error"),
            ("Job running...\nJob cancelled. See logs for details\n", "output-error"),
            ("Job running...\nJob encountered a fatal error\n", "output-error"),
        ):
            with self.subTest(answer):
                events, result = self.optimize((answer, ANDROID_14[1]))
                # 앞의 명령이 실패해도 다음 명령을 실행한다.
                self.assert_result(result, 2, reason, ["failed", "done"])
                self.assertIn("error", [event["level"] for event in events if event["type"] == "log"])
        self.run_text("tools", "optimize-apps", "--yes")
        self.assertIn("명령을 실행하지 못했습니다: adb shell", self.stderr)

    def test_failed_compile(self):
        exception = "\nException occurred while executing 'compile':\njava.lang.SecurityException\n"
        for answer, reason in (
            ("[com.android.settings] Failure\n[com.sonymobile.home] Failure\n", "output-error"),
            (Completed(255, exception, ""), "command-failed"),
        ):
            with self.subTest(answer):
                _, result = self.optimize((ANDROID_14[0], answer))
                self.assert_result(result, 2, reason, ["done", "failed"])
        # 이유는 처음 실패한 것이다.
        self.assert_result(self.optimize(("Failure\n", answer))[1], 1, "output-error", ["failed", "failed"])

    def test_app_that_stops_the_compile(self):
        """정보를 읽을 수 없는 앱이 있으면 Android는 다른 앱도 최적화하지 않는다. 그 앱을 알리고 실패로 둔다."""
        one_line = ARCHIVED.split("      unarchiveInstallerTitle")[0]
        for dump, reason, name in (
            (ARCHIVED, "app-archived", "예시 앱"),
            (ARCHIVED.replace("예시 앱", "예시, 앱"), "app-archived", "예시, 앱"),
            (ARCHIVED.replace("예시 앱", "null"), "app-archived", None),
            (one_line + "      title=예시 앱\n", "app-archived", "예시 앱"),
            (one_line + "      [title=예시 앱, icon=null]\n", "app-archived", "예시 앱"),
            (one_line, "app-archived", None),
            (one_line + "      installerTitle=Store\n      title=null\n", "app-archived", None),
            (one_line + f"      title={'가' * 500}\n", "app-archived", None),
            (f"    title=예시 앱\n  Package [{NAME}] (a1b2c3):\n", "app-unreadable", None),
            ("      archiveTime=0\n", "app-unreadable", None),
            ("archiveTime=", "app-unreadable", None),
            ("", "app-unreadable", None),
            (failed("error: device offline"), "app-unreadable", None),
            (ToolTimeout(), "app-unreadable", None),
        ):
            with self.subTest(dump=dump):
                self.answers[DUMP] = dump
                events, result = self.optimize((ANDROID_14[0], UNREADABLE))
                self.assert_result(result, 2, reason, ["done", "failed"])
                found = {"package": NAME, "name": name}
                self.assertEqual(result["args"], found)
                self.assertEqual(result["items"][1]["reason"], reason)
                self.assertEqual(result["items"][1]["args"], {"current": 2, "total": 2, **found})
                verdicts = [event["key"] for event in events if event.get("line") == "verdict"]
                self.assertEqual(verdicts, ["common.log.verdict.exitcode"])
                self.assertEqual(self.read_record(result["historyId"])["error"]["messageArgs"]["package"], NAME)

    def test_app_that_stops_the_compile_in_text(self):
        for dump, shown in (
            (ARCHIVED, f"최적화하지 못했습니다: 예시 앱 ({NAME})\n앱을 복원하거나 삭제한 후"),
            (ARCHIVED.replace("title =", "x ="), f"보관 처리된 앱이 있어 최적화하지 못했습니다: {NAME}\n"),
            ("", f"정보를 읽을 수 없는 앱이 있어 최적화하지 못했습니다: {NAME}\n"),
        ):
            self.answers |= {DUMP: dump, BG_DEXOPT: ANDROID_14[0], COMPILE: UNREADABLE}
            self.assertEqual(self.run_text("tools", "optimize-apps", "--yes")[0], 2)
            self.assertIn(shown, self.stderr.replace("\r\n", "\n"))

    def test_app_is_looked_up_only_after_that_error(self):
        """패키지 이름이 아닌 말은 기기의 셸에 넘기지 않는다."""
        for text in ("Error: Unable to get package\n", "Error: Unable to get package a;reboot\n", "Error: other\n"):
            _, result = self.optimize((ANDROID_14[0], Completed(1, text, "")))
            self.assert_result(result, 2, "command-failed", ["done", "failed"])
        self.optimize(ANDROID_14)
        self.connect(ON, [])
        self.assert_result(self.optimize((ANDROID_14[0], UNREADABLE))[1], 2, "device-lost", ["done", "unknown"])
        self.assertEqual(self.sent(f"{ADB} shell dumpsys"), [])

    def test_app_is_looked_up_after_a_stop(self):
        self.answers[DUMP] = ARCHIVED
        _, result = self.optimize((ANDROID_14[0], self.cancelling(UNREADABLE)))
        self.assert_result(result, 2, "app-archived", ["done", "failed"])

    def test_some_apps_fail_on_android_13(self):
        """Android 13은 앱 하나만 실패해도 1로 끝난다. Android 14처럼 일부 앱의 실패는 성공이다."""
        self.assert_result(self.optimize((ANDROID_13[0], NOTHING_COMPILED))[1], 2, "command-failed", ["done", "failed"])
        text = (
            "1/3: com.android.settings\n2/3: com.sonymobile.home\n3/3: com.example.app\n"
            "Failure: package com.example.app could not be compiled\n"
        )
        _, result = self.optimize((ANDROID_13[0], Completed(1, text, "")))
        self.assert_result(result, 0, None, ["done", "done"])

    def test_timeout_and_lost_device(self):
        self.assert_result(self.optimize((ToolTimeout(), ""))[1], 1, "timeout", ["unknown", "skipped"])
        self.assertEqual(self.sent(COMPILE), [])
        self.connect(ON, [])
        self.assert_result(self.optimize((ANDROID_14[0], LOST))[1], 2, "device-lost", ["done", "unknown"])

    def test_stop(self):
        _, result = self.optimize((self.cancelling(ANDROID_14[0]), ANDROID_14[1]))
        self.assert_result(result, 4, None, ["done", "skipped"])
        # compile을 실행하는 중에 멈추면 남긴 일이 없다.
        _, result = self.optimize((ANDROID_14[0], self.cancelling(ANDROID_14[1])))
        self.assert_result(result, 0, None, ["done", "done"])

    def test_plan(self):
        data = self.run_json("plan", "tools", "optimize-apps")["data"]
        self.assertEqual((data["commands"], data["needsReboot"]), (SHOWN_OPTIMIZE, False))
        refused = self.run_json("tools", "optimize-apps")
        self.assertEqual((refused["exitCode"], refused["data"]["plan"]), (3, data))
        self.assertEqual(self.sent(f"{ADB} shell cmd"), [])


class ShizukuTest(AppTest):
    def setUp(self):
        super().setUp()
        for name, value in (("_START_CHECKS", 3), ("_CHECK_INTERVAL", 0.01)):
            patch = mock.patch.object(shizuku_commands, name, value)
            patch.start()
            self.addCleanup(patch.stop)
        self.answers[RUN_SCRIPT] = self.answers[RUN_LIBRARY] = STARTED

    def query(self, *answers):
        """상태를 조회할 때마다 돌려줄 답."""
        self.answer_package(SHIZUKU, list(answers))

    def start(self, *options, yes=("--yes",)):
        return self.run_events("tools", "shizuku-start", *options, *yes)

    def starts(self):
        return self.sent(RUN_SCRIPT, RUN_LIBRARY)

    def queries(self):
        return len(self.sent(f"{ADB} shell p="))

    def test_status(self):
        for answer, expected in (
            (STOPPED, {"installed": True, "running": False, "version": OLD}),
            (shizuku(NEW, "4321 4400"), {"installed": True, "running": True, "version": NEW}),
            (shizuku(None), {"installed": False, "running": False, "version": None}),
        ):
            self.query(answer)
            result = self.run_json("tools", "shizuku-status")
            self.assertEqual((result["exitCode"], result["data"], result["historyId"]), (0, expected, None))
        self.query(package(ready=""))
        self.assertEqual(self.run_json("tools", "shizuku-status")["reason"], "command-failed")

    def test_status_text(self):
        self.query(RUNNING)
        code, text = self.run_text("tools", "shizuku-status")
        self.assertEqual(code, 0)
        self.assertEqual([line.split()[2:] for line in text.splitlines()], [["설치됨", OLD], ["실행", "중"]])

    def test_plan_follows_the_version(self):
        script, direct = f"adb shell sh {SCRIPT}", f"adb shell {LIBRARY}"
        for answer, command in (
            (shizuku(OLD), script),
            (shizuku(NEW), direct),
            (shizuku("14.0"), direct),
            # 앱에 든 파일을 찾지 못했거나 위치가 이상하면 셸에 넘기지 않는다.
            (shizuku(NEW, library=""), script),
            (shizuku(NEW, library="/data/app/x;reboot/libshizuku.so"), script),
            (shizuku(NEW).replace("versionName=", ""), script),
            (shizuku(None), script),
        ):
            with self.subTest(answer):
                self.query(answer)
                data = self.run_json("plan", "tools", "shizuku-start")["data"]
                self.assertEqual((data["commands"], len(data["targets"])), ([command], 1))
        self.assertEqual(self.starts(), [])

    def test_plan_without_a_readable_device(self):
        def check():
            result = self.run_json("plan", "tools", "shizuku-start")
            data = result["data"]
            self.assertEqual((result["exitCode"], data["commands"]), (0, [f"adb shell sh {SCRIPT}"]))
            self.assertEqual(data["targets"], [])

        for answer in (package(ready=""), ToolTimeout()):
            self.query(answer)
            check()
        for rows in ([], [*ON, (OTHER_SERIAL, "device")]):
            self.connect(rows)
            check()
        (self.app / "data" / "tools" / "platform-tools" / "adb.exe").unlink()
        check()

    def test_start(self):
        for version, call in ((OLD, RUN_SCRIPT), (NEW, RUN_LIBRARY)):
            with self.subTest(version):
                self.tools.calls.clear()
                # 시작 명령이 끝난 뒤에 서비스가 뜬다.
                self.query(shizuku(version), shizuku(version), shizuku(version, "4321"))
                events, result = self.start("--task=tools.shizuku", "--source=tools", "--timeout=30")
                self.assert_result(result, 0, None, ["done"])
                self.assertEqual((self.starts(), self.queries()), ([call], 3))
                steps = [event for event in events if event["type"] == "step"]
                self.assertEqual(
                    [(step["id"], step["kind"], step["nameKey"], step.get("status")) for step in steps],
                    [("shizuku", "read", "common.step.shizuku", status) for status in (None, "done")],
                )
                record = self.read_record(result["historyId"])
                self.assertEqual((record["task"], record["outcome"]), ("tools.shizuku", "done"))
                self.assertEqual(record["inputs"], {})

    def test_a_running_service_is_started_again(self):
        self.query(RUNNING)
        code, text = self.run_text("tools", "shizuku-start", "--yes")
        self.assertEqual((code, text.strip()), (0, "Shizuku 서비스를 시작했습니다."))
        self.assertEqual(len(self.starts()), 1)

    def test_missing_app(self):
        self.query(shizuku(None))
        events, result = self.start()
        self.assert_result(result, 1, "not-applied", [])
        self.assertEqual((result["args"], self.starts()), ({"cause": "missing"}, []))
        self.assertEqual(events[-1]["status"], "failed")
        self.run_text("tools", "shizuku-start", "--yes")
        self.assertIn("Shizuku 앱이 설치되어 있지 않습니다", self.stderr)

    def test_the_service_does_not_start(self):
        self.query(STOPPED)
        events, result = self.start()
        self.assert_result(result, 1, "not-applied", [])
        self.assertEqual((result["args"], len(self.starts()), self.queries()), ({}, 1, 4))
        self.assertEqual(events[-1]["status"], "failed")
        self.run_text("tools", "shizuku-start", "--yes")
        self.assertIn("Shizuku 앱을 한 번 연 후", self.stderr)

    def test_no_start_script(self):
        """앱을 한 번도 열지 않으면 start.sh가 없다. 이 이유여야 앱을 열라는 안내가 보인다."""
        self.query(STOPPED)
        self.answers[RUN_SCRIPT] = Completed(127, f"sh: {SCRIPT}: No such file or directory\n", "")
        self.assertEqual(self.start()[1]["reason"], "not-applied")

    def test_a_root_service_cannot_be_replaced(self):
        """루트로 시작한 서비스는 시작 명령이 끝내지 못하지만 계속 쓸 수 있다."""
        self.query(shizuku(OLD, "4321"))
        self.answers[RUN_SCRIPT] = failed("fatal: can't kill process", 9)
        self.assertEqual(self.start()[1]["exitCode"], 0)

    def test_lost_device(self):
        broken = failed("error: device offline")
        # 상태 조회, 시작 명령, 시작한 뒤의 확인에서 끊긴다.
        for answers, started in (([broken], STARTED), ([STOPPED], LOST), ([STOPPED, broken], STARTED)):
            with self.subTest(answers, started=started):
                self.connect(ON, [])
                self.query(*answers)
                self.answers[RUN_SCRIPT] = started
                self.assert_result(self.start()[1], 1, "device-lost", [])
        # 연결은 그대로인데 답하지 않는다.
        self.connect(ON)
        self.assert_result(self.start()[1], 1, "command-failed", [])

    def test_cancel_and_timeout(self):
        self.query(STOPPED)
        with mock.patch.object(shizuku_commands, "_CHECK_INTERVAL", 5):
            events, result = self.start("--timeout=0.3")
            # 시작 명령은 끝났으므로 서비스가 뜨지 않은 것이다.
            self.assert_result(result, 1, "not-applied", [])
            self.assertEqual(events[-1]["status"], "failed")
            self.answers[RUN_SCRIPT] = ToolTimeout()
            self.assert_result(self.start()[1], 1, "timeout", [])
            self.answers[RUN_SCRIPT] = STARTED
            # 조회·대기 작업이라 바로 멈춘다.
            self.query(STOPPED, self.cancelling(STOPPED))
            events, result = self.start()
        self.assert_result(result, 4, None, [])
        self.assertEqual(events[-1]["status"], "skipped")

    def test_confirmation(self):
        self.query(shizuku(NEW))
        _, result = self.start(yes=())
        self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (3, "confirm-needed", None))
        self.assertEqual(result["data"]["plan"]["commands"], [f"adb shell {LIBRARY}"])
        self.assertEqual((self.starts(), self.record_ids()), ([], []))


if __name__ == "__main__":
    unittest.main()
