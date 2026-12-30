"""
관리자 권한이 필요한 명령을 대신 실행하는 보조 프로세스(gui-planning '사용자 조작과 표준 입력'의 admin-consent).

엔진은 UAC 승인을 한 번 받아 자신을 보조 프로세스로 한 번 더 실행하고 파이프로 작업을 보낸다. 보조 프로세스는
명령줄을 받지 않는다. 아래에 정해 둔 작업만 하고 실행할 파일과 인수는 스스로 정한다. 작업을 보내지 않고 연결을
끊으면 아무것도 하지 않고 끝난다.
"""

from __future__ import annotations

import hashlib
import json
import os
import re
import secrets
import signal
import sys
import time
from collections.abc import Callable, Iterator, Sequence
from contextlib import contextmanager, suppress
from pathlib import Path

from . import drivers, usbdriver, winapi
from .contract import EngineError
from .control import Control, TimedOut
from .jobs import Job
from .paths import DEV_APP_FOLDER_VARIABLE, AppFolder, find_app_folder
from .process import ToolTimeout, stream

# 엔진을 보조 프로세스로 실행하는 숨은 인수.
ARGUMENT = "--elevated-helper"
CONSENT = "admin-consent"

INSTALL_DRIVER = "install-driver"
REMOVE_DRIVER = "remove-driver"
CONNECT_DRIVER = "connect-driver"

_IDLE_TIMEOUT = 600.0
# 승인한 뒤 보조 프로세스가 연결하기까지. 백신이 처음 보는 실행 파일을 검사하면 오래 걸릴 수 있다.
_CONNECT_TIMEOUT = 60.0
_MAX_TASK = 4096
_PIPE_NAME = re.compile(r"sonyvolte-[0-9a-f]{32}")
# pnputil의 일을 대신 하는 Windows의 프로세스. pnputil의 하위 프로세스가 아니다.
_INSTALL_SERVICES = ("drvinst.exe",)


class InstallerMissing(Exception):
    """설치 파일이 없거나 배포한 파일과 다르다."""


class HelperError(Exception):
    """보조 프로세스를 쓸 수 없다."""

    def __init__(self, code: int | None = None):
        super().__init__(code)
        self.code = code


class Refused(HelperError):
    """사용자가 UAC 창에서 거부했거나 정한 시간 안에 승인하지 않았다."""


class HelperLost(HelperError):
    """작업을 맡긴 보조 프로세스가 결과를 알리지 않고 끝났다. 어디까지 했는지 알 수 없다."""


class Helper:
    """엔진 쪽. 처음 필요할 때 한 번만 승인을 받고, 거부하면 다시 묻지 않는다."""

    def __init__(
        self,
        job: Job,
        *,
        guide: str = "deps.install.uac",
        consent_limit: float | None = None,
        is_abandoned: Callable[[], bool] = lambda: False,
    ):
        """
        guide는 승인을 기다리는 동안 터미널에 보일 문구다. consent_limit초 안에 승인하지 않으면 거부로 보고,
        is_abandoned가 참이 되면 취소로 본다.
        """
        self._job = job
        self._guide = guide
        self._consent_limit = consent_limit
        self._is_abandoned = is_abandoned
        self._process: int | None = None
        self._connection = None
        self._problem: HelperError | None = None

    def __enter__(self) -> Helper:
        return self

    def __exit__(self, *_: object) -> None:
        if self._connection:
            self._connection.close()
        if self._process:
            winapi.close_handle(self._process)

    def run(self, shown: str, task: str, **details: str) -> int:
        """작업 하나를 맡기고 실행한 명령의 종료 코드를 돌려준다. shown은 보여 주는 명령어다."""
        self.start()
        self._job.command(shown)
        limit = self._job.idle_limit(_IDLE_TIMEOUT)
        answer = self._ask({"task": task, "idleTimeout": limit, **details})
        if answer.get("problem") == "timeout":
            self._job.timeout_verdict(limit)
            raise ToolTimeout
        if "exitCode" not in answer:
            raise InstallerMissing
        return answer["exitCode"]

    def start(self) -> None:
        """승인을 받아 보조 프로세스를 준비한다. 이미 준비했으면 아무것도 하지 않는다."""
        if self._problem:
            raise self._problem
        if not self._connection:
            try:
                self._connection = self._start()
            except HelperError as error:
                self._problem = error
                raise

    def connect_driver(self, serial: str, mode: str, limit: float) -> usbdriver.Result:
        """
        드라이버가 없는 기기에 Windows의 드라이버를 연결한다. limit초를 넘기면 ToolTimeout이고, 하던 연결은 보조
        프로세스가 마저 하고 끝난다.
        """
        self.start()
        answer = self._ask({"task": CONNECT_DRIVER, "serial": serial, "mode": mode}, limit)
        if "code" in answer:
            raise HelperError(answer["code"])
        return usbdriver.Result(answer["deviceProblem"], answer["needsReboot"])

    def _start(self):
        """승인을 받아 보조 프로세스를 띄우고 연결한다. 기다리는 동안 취소하면 Cancelled다."""
        control = self._job.context.control.limited(None, self._is_abandoned)
        name = f"sonyvolte-{secrets.token_hex(16)}"
        try:
            pipe = winapi.create_pipe(name)
        except OSError as error:
            raise HelperError(error.winerror) from error
        # 여기서 끝나면 파이프가 닫힌다. 그 뒤에 승인해도 보조 프로세스는 연결하지 못해 그냥 끝난다.
        connection, waiting = _connect(pipe), winapi.wait_for_client(pipe)
        try:
            self._ask_consent()
            try:
                self._process = control.limited(self._consent_limit, self._is_abandoned).run_blocking(
                    lambda: winapi.run_as_admin(*_launch(self._job.context.folder, name))
                )
            except TimedOut:
                raise Refused from None
            until = time.monotonic() + _CONNECT_TIMEOUT
            while not winapi.is_connected(waiting, 0.05):
                control.check()
                code = winapi.exit_code(self._process, 0)
                if code is not None or time.monotonic() >= until:
                    raise HelperError(code)
            if winapi.pipe_client(pipe) != winapi.process_id(self._process):
                raise HelperError
            control.check()
            return connection
        except BaseException as error:
            waiting.cancel()
            connection.close()
            if isinstance(error, OSError):
                refused = error.winerror == winapi.ERROR_CANCELLED
                raise (Refused if refused else HelperError)(error.winerror) from error
            raise

    def _ask_consent(self) -> None:
        if winapi.is_admin():
            # 이미 관리자 권한이면 UAC 창이 나오지 않는다.
            return
        context = self._job.context
        self._job.action(CONSENT)
        if context.output.is_human:
            context.output.notice(context.strings(self._guide))

    def _ask(self, task: dict, limit: float | None = None) -> dict:
        connection = self._connection
        until = None if limit is None else time.monotonic() + limit
        try:
            connection.send_bytes(json.dumps(task).encode())
            while True:
                # 나눠 기다려야 그동안에도 Ctrl+C를 받는다.
                while not connection.poll(0.1):
                    if until is not None and time.monotonic() >= until:
                        raise ToolTimeout
                answer = json.loads(connection.recv_bytes())
                if "output" not in answer:
                    return answer
                self._job.output(answer["output"])
        except (EOFError, OSError):
            code = winapi.exit_code(self._process, 1.0)
            self._problem = HelperError(code)
            raise HelperLost(code) from None


def _launch(folder: AppFolder, name: str) -> tuple[str, list[str], str]:
    """보조 프로세스의 실행 파일, 인수와 작업 폴더."""
    if getattr(sys, "frozen", False):
        return sys.executable, [ARGUMENT, name], str(Path(sys.executable).parent)
    # 관리자 권한으로 띄운 프로세스는 이 프로세스의 환경 변수를 물려받지 않는다. 가상 환경의 python.exe는 진짜
    # Python을 하위 프로세스로 띄우므로 연결한 프로세스를 확인할 수 없어 쓰지 않는다.
    python = getattr(sys, "_base_executable", sys.executable)
    engine = str(Path(__file__).resolve().parents[1])
    script = (
        f"import os, sys; os.environ[{DEV_APP_FOLDER_VARIABLE!r}] = {str(folder.root)!r}; "
        f"sys.path.insert(0, {engine!r}); from sonyvolte.cli import run; run()"
    )
    return python, ["-B", "-P", "-c", script, ARGUMENT, name], str(Path(python).parent)


def serve(arguments: Sequence[str]) -> int:
    """보조 프로세스의 본체. 연결이 끊기면 하던 설치만 마치고 끝난다."""
    if len(arguments) != 1 or not _PIPE_NAME.fullmatch(arguments[0]):
        return 1
    try:
        connection = _connect(winapi.open_pipe(arguments[0]))
    except OSError:
        # 승인하기 전에 취소했거나 엔진이 끝났다.
        return 1

    def send(answer: dict) -> None:
        # 엔진이 먼저 끝나도 실행 중인 설치 프로그램은 끊지 않는다.
        with suppress(OSError):
            connection.send_bytes(json.dumps(answer).encode())

    while True:
        try:
            task = json.loads(connection.recv_bytes(_MAX_TASK))
        except (EOFError, OSError):
            return 0
        send(_perform(task, lambda line: send({"output": line})))


def _perform(task: dict, on_output: Callable[[str], None]) -> dict:
    if task["task"] == CONNECT_DRIVER:
        return _connect_driver(task)
    installers = _InstallerProcesses()
    try:
        with _command(task) as (executable, arguments):
            completed = stream(
                Control(),
                executable,
                arguments,
                on_output,
                task["idleTimeout"],
                cwd=Path(winapi.system_folder()),
                activity=installers.activity,
            )
    except ToolTimeout:
        installers.stop()
        return {"problem": "timeout"}
    except InstallerMissing:
        return {"problem": "missing"}
    except EngineError as error:
        # 실행 파일이 있는데 Windows가 실행하지 못했다.
        return {"exitCode": error.details.get("code") or 1}
    return {"exitCode": completed.exit_code}


def _connect_driver(task: dict) -> dict:
    """대상과 드라이버는 usbdriver가 스스로 다시 확인한다. 엔진에서 받는 것은 어느 기기인지뿐이다."""
    try:
        result = usbdriver.connect(str(task["serial"]), str(task["mode"]))
    except OSError as error:
        return {"code": (error.winerror or 0) & 0xFFFFFFFF}
    return {"deviceProblem": result.problem, "needsReboot": result.needs_reboot}


@contextmanager
def _command(task: dict) -> Iterator[tuple[Path, Sequence[str]]]:
    """작업에 정해 둔 실행 파일과 인수. 설치 파일은 끝날 때까지 다른 프로세스가 바꾸지 못하게 붙잡는다."""
    installers = find_app_folder().installers
    pnputil = Path(winapi.system_folder()) / "pnputil.exe"
    name = task["task"]
    if name == INSTALL_DRIVER:
        driver = next(driver for driver in drivers.DRIVERS if driver.path == task["path"])
        with _verified(driver.source(installers), driver.sha256) as path:
            yield pnputil, ("/add-driver", str(path), "/install")
    elif name == REMOVE_DRIVER:
        entry = {"inf": task["inf"], "originalInf": task["originalInf"]}
        if not drivers.is_unchanged(entry):
            raise ValueError("unknown driver")
        yield pnputil, ("/delete-driver", entry["inf"], "/uninstall")
    else:
        raise ValueError("unknown task")


@contextmanager
def _verified(path: Path, sha256: str) -> Iterator[Path]:
    try:
        file, actual = winapi.open_unchanging(str(path))
    except OSError as error:
        raise InstallerMissing from error
    with file:
        if hashlib.file_digest(file, "sha256").hexdigest() != sha256:
            raise InstallerMissing
        yield Path(actual)


class _InstallerProcesses:
    """보조 프로세스가 띄운 설치 명령. 그 명령이 다시 띄운 하위 프로세스까지 본다."""

    def __init__(self) -> None:
        self._me = os.getpid()
        # PID와 시작한 시각. PID는 다시 쓰이므로 함께 비교한다.
        self._running = {self._me: winapi.process_start_id(self._me) or "0"}
        self._activity: list[tuple[int, int]] = []
        self._next_look = 0.0

    def activity(self) -> list[tuple[int, int]]:
        """설치 프로세스의 변화(프로세스마다 쓴 CPU 시간). 아무것도 출력하지 않는 설치가 멈췄는지 판단한다."""
        if time.monotonic() >= self._next_look:
            self._next_look = time.monotonic() + 0.5
            processes = winapi.processes()
            self._find_children(processes)
            services = {pid for pid, _, name in processes if name.lower() in _INSTALL_SERVICES}
            watched = (self._running.keys() | services) - {self._me}
            self._activity = [(pid, winapi.cpu_time(pid)) for pid in sorted(watched)]
        return self._activity

    def stop(self) -> None:
        """남은 설치 프로그램을 끝낸다. 처음에 띄운 프로세스는 이미 끝냈다."""
        for pid, started in self._running.items():
            if pid != self._me and winapi.process_start_id(pid) == started:
                with suppress(OSError):
                    os.kill(pid, signal.SIGTERM)

    def _find_children(self, processes: list[tuple[int, int, str]]) -> None:
        # 부모가 먼저 끝난 하위 프로세스도 계속 본다.
        running = {pid: started for pid, started in self._running.items() if winapi.process_start_id(pid) == started}
        while True:
            children = {
                pid: started
                for pid, parent, _ in processes
                if pid not in running
                and parent in running
                and (started := winapi.process_start_id(pid))
                and int(started) >= int(running[parent])
            }
            if not children:
                break
            running |= children
        self._running = running


def _connect(handle: int):
    # 이 모듈은 불러오는 데 오래 걸려(소켓 등) 필요할 때만 부른다.
    from multiprocessing.connection import PipeConnection

    return PipeConnection(handle)
