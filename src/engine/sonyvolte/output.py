"""결과와 이벤트 출력. --json과 --events는 BOM 없는 UTF-8이고 한 줄에 객체 하나다."""

from __future__ import annotations

import json
import sys
import threading

from .commandline import EVENTS, HUMAN
from .contract import utc_now


class Output:
    def __init__(self, mode: str):
        self.mode = mode
        self._lock = threading.Lock()
        for stream in (sys.stdout, sys.stderr):
            if mode != HUMAN:
                # 해석할 수 없는 파일 이름의 글자는 JSON에서도 유효한 \udcXX로 남는다.
                stream.reconfigure(encoding="utf-8", errors="backslashreplace", newline="\n")
            else:
                stream.reconfigure(errors="replace")

    @property
    def is_human(self) -> bool:
        return self.mode == HUMAN

    def event(self, event_type: str, /, **fields: object) -> None:
        """진행 이벤트. --events에서만 보낸다."""
        if self.mode == EVENTS:
            self._write_json({"type": event_type, "time": utc_now(), **fields})

    def result(self, result: dict) -> None:
        self._write_json(result)

    def line(self, text: str = "") -> None:
        self._write(sys.stdout, text)

    def notice(self, text: str) -> None:
        """결과가 아닌 안내와 오류. 표준 출력을 파일로 받아도 섞이지 않게 표준 오류에 쓴다."""
        self._write(sys.stderr, text)

    def _write_json(self, value: dict) -> None:
        self._write(sys.stdout, json.dumps(value, ensure_ascii=False, separators=(",", ":")))

    def _write(self, stream, text: str) -> None:
        with self._lock:
            try:
                stream.write(text + "\n")
                stream.flush()
            except (OSError, ValueError):
                # 앱이 먼저 끝나 읽는 쪽이 없어도 하던 일(설정 저장 등)은 마친다.
                pass
