"""history export: 지원용 로그의 모양, 언어, 가리기와 저장."""

import hashlib
import json
import os
import unittest
from datetime import datetime
from pathlib import Path
from unittest import mock

from support import OTHER_SERIAL, SERIAL, EngineTest

from sonyvolte import cli, dependencies, history, human, jobs, supportlog, winapi
from sonyvolte.contract import EngineError
from sonyvolte.devices import ADB, DEVICE, Device
from sonyvolte.redact import Redactor

DOTS = "\u2022" * 4
MASKED = f"QV71{DOTS}A2"
# 형식만 맞춘 값이다.
CODE = "0x00112233445566FF"
IMEI = "123456789012345"
GONE = {"pid": 4, "startedAt": "1"}


def at(minute, second=0, day=19):
    """이 PC의 시간대로 적은 시각. 표시하는 시각이 시험하는 PC의 시간대에 따라 바뀌지 않는다."""
    return datetime(2026, 12, day, 15, minute, second).astimezone().isoformat()


def step(name, status="done", **args):
    return {"id": name, "nameKey": name, "args": args, "kind": "write", "status": status, "startedAt": at(12)}


def log(minute, second, line, text=None, key=None, day=19, **args):
    body = {"key": key, "args": args} if key else {"text": text}
    return {"at": at(minute, second, day), "line": line, "level": "normal", **body}


class ExportTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.output = self.app / "data" / "work" / "export-1.txt"

    def write(self, number, minute=12, **changes):
        record_id = f"20261219T06{minute:02}00Z-{number:06x}"
        content = {
            "formatVersion": 1,
            "id": record_id,
            "group": None,
            "task": "unroot",
            "taskArgs": {},
            "source": "wizard",
            "startedAt": at(minute, 40),
            "endedAt": at(minute + 1, 38),
            "savedAt": at(minute + 1, 38),
            "outcome": "partial",
            "exitCode": 2,
            "interruptedAt": None,
            "device": {
                "model": "Xperia 1 VI",
                "maskedSerial": MASKED,
                "build": "69.1.A.2.78",
                "serialHash": history.serial_hash(SERIAL),
            },
            "versions": {"app": None, "engine": "0.1.0"},
            "inputs": {},
            "steps": [],
            "error": None,
            "log": [],
            "owner": GONE,
            "engine": GONE,
        } | changes
        folder = self.app / "data" / "history"
        folder.mkdir(parents=True, exist_ok=True)
        (folder / f"{record_id}.json").write_text(json.dumps(content), encoding="utf-8")
        return record_id

    def export(self, *ids, lang="ko-KR", options=()):
        """내보낸 글. 앱처럼 --lang을 함께 넘긴다."""
        result = self.run_json("history", "export", *ids, f"--output={self.output}", f"--lang={lang}", *options)
        self.assertEqual((result["exitCode"], result["historyId"], result["data"]), (0, None, {}), result)
        self.assertEqual([path.name for path in self.output.parent.iterdir()], [self.output.name])
        content = self.output.read_bytes()
        self.assertFalse(content.startswith(b"\xef\xbb\xbf"))
        self.assertNotIn(b"\r", content)
        return content.decode("utf-8")


class FormatTest(ExportTest):
    def test_one_record(self):
        record = self.write(
            1,
            inputs={
                "partition": "init_boot",
                "slots": ["a", "b"],
                "file": "init_boot.img",
                "sim1": None,
                "items": ["deps.item.unsin.name", "deps.item.driver.name"],
                "bandset": False,
            },
            steps=[
                step("common.step.reboot.fastboot"),
                step("common.step.flash", partition="init_boot_a"),
                step("common.step.flash", "failed", partition="init_boot_b"),
                step("common.step.reboot.system", "started"),
            ],
            error={"messageKey": "common.flash.partial.body", "messageArgs": {"done": "init_boot_a"}},
            log=[
                log(12, 41, "command", "adb reboot fastboot"),
                log(13, 22, "output", "FAILED (remote: 'Flashing failed')"),
                log(13, 23, "output", key="common.log.exitcode", code=1),
                log(
                    13,
                    24,
                    "verdict",
                    key="common.log.verdict.timeout",
                    step={"key": "common.step.flash", "args": {"partition": "init_boot_b"}},
                    seconds=300,
                ),
                log(13, 25, "verdict", key="deps.reason.uac"),
                log(9, 0, "check", key="deps.reason.ok", day=20),
            ],
        )
        header, summary, steps, lines = (block.splitlines() for block in self.export(record).split("\n\n"))
        self.assertEqual(header[0], "SONY VoLTE Patch Tools 지원용 로그")
        self.assertRegex(header[1], r"^앱 .+ · 엔진 \d")
        self.assertRegex(header[2], r"\d{4}\.\d\d\.\d\d \d\d:\d\d:\d\d$")
        self.assertEqual(len(header), 3)
        self.assertEqual(
            summary[:3],
            [
                f"VoLTE 패치 · 언루팅 ({record})",
                "결과 일부 적용 · 종료 코드 2 · 2026.12.19 15:12:40 · 58초",
                f"기기 Xperia 1 VI · {MASKED} · 69.1.A.2.78",
            ],
        )
        self.assertEqual(
            summary[3:-1],
            ["파티션: init_boot", "slots: a, b", "파일: init_boot.img", "설치 항목: UnSIN, 필수 드라이버", "bandset: false"],
        )
        # 오류는 첫 줄만 보인다.
        self.assertEqual(summary[-1], self.phrase("common.flash.partial.body", done="init_boot_a").splitlines()[0])
        self.assertEqual(
            steps,
            [
                f"{self.phrase('common.step.reboot.fastboot')} · 완료",
                "init_boot_a 기록 · 완료",
                "init_boot_b 기록 · 실패",
                f"{self.phrase('common.step.reboot.system')} · 미확인",
            ],
        )
        self.assertEqual(
            lines,
            [
                "15:12:41 [명령어 실행함] adb reboot fastboot",
                "15:13:22 [출력] FAILED (remote: 'Flashing failed')",
                "15:13:23 [출력] 종료 코드 1",
                "15:13:24 [판정] init_boot_b 기록: 제한 시간 300초 초과 → 적용 여부 알 수 없음",
                "15:13:25 [판정] 관리자 권한 요청이 거부되었습니다.",
                # 이어 쓴 기록은 날이 바뀔 수 있다.
                "2026.12.20 15:09:00 [확인] 설치 완료",
            ],
        )

    def phrase(self, key, lang="ko-KR", **args):
        strings = json.loads((self.app / "lang" / f"{lang}.json").read_text(encoding="utf-8"))["strings"]
        text = strings[key]
        for name, value in args.items():
            text = text.replace(f"{{{name}}}", value)
        return text

    def test_language(self):
        record = self.write(1, steps=[step("common.step.flash", partition="init_boot_a")])
        for lang in ("en-US", "ja-JP"):
            with self.subTest(lang):
                text = self.export(record, lang=lang)
                for key in ("history.export.title", "common.task.unroot", "common.status.partial"):
                    self.assertIn(self.phrase(key, lang), text)
                self.assertIn(self.phrase("common.step.flash", lang, partition="init_boot_a"), text)
                self.assertNotRegex(text, "[가-힣]")

    def test_record_of_a_removed_program(self):
        """v0.29까지는 .NET SDK도 설치했다. 그 기록에 키가 그대로 보이면 안 된다."""
        name = "deps.item.dotnet.name"
        steps = [step("common.step.install") | {"args": {"name": {"key": name}}}]
        record = self.write(1, task="deps.install", inputs={"items": [name]}, steps=steps)
        for lang in ("ko-KR", "en-US", "ja-JP"):
            with self.subTest(lang):
                text = self.export(record, lang=lang)
                self.assertGreaterEqual(text.count(".NET SDK 5.0"), 2)
                self.assertNotIn(name, text)

    def test_records_are_joined_in_start_order_under_one_header(self):
        late, early = self.write(1, 30, task="efs"), self.write(2, 10, task="unlock")
        text = self.export(late, early, late)
        self.assertEqual(text.count("SONY VoLTE Patch Tools"), 1)
        self.assertEqual((text.count(late), text.count(early)), (1, 1))
        self.assertLess(text.index(early), text.index(late))

    def test_exit_code_is_shown_only_when_it_matches_the_result(self):
        for outcome, code, shown in (
            ("done", 0, True),
            # 실패한 뒤 다시 시도해 마친 기록.
            ("done", 1, False),
            ("cancelled", 0, False),
            ("cancelled", 4, True),
            ("partial", 2, True),
        ):
            with self.subTest((outcome, code)):
                text = self.export(self.write(1, outcome=outcome, exitCode=code))
                self.assertEqual("종료 코드" in text, shown)

    def test_open_records(self):
        me = {"pid": os.getpid(), "startedAt": winapi.process_start_id(os.getpid())}
        for owner, outcome in ((GONE, "중단됨"), (me, "미확인")):
            with self.subTest(outcome):
                lines = [log(12, 41, "command", "adb reboot")]
                record = self.write(1, outcome=None, endedAt=None, exitCode=None, owner=owner, log=lines)
                text = self.export(record)
                self.assertIn(f"결과 {outcome} · 2026.12.19 15:12:40\n", text)
                self.assertIn("adb reboot", text)

    def test_source_and_versions_that_the_header_does_not_tell(self):
        text = self.export(self.write(1, versions={"app": "0.0.9", "engine": "0.0.9"}, source="cli"))
        self.assertIn("실행 위치 CLI\n버전 앱 0.0.9 · 엔진 0.0.9\n", text)
        text = self.export(self.write(1, task="cli", source="cli", taskArgs={"command": "run flash"}))
        self.assertIn("CLI · run flash", text)
        self.assertNotIn("실행 위치", text)

    def test_backup(self):
        path = f"%USERPROFILE%\\app\\data\\backup\\{MASKED}"
        steps = [step("common.step.reboot.system"), step(history.STEP_UPLOAD, slot=1, carrier="KT")]
        for state, status in (("off", "건너뜀"), ("reused", "완료")):
            with self.subTest(state):
                backup = {"state": state, "path": path, "files": [{"name": "modemst1.img", "size": 1}]}
                text = self.export(self.write(1, task="efs", steps=steps, backup=backup))
                self.assertIn(f"모뎀 데이터 백업 위치: {path}\n", text)
                self.assertNotIn("modemst1", text)
                rows = text.split("\n\n")[2].splitlines()
                self.assertEqual((len(rows), rows[1]), (3, f"모뎀 데이터 백업 · {status}"))
        backup = {"state": "reused", "path": None}
        text = self.export(self.write(1, steps=[step("common.step.efs.backup")], backup=backup))
        self.assertEqual(text.count("모뎀 데이터 백업"), 1)

    def test_environment(self):
        items = {item.id: item for item in dependencies.CATALOG}
        found = {
            "driver": dependencies.Finding(dependencies.ERROR, reason="unverified"),
            "adb": dependencies.Finding(dependencies.INSTALLED, "1.0.41", f"C:\\{SERIAL}\\adb.exe", "custom"),
            "magisk": dependencies.Finding(dependencies.INSTALLED),
            "efstools": dependencies.Finding(dependencies.MISSING),
        }
        catalog = tuple(
            dependencies.Item(name, items[name].kind, False, frozenset(), lambda _, record, name=name: found[name])
            for name in found
        )
        values = {
            "ProductName": "Windows 10 Pro",
            "CurrentBuildNumber": "26100",
            "DisplayVersion": "24H2",
            "PROCESSOR_ARCHITECTURE": "AMD64",
        }
        record = self.write(1)
        with (
            mock.patch.object(dependencies, "CATALOG", catalog),
            mock.patch.object(supportlog, "_registry", lambda key, name: values.get(name)),
        ):
            text = self.export(record, options=["--include-env"])
            self.assertEqual(
                text.splitlines()[3],
                "Windows 11 Pro 24H2 x64 · 필수 드라이버: 확인 실패"
                " · ADB (Android Debug Bridge): 1.0.41 · Magisk APK: 설치됨 · EFS Tools: 없음",
            )
            values.clear()
            self.assertTrue(self.export(record, options=["--include-env"]).splitlines()[3].startswith("Windows · "))
        self.assertNotIn("Windows", self.export(record))

    def test_windows_version_of_this_pc(self):
        self.assertRegex(supportlog._windows_name(), r"^Windows .*(x64|ARM64)$")


class PrivacyTest(ExportTest):
    def test_nothing_private_is_left(self):
        """가리지 않고 저장된 기록이라도 보내는 파일에는 남지 않는다."""
        profile = os.environ["USERPROFILE"]
        private = [
            f"adb -s {SERIAL} shell",
            f"{SERIAL}.img",
            f"backup_{SERIAL}_1",
            f"{OTHER_SERIAL}\tdevice",
            f"[ro.serialno]: [{OTHER_SERIAL}]",
            f"IMEI: {IMEI}",
            f"fastboot oem unlock {CODE}",
            f"FAILED (remote: 'code {CODE[2:].lower()} rejected')",
            f"{profile}\\Desktop\\a.img",
            "C:/Users/HongGildong/a.img",
            "/c/Users/HongGildong/a.img",
            "C:\\Users\\HONGGI~1\\AppData\\Local\\Temp",
        ]
        text = "\n".join(private)
        record = self.write(
            1,
            task="cli",
            taskArgs={"command": text},
            device={"model": SERIAL, "maskedSerial": SERIAL, "build": text, "serialHash": history.serial_hash(SERIAL)},
            versions={"app": text, "engine": text},
            inputs={"file": text, "items": private, "nested": {"path": text}, text: 1},
            steps=[step("common.step.flash", partition=text), step(text)],
            error={"messageKey": "common.step.flash", "messageArgs": {"partition": text}},
            backup={"state": "saved", "path": f"{profile}\\{SERIAL}"},
            log=[log(12, 41, "output", line) for line in private]
            + [log(12, 42, text, text), log(12, 43, "check", key="common.step.flash", partition=text)],
        )
        for lang in ("ko-KR", "en-US", "ja-JP"):
            exported = self.export(record, lang=lang).lower()
            names = [SERIAL, OTHER_SERIAL, IMEI, CODE[2:], "honggi", os.path.basename(profile), SERIAL[4:]]
            for value in names:
                with self.subTest(lang=lang, value=names.index(value)):
                    self.assertNotIn(value.lower(), exported)
            self.assertNotIn(history.serial_hash(SERIAL), exported)

    def hide(self, text, *serials):
        return supportlog.hide(Redactor("D:\\Home\\Tester"), text, {history.serial_hash(serial) for serial in serials})

    def test_serials(self):
        cases = {
            f"adb -s {SERIAL} shell ls": f"adb -s {MASKED} shell ls",
            f'"C:\\a\\fastboot.exe" -s "{SERIAL}" reboot': f'"C:\\a\\fastboot.exe" -s "{MASKED}" reboot',
            "adb -s 192.168.0.20:5555 shell": f"adb -s 192.{DOTS}55 shell",
            f"15:12:41 [출력] {SERIAL}\tunauthorized": f"15:12:41 [출력] {MASKED}\tunauthorized",
            f"{SERIAL}           device product:x": f"{MASKED}           device product:x",
            f"(bootloader) serialno:{SERIAL}": f"(bootloader) serialno:{MASKED}",
            f"USB\\VID_0FCE&PID_0DDE\\{SERIAL}": f"USB\\VID_0FCE&PID_0DDE\\{MASKED}",
            f"USB\\VID_18D1&PID_4EE0\\{SERIAL}\n{SERIAL}": f"USB\\VID_18D1&PID_4EE0\\{MASKED}\n{MASKED}",
            "USB\\VID_18D1&PID_4EE0\\ABC123.": f"USB\\VID_18D1&PID_4EE0\\{DOTS}.",
            # 시리얼이 아닌 인스턴스는 다른 자리의 같은 글자를 바꾸지 않는다.
            "USB\\VID_05C6&PID_90F7\\1\n1.2.1": f"USB\\VID_05C6&PID_90F7\\{DOTS}\n1.2.1",
            # 한 자리에서 찾은 시리얼은 다른 자리에서도 가린다.
            f"serialno: {SERIAL}\n{SERIAL}.img": f"serialno: {MASKED}\n{MASKED}.img",
        }
        for text, hidden in cases.items():
            with self.subTest(text):
                self.assertEqual(self.hide(text), hidden)
                self.assertEqual(self.hide(hidden), hidden)
        self.assertEqual(self.hide(f"dump_{SERIAL}.bin", SERIAL), f"dump_{MASKED}.bin")

    def test_usb_instance_in_an_old_record(self):
        """가리는 규칙이 없던 판이 저장한 기록도 내보낼 때 가린다."""
        line = f"Driver package installed on device: USB\\VID_18D1&PID_4EE0\\{OTHER_SERIAL}"
        record = self.write(1, device=None, log=[log(12, 41, "output", line)], error={"output": [line]})
        text = self.export(record)
        self.assertNotIn(OTHER_SERIAL, text)
        self.assertIn(f"USB\\VID_18D1&PID_4EE0\\{OTHER_SERIAL[:4]}{DOTS}{OTHER_SERIAL[-2:]}", text)

    def test_unlock_codes(self):
        hidden = f"0x{DOTS}"
        cases = {
            f"fastboot oem unlock {CODE}": f"fastboot oem unlock {hidden}",
            f'fastboot oem unlock "{CODE}"': f'fastboot oem unlock "{hidden}"',
            f"oem unlock {CODE[2:]}\nbad code {CODE.lower()}": f"oem unlock {hidden}\nbad code {hidden}",
            f"fastboot oem unlock {CODE}Z": f"fastboot oem unlock {hidden}",
            f"FAILED {CODE}": f"FAILED {hidden}",
        }
        for text, expected in cases.items():
            with self.subTest(text):
                self.assertEqual(self.hide(text), expected)
                self.assertEqual(self.hide(expected), expected)

    def test_user_folders(self):
        cases = {
            "D:\\Home\\Tester\\a.img": "%USERPROFILE%\\a.img",
            "C:\\Users\\Hong Gildong\\a.img": "%USERPROFILE%\\a.img",
            '"C:\\\\Users\\\\Hong\\\\a.img"': '"%USERPROFILE%\\\\a.img"',
            "file:///C:/Users/Hong%20Gildong/a.img": "file:///%USERPROFILE%/a.img",
            "/c/Users/Hong/a.img": "%USERPROFILE%/a.img",
            "/mnt/c/users/Hong/a.img": "%USERPROFILE%/a.img",
            "C:\\Users\\HONGGI~1\\Temp": "%USERPROFILE%\\Temp",
            "C:\\Users\\Hong Gildong": "%USERPROFILE%",
        }
        for text, expected in cases.items():
            with self.subTest(text):
                self.assertEqual(self.hide(text), expected)

    def test_user_names_outside_the_user_folder(self):
        """문서 폴더를 다른 드라이브로 옮기면 앱 폴더의 경로에 사용자 이름이 남는다."""
        cases = {
            "Processing 'E:\\Library\\Tester\\app\\data\\work\\sim1' ...": (
                "Processing 'E:\\Library\\%USERNAME%\\app\\data\\work\\sim1' ..."
            ),
            "E:/Library/TESTER/a.img": "E:/Library/%USERNAME%/a.img",
            '"E:\\\\Tester\\\\a.img"': '"E:\\\\%USERNAME%\\\\a.img"',
            "E:\\Tester": "E:\\%USERNAME%",
            "E:\\Tester_backup\\a.img": "E:\\%USERNAME%_backup\\a.img",
            "C:\\a.img E:\\Tester\\b.img": "C:\\a.img E:\\%USERNAME%\\b.img",
            "\\\\server\\Tester\\a.img": "\\\\server\\%USERNAME%\\a.img",
            "D:\\Home\\Tester\\Tester\\a.img": "%USERPROFILE%\\%USERNAME%\\a.img",
            "'\\\\\\\\server\\\\Tester\\\\a.img'": "'\\\\\\\\server\\\\%USERNAME%\\\\a.img'",
            "\\\\?\\UNC\\server\\Tester\\a": "\\\\?\\UNC\\server\\%USERNAME%\\a",
            "\\\\?\\E:\\Tester\\a": "\\\\?\\E:\\%USERNAME%\\a",
            "file://server/Tester/a": "file://server/%USERNAME%/a",
            "/e/Tester/a": "/e/%USERNAME%/a",
            "/mnt/e/Tester/a": "/mnt/e/%USERNAME%/a",
            "E:\\TESTER~1\\a": "E:\\%USERNAME%\\a",
            "E:\\Tester에 저장했습니다.": "E:\\%USERNAME%에 저장했습니다.",
            "D:\\Home\\Tester에 저장": "D:\\Home\\%USERNAME%에 저장",
            # 다른 말의 일부, PC의 경로가 아닌 것은 그대로 둔다.
            "failed to copy 'E:\\a.bin' to '/data/tester/a.bin': denied": (
                "failed to copy 'E:\\a.bin' to '/data/tester/a.bin': denied"
            ),
            "E:\\adb.exe shell ls /data/tester/0": "E:\\adb.exe shell ls /data/tester/0",
            "E:\\Testers\\a.img": "E:\\Testers\\a.img",
            "/data/tester/a.img": "/data/tester/a.img",
            "https://example.com/tester/a": "https://example.com/tester/a",
            "tester: device": "tester: device",
        }
        for text, expected in cases.items():
            with self.subTest(text):
                self.assertEqual(self.hide(text), expected)
                self.assertEqual(self.hide(expected), expected)
        spaced = Redactor("C:\\Users\\Hong Gildong")
        self.assertEqual(supportlog.hide(spaced, "file:///E:/Hong%20Gildong/a", ()), "file:///E:/%USERNAME%/a")
        korean = Redactor("C:\\Users\\김민수")
        self.assertEqual(supportlog.hide(korean, Path("E:/김민수/a").as_uri(), ()), "file:///E:/%USERNAME%/a")
        self.assertEqual(supportlog.hide(korean, "E:\\김민수에서 찾지 못함", ()), "E:\\%USERNAME%에서 찾지 못함")
        # 드라이브 문자와 같은 이름이라도 드라이브는 남긴다.
        self.assertEqual(supportlog.hide(Redactor("C:\\Users\\e"), "E:\\e\\a", ()), "E:\\%USERNAME%\\a")
        self.assertEqual(supportlog.hide(Redactor(""), "E:\\a.img", ()), "E:\\a.img")

    def test_account_name_differs_from_the_folder(self):
        with mock.patch.dict(os.environ, {"USERPROFILE": "C:\\Users\\hong0", "USERNAME": "Gildong"}):
            hidden = supportlog.hide(Redactor(), "E:\\Gildong\\a E:\\hong0\\b", ())
        self.assertEqual(hidden, "E:\\%USERNAME%\\a E:\\%USERNAME%\\b")

    def test_ordinary_text_is_kept(self):
        for text in (
            "adb shell pm list packages -s com.example1",
            "* daemon started successfully\nwaiting for device",
            "error: no devices/emulators found",
            "Sending 'init_boot_b' (8192 KB)                    OKAY [  0.203s]",
            "fastboot oem unlock failed",
            f"sha256: {hashlib.sha256(b'a').hexdigest()}",
            "/storage/emulated/0/Download/magisk_patched-30700_a1B2c.img",
            "/data/user/0/com.android.shell",
            "2026.12.19 15:12:41 serialno: unknown",
        ):
            with self.subTest(text):
                self.assertEqual(self.hide(text, SERIAL), text)


class RobustTest(ExportTest):
    def test_wrong_types_do_not_stop_the_export(self):
        wrong = (5, True, "text", [1], {"a": 1}, None)
        names = ("source", "endedAt", "outcome", "exitCode", "versions", "error", "backup", "log", "group")
        for name in names:
            for value in wrong:
                with self.subTest(name=name, value=value):
                    self.export(self.write(1, **{name: value}))
        for value in wrong:
            with self.subTest(value):
                record = self.write(
                    1,
                    task="cli",
                    taskArgs={"command": {"key": "common.step.flash", "args": value}},
                    device={"model": value, "maskedSerial": value, "build": value, "serialHash": value},
                    versions={"app": value, "engine": value},
                    inputs={"file": value, "items": [value], "other": value},
                    steps=[step("common.step.flash", value) | {"nameKey": value}],
                    error={"messageKey": value, "messageArgs": value},
                    backup={"state": value, "path": value},
                    log=[
                        value,
                        {"at": value, "line": value, "text": value},
                        {"at": value, "line": "check", "key": value, "args": value},
                        {},
                        log(12, 41, "output", "last"),
                    ],
                )
                self.assertTrue(self.export(record).endswith("15:12:41 [출력] last\n"))

    def test_times_this_pc_cannot_show(self):
        old = "0001-01-01T00:00:00+14:00"
        text = self.export(self.write(1, startedAt=old, log=[log(12, 41, "output", "last") | {"at": old}]))
        self.assertIn(f"{old} [출력] last", text)

    def test_newer_values_are_shown_as_saved(self):
        record = self.write(1, task="new.task", outcome="new-outcome", steps=[step("common.step.new", "new")])
        text = self.export(record)
        for value in ("new.task", "결과 new-outcome", "common.step.new · 미확인"):
            self.assertIn(value, text)
        # 없어진 문구의 키는 오류 설명으로 보이지 않는다.
        self.assertNotIn("gone.key", self.export(self.write(1, error={"messageKey": "gone.key"})))

    def test_lines_inside_a_value(self):
        text = self.export(self.write(1, log=[log(12, 41, "output", "one\r\ntwo\udc80")]))
        self.assertTrue(text.endswith("15:12:41 [출력] one two\\udc80\n"))


class CommandTest(ExportTest):
    def test_ids(self):
        good = self.write(1)
        for ids in ((), ("..\\settings",), (good, "x")):
            with self.subTest(ids):
                result = self.run_json("history", "export", *ids, f"--output={self.output}")
                self.assertEqual((result["exitCode"], result["reason"]), (5, "invalid-args"))
                self.assertEqual(result["args"], {"name": "id"})
        result = self.run_json("history", "export", good)
        self.assertEqual((result["exitCode"], result["args"]["name"]), (5, "--output"))
        self.assertFalse(self.output.exists())

    def test_unreadable_records(self):
        good, newer = self.write(1), self.write(2, formatVersion=2)
        broken = self.write(3)
        (self.app / "data" / "history" / f"{broken}.json").write_text("{", encoding="utf-8")
        for bad in (newer, broken, "20261219T000000Z-ffffff"):
            with self.subTest(bad):
                result = self.run_json("history", "export", good, bad, f"--output={self.output}")
                self.assertEqual((result["exitCode"], result["reason"]), (1, "history-unreadable"))
                self.assertFalse(self.output.exists())

    def test_existing_file_is_replaced(self):
        self.output.parent.mkdir(parents=True)
        self.output.write_text("x" * 9999, encoding="utf-8")
        self.assertTrue(self.export(self.write(1)).startswith("SONY VoLTE"))

    def test_save_failure(self):
        record = self.write(1)
        blocker = self.app / "file"
        blocker.write_text("keep", encoding="utf-8")
        folder = self.app / "folder"
        folder.mkdir()
        for output in (blocker / "a.txt", folder):
            with self.subTest(output):
                result = self.run_json("history", "export", record, f"--output={output}")
                self.assertEqual((result["exitCode"], result["reason"]), (1, "save-failed"))
        self.assertEqual(blocker.read_text(encoding="utf-8"), "keep")
        self.assertEqual([path.name for path in self.app.iterdir() if path.suffix == ".tmp"], [])

    def test_failed_save_keeps_the_old_file(self):
        record = self.write(1)
        self.output.parent.mkdir(parents=True)
        self.output.write_text("old", encoding="utf-8")
        with mock.patch.object(supportlog.os, "replace", side_effect=PermissionError):
            result = self.run_json("history", "export", record, f"--output={self.output}")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "save-failed"))
        self.assertEqual([path.read_text(encoding="utf-8") for path in self.output.parent.iterdir()], ["old"])

    def test_no_record_is_made_and_the_path_is_shown(self):
        record = self.write(1)
        code, text = self.run_text("history", "export", record, f"--output={self.output}")
        self.assertEqual((code, text.rstrip()), (0, f"저장했습니다: {self.output}"))
        self.assertEqual(self.record_ids(), [record])

    def test_a_record_written_by_the_engine(self):
        def body(job):
            with job.step("one", "common.step.flash", partition="init_boot_a"):
                job.command(f"fastboot -s {SERIAL} flash init_boot_a a.img")
                job.output("Sending 'init_boot_a'\nOKAY")
            with job.step("two", "common.step.flash", partition="init_boot_b"):
                job.exit_code(1)
                raise EngineError("command-failed", {"command": "fastboot"})

        def run(context):
            device = Device(SERIAL, ADB, DEVICE, model_code="XQ-EC72", build="69.1.A.2.78")
            return jobs.run(context, body, device=device, inputs={"partition": "init_boot"})

        command = cli.Command(run, human.show_done, cli.Syntax(cli._CONFIRMED), "", None, is_write=True)
        with mock.patch.dict(cli.COMMANDS, {"dev write": command}):
            record = self.run_json("dev", "write", "--task=unroot")["historyId"]
        text = self.export(record)
        self.assertNotIn(SERIAL, text)
        for part in ("결과 실패 · 종료 코드 1", "init_boot_b 기록 · 실패", f"fastboot -s {MASKED} flash", "실행 위치 CLI"):
            self.assertIn(part, text)


if __name__ == "__main__":
    unittest.main()
