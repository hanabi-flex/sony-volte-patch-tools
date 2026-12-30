"""tools pixelims-status와 tools pixelims-setup. 실제 도구의 예시 출력과 127.0.0.1의 임시 서버만 쓴다."""

import hashlib
import json
import os
import unittest
from pathlib import Path
from unittest import mock

import test_device_apps as apps
import test_patches_update as patches_update
from support import REPOSITORY, SERIAL, failed

from sonyvolte import github, models, pixelims
from sonyvolte.commands import pixelims as pixelims_commands
from sonyvolte.commands import shizuku as shizuku_commands
from sonyvolte.contract import EngineError
from sonyvolte.control import Control
from sonyvolte.process import Completed, ToolTimeout

Answer = patches_update.Answer
ADB = apps.ADB
SETUP = ("tools", "pixelims-setup")
OPEN = f"{ADB} shell {pixelims.OPEN}"
OPENED = "Starting: Intent { cmp=dev.bluehouse.enablevolte/.HomeActivity }\n"
STEPS = ["download-shizuku", "download-pixelims", "install-shizuku", "install-pixelims", "shizuku", "open"]
EXPECTED = "1.3.2"
MISSING = apps.shizuku(None)
STOPPED, RUNNING = apps.shizuku(apps.NEW), apps.shizuku(apps.NEW, "4321")


def app(version):
    return apps.package(version)


class Answers(apps.Answers):
    """설치하는 파일은 임시 폴더에 있어 이름으로 찾는다."""

    def __missing__(self, call):
        if call.startswith(f"{ADB} install "):
            path = Path(call.removeprefix(f"{ADB} install "))
            self["received"][path.name.partition("-")[0]] = path.read_bytes()
            return self[f"install {path.name.partition('-')[0]}"]
        return super().__missing__(call)


class PixelImsTest(apps.AppTest):
    def setUp(self):
        super().setUp()
        self.answers = self.tools.answers = Answers(self.tools.answers)
        self.received = self.answers["received"] = {}
        self.device(MISSING, None)

    def device(self, service, version):
        """지금 기기의 상태. service는 Shizuku를 조회한 답이다."""
        self.answer_package(apps.SHIZUKU, service)
        self.answer_package(pixelims.PACKAGE, version if isinstance(version, Completed) else app(version))


class StatusTest(PixelImsTest):
    def test_status(self):
        for version, state in (
            (None, "missing"),
            ("1.3.1", "older"),
            ("1.3.2", "same"),
            ("1.3.2.0", "same"),
            ("1.3.10", "newer"),
            ("2.0-beta", "newer"),
            # 버전 이름이 없거나 숫자로 시작하지 않는다.
            ("null", None),
            ("dev", None),
        ):
            with self.subTest(version):
                self.device(RUNNING, version)
                result = self.run_json("tools", "pixelims-status")
                self.assertEqual((result["exitCode"], result["historyId"]), (0, None))
                data = result["data"]
                self.assertEqual(data["device"]["modelTraits"], [])
                self.assertEqual(data["shizuku"], {"installed": True, "running": True, "version": apps.NEW})
                shown = None if version == "null" else version
                self.assertEqual(
                    data["pixelIms"],
                    {"installed": version is not None, "version": shown, "expected": EXPECTED, "state": state},
                )
        self.assertEqual(self.record_ids(), [])

    def test_unread(self):
        self.device(RUNNING, failed())
        self.assertEqual(self.run_json("tools", "pixelims-status")["reason"], "command-failed")
        self.connect([])
        self.assertEqual(self.run_json("tools", "pixelims-status")["reason"], "device-not-found")

    def test_text(self):
        for version, shown in (
            (None, "설치 안 됨"),
            ("1.3.2", "설치됨 · 1.3.2"),
            ("1.4.0", "설치됨 · 1.4.0 (확인한 버전은 1.3.2)"),
            ("null", "설치됨"),
        ):
            self.device(STOPPED, version)
            code, text = self.run_text("tools", "pixelims-status")
            self.assertEqual(code, 0)
            lines = text.splitlines()
            self.assertEqual((len(lines), " ".join(lines[2].split())), (3, f"Pixel IMS 앱 {shown}"))
            self.assertIn(apps.NEW, lines[0])


class SetupFixture(PixelImsTest):
    """임시 서버의 APK를 내려받아 설치하는 가짜 기기."""

    def setUp(self):
        super().setUp()
        self.server = patches_update.Server()
        self.addCleanup(self.server.close)
        self.contents = {"shizuku": b"PK shizuku" * 3000, "pixelims": b"PK pixel ims" * 5000}
        path = self.app / "defaults.json"
        defaults = json.loads(path.read_text(encoding="utf-8"))
        for name, prefix in (("shizuku", "apps.shizuku"), ("pixelims", "apps.pixelIms")):
            content = self.contents[name]
            self.server.pages[f"/{name}"] = content
            defaults["settings"] |= {
                f"{prefix}.url": f"{self.server.url}/{name}",
                f"{prefix}.size": str(len(content)),
                f"{prefix}.sha256": hashlib.sha256(content).hexdigest(),
            }
        path.write_text(json.dumps(defaults), encoding="utf-8")
        for patch in (
            mock.patch.object(github, "_SECURE", "http://"),
            mock.patch.object(github, "RETRY_DELAY", 0.01),
            mock.patch.dict(os.environ, {"no_proxy": "*"}),
            mock.patch.object(shizuku_commands, "_START_CHECKS", 3),
            mock.patch.object(shizuku_commands, "_CHECK_INTERVAL", 0.01),
            mock.patch.object(pixelims_commands, "_OPEN_DELAY", 0.01),
        ):
            patch.start()
            self.addCleanup(patch.stop)
        # 명령이 끝나면 기기의 상태가 바뀐다.
        self.found = {"service": MISSING, "version": None}
        self.answers["install shizuku"] = self.changing(apps.INSTALLED, service=STOPPED)
        self.answers["install pixelims"] = self.changing(apps.INSTALLED, version=EXPECTED)
        self.answers[apps.RUN_LIBRARY] = self.changing(apps.STARTED, service=RUNNING)
        self.answers[OPEN] = OPENED

    def changing(self, answer, **changes):
        def run():
            self.have(**changes)
            return answer

        return run

    def have(self, **changes):
        self.found |= changes
        self.device(self.found["service"], self.found["version"])


class SetupTest(SetupFixture):
    def setup(self, *options, yes=("--yes",)):
        return self.run_events(*SETUP, *options, *yes)

    def installs(self):
        return [Path(call).name for call in self.sent(f"{ADB} install")]

    def changes(self):
        return self.sent(f"{ADB} install", apps.RUN_LIBRARY, apps.RUN_SCRIPT, f"{ADB} shell am")

    def assert_steps(self, result, code, reason, **statuses):
        """적지 않은 단계는 건너뛴 것이다. 임시 파일은 남지 않는다."""
        self.assertEqual((result["exitCode"], result["reason"]), (code, reason), result)
        self.assertEqual(sorted(item["id"] for item in result["items"]), sorted(STEPS))
        found = {item["id"]: item["status"] for item in result["items"] if item["status"] != "skipped"}
        self.assertEqual(found, {name.replace("_", "-"): status for name, status in statuses.items()})
        work = self.app / "data" / "work"
        self.assertEqual(list(work.iterdir()) if work.exists() else [], [])
        record = self.read_record(result["historyId"])
        self.assertEqual(
            {step["id"]: step["status"] for step in record["steps"]},
            {item["id"]: item["status"] for item in result["items"]},
        )

    def test_everything(self):
        events, result = self.setup("--task=efs.pixelims", "--source=wizard", "--history=new")
        self.assert_steps(result, 0, None, **{step.replace("-", "_"): "done" for step in STEPS})
        self.assertEqual([item["id"] for item in result["items"]], STEPS)
        self.assertEqual(self.received, self.contents)
        self.assertEqual(self.installs(), ["shizuku-13.6.0.apk", "pixelims-1.3.2.apk"])
        self.assertEqual(self.changes()[2:], [apps.RUN_LIBRARY, OPEN])
        self.assertEqual(self.server.requests, ["/shizuku", "/pixelims"])

        starts = [event for event in events if event.get("phase") == "start"]
        self.assertEqual([(step["id"], step["kind"]) for step in starts], [(step, "write") for step in STEPS])
        self.assertEqual(
            [(step["nameKey"], step["args"]) for step in starts],
            [
                ("common.step.pixelims.download", {"name": "Shizuku"}),
                ("common.step.pixelims.download", {"name": "Pixel IMS"}),
                ("common.step.install", {"name": "Shizuku"}),
                ("common.step.install", {"name": "Pixel IMS"}),
                ("common.step.shizuku", {}),
                ("common.step.pixelims.open", {}),
            ],
        )
        for step in STEPS[:2]:
            values = [event["value"] for event in events if event["type"] == "progress" and event["id"] == step]
            self.assertEqual((values, values[-1]), (sorted(set(values)), 1))
        self.assertEqual({self.limits[call] for call in self.sent(f"{ADB} install")}, {120})
        self.assertEqual((self.limits[apps.RUN_LIBRARY], self.limits[OPEN]), (30, 30))

        data = result["data"]
        self.assertEqual(data["device"]["serial"], SERIAL)
        self.assertEqual(data["shizuku"], {"installed": True, "running": True, "version": apps.NEW})
        self.assertEqual(data["pixelIms"]["state"], "same")
        record = self.read_record(result["historyId"])
        self.assertEqual(record["task"], "efs.pixelims")
        self.assertEqual(record["inputs"], {"shizukuVersion": "13.6.0", "pixelImsVersion": "1.3.2"})
        self.assertNotIn(SERIAL, json.dumps(record))

    def test_what_is_there_is_kept(self):
        cases = (
            # Shizuku는 버전과 관계없이 쓴다.
            (apps.shizuku(apps.OLD, "4321"), EXPECTED, {}),
            (RUNNING, "1.4.0", {}),
            (RUNNING, "null", {}),
            (STOPPED, EXPECTED, {"shizuku": "done"}),
            (RUNNING, "1.3.1", {"download_pixelims": "done", "install_pixelims": "done"}),
            (RUNNING, None, {"download_pixelims": "done", "install_pixelims": "done"}),
        )
        for service, version, statuses in cases:
            with self.subTest(service=service, version=version):
                self.tools.calls.clear()
                self.have(service=service, version=version)
                events, result = self.setup()
                self.assert_steps(result, 0, None, **statuses, open="done")
                inputs = self.read_record(result["historyId"])["inputs"]
                kept = {"null": None, "1.4.0": "1.4.0"}.get(version, EXPECTED)
                self.assertEqual(inputs["pixelImsVersion"], kept)
                self.assertEqual(inputs["shizukuVersion"], result["data"]["shizuku"]["version"])
                warnings = [event for event in events if event.get("key") == "common.pixelims.state.newer"]
                self.assertEqual(len(warnings), version == "1.4.0")

    def test_download_fails(self):
        content = self.contents["pixelims"]
        cases = (
            (Answer(status=404), "http"),
            (Answer(status=403, x_ratelimit_remaining="0"), "ratelimit"),
            (Answer(content[:100], announced=len(content)), "network"),
            (content[:-1], "integrity"),
            (content + b"x", "integrity"),
            (b"x" * len(content), "integrity"),
            # HTTPS가 아닌 주소로 옮겨 간다.
            (Answer(status=302, location="ftp://127.0.0.1/pixelims"), "http"),
        )
        for answer, reason in cases:
            with self.subTest(reason, answer=getattr(answer, "status", None)):
                self.server.pages["/pixelims"] = answer
                _, result = self.setup()
                self.assert_steps(result, 1, reason, download_shizuku="done", download_pixelims="failed")
                [item] = [item for item in result["items"] if item["status"] == "failed"]
                self.assertEqual((item["reason"], item["args"]), (reason, {"name": "Pixel IMS"}))
                self.assertEqual(result["data"]["pixelIms"]["state"], "missing")
        # 두 파일을 모두 확인하기 전에는 설치하지 않는다.
        self.assertEqual(self.changes(), [])

    def test_redirect_is_followed(self):
        self.server.pages["/files/pixelims"] = self.contents["pixelims"]
        self.server.pages["/pixelims"] = Answer(status=302, location="/files/pixelims")
        self.assertEqual(self.setup()[1]["exitCode"], 0)
        self.server.pages["/pixelims"] = Answer(status=302, location="/pixelims")
        self.have(service=RUNNING, version=None)
        self.assertEqual(self.setup()[1]["reason"], "http")

    def test_file_is_not_written(self):
        with mock.patch.object(Path, "write_bytes", side_effect=PermissionError):
            _, result = self.setup()
        self.assert_steps(result, 1, "save-failed", download_shizuku="failed")

    def test_install_is_refused(self):
        refused = apps.refusal("INSTALL_FAILED_INSUFFICIENT_STORAGE")
        self.answers["install pixelims"] = refused
        _, result = self.setup()
        done = {"download_shizuku": "done", "download_pixelims": "done", "install_shizuku": "done"}
        self.assert_steps(result, 2, "command-failed", **done, install_pixelims="failed")
        [item] = [item for item in result["items"] if item["status"] == "failed"]
        self.assertEqual(item["args"], {"name": "Pixel IMS", "code": "INSTALL_FAILED_INSUFFICIENT_STORAGE"})
        self.assertTrue(result["data"]["shizuku"]["installed"])
        # 이번에 설치한 앱이 없다.
        self.assertEqual(self.setup()[1]["exitCode"], 1)

    def test_install_times_out_or_loses_the_device(self):
        for answer, reason in ((ToolTimeout(), "timeout"), (apps.LOST, "device-lost")):
            with self.subTest(reason):
                self.answers["install shizuku"] = answer
                self.connect(apps.ON, [])
                _, result = self.setup()
                done = {"download_shizuku": "done", "download_pixelims": "done"}
                self.assert_steps(result, 1, reason, **done, install_shizuku="unknown")

    def test_service_does_not_start(self):
        self.have(service=STOPPED, version=EXPECTED)
        self.answers[apps.RUN_LIBRARY] = apps.STARTED
        self.assert_steps(self.setup()[1], 1, "not-applied", shizuku="failed")
        self.have(version="1.3.1")
        done = {"download_pixelims": "done", "install_pixelims": "done"}
        self.assert_steps(self.setup()[1], 2, "not-applied", **done, shizuku="failed")

    def test_state_is_unread_before_the_start(self):
        """시작 명령을 보내지 않았으므로 적용 여부를 모르는 것이 아니다."""

        def install():
            self.have(version=EXPECTED)
            self.device(ToolTimeout(), EXPECTED)
            return apps.INSTALLED

        self.have(service=STOPPED)
        self.answers["install pixelims"] = install
        done = {"download_pixelims": "done", "install_pixelims": "done"}
        self.assert_steps(self.setup()[1], 2, "command-failed", **done, shizuku="failed")
        self.assertEqual(self.sent(apps.RUN_LIBRARY, apps.RUN_SCRIPT), [])

    def test_not_opened(self):
        """직접 열 수 있으므로 전체는 완료다."""
        self.have(service=RUNNING, version=EXPECTED)
        for answer, reason in (
            (Completed(0, "Error: Activity class {No activity found} does not exist.\n", ""), "output-error"),
            (Completed(1, "Exception occurred while executing 'start'\n", ""), "command-failed"),
            (ToolTimeout(), "timeout"),
        ):
            with self.subTest(reason):
                self.answers[OPEN] = answer
                _, result = self.setup()
                self.assert_steps(result, 0, None, open="failed")
                self.assertEqual(result["items"][-1]["reason"], reason)

    def test_stop(self):
        def leave(handler):
            handler.send_response(200)
            handler.send_header("Content-Length", str(len(self.contents["shizuku"])))
            handler.end_headers()
            handler.wfile.write(b"PK")
            handler.wfile.flush()
            self.cancel()

        # 내려받는 동안에는 바로 멈춘다.
        self.server.pages["/shizuku"] = leave
        self.assert_steps(self.setup()[1], 4, None)
        self.assertEqual(self.changes(), [])

        # 설치를 시작한 뒤에는 지금 명령을 마치고 멈춘다. 이미 설치한 것은 남는다.
        self.server.pages["/shizuku"] = self.contents["shizuku"]
        install = self.answers["install shizuku"]
        self.answers["install shizuku"] = lambda: (self.cancel(), install())[1]
        _, result = self.setup()
        done = {"download_shizuku": "done", "download_pixelims": "done", "install_shizuku": "done"}
        self.assert_steps(result, 4, None, **done)
        self.assertEqual((result["data"]["shizuku"]["installed"], len(self.changes())), (True, 1))

        # 시작하는 도중에 받은 취소는 시작을 마친 뒤에 따른다.
        self.have(version=EXPECTED)
        start = self.answers[apps.RUN_LIBRARY]
        self.answers[apps.RUN_LIBRARY] = lambda: (self.cancel(), start())[1]
        self.assert_steps(self.setup()[1], 4, None, shizuku="done")

        # 남은 일이 없으면 완료다.
        self.answers[OPEN] = self.cancelling(OPENED)
        _, result = self.setup()
        self.assert_steps(result, 0, None, open="done")
        self.assertTrue(result["cancelRequested"])

    def test_open_waits_for_a_new_service(self):
        """새로 시작한 Shizuku가 앱에 연결을 보낸 뒤에 연다. 기다리는 동안 취소하면 열지 않고, 시작한 서비스는 남는다."""
        waited, real_wait = [], Control.wait

        def wait(control, seconds):
            if seconds == 7:
                waited.append(self.changes())
                self.cancel()
            real_wait(control, seconds)

        with mock.patch.object(pixelims_commands, "_OPEN_DELAY", 7), mock.patch.object(Control, "wait", wait):
            self.have(service=RUNNING, version=EXPECTED)
            self.assert_steps(self.setup()[1], 0, None, open="done")
            self.assertEqual(waited, [])
            self.tools.calls.clear()
            self.have(service=STOPPED)
            self.assert_steps(self.setup()[1], 4, None, shizuku="done")
        self.assertEqual((waited, self.changes()), ([[apps.RUN_LIBRARY]], [apps.RUN_LIBRARY]))

    def test_state_cannot_be_read(self):
        self.device(ToolTimeout(), None)
        self.assert_steps(self.setup()[1], 1, "command-failed")
        self.assertEqual((self.server.requests, self.changes()), ([], []))
        # 실행을 확인하려고 계획을 만들 때도 같다.
        self.device(ToolTimeout(), None)
        result = self.setup(yes=())[1]
        self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (1, "command-failed", None))

    def test_confirmation_and_plan(self):
        installs = ['adb install "shizuku-13.6.0.apk"', 'adb install "pixelims-1.3.2.apk"']
        start, opening = f"adb shell {apps.LIBRARY}", f'adb shell "{pixelims.OPEN}"'
        for service, version, commands in (
            # 설치하기 전에는 앱에 든 시작 프로그램의 위치를 모른다.
            (MISSING, None, [*installs, f"adb shell sh {apps.SCRIPT}", opening]),
            (STOPPED, "1.3.1", [installs[1], start, opening]),
            (RUNNING, "1.4.0", [opening]),
        ):
            self.have(service=service, version=version)
            _, result = self.setup(yes=())
            self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (3, "confirm-needed", None))
            planned = self.run_json("plan", *SETUP)["data"]
            self.assertEqual((result["data"]["plan"], planned["commands"]), (planned, commands))
            self.assertEqual([target["serial"] for target in planned["targets"]], [SERIAL])
        self.assertEqual((self.server.requests, self.changes(), self.record_ids()), ([], [], []))
        self.connect([])
        self.assertEqual(self.run_json("plan", *SETUP)["reason"], "device-not-found")

    def test_text(self):
        code, text = self.run_text(*SETUP, "--yes")
        self.assertEqual(code, 0)
        lines = [" ".join(line.split()) for line in text.splitlines()]
        self.assertEqual((lines[0], lines[-1]), ("Shizuku 다운로드 완료", "Pixel IMS 열기 완료"))

        self.have(version=None)
        for answer, message in (
            (Answer(status=404), "앱을 내려받지 못했습니다"),
            (b"x", "내려받은 파일이 확인한 파일과 다릅니다"),
        ):
            self.server.pages["/pixelims"] = answer
            self.assertEqual(self.run_text(*SETUP, "--yes")[0], 1)
            self.assertIn(message, self.stderr)
        self.have(service=STOPPED, version=EXPECTED)
        self.answers[apps.RUN_LIBRARY] = apps.STARTED
        self.run_text(*SETUP, "--yes")
        self.assertIn("Shizuku 앱을 한 번 연 후", self.stderr)


class DownloadTest(unittest.TestCase):
    def test_only_https(self):
        """주소가 HTTPS가 아니면 연결하지 않는다."""
        with (
            mock.patch.object(github, "_send", side_effect=AssertionError),
            self.assertRaises(EngineError) as caught,
        ):
            github.Downloader(Control()).download("http://127.0.0.1/a.apk", 1, "0" * 64, lambda size: None)
        self.assertEqual(caught.exception.reason, "http")

    def test_defaults_are_complete(self):
        """앱과 함께 나가는 값."""
        path = REPOSITORY / "src" / "defaults.json"
        settings = json.loads(path.read_text(encoding="utf-8"))["settings"]
        for apk in (pixelims.shizuku_apk(settings), pixelims.pixelims_apk(settings)):
            self.assertTrue(apk.url.startswith("https://github.com/"))
            self.assertGreater(apk.size, 1_000_000)
            self.assertRegex(apk.sha256, r"^[0-9a-f]{64}$")


class TraitsTest(unittest.TestCase):
    def test_every_model(self):
        """gui-planning 'modelTraits의 값'."""
        expected = {
            "pixel-ims": "1, 5, 10, 10 Plus, Ace, 1 II, 5 II, 10 II, PRO, "
            "1 III, 5 III, 10 III, 10 III Lite, PRO-I, Ace II",
            "softbank-modem": "1 IV, 5 IV",
            "roaming-toggle": "1 VIII",
        }
        found = {trait: set() for trait in expected}
        for model in models._MODELS:
            code = model.codes[0] if model.codes else f"{model.series}52"
            for trait in models.traits(code) or []:
                found[trait].add(model.name.removeprefix("Xperia "))
        self.assertEqual(found, {trait: set(names.split(", ")) for trait, names in expected.items()})

    def test_unknown(self):
        ace = next(model for model in models._MODELS if model.name == "Xperia Ace III")
        for code in (None, "", "XQ-ZZ99", "Pixel 8", ace.codes[0]):
            self.assertIsNone(models.traits(code), code)
        self.assertEqual(models.traits("XQ-EC72"), [])


if __name__ == "__main__":
    unittest.main()
