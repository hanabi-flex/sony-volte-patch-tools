"""
dependencies install과 remove. 진짜 설치 파일, pnputil, adb와 UAC는 실행하지 않는다.

권한 상승은 같은 보조 프로세스를 일반 권한의 하위 프로세스로 띄워 대신하고, 그 안에서는 설치 프로그램 대신 정해 둔
출력과 종료 코드를 내는 스크립트를 실행한다.
"""

import _winapi
import contextlib
import dataclasses
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import threading
import time
import unittest
from pathlib import Path, PureWindowsPath
from unittest import mock

from support import ENGINE, REPOSITORY, SERIAL, EngineTest, access, exclusive, failed, ordinary_access, write_executable

from sonyvolte import dependencies, drivers, elevation, files, installers, locks, winapi
from sonyvolte.contract import EngineError
from sonyvolte.process import ToolTimeout
from sonyvolte.redact import Redactor

# 저장소에 올리지 않는 기존 배포본의 드라이버.
# 배포할 앱 폴더.
BUNDLE = REPOSITORY / "build" / "app" / "필수 프로그램"

# 설치 프로그램 대신 실행한다. 부른 인수를 calls.txt에 남기고 scenario.json대로 움직인다.
FAKE_INSTALLER = """
import json, os, subprocess, sys, time
folder, name, *arguments = sys.argv[1:]
with open(os.path.join(folder, "calls.txt"), "a", encoding="utf-8") as calls:
    calls.write(" ".join([name, *arguments]) + "\\n")
scenario = json.load(open(os.path.join(folder, "scenario.json"), encoding="utf-8"))
step = scenario.get(arguments[0], {})
for line in step.get("output", []):
    print(line, flush=True)
if step.get("child"):
    child = subprocess.Popen([sys.executable, "-I", "-c", "import time; time.sleep(60)"])
    open(os.path.join(folder, "child.txt"), "w").write(str(child.pid))
if step.get("killsHelper"):
    os.kill(os.getppid(), 15)
until = time.monotonic() + step.get("busy", 0)
while time.monotonic() < until:
    pass
time.sleep(step.get("sleep", 0))
open(os.path.join(folder, "finished.txt"), "a").write("x")
sys.exit(step.get("code", 0))
"""

# adb 서버 대신 실행한다. 포트를 출력하고, 받은 내용을 연결마다 한 줄로 출력한다. 표준 입력이 닫히면 밀린 연결까지
# 보고 끝난다.
FAKE_SERVER = """
import os, socket, sys, threading
servers = [socket.create_server(("127.0.0.1", 0)) for _ in range(int(sys.argv[1]))]
def serve(server):
    while True:
        client = server.accept()[0]
        received = b""
        while chunk := client.recv(100):
            received += chunk
            if received == b"0009host:kill":
                print(received.decode(), flush=True)
                client.sendall(b"OKAY")
                os._exit(0)
        if received == b"end":
            return
        print(received.decode(), flush=True)
threads = [threading.Thread(target=serve, args=(server,), daemon=True) for server in servers]
for thread in threads:
    thread.start()
print(*[server.getsockname()[1] for server in servers], flush=True)
sys.stdin.read()
for server, thread in zip(servers, threads):
    with socket.create_connection(server.getsockname()) as client:
        client.sendall(b"end")
    thread.join(5)
os._exit(3)
"""

# 보조 프로세스가 엔진을 불러오기 전에 바꿔 두는 것.
HELPER_PATCH = """
import sys; sys.path.insert(0, {engine!r})
from pathlib import Path
from sonyvolte import drivers, elevation
real = elevation.stream
def stream(control, executable, arguments, *rest, **named):
    fake = ["-I", {script!r}, {folder!r}, Path(executable).name, *arguments]
    return real(control, Path(sys.executable), fake, *rest, **named)
elevation.stream = stream
drivers.DRIVERS = tuple(drivers.Driver(*driver) for driver in {drivers!r})
drivers.original_name = {published!r}.get
drivers._inf_folder = lambda: Path({inf!r})
"""


class InstallTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.fake = self.app / "fake"
        self.fake.mkdir()
        (self.fake / "installer.py").write_text(FAKE_INSTALLER, encoding="utf-8")
        self.play()
        self.published = {}
        self.launches = []
        for patch in (
            mock.patch.object(winapi, "is_admin", lambda: False),
            mock.patch.object(winapi, "run_as_admin", self.launch),
            mock.patch.object(installers, "_RELEASE_TIMEOUT", 0.3),
        ):
            patch.start()
            self.addCleanup(patch.stop)

    # 준비

    def play(self, **scenario):
        """설치 프로그램의 첫 인수마다 할 일."""
        content = {f"/{name.replace('_', '-')}": step for name, step in scenario.items()}
        (self.fake / "scenario.json").write_text(json.dumps(content), encoding="utf-8")

    def add_platform_tools(self):
        folder = self.app / "필수 프로그램" / "platform-tools"
        write_executable(folder / "adb.exe")
        write_executable(folder / "fastboot.exe")
        (folder / "source.properties").write_text("new", encoding="utf-8")

    def write_records(self, items):
        path = self.app / "data" / "dependencies.json"
        path.parent.mkdir(exist_ok=True)
        path.write_text(json.dumps({"formatVersion": 1, "items": items}), encoding="utf-8")

    def records(self):
        return json.loads((self.app / "data" / "dependencies.json").read_text(encoding="utf-8"))["items"]

    def use_drivers(self, *names):
        """목록에 INF를 넣고, 설치 프로그램을 부른 뒤에 등록된 것으로 보이게 한다."""
        listed = []
        for name in names:
            path = self.app / "필수 프로그램" / "Driver" / "pack" / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(name, encoding="utf-8")
            listed.append(drivers.Driver(f"pack\\{name}", hashlib.sha256(name.encode()).hexdigest()))
        self.inf = self.app / "Windows" / "INF"
        self.inf.mkdir(parents=True)
        for patch in (
            mock.patch.object(drivers, "DRIVERS", tuple(listed)),
            mock.patch.object(drivers, "_inf_folder", lambda: self.inf),
            mock.patch.object(drivers, "original_name", self.original_name),
        ):
            patch.start()
            self.addCleanup(patch.stop)

    def original_name(self, published):
        """가짜 INF는 첫 줄이 원본 이름이다."""
        path = self.inf / published
        return path.read_text(encoding="utf-8").split("\n")[0] if path.exists() else None

    @contextlib.contextmanager
    def pnputil(self, act):
        """보조 프로세스의 명령이 끝나면 act(명령어)로 등록 상태를 바꾼다."""
        run = elevation.Helper.run

        def wrapped(helper, shown, *rest, **details):
            code = run(helper, shown, *rest, **details)
            act(shown)
            return code

        with mock.patch.object(elevation.Helper, "run", wrapped):
            yield

    def register(self, shown):
        """pnputil /add-driver가 a.inf를 oem1.inf로, b.inf를 oem2.inf로 등록한다."""
        name = shown.split()[2]
        (self.inf / {"a.inf": "oem1.inf", "b.inf": "oem2.inf"}[name]).write_text(name, encoding="utf-8")

    # 권한 상승의 대역

    def launch(self, executable, arguments, folder):
        """보조 프로세스를 실제와 같은 인수로 띄우되 UAC를 요청하지 않는다."""
        process = self.start_helper(executable, arguments, folder)
        return _winapi.OpenProcess(0x00100000 | 0x1000, False, process.pid)

    def start_helper(self, executable, arguments, folder):
        patch = HELPER_PATCH.format(
            engine=str(ENGINE),
            script=str(self.fake / "installer.py"),
            folder=str(self.fake),
            drivers=[(driver.path, driver.sha256) for driver in drivers.DRIVERS],
            published=self.published,
            inf=str(self.app / "Windows" / "INF"),
        )
        index = arguments.index("-c") + 1
        arguments = [*arguments[:index], patch + arguments[index], *arguments[index + 1 :]]
        process = subprocess.Popen(
            [executable, *arguments],
            cwd=folder,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.PIPE,
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
        self.launches.append(process)
        self.addCleanup(self.finish, process)
        return process

    def finish(self, process):
        if process.poll() is None:
            process.kill()
        process.communicate()

    def calls(self):
        path = self.fake / "calls.txt"
        return path.read_text(encoding="utf-8").splitlines() if path.exists() else []

    # 확인

    def install(self, *argv):
        return self.run_events("dependencies", "install", "--yes", *argv)

    def remove(self, *argv):
        return self.run_events("dependencies", "remove", "--yes", *argv)

    def states(self, result):
        return {item["id"]: (item["status"], item["reason"]) for item in result["items"]}

    def shape(self, events):
        """이벤트의 순서를 짧게."""
        names = []
        for event in events:
            if event["type"] == "step":
                names.append(f"{event['id']} {event['phase']}" + (f" {event['status']}" if "status" in event else ""))
            elif event["type"] == "log":
                names.append(f"{event['line']} {event.get('text') or event['key']}")
            else:
                names.append(f"{event['type']} {event['action']}")
        return names


class ElevationTest(InstallTest):
    """승인 대기, 거부, 제한 시간과 어느 한쪽이 먼저 끝나는 경우."""

    def setUp(self):
        super().setUp()
        self.use_drivers("a.inf")
        self.add_platform_tools()
        # 명령을 마치면 등록된 것으로 보인다.
        self.enterContext(self.pnputil(self.register))

    def test_refused(self):
        with mock.patch.object(winapi, "run_as_admin", side_effect=OSError(0, "", None, 1223)):
            events, result = self.install("adb", "driver")
        self.assertEqual((result["exitCode"], result["reason"]), (2, "uac"))
        self.assertEqual(self.states(result), {"driver": ("failed", "uac"), "adb": ("done", None)})
        self.assertEqual(result["items"][0]["args"], {"code": 1223})
        self.assertEqual(
            self.shape(events)[:4],
            ["driver start", "action admin-consent", "verdict common.log.verdict.exitcode", "driver end failed"],
        )

    def test_other_start_failure(self):
        with mock.patch.object(winapi, "run_as_admin", side_effect=OSError(0, "", None, 2)):
            _, result = self.install("driver")
        self.assertEqual(self.states(result)["driver"], ("failed", "command-failed"))

    def test_cancel_while_waiting_for_consent(self):
        approve, launched = threading.Event(), threading.Event()

        def wait_for_user(*launch):
            # UAC 창이 떠 있는 동안 취소하고, 명령이 끝난 뒤에 승인한다.
            self.cancel()
            approve.wait(20)
            handle = self.launch(*launch)
            launched.set()
            return handle

        with mock.patch.object(winapi, "run_as_admin", wait_for_user):
            events, result = self.install("driver", "adb")
            approve.set()
            self.assertTrue(launched.wait(20))
        self.assertEqual((result["exitCode"], result["reason"], result["cancelRequested"]), (4, None, True))
        self.assertEqual(self.states(result), {"driver": ("skipped", None), "adb": ("skipped", None)})
        self.assertEqual(self.shape(events), ["driver start", "action admin-consent", "driver end skipped"])
        steps = self.read_record(result["historyId"])["steps"]
        self.assertEqual([step["status"] for step in steps], ["skipped", "skipped"])
        self.assertEqual(self.launches[0].wait(20), 1)
        self.assertEqual(self.calls(), [])

    def test_cancel_during_an_install_finishes_that_item(self):
        self.play(add_driver={"output": ["working"], "sleep": 0.5})
        output = installers.Job.output

        def cancel_on_output(job, text, *rest):
            self.cancel()
            output(job, text, *rest)

        with mock.patch.object(installers.Job, "output", cancel_on_output):
            _, result = self.install("driver", "adb")
        self.assertEqual(result["exitCode"], 4)
        self.assertEqual(self.states(result), {"driver": ("done", None), "adb": ("skipped", None)})
        self.assertTrue((self.fake / "finished.txt").exists())
        # 남긴 항목이 없으면 실제 결과다.
        with mock.patch.object(installers.Job, "output", cancel_on_output):
            _, result = self.install("driver")
        self.assertEqual((result["exitCode"], result["cancelRequested"]), (0, True))

    def test_silent_installer_is_stopped(self):
        self.play(add_driver={"child": True, "sleep": 60})
        events, result = self.install("driver", "adb", "--timeout=2")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "timeout"))
        self.assertEqual(self.states(result), {"driver": ("unknown", "timeout"), "adb": ("skipped", None)})
        verdict = events[-2]
        self.assertEqual((verdict["key"], verdict["args"]["seconds"]), ("common.log.verdict.timeout", 2))
        self.assertEqual(self.launches[0].wait(20), 0)
        # 설치 프로그램이 띄운 프로세스도 함께 끝낸다.
        self.assert_exited(int((self.fake / "child.txt").read_text()))

    def test_busy_installer_without_output_is_not_stopped(self):
        self.play(add_driver={"busy": 3})
        _, result = self.install("driver", "--timeout=1.5")
        self.assertEqual(result["exitCode"], 0)

    def test_helper_that_dies(self):
        self.play(add_driver={"killsHelper": True})
        events, result = self.install("driver", "adb")
        self.assertEqual((result["exitCode"], result["reason"]), (2, "command-failed"))
        self.assertEqual(self.states(result), {"driver": ("unknown", "command-failed"), "adb": ("done", None)})
        self.assertEqual(result["items"][0]["args"], {"code": 15})

    def test_helper_that_dies_before_it_connects(self):
        def launch(*_):
            process = subprocess.Popen([sys.executable, "-I", "-c", "raise SystemExit(7)"])
            self.addCleanup(process.wait)
            return _winapi.OpenProcess(0x00100000 | 0x1000, False, process.pid)

        with mock.patch.object(winapi, "run_as_admin", launch):
            events, result = self.install("driver")
        self.assertEqual(self.states(result)["driver"], ("failed", "command-failed"))
        self.assertEqual(result["items"][0]["args"], {"code": 7})
        self.assertNotIn("command", [event.get("line") for event in events])

    def test_another_process_on_the_pipe_is_refused(self):
        real = self.launch

        def launch(executable, arguments, folder):
            # 연결한 프로세스와 띄운 프로세스가 다르다.
            real(executable, arguments, folder)
            other = subprocess.Popen([sys.executable, "-I", "-c", "import time; time.sleep(60)"])
            self.addCleanup(self.finish, other)
            return _winapi.OpenProcess(0x00100000 | 0x1000, False, other.pid)

        with mock.patch.object(winapi, "run_as_admin", launch):
            _, result = self.install("driver")
        self.assertEqual(self.states(result)["driver"], ("failed", "command-failed"))
        self.assertEqual(self.launches[0].wait(20), 0)
        self.assertEqual(self.calls(), [])

    def test_engine_that_ends_first(self):
        # 설치 중에 엔진이 끝나면 하던 설치를 마치고, 작업을 받기 전이면 아무것도 하지 않는다.
        self.play(add_driver={"output": ["a"], "sleep": 1})
        for sends in (True, False):
            with self.subTest(sends):
                (self.fake / "finished.txt").unlink(missing_ok=True)
                name = f"sonyvolte-{'0' * 32}"
                pipe = winapi.create_pipe(name)
                connection, waiting = elevation._connect(pipe), winapi.wait_for_client(pipe)
                process = self.start_helper(*elevation._launch(self.folder(), name))
                self.assertTrue(winapi.is_connected(waiting, 20))
                if sends:
                    task = {"task": elevation.INSTALL_DRIVER, "path": "pack\\a.inf", "idleTimeout": None}
                    connection.send_bytes(json.dumps(task).encode())
                    self.assertEqual(json.loads(connection.recv_bytes()), {"output": "a"})
                connection.close()
                self.assertEqual(process.wait(20), 0)
                self.assertEqual((self.fake / "finished.txt").exists(), sends)

    def test_helper_only_does_known_tasks(self):
        for task in (
            {"task": "run", "path": "cmd.exe"},
            {"task": elevation.INSTALL_DRIVER, "path": "..\\other.inf"},
            {"task": elevation.REMOVE_DRIVER, "inf": "oem1.inf", "originalInf": "other.inf"},
        ):
            with self.subTest(task["task"]), self.assertRaises((ValueError, StopIteration, RuntimeError)):
                with elevation._command(task):
                    self.fail()
        for arguments in ([], ["other"], [f"sonyvolte-{'0' * 32}", "more"], [f"..\\sonyvolte-{'0' * 32}"]):
            self.assertEqual(elevation.serve(arguments), 1)

    def test_installer_cannot_be_changed_while_it_runs(self):
        path = self.app / "필수 프로그램" / "Driver" / "pack" / "a.inf"
        with elevation._verified(path, hashlib.sha256(b"a.inf").hexdigest()) as actual:
            self.assertTrue(os.path.samefile(actual, path))
            for change in (lambda: path.write_bytes(b"x"), path.unlink, lambda: path.parent.rename(self.app / "x")):
                with self.assertRaises(PermissionError):
                    change()
            self.assertEqual(actual.read_bytes(), b"a.inf")

    def test_pipe(self):
        name = f"sonyvolte-{'1' * 32}"
        pipe = winapi.create_pipe(name)
        self.addCleanup(winapi.close_handle, pipe)
        with self.assertRaises(OSError):
            winapi.create_pipe(name)

    def folder(self):
        return elevation.AppFolder(self.app)

    def assert_exited(self, pid):
        until = time.monotonic() + 5
        while winapi.process_start_id(pid) and time.monotonic() < until:
            time.sleep(0.05)
        self.assertIsNone(winapi.process_start_id(pid))


class DriverTest(InstallTest):
    """등록된 드라이버는 가짜 INF 폴더로 흉내 낸다."""

    def test_list(self):
        paths = [PureWindowsPath(driver.path) for driver in drivers.DRIVERS]
        self.assertEqual(len({driver.sha256 for driver in drivers.DRIVERS}), len(paths))
        for driver, path in zip(drivers.DRIVERS, paths, strict=True):
            self.assertRegex(driver.sha256, r"\A[0-9a-f]{64}\Z")
            self.assertEqual(len(path.parts), 2)

    @unittest.skipUnless(all(driver.source(BUNDLE).is_file() for driver in drivers.DRIVERS), "배포 폴더에 드라이버가 없다")
    def test_list_matches_the_bundle(self):
        for driver in drivers.DRIVERS:
            content = driver.source(BUNDLE).read_bytes()
            self.assertEqual(hashlib.sha256(content).hexdigest(), driver.sha256, driver.path)
        # 쓰지 않는 드라이버를 배포하지 않는다.
        folder = BUNDLE / "Driver"
        found = {str(path.relative_to(folder)) for path in folder.rglob("*.inf")}
        self.assertEqual(found, {driver.path for driver in drivers.DRIVERS})

    def test_without_the_files_nothing_is_run(self):
        events, result = self.install("driver")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "missing"))
        self.assertEqual(self.shape(events), ["driver start", "verdict deps.reason.missing", "driver end failed"])
        self.assertEqual(self.launches, [])
        # 실행할 것이 없으면 --json이어도 승인을 요청하지 않는다.
        result = self.run_json("dependencies", "install", "driver", "--yes")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "missing"))
        plan = self.run_json("plan", "dependencies", "install", "driver")["data"]
        self.assertEqual(len(plan["commands"]), len(drivers.DRIVERS))

    def test_driver_without_a_record_can_be_removed(self):
        """앱 폴더를 새로 풀면 드라이버는 남고 기록만 없어진다."""
        self.use_drivers("a.inf", "b.inf")
        with self.pnputil(self.register):
            self.assertEqual(self.install("driver")[1]["exitCode"], 0)
        self.assertEqual(self.driver_flags(), ("installed", True, False))
        kept = self.records()["driver"]["drivers"][:1]
        for records, recorded in (
            # 하나만 기록했거나, 다른 PC의 기록이거나, 기록이 없다.
            ({"driver": {"drivers": kept}}, kept),
            ({"driver": {"drivers": [{"inf": "oem7.inf", "originalInf": "a.inf"}]}}, []),
            ({}, []),
        ):
            with self.subTest(records):
                self.write_records(records)
                self.assertEqual(self.driver_flags(), ("installed", True, True))
                plan = self.run_json("plan", "dependencies", "remove", "driver")["data"]
                self.assertEqual(
                    plan["commands"],
                    ["pnputil /delete-driver oem1.inf /uninstall", "pnputil /delete-driver oem2.inf /uninstall"],
                )
                # 지우지 못했으면 기록에 있던 것만 기록에 남는다.
                self.published |= {"oem1.inf": "a.inf", "oem2.inf": "b.inf"}
                self.play(delete_driver={"code": 5})
                self.assertEqual(self.states(self.remove("driver")[1])["driver"], ("failed", "command-failed"))
                self.assertEqual(self.records().get("driver", {}).get("drivers", []), recorded)
        self.play()
        with self.pnputil(lambda shown: (self.inf / shown.split()[2]).unlink()):
            self.assertEqual(self.remove("driver")[1]["exitCode"], 0)
        self.assertEqual(list(self.inf.iterdir()), [])
        self.assertEqual(self.driver_flags(), ("missing", False, False))

    def driver_flags(self):
        item = self.run_json("dependencies", "check")["items"][0]
        return item["state"], item["removable"], item["unrecorded"]

    def test_remove_only_the_drivers_of_the_app(self):
        self.use_drivers("a.inf")
        # 이름만 같고 내용이 다른 드라이버다.
        (self.inf / "oem1.inf").write_text("a.inf\nother", encoding="utf-8")
        for argv in (("dependencies", "remove", "driver", "--yes"), ("plan", "dependencies", "remove", "driver")):
            result = self.run_json(*argv)
            self.assertEqual((result["exitCode"], result["reason"]), (1, "recheck"))
            self.assertEqual(result["data"], {"mismatch": "file"})
        self.assertEqual(self.launches, [])

    def test_changed_file_is_not_run(self):
        self.use_drivers("a.inf")
        (self.app / "필수 프로그램" / "Driver" / "pack" / "a.inf").write_text("something else", encoding="utf-8")
        _, result = self.install("driver")
        self.assertEqual(self.states(result)["driver"], ("failed", "missing"))
        self.assertEqual(self.calls(), [])

    def test_events_and_record(self):
        self.use_drivers("a.inf")
        self.play(add_driver={"output": ["one", "two"]})
        with self.pnputil(self.register):
            events, result = self.install("driver", "--history=new", "--source=deps", "--task=deps.install")
        self.assertEqual(result["exitCode"], 0)
        self.assertEqual(
            self.shape(events),
            ["driver start", "action admin-consent", "command pnputil /add-driver a.inf /install"]
            + ["output one", "output two", "verdict deps.reason.ok", "driver end done"],
        )
        self.assertEqual((events[0]["kind"], events[0]["nameKey"]), ("write", "common.step.install"))
        self.assertEqual(events[0]["args"], {"name": {"key": "deps.item.driver.name"}})
        item = result["items"][0]
        self.assertEqual((item["nameKey"], item["args"], item["rebootPending"]), ("deps.item.driver.name", {}, False))
        self.assertEqual(set(self.records()["driver"]), {"installedAt", "drivers"})
        self.assertEqual(self.read_record(result["historyId"])["inputs"], {"items": ["deps.item.driver.name"]})
        self.assertEqual(self.launches[0].wait(10), 0)

    def test_serial_in_the_output_is_hidden(self):
        """pnputil은 드라이버를 설치한 기기의 인스턴스 ID를 출력한다. 엔진은 그 시리얼을 모른다."""
        self.use_drivers("a.inf")
        instance = "USB\\VID_18D1&PID_4EE0\\"
        self.play(add_driver={"output": [f"Installed on device: {instance}{SERIAL}"], "code": 5})
        events, result = self.install("driver")
        shown = f"Installed on device: {instance}QV71\u2022\u2022\u2022\u2022A2"
        self.assertIn(shown, [event.get("text") for event in events])
        record = self.read_record(result["historyId"])
        self.assertIn(shown, [entry.get("text") for entry in record["log"]])
        saved = [path for name in ("history", "logs") for path in (self.app / "data" / name).iterdir()]
        self.assertGreaterEqual(len(saved), 2)
        for text in (json.dumps(events), json.dumps(result), *(path.read_text(encoding="utf-8") for path in saved)):
            self.assertNotIn(SERIAL, text)

    def test_driver_that_is_not_registered(self):
        self.use_drivers("a.inf", "b.inf")
        # 하나가 등록되지 않아도 나머지 드라이버는 설치하고 기록한다.
        with self.pnputil(lambda shown: self.register(shown) if "b.inf" in shown else None):
            result = self.install("driver")[1]
            self.assertEqual((result["exitCode"], result["reason"]), (1, "verify"))
            self.assertEqual(self.states(result)["driver"], ("failed", "verify"))
            self.assertEqual(self.records()["driver"]["drivers"], [{"inf": "oem2.inf", "originalInf": "b.inf"}])
            # 종료 코드가 있어도 이유는 같다.
            self.play(add_driver={"code": 5})
            result = self.install("driver")[1]
            self.assertEqual(self.states(result)["driver"], ("failed", "verify"))
            self.assertEqual(result["items"][0]["args"], {"code": 5})

    def test_record_of_a_driver_the_app_no_longer_installs(self):
        """이전 빌드가 설치한 드라이버는 지우지 않고, 다시 설치하면 기록에서만 뺀다."""
        self.use_drivers("a.inf", "b.inf")
        with self.pnputil(self.register):
            self.assertEqual(self.install("driver")[1]["exitCode"], 0)
            with mock.patch.object(drivers, "DRIVERS", drivers.DRIVERS[:1]):
                self.assertEqual([entry["originalInf"] for entry in drivers.removable()], ["a.inf"])
                self.assertEqual(self.install("driver")[1]["exitCode"], 0)
        self.assertEqual([entry["originalInf"] for entry in self.records()["driver"]["drivers"]], ["a.inf"])
        self.assertTrue((self.inf / "oem2.inf").exists())

    def test_reboot(self):
        self.use_drivers("a.inf")
        for code in (3010, 1641):
            with self.subTest(code), self.pnputil(self.register):
                self.play(add_driver={"code": code})
                events, result = self.install("driver")
                self.assertEqual((result["exitCode"], result["items"][0]["rebootPending"]), (0, True))
                self.assertEqual((events[-2]["key"], events[-2]["level"]), ("deps.reason.reboot", "warning"))
                self.assertEqual((events[-3]["args"], events[-3]["level"]), ({"code": code}, "normal"))
                self.assertIn("rebootPendingAt", self.records()["driver"])
        self.assertTrue(self.run_json("dependencies", "check")["items"][0]["rebootPending"])
        # 다시 시작하기 전에 또 설치해도 재부팅이 필요하다.
        self.play()
        events, result = self.install("driver")
        self.assertTrue(result["items"][0]["rebootPending"])
        self.assertEqual(events[-2]["key"], "deps.reason.reboot")

    def test_failure_codes(self):
        self.use_drivers("a.inf")
        with self.pnputil(self.register):
            self.install("driver")
        self.published["oem1.inf"] = "a.inf"
        for code, reason in ((5, "command-failed"), (1602, "command-failed"), (1223, "uac")):
            with self.subTest(code):
                self.play(delete_driver={"code": code})
                events, result = self.remove("driver")
                self.assertEqual((result["exitCode"], result["reason"]), (1, reason))
                self.assertEqual(result["items"][0]["args"], {"code": code})
                self.assertEqual(self.states(result)["driver"], ("failed", reason))
                self.assertEqual((events[-2]["key"], events[-2]["level"]), ("common.log.verdict.exitcode", "error"))
                self.assertEqual(self.read_record(result["historyId"])["error"]["stepId"], "driver")
        # 성공했다고 알리고도 남아 있다.
        self.play()
        self.assertEqual(self.states(self.remove("driver")[1])["driver"], ("failed", "command-failed"))
        self.assertIn("installedAt", self.records()["driver"])

    def test_json_does_not_wait_for_consent(self):
        self.use_drivers("a.inf")
        result = self.run_json("dependencies", "install", "driver", "adb", "--yes")
        self.assertEqual((result["exitCode"], result["reason"]), (3, "user-action"))
        self.assertEqual(result["args"], {"action": "admin-consent"})
        self.assertEqual(self.launches, [])
        self.assertEqual(self.read_record(result["historyId"])["steps"], [])

    def test_admin_needs_no_consent(self):
        self.use_drivers("a.inf")
        with mock.patch.object(winapi, "is_admin", lambda: True), self.pnputil(self.register):
            events, result = self.install("driver")
            self.assertEqual(result["exitCode"], 0)
            self.assertNotIn("action admin-consent", self.shape(events))
            self.assertEqual(self.run_json("dependencies", "install", "driver", "--yes")["exitCode"], 0)

    def test_records_that_cannot_be_changed(self):
        self.use_drivers("a.inf")
        path = self.app / "data" / "dependencies.json"
        path.parent.mkdir(exist_ok=True)
        newer = json.dumps({"formatVersion": 2, "items": {}})
        path.write_text(newer, encoding="utf-8")
        _, result = self.install("driver")
        self.assertEqual((result["exitCode"], result["reason"], result["items"]), (1, "save-failed", []))
        self.assertEqual(path.read_text(encoding="utf-8"), newer)
        self.assertEqual(self.launches, [])
        for damaged in ("{", json.dumps({"formatVersion": 1, "items": []})):
            path.write_text(damaged, encoding="utf-8")
            (self.inf / "oem1.inf").unlink(missing_ok=True)
            with self.pnputil(self.register):
                self.assertEqual(self.install("driver")[1]["exitCode"], 0)
            self.assertEqual(path.with_name("dependencies.damaged.json").read_text(encoding="utf-8"), damaged)
            self.assertIn("driver", self.records())

    def test_unsaved_records_do_not_change_the_result(self):
        self.use_drivers("a.inf")
        self.play(add_driver={"code": 3010})
        write = files.write_json

        def refuse(path, value, *rest):
            if path == self.app / "data" / "dependencies.json":
                raise PermissionError
            write(path, value, *rest)

        with mock.patch.object(files, "write_json", refuse), self.pnputil(self.register):
            _, result = self.install("driver")
        self.assertEqual((result["exitCode"], result["items"][0]["rebootPending"]), (0, True))
        self.assertIn("unsaved", self.read_log())

    def test_record_of_a_removed_program_is_kept(self):
        """v0.29까지 설치한 .NET SDK의 기록. 더는 쓰지 않지만 지우지도 않는다."""
        old = {"dotnet": {"installedAt": "2026-01-01T00:00:00Z"}}
        self.write_records(old)
        self.use_drivers("a.inf")
        with self.pnputil(self.register):
            _, result = self.install("driver")
        self.assertEqual([item["id"] for item in result["items"]], ["driver"])
        self.assertEqual(self.records(), old | {"driver": self.records()["driver"]})

    def test_install_and_remove(self):
        self.use_drivers("a.inf", "b.inf")
        (self.inf / "oem1.inf").write_text("b.inf", encoding="utf-8")
        # 기기가 없으면 등록하고도 259를 돌려준다.
        self.play(add_driver={"code": 259, "output": ["done"]}, delete_driver={"code": 3010})
        self.assertEqual(self.run_json("dependencies", "check")["items"][0]["state"], "missing")
        with self.pnputil(lambda shown: (self.inf / "oem7.inf").write_text("a.inf", encoding="utf-8")):
            events, result = self.install("driver")
        self.assertEqual(result["exitCode"], 0)
        self.assertEqual([name for name in self.shape(events) if "action" in name], ["action admin-consent"])
        self.assertEqual(
            [event["text"] for event in events if event.get("line") == "command"],
            ["pnputil /add-driver a.inf /install", "pnputil /add-driver b.inf /install"],
        )
        self.assertEqual(len(self.launches), 1)
        source = self.app / "필수 프로그램" / "Driver" / "pack" / "a.inf"
        self.assertEqual(self.calls()[0], f"pnputil.exe /add-driver {source.resolve()} /install")
        # 설치하기 전부터 있던 b.inf는 기록하지 않지만 함께 제거할 수 있다.
        self.assertEqual(self.records()["driver"]["drivers"], [{"inf": "oem7.inf", "originalInf": "a.inf"}])
        checked = self.run_json("dependencies", "check")["items"][0]
        self.assertEqual((checked["state"], checked["removable"], checked["unrecorded"]), ("installed", True, True))

        plan = self.run_json("plan", "dependencies", "remove", "driver")["data"]
        self.assertEqual(
            plan["commands"],
            ["pnputil /delete-driver oem7.inf /uninstall", "pnputil /delete-driver oem1.inf /uninstall"],
        )
        self.published |= {"oem7.inf": "a.inf", "oem1.inf": "b.inf"}
        with self.pnputil(lambda shown: (self.inf / shown.split()[2]).unlink()):
            _, result = self.remove("driver")
        self.assertEqual((result["exitCode"], result["items"][0]["rebootPending"]), (0, True))
        self.assertEqual(self.calls()[-1], "pnputil.exe /delete-driver oem1.inf /uninstall")
        self.assertEqual(list(self.records()["driver"]), ["rebootPendingAt"])
        self.assertEqual(list(self.inf.iterdir()), [])

    def test_unregistered_driver_is_a_failure(self):
        self.use_drivers("a.inf", "b.inf")
        self.play(add_driver={"code": 5})
        with self.pnputil(lambda shown: (self.inf / "oem7.inf").write_text("a.inf", encoding="utf-8")):
            _, result = self.install("driver")
        self.assertEqual(self.states(result)["driver"], ("failed", "verify"))
        self.assertEqual(result["items"][0]["args"], {"code": 5})
        # 등록한 것까지는 기록해 나중에 제거할 수 있다.
        self.assertEqual(len(self.records()["driver"]["drivers"]), 1)

    def test_rest_can_be_removed_after_a_partial_removal(self):
        self.use_drivers("a.inf", "b.inf")
        with self.pnputil(self.register):
            self.assertEqual(self.install("driver")[1]["exitCode"], 0)
        self.published |= {"oem1.inf": "a.inf", "oem2.inf": "b.inf"}
        self.play(delete_driver={"code": 5})
        with self.pnputil(lambda shown: (self.inf / "oem1.inf").unlink() if "oem1.inf" in shown else None):
            _, result = self.remove("driver")
        self.assertEqual(self.states(result)["driver"], ("failed", "command-failed"))
        checked = self.run_json("dependencies", "check")["items"][0]
        self.assertEqual((checked["state"], checked["removable"]), ("missing", True))
        self.play()
        with self.pnputil(lambda shown: (self.inf / shown.split()[2]).unlink()):
            _, result = self.remove("driver")
        self.assertEqual(result["exitCode"], 0)
        self.assertEqual(self.calls()[-1], "pnputil.exe /delete-driver oem2.inf /uninstall")
        self.assertEqual(list(self.inf.iterdir()), [])

    def test_driver_registered_before_the_command_got_stuck_is_recorded(self):
        for error in (ToolTimeout, lambda: elevation.HelperLost(1)):
            with self.subTest(error=error):
                self.setUp()
                self.use_drivers("a.inf", "b.inf")

                def stuck(shown, error=error):
                    self.register(shown)
                    if "b.inf" in shown:
                        raise error()

                with self.pnputil(stuck):
                    _, result = self.install("driver")
                self.assertEqual(self.states(result)["driver"][0], "unknown")
                recorded = [entry["inf"] for entry in self.records()["driver"]["drivers"]]
                self.assertEqual(recorded, ["oem1.inf", "oem2.inf"])

    def test_driver_with_another_original_name_is_not_removed(self):
        self.use_drivers("a.inf")
        # 내용은 앱의 드라이버와 같아도 원본 이름이 다르다.
        (self.inf / "oem7.inf").write_text("a.inf", encoding="utf-8")
        self.write_records({"driver": {"drivers": [{"inf": "oem7.inf", "originalInf": "a.inf"}, 3, {"inf": 1}]}})
        with mock.patch.object(drivers, "original_name", lambda name: "other.inf"):
            self.assertEqual(self.driver_flags(), ("installed", False, False))
            self.assertEqual(self.remove("driver")[1]["reason"], "recheck")
        self.assertEqual(self.launches, [])

    def test_another_driver_with_the_same_original_name_is_not_removed(self):
        self.use_drivers("a.inf")
        # 기록한 뒤 앱의 드라이버가 없어지고 같은 번호를 이름이 같은 다른 드라이버가 받았다.
        other = {"inf": "oem42.inf", "originalInf": "a.inf"}
        (self.inf / "oem42.inf").write_text("a.inf\nother", encoding="utf-8")
        self.published["oem42.inf"] = "a.inf"
        self.write_records({"driver": {"drivers": [other]}})
        with self.pnputil(lambda shown: (self.inf / "oem43.inf").write_text("a.inf", encoding="utf-8")):
            self.assertEqual(self.install("driver")[1]["exitCode"], 0)
        self.assertEqual(self.records()["driver"]["drivers"], [{"inf": "oem43.inf", "originalInf": "a.inf"}])
        plan = self.run_json("plan", "dependencies", "remove", "driver")["data"]
        self.assertEqual(plan["commands"], ["pnputil /delete-driver oem43.inf /uninstall"])
        # 점검한 뒤에 바뀌었어도 보조 프로세스가 지우기 직전에 다시 확인한다.
        installed = len(self.calls())
        with mock.patch.object(drivers, "removable", lambda: [other]):
            self.assertEqual(self.remove("driver")[1]["exitCode"], 1)
        self.assertEqual(len(self.calls()), installed)

    def test_original_name_comes_from_the_driver_store(self):
        self.assertIsNone(drivers.original_name("..\\oem1.inf"))
        store = "C:\\Windows\\System32\\DriverStore\\FileRepository\\a.inf_amd64_0\\a.inf"
        with mock.patch.object(winapi, "driver_store_path", lambda path: store):
            self.assertEqual(drivers.original_name("oem1.inf"), "a.inf")


class AdbTest(InstallTest):
    def setUp(self):
        super().setUp()
        self.add_platform_tools()
        self.target = self.app / "data" / "tools" / "platform-tools"

    def work_files(self):
        return list((self.app / "data" / "work").iterdir())

    def install_server(self, folder):
        """실제 adb 대신 실행할 수 있는 Python을 adb.exe로 둔다."""
        shutil.rmtree(folder, ignore_errors=True)
        folder.mkdir(parents=True)
        shutil.copy(sys.executable, folder / "adb.exe")
        for name in ("python312.dll", "vcruntime140.dll"):
            shutil.copy(Path(sys.base_prefix, name), folder)
        write_executable(folder / "fastboot.exe")

    def start_server(self, folder, ports=1):
        """빈 포트에 띄운 가짜 서버."""
        server = subprocess.Popen(
            [folder / "adb.exe", "-P", "-c", FAKE_SERVER, str(ports)],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            text=True,
            cwd=folder,
            env=os.environ | {"PYTHONHOME": sys.base_prefix},
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
        self.addCleanup(server.wait)
        self.addCleanup(server.kill)
        server.ports = [int(port) for port in server.stdout.readline().split()]
        return server

    def finish_server(self, server):
        """종료 코드와 연결마다 받은 내용."""
        output, _ = server.communicate(timeout=30)
        return server.returncode, output.splitlines()

    def test_install(self):
        self.install_adb()
        (self.target / "old.txt").write_text("old", encoding="utf-8")
        with mock.patch.object(installers, "_kill_server") as kill_server:
            events, result = self.install("adb")
        self.assertEqual(result["exitCode"], 0)
        command = f'copy platform-tools "{self.target}"'
        self.assertEqual(
            self.shape(events),
            ["adb start", f"command {Redactor()(command)}", "verdict deps.reason.ok", "adb end done"],
        )
        names = {path.name for path in self.target.iterdir()}
        self.assertEqual(names, {"adb.exe", "fastboot.exe", "source.properties"})
        self.assertEqual(access(self.target), ordinary_access(self.target.parent))
        self.assertEqual(self.work_files(), [])
        # 바꿀 수 있으면 다른 프로그램도 쓰는 ADB 서버를 끝내지 않는다.
        kill_server.assert_not_called()
        self.assertFalse((self.app / "data" / "dependencies.json").exists())
        self.assertEqual(self.run_json("plan", "dependencies", "install", "adb")["data"]["commands"], [command])

    def test_install_does_not_need_the_records(self):
        path = self.app / "data" / "dependencies.json"
        path.parent.mkdir()
        path.write_text("{", encoding="utf-8")
        self.assertEqual(self.run_json("dependencies", "install", "adb", "--yes")["exitCode"], 0)
        self.assertEqual(path.read_text(encoding="utf-8"), "{")

    def test_install_without_a_source(self):
        (self.app / "필수 프로그램" / "platform-tools" / "fastboot.exe").unlink()
        self.assertEqual(self.states(self.install("adb")[1])["adb"], ("failed", "missing"))
        self.assertFalse(self.target.exists())

    def test_files_in_use(self):
        adb = self.install_adb()
        with exclusive(adb):
            for change, reason in ((self.install, "save-failed"), (self.remove, "inuse")):
                with mock.patch.object(dependencies, "require_removable", lambda *_: None):
                    _, result = change("adb")
                self.assertEqual(self.states(result)["adb"], ("failed", reason))
                # 일부만 지우거나 바꾼 폴더를 남기지 않는다.
                self.assertEqual({path.name for path in self.target.iterdir()}, {"adb.exe", "fastboot.exe"})
        self.assertEqual(self.work_files(), [])

    def test_server_that_holds_the_files_is_stopped(self):
        for change in (self.install, self.remove):
            self.install_server(self.target)
            server = self.start_server(self.target)
            # 끝난 서버가 파일을 놓기를 넉넉히 기다린다.
            with mock.patch.object(installers, "_RELEASE_TIMEOUT", 10):
                events, result = change("adb")
            self.assertEqual(result["exitCode"], 0)
            self.assertIn("command adb kill-server", self.shape(events))
            self.assertEqual(self.finish_server(server), (0, ["0009host:kill"]))
            self.assertEqual((self.target / "source.properties").exists(), change == self.install)
            self.assertFalse((self.target / "python312.dll").exists())

    def test_every_server_that_holds_the_files_is_stopped(self):
        self.install_server(self.target)
        servers = [self.start_server(self.target) for _ in range(2)]
        with mock.patch.object(installers, "_RELEASE_TIMEOUT", 10):
            self.assertEqual(self.remove("adb")[1]["exitCode"], 0)
        for server in servers:
            self.assertEqual(self.finish_server(server), (0, ["0009host:kill"]))

    def test_server_of_another_program_is_kept(self):
        other = self.app / "other" / "platform-tools"
        self.install_server(other)
        self.install_adb()
        server = self.start_server(other)
        # 어떤 포트에 있어도 연결하지 않는다.
        with mock.patch.object(installers, "_DEFAULT_ADB_PORT", server.ports[0]):
            events, result = self.remove("adb")
        self.assertEqual(result["exitCode"], 0)
        self.assertNotIn("command adb kill-server", self.shape(events))
        self.assertEqual(self.finish_server(server), (3, []))

    def test_server_that_took_the_port_is_kept(self):
        """포트를 찾은 뒤 연결하기 전에 다른 프로그램의 서버로 바뀌었다."""
        self.install_server(self.target)
        server = self.start_server(self.target)
        read = winapi.tcp_table

        def changed():
            return [
                entry if entry.state == winapi.TCP_LISTEN else dataclasses.replace(entry, pid=4) for entry in read()
            ]

        with mock.patch.object(winapi, "tcp_table", changed):
            events, result = self.remove("adb")
        self.assertEqual(self.states(result)["adb"], ("failed", "inuse"))
        self.assertNotIn("command adb kill-server", self.shape(events))
        self.assertEqual(self.finish_server(server), (3, [""]))

    def test_server_with_a_forward(self):
        self.install_server(self.target)
        server = self.start_server(self.target, ports=2)
        self.assertEqual(self.states(self.remove("adb")[1])["adb"], ("failed", "inuse"))
        with (
            mock.patch.object(installers, "_DEFAULT_ADB_PORT", server.ports[1]),
            mock.patch.object(installers, "_RELEASE_TIMEOUT", 10),
        ):
            self.assertEqual(self.remove("adb")[1]["exitCode"], 0)
        self.assertEqual(self.finish_server(server), (0, ["0009host:kill"]))

    def test_failed_swap_keeps_the_old_tools(self):
        adb = self.install_adb()
        rename = os.rename

        def refuse_new(source, target):
            if Path(source).name == "new":
                raise OSError(28, "disk full")
            rename(source, target)

        with mock.patch.object(installers.os, "rename", refuse_new):
            _, result = self.install("adb")
        self.assertEqual(self.states(result)["adb"], ("failed", "save-failed"))
        self.assertTrue(adb.exists())

    def test_failed_check(self):
        self.tools.answers["adb version"] = failed()
        events, result = self.install("adb")
        self.assertEqual(self.states(result)["adb"], ("failed", "verify"))
        self.assertEqual(events[-2]["key"], "deps.reason.verify")

    def test_remove(self):
        self.install_adb()
        other = self.app / "data" / "tools" / "other.txt"
        other.write_text("x", encoding="utf-8")
        plan = self.run_json("plan", "dependencies", "remove", "adb")["data"]
        self.assertEqual(plan["commands"], ["adb kill-server"])
        self.assertEqual([item["path"] for item in plan["deletes"]], ["data\\tools\\platform-tools"])
        # 서버를 찾지 못해도 파일을 지울 수 있으면 제거한 것이다.
        for sockets in ([], OSError()):
            self.install_adb()
            with mock.patch.object(winapi, "tcp_table", side_effect=[sockets]):
                events, result = self.remove("adb")
            self.assertEqual(result["exitCode"], 0)
            self.assertEqual(self.shape(events), ["adb start", "verdict deps.reason.remove.ok", "adb end done"])
            self.assertFalse(self.target.exists())
        self.assertTrue(other.exists())
        self.assertEqual(self.work_files(), [])

    def test_remove_does_not_follow_links(self):
        outside = self.app / "outside"
        write_executable(outside / "adb.exe")
        write_executable(outside / "fastboot.exe")
        inside = self.app / "data" / "tools"
        inside.mkdir(parents=True)
        _winapi.CreateJunction(str(outside), str(self.target))
        self.assertEqual(self.remove("adb")[1]["exitCode"], 0)
        self.assertFalse(os.path.lexists(self.target))
        self.install_adb()
        _winapi.CreateJunction(str(outside), str(self.target / "link"))
        self.assertEqual(self.remove("adb")[1]["exitCode"], 0)
        self.assertEqual(len(list(outside.iterdir())), 2)
        self.assertEqual(self.work_files(), [])

    def test_custom_path_is_not_removed(self):
        self.install_adb()
        custom = self.app / "mine" / "adb.exe"
        write_executable(custom)
        write_executable(custom.with_name("fastboot.exe"))
        self.run_json("config", "set", "tools.adb", str(custom))
        self.assertEqual(self.remove("adb")[1]["reason"], "recheck")
        self.assertTrue(custom.exists() and self.target.exists())


class CommandTest(InstallTest):
    def test_items(self):
        for argv, name in (
            ((), "items"),
            (("unsin",), "unsin"),
            (("java",), "java"),
            # v0.29까지 있던 항목.
            (("dotnet",), "dotnet"),
            (("adb", "adb"), "adb"),
        ):
            for command in (("dependencies", "install", "--yes"), ("plan", "dependencies", "remove")):
                result = self.run_json(*command, *argv)
                self.assertEqual((result["exitCode"], result["reason"]), (5, "invalid-args"))
                self.assertEqual(result["args"]["name"], name)
        self.assertEqual(self.record_ids(), [])

    def test_order_and_plan(self):
        self.add_platform_tools()
        result = self.run_json("dependencies", "install", "adb", "driver")
        self.assertEqual((result["exitCode"], result["reason"]), (3, "confirm-needed"))
        plan = result["data"]["plan"]
        self.assertEqual(
            [command.split()[0] for command in plan["commands"]],
            ["pnputil"] * len(drivers.DRIVERS) + ["copy"],
        )
        self.assertFalse(plan["needsReboot"])
        _, result = self.install("adb", "driver")
        self.assertEqual([item["id"] for item in result["items"]], ["driver", "adb"])
        # 앞의 항목은 설치 파일이 없다.
        self.assertEqual((result["exitCode"], result["reason"]), (2, "missing"))

    def test_locked(self):
        folder = elevation.AppFolder(self.app)
        with locks.hold(folder, locks.DEPENDENCIES, "other"), self.assertRaises(EngineError):
            with locks.hold(folder, locks.DEPENDENCIES, "again"):
                pass
        with locks.hold(folder, locks.DEPENDENCIES, "other"):
            self.assertEqual(self.install("adb")[1]["reason"], "locked")

    def test_cancel_before_the_first_item(self):
        self.install_adb()

        def cancel():
            self.cancel()
            return "Android Debug Bridge version 1.0.41\n"

        self.tools.answers["adb version"] = cancel
        _, result = self.remove("adb")
        self.assertEqual((result["exitCode"], self.states(result)), (4, {"adb": ("skipped", None)}))
        self.assertTrue((self.app / "data" / "tools" / "platform-tools").exists())

    def test_terminal(self):
        self.add_platform_tools()
        code, text = self.run_text("dependencies", "install", "adb", "--yes")
        self.assertEqual(code, 0)
        self.assertIn("ADB (Android Debug Bridge)", text)
        self.use_drivers("a.inf")
        self.run_text("dependencies", "install", "driver", "--yes")
        self.assertIn("UAC", self.stderr)


class WindowsTest(unittest.TestCase):
    """이 PC에서 바꾸지 않고 확인할 수 있는 Windows 기능."""

    def test_shell_execute(self):
        # 권한 상승 없이 같은 함수로 실행한다.
        with mock.patch.object(winapi, "_RUN_AS_ADMIN", "open"):
            handle = winapi.run_as_admin(
                sys.executable, ["-I", "-c", "import sys; sys.exit(len(sys.argv[1]))", 'a "b" c'], str(ENGINE)
            )
            self.addCleanup(winapi.close_handle, handle)
            self.assertGreater(winapi.process_id(handle), 0)
            self.assertEqual(winapi.exit_code(handle, 20), 7)
            with self.assertRaises(OSError):
                winapi.run_as_admin(str(ENGINE / "missing.exe"), [], str(ENGINE))

    def test_registered_drivers(self):
        self.assertIsNone(winapi.driver_store_path(str(drivers._inf_folder() / "oem99999.inf")))
        self.assertEqual(drivers.registered(drivers.Driver("a.inf", "0" * 64)), set())


if __name__ == "__main__":
    unittest.main()
