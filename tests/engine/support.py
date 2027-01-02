"""
엔진 시험의 공통 도구. 실제 adb, fastboot, 네트워크와 앱 폴더를 쓰지 않는다.

시리얼은 설계서의 예시 기기(QV71••••A2, HQ63••••K9)에 맞춰 만든 값이다.
"""

from __future__ import annotations

import contextlib
import ctypes
import hashlib
import io
import json
import os
import re
import secrets
import shutil
import socket
import struct
import subprocess
import sys
import tarfile
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest import mock

REPOSITORY = Path(__file__).resolve().parents[2]
ENGINE = REPOSITORY / "src" / "engine"
sys.path.insert(0, str(ENGINE))
sys.dont_write_bytecode = True

from sonyvolte import backup, cli, drivers, jobs, patches, process, usbdriver, winapi  # noqa: E402

SERIAL = "QV71TEST00A2"
OTHER_SERIAL = "HQ63TEST00K9"
CACHE_COMMIT = "a" * 40
CACHE_INFO = '{\n\tsource: "https://example.com/1 + version: test"\n\tversion: "261111-0655"\n}'

GETPROP = """[ro.boot.flash.locked]: [1]
[ro.build.display.id]: [69.1.A.2.78 release-keys]
[ro.build.version.security_patch]: [2026-10-01]
[ro.product.model]: [XQ-EC72]
[sys.oem_unlock_allowed]: [0]
"""


def adb_devices(*rows: tuple[str, str] | tuple[str, str, int]) -> str:
    """adb devices -l의 출력. 행은 (시리얼, 상태, 연결 번호)다."""
    lines = [f"{row[0]:<22} {row[1]} transport_id:{row[2] if len(row) > 2 else 1}" for row in rows]
    return "\n".join(["List of devices attached", *lines, "", ""])


class FakeTools:
    """외부 도구 대신 예시 출력을 돌려준다. 목록을 주면 부를 때마다 다음 값을 쓰고 마지막 값을 되풀이한다."""

    def __init__(self):
        self.answers: dict[str, object] = {
            "adb version": "Android Debug Bridge version 1.0.41\nVersion 35.0.2-12147458\n",
            "adb devices -l": adb_devices(),
            "fastboot devices": "",
        }
        # Bootloader 기기의 모델과 부팅 슬롯. 모르는 변수라고 답하는 기기로 둔다.
        for serial in (SERIAL, OTHER_SERIAL):
            answer = process.Completed(1, "", "FAILED (remote: 'unknown variable')\n")
            for name in ("product", "current-slot"):
                self.answers[f"fastboot -s {serial} getvar {name}"] = answer
        self.calls: list[str] = []

    def run(self, executable: Path, arguments, timeout: float | None) -> process.Completed:
        call = " ".join([executable.stem, *arguments])
        self.calls.append(call)
        answer = self.answers[call]
        if isinstance(answer, list):
            answer = answer.pop(0) if len(answer) > 1 else answer[0]
        if callable(answer):
            answer = answer()
        if isinstance(answer, Exception):
            raise answer
        return answer if isinstance(answer, process.Completed) else process.Completed(0, answer, "")


def stream_from(tools: FakeTools):
    """process.stream 대신 쓴다. 출력을 줄마다 넘기고 취소는 도구를 부르기 전과 뒤에 확인한다."""

    def stream(control, executable, arguments, on_output, idle_timeout, *, can_cancel=False, **activity):
        if can_cancel:
            control.check()
        completed = tools.run(executable, arguments, idle_timeout)
        for line in (completed.stdout + completed.stderr).splitlines():
            on_output(line)
        if can_cancel:
            control.check()
        return completed

    return stream


def capture_from(tools: FakeTools):
    """process.capture 대신 쓴다. 예시 출력을 파일 내용으로 넘긴다."""

    def capture(control, executable, arguments, sink, timeout):
        control.check()
        completed = tools.run(executable, arguments, timeout)
        content = completed.stdout.encode("latin-1")
        for start in range(0, len(content), 1000):
            sink(content[start : start + 1000])
        control.check()
        return process.Completed(completed.exit_code, "", completed.stderr)

    return capture


def failed(stderr: str = "error", code: int = 1) -> process.Completed:
    return process.Completed(code, "", stderr)


def write_executable(path: Path) -> None:
    """실행할 수는 없지만 PE 머리글이 맞는 파일."""
    path.parent.mkdir(parents=True, exist_ok=True)
    header = bytearray(68)
    header[:2] = b"MZ"
    struct.pack_into("<I", header, 0x3C, 64)
    header[64:68] = b"PE\0\0"
    path.write_bytes(header)


def write_apk(path: Path, package: str = "com.topjohnwu.magisk", name: str = "30.7", code: int = 30700) -> None:
    """바이너리 AndroidManifest.xml만 든 APK."""
    strings = ["versionCode", "versionName", "package", "manifest", name, package]
    data, offsets = b"", []
    for text in strings:
        offsets.append(len(data))
        data += struct.pack("<H", len(text)) + text.encode("utf-16-le") + b"\0\0"
    data += b"\0" * (-len(data) % 4)
    start = 28 + 4 * len(strings)
    pool = struct.pack("<HHIIIIII", 1, 28, start + len(data), len(strings), 0, 0, start, 0)
    pool += struct.pack(f"<{len(strings)}I", *offsets) + data
    resources = struct.pack("<HHI2I", 0x180, 8, 16, 0x0101021B, 0x0101021C)
    none = 0xFFFFFFFF
    attributes = struct.pack("<IIIHBBI", none, 0, none, 8, 0, 0x10, code)
    attributes += struct.pack("<IIIHBBI", none, 1, 4, 8, 0, 3, 4) + struct.pack("<IIIHBBI", none, 2, 5, 8, 0, 3, 5)
    element = struct.pack("<HHIIIIIHHHHHH", 0x102, 16, 36 + len(attributes), 1, none, none, 3, 20, 20, 3, 0, 0, 0)
    body = pool + resources + element + attributes
    path.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("AndroidManifest.xml", struct.pack("<HHI", 3, 8, 8 + len(body)) + body)


def write_sin(path: Path, *parts: bytes) -> None:
    """이미지 조각과 서명이 든 .sin 파일."""
    entries = {"image.cms": b"signature"} | {f"image.{number:03}": part for number, part in enumerate(parts)}
    path.write_bytes(pack_tar(entries.items()))


def pack_tar(entries) -> bytes:
    content = io.BytesIO()
    with tarfile.open(fileobj=content, mode="w", format=tarfile.USTAR_FORMAT) as archive:
        for name, data in entries:
            info = tarfile.TarInfo(name)
            info.size = len(data)
            archive.addfile(info, io.BytesIO(data))
    return content.getvalue()


def write_newflasher(path: Path, content: bytes = b"MZ newflasher") -> None:
    """내려받은 newflasher zip. 다른 운영체제용 파일도 들어 있다."""
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("newflasher.x64", b"ELF")
        archive.writestr("newflasher.exe", content)


def damage_apk(path: Path) -> None:
    """압축한 내용만 깨뜨린다. ZIP의 목록은 그대로라 열리기는 한다."""
    content = bytearray(path.read_bytes())
    start = 30 + len("AndroidManifest.xml")
    content[start : start + 40] = b"\xff" * 40
    path.write_bytes(content)


@contextlib.contextmanager
def exclusive(path: Path):
    """백신이나 백업 프로그램처럼 다른 프로세스가 열지 못하게 파일을 붙잡는다."""
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.CreateFileW.restype = ctypes.c_void_p
    handle = kernel32.CreateFileW(str(path), 0x80000000, 0, None, 3, 0, None)
    if handle == ctypes.c_void_p(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        yield
    finally:
        kernel32.CloseHandle(ctypes.c_void_p(handle))


def access(path: Path) -> list[str]:
    """폴더에 준 권한. 물려받은 표시 (I)는 Windows와 계정에 따라 없을 수 있어 뺀다."""
    shown = subprocess.run(["icacls", str(path)], capture_output=True, check=True).stdout.decode("oem", "replace")
    found = re.findall(r"[^\r\n]+:\(\S+", shown.replace(str(path), "", 1))
    return sorted(entry.strip().replace("(I)", "") for entry in found)


def ordinary_access(parent: Path) -> list[str]:
    """parent에 그냥 만든 폴더의 권한. 이와 다르면 같은 앱 폴더를 쓰는 다른 계정이 읽지 못할 수 있다."""
    folder = parent / f"ordinary-{secrets.token_hex(4)}"
    folder.mkdir()
    try:
        return access(folder)
    finally:
        folder.rmdir()


def local_address(host, *rest, find=socket.getaddrinfo, **options):
    """이 PC의 임시 서버만 찾는다."""
    if host not in ("127.0.0.1", "localhost"):
        raise AssertionError("외부 네트워크에 연결하려고 했다.")
    return find(host, *rest, **options)


class EngineTest(unittest.TestCase):
    """임시 앱 폴더에서 명령을 실행한다."""

    def setUp(self):
        # mkdtemp의 폴더는 만든 사용자만 쓸 수 있어 실제 앱 폴더와 권한이 다르다.
        self.app = Path(tempfile.gettempdir()) / f"sonyvolte-{secrets.token_hex(4)}"
        self.app.mkdir()
        self.addCleanup(shutil.rmtree, self.app, ignore_errors=True)
        shutil.copytree(REPOSITORY / "src" / "lang", self.app / "lang")
        shutil.copy(REPOSITORY / "src" / "defaults.json", self.app)
        self.tools = FakeTools()
        self.cancel = lambda: None
        self.stderr = ""
        self.ports: list[winapi.SerialPort] = []
        # 드라이버가 없는 기기.
        self.driverless: list[usbdriver.UsbDevice] = []

        def run(runner, executable, arguments, timeout):
            runner._control.check()
            return self.tools.run(executable, arguments, timeout)

        for patch in (
            mock.patch.dict(os.environ, {"SONYVOLTE_APP_DIR": str(self.app)}),
            mock.patch.object(process.Runner, "run", run),
            mock.patch.object(jobs, "stream", stream_from(self.tools)),
            mock.patch.object(backup, "capture", capture_from(self.tools)),
            mock.patch.object(cli.standard_input, "listen", self._listen),
            mock.patch.object(cli.signal, "signal"),
            mock.patch.object(cli.winapi, "ui_languages", lambda: ["ko-KR"]),
            # 이 PC에 연결된 포트와 기기를 보지 않는다.
            mock.patch.object(winapi, "serial_ports", lambda: list(self.ports)),
            mock.patch.object(usbdriver, "find_missing", lambda: list(self.driverless)),
            # 이 PC에 등록된 드라이버를 보지 않는다.
            mock.patch.object(drivers, "_inf_folder", lambda: self.app / "Windows" / "INF"),
            # 외부 네트워크에 연결하지 않는다.
            mock.patch.object(socket, "getaddrinfo", local_address),
        ):
            patch.start()
            self.addCleanup(patch.stop)

    def _listen(self, inbox):
        self.inbox = inbox
        self.cancel = lambda: inbox.receive({"type": "cancel"})

    def install_adb(self) -> Path:
        folder = self.app / "data" / "tools" / "platform-tools"
        write_executable(folder / "adb.exe")
        write_executable(folder / "fastboot.exe")
        return folder / "adb.exe"

    def run_text(self, *argv: str) -> tuple[int, str]:
        """종료 코드와 표준 출력. 표준 오류는 self.stderr에 둔다."""
        stdout, stderr = (io.TextIOWrapper(io.BytesIO(), encoding="utf-8") for _ in range(2))
        with mock.patch.object(sys, "stdout", stdout), mock.patch.object(sys, "stderr", stderr):
            code = cli.main(list(argv))
        self.stderr = stderr.buffer.getvalue().decode("utf-8")
        return code, stdout.buffer.getvalue().decode("utf-8")

    def run_json(self, *argv: str) -> dict:
        """--json 결과. 한 줄에 객체 하나이고 종료 코드가 같은지도 본다."""
        code, text = self.run_text(*argv, "--json")
        self.assertEqual(text.count("\n"), 1, text)
        result = json.loads(text)
        self.check_result(result, code)
        return result

    def run_events(self, *argv: str) -> tuple[list[dict], dict]:
        """--events의 이벤트와 마지막 결과."""
        code, text = self.run_text(*argv, "--events")
        events = [json.loads(line) for line in text.splitlines()]
        self.assertEqual([event["type"] for event in events].count("result"), 1)
        self.assertEqual(events[-1]["type"], "result")
        self.check_result(events[-1], code)
        return events[:-1], events[-1]

    def check_result(self, result: dict, code: int) -> None:
        self.assertEqual(
            list(result),
            ["type", "time", "command", "exitCode", "status", "reason", "args", "items"]
            + ["cancelRequested", "historyId", "warnings", "data"],
        )
        self.assertEqual(result["exitCode"], code)
        statuses = ["done", "failed", "partial", "action-needed", "cancelled", "input-error"]
        self.assertEqual(result["status"], statuses[code])
        self.assertTrue(result["time"].endswith("Z"))

    def read_settings(self) -> dict:
        return json.loads((self.app / "data" / "settings.json").read_text(encoding="utf-8"))

    def read_record(self, record_id: str) -> dict:
        return json.loads((self.app / "data" / "history" / f"{record_id}.json").read_text(encoding="utf-8"))

    def record_ids(self) -> list[str]:
        return sorted(path.stem for path in (self.app / "data" / "history").glob("*.json"))

    def read_log(self) -> str:
        return "".join(path.read_text(encoding="utf-8") for path in (self.app / "data" / "logs").glob("*.log"))


class CacheTest(EngineTest):
    """받아 둔 EFS 프로필이 있는 앱 폴더."""

    def setUp(self):
        super().setUp()
        self.cache = self.app / "data" / "cache" / "patches"
        self.files = {patches.GLOBAL_BANDSET: b"global", "info.json": CACHE_INFO.encode()}
        for carrier in patches.CARRIERS:
            for sim in patches.SIMS:
                self.files[patches.bandset_path(carrier, sim)] = b"global"
        self.files[patches.bandset_path("KT", 2)] = b"kt"

    def write_cache(self, tag="261111-1425", version="261111-0655"):
        for path, content in self.files.items():
            target = self.cache / CACHE_COMMIT / "files" / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(content)
        self.manifest = {
            "formatVersion": 1,
            "repository": "hellojo011/Xperia_KR_EFS_REPO",
            "commit": CACHE_COMMIT,
            "commitTime": "2026-11-11T04:48:27Z",
            "infoVersion": version,
            "files": [
                {"path": path, "size": len(content), "sha256": hashlib.sha256(content).hexdigest()}
                for path, content in self.files.items()
            ],
        }
        self.write(f"{CACHE_COMMIT}/manifest.json", self.manifest)
        current = {"formatVersion": 1, "tag": tag, "commit": CACHE_COMMIT, "updatedAt": "2026-12-24T00:00:00Z"}
        self.write("current.json", current)

    def write(self, name, content):
        text = content if isinstance(content, str) else json.dumps(content)
        (self.cache / name).write_text(text, encoding="utf-8")
