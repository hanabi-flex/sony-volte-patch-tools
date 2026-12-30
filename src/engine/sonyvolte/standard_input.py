"""표준 입력으로 받는 메시지(docs/gui-planning.md '사용자 조작과 표준 입력')."""

from __future__ import annotations

import json
import os
import queue
import threading

from .control import Control

_MAX_LINE = 64 * 1024
_INTERVAL = 0.05


class Inbox:
    """받은 메시지. 모르는 메시지와 이 명령이 기다리지 않는 메시지는 아무 일도 하지 않는다."""

    def __init__(self, control: Control):
        self._control = control
        self._codes: queue.SimpleQueue[object] = queue.SimpleQueue()
        self._is_closed = threading.Event()
        # 앱이 이동을 묻는 동안 언락·락을 시작하지 않는다.
        self.is_held = False

    def receive(self, message: dict) -> None:
        kind = message.get("type")
        if kind == "cancel":
            self._control.cancel()
        elif kind in ("hold", "resume"):
            self.is_held = kind == "hold"
        elif kind == "unlock-code":
            self._codes.put(message.get("code"))

    def close(self) -> None:
        self._is_closed.set()

    @property
    def is_closed(self) -> bool:
        return self._is_closed.is_set()

    def wait_for_code(self) -> object:
        """언락 코드 메시지의 값. 보내지 않고 입력을 닫았으면 None이다."""
        while True:
            is_closed = self._is_closed.is_set()
            try:
                return self._codes.get_nowait()
            except queue.Empty:
                if is_closed:
                    return None
            self._control.wait(_INTERVAL)

    def wait_until_released(self) -> None:
        """hold를 받았으면 resume까지 기다린다. 앱이 사라진 뒤 언락하지 않게 입력이 닫히면 취소로 본다."""
        while self.is_held:
            if self._is_closed.is_set():
                self._control.cancel()
            self._control.wait(_INTERVAL)


def listen(inbox: Inbox, descriptor: int = 0) -> None:
    """
    한 줄에 JSON 객체 하나를 받는다. 입력이 닫힌 것은 취소가 아니다. 스크립트는 입력을 닫은 채로 부르기도 한다.
    """
    threading.Thread(target=_read, args=(inbox, descriptor), daemon=True).start()


def _read(inbox: Inbox, descriptor: int) -> None:
    pending = b""
    try:
        # sys.stdin으로 읽으면 엔진이 끝날 때 읽던 스레드의 잠금 때문에 비정상 종료할 수 있다.
        while chunk := os.read(descriptor, 4096):
            *lines, pending = (pending + chunk).split(b"\n")
            for line in lines:
                _handle(line, inbox)
            pending = pending[-_MAX_LINE:]
        _handle(pending, inbox)
    except OSError:
        pass
    finally:
        inbox.close()


def _handle(line: bytes, inbox: Inbox) -> None:
    message = parse(line)
    if message is not None:
        inbox.receive(message)


def parse(line: bytes) -> dict | None:
    """메시지 한 줄. 형식이 다르면 None이다."""
    try:
        message = json.loads(line.decode("utf-8-sig"))
    except (ValueError, RecursionError):
        return None
    return message if isinstance(message, dict) else None
