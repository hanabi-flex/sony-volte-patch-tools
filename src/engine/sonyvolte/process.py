"""외부 도구 실행(docs/gui-planning.md '외부 도구 실행'). 전체 경로와 인수 목록으로 직접 실행한다."""

from __future__ import annotations

import os
import queue
import subprocess
import threading
import time
from collections.abc import Callable, Sequence
from dataclasses import dataclass
from functools import partial
from pathlib import Path

from . import winapi
from .contract import EngineError
from .control import Control

# adb가 띄운 서버가 출력 핸들을 물려받아도 이만큼만 기다리고 넘어간다.
_DRAIN_SECONDS = 1.0
_MAX_OUTPUT = 4 * 1024 * 1024


class ToolTimeout(Exception):
    """외부 도구가 정한 시간 안에 끝나지 않아 멈췄다. output은 그때까지의 출력이다."""

    def __init__(self, output: str = ""):
        super().__init__()
        self.output = output


@dataclass(frozen=True)
class Completed:
    exit_code: int
    stdout: str
    stderr: str


class Runner:
    def __init__(self, control: Control):
        self._control = control

    def run(self, executable: Path, arguments: Sequence[str], timeout: float) -> Completed:
        self._control.check()
        process = _start(executable, arguments, subprocess.PIPE)
        captures = [_Capture(process.stdout), _Capture(process.stderr)]
        until = time.monotonic() + timeout
        try:
            while process.poll() is None:
                if time.monotonic() >= until:
                    raise ToolTimeout
                self._control.wait(0.02)
        except BaseException:
            # 실행한 도구만 끝낸다. 그 도구가 띄운 adb 서버는 다른 프로그램도 쓰므로 남겨 둔다.
            process.kill()
            process.wait()
            raise
        finally:
            drain_until = time.monotonic() + _DRAIN_SECONDS
            stdout, stderr = (capture.text(drain_until) for capture in captures)
        return Completed(process.returncode, stdout, stderr)


def capture(
    control: Control, executable: Path, arguments: Sequence[str], sink: Callable[[bytes], object], timeout: float
) -> Completed:
    """
    도구가 표준 출력으로 보내는 파일 내용을 읽는 대로 sink에 넘긴다. 결과의 stdout은 비어 있다. 취소되거나 timeout을
    넘기거나 sink가 실패하면 도구를 끝낸다.
    """
    control.check()
    process = _start(executable, arguments, subprocess.PIPE)
    errors = _Capture(process.stderr)
    chunks: queue.SimpleQueue[bytes | None] = queue.SimpleQueue()
    threading.Thread(target=_pump, args=(process.stdout, chunks), daemon=True).start()
    until = time.monotonic() + timeout
    is_open = True
    try:
        while is_open or process.poll() is None:
            control.check()
            if time.monotonic() >= until:
                raise ToolTimeout
            if not is_open:
                control.wait(0.02)
                continue
            try:
                chunk = chunks.get(timeout=0.05)
            except queue.Empty:
                continue
            if chunk is None:
                is_open = False
            else:
                sink(chunk)
    except BaseException:
        process.kill()
        process.wait()
        raise
    return Completed(process.returncode, "", errors.text(time.monotonic() + _DRAIN_SECONDS))


def stream(
    control: Control,
    executable: Path,
    arguments: Sequence[str],
    on_output: Callable[[str], None],
    idle_timeout: float | None,
    *,
    can_cancel: bool = False,
    cwd: Path | None = None,
    activity: Callable[[], object] | None = None,
    counts_io: bool = False,
) -> Completed:
    """
    오래 걸리는 도구를 실행하며 출력한 줄을 바로 on_output에 넘긴다. 표준 오류도 출력 순서대로 함께 넘긴다.
    출력과 activity가 돌려주는 값이 idle_timeout 동안 그대로이면 도구를 끝내고 ToolTimeout을 낸다. 기록하는 도구는
    도중에 멈추면 안 되므로 can_cancel일 때만 취소와 명령의 제한 시간을 따른다. counts_io이면 도구가 읽고 쓴 양도 본다.
    adb는 터미널이 아니면 파일을 보내는 동안 진행률을 출력하지 않는다.
    """
    if can_cancel:
        control.check()
    process = _start(executable, arguments, subprocess.STDOUT, cwd)
    if counts_io:
        activity = partial(winapi.transferred, int(process._handle))
    chunks: queue.SimpleQueue[bytes | None] = queue.SimpleQueue()
    threading.Thread(target=_pump, args=(process.stdout, chunks), daemon=True).start()
    lines = _Lines(on_output)
    last_change, last_activity = time.monotonic(), activity() if activity else None

    def check(has_output: bool = False) -> None:
        nonlocal last_change, last_activity
        if can_cancel:
            control.check()
        current = activity() if activity else None
        if has_output or current != last_activity:
            last_change, last_activity = time.monotonic(), current
        elif idle_timeout is not None and time.monotonic() - last_change >= idle_timeout:
            raise ToolTimeout("\n".join(lines.kept))

    try:
        while True:
            try:
                chunk = chunks.get(timeout=0.05)
            except queue.Empty:
                chunk = b""
            if chunk is None:
                break
            if chunk:
                lines.add(chunk)
            if process.poll() is not None:
                _drain(chunks, lines)
                break
            check(has_output=bool(chunk))
        # 출력만 먼저 닫고 계속 실행하는 도구도 있다.
        while process.poll() is None:
            check()
            time.sleep(0.02)
    except BaseException:
        process.kill()
        process.wait()
        raise
    finally:
        lines.finish()
    return Completed(process.returncode, "\n".join(lines.kept), "")


def _start(executable: Path, arguments: Sequence[str], stderr: int, cwd: Path | None = None) -> subprocess.Popen:
    try:
        return subprocess.Popen(
            [str(executable), *arguments],
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=stderr,
            bufsize=0,
            # 남는 프로세스(adb 서버)가 사용자의 작업 폴더를 붙잡지 않게 도구의 폴더에서 실행한다.
            cwd=str(cwd or executable.parent),
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
    except (FileNotFoundError, NotADirectoryError):
        raise EngineError("tool-missing", {"name": executable.name}) from None
    except OSError as error:
        raise EngineError("command-failed", {"command": executable.name, "code": error.winerror}) from error


def _pump(pipe, chunks: queue.SimpleQueue) -> None:
    try:
        while chunk := os.read(pipe.fileno(), 65536):
            chunks.put(chunk)
        pipe.close()
    except (OSError, ValueError):
        pass
    chunks.put(None)


def _drain(chunks: queue.SimpleQueue, lines: _Lines) -> None:
    """끝난 도구가 남긴 출력을 읽는다. 도구가 띄운 다른 프로세스가 출력 핸들을 닫지 않아도 넘어간다."""
    until = time.monotonic() + _DRAIN_SECONDS
    while True:
        try:
            chunk = chunks.get(timeout=max(0.0, until - time.monotonic()))
        except queue.Empty:
            return
        if chunk is None:
            return
        lines.add(chunk)


class _Lines:
    """읽은 바이트를 줄로 나눈다. 진행률처럼 같은 줄을 고쳐 쓰는 출력(\\r)도 줄로 본다."""

    def __init__(self, on_line: Callable[[str], None]):
        self.kept: list[str] = []
        self._size = 0
        self._pending = b""
        self._on_line = on_line

    def add(self, chunk: bytes) -> None:
        *lines, self._pending = (self._pending + chunk).replace(b"\r", b"\n").split(b"\n")
        for line in lines:
            self._send(line)

    def finish(self) -> None:
        pending, self._pending = self._pending, b""
        self._send(pending)

    def _send(self, line: bytes) -> None:
        text = decode(line).rstrip()
        if not text:
            return
        if self._size < _MAX_OUTPUT:
            self.kept.append(text)
            self._size += len(line)
        self._on_line(text)


def decode(output: bytes) -> str:
    """Windows에 든 도구(pnputil 등)는 UTF-8이 아니라 콘솔의 문자 집합으로 쓴다."""
    try:
        return output.decode("utf-8")
    except UnicodeDecodeError:
        return output.decode("oem", "replace")


class _Capture:
    def __init__(self, stream):
        self._stream = stream
        self._chunks: list[bytes] = []
        self._thread = threading.Thread(target=self._read, daemon=True)
        self._thread.start()

    def _read(self) -> None:
        size = 0
        try:
            while chunk := os.read(self._stream.fileno(), 65536):
                if size < _MAX_OUTPUT:
                    self._chunks.append(chunk)
                    size += len(chunk)
        except (OSError, ValueError):
            pass

    def text(self, until: float) -> str:
        self._thread.join(max(0.0, until - time.monotonic()))
        if not self._thread.is_alive():
            # 읽는 중인 파이프를 닫으면 멈추므로 다 읽었을 때만 닫는다.
            self._stream.close()
        return b"".join(self._chunks).decode("utf-8", "replace").replace("\r\n", "\n")
