"""
엔진 실행 로그(docs/gui-planning.md '앱 데이터 위치'의 data\\logs\\).

한 줄은 탭으로 나눈 여섯 칸이다: 로컬 시각, 명령 이름, 종료 코드, 이유 코드, 작업 기록 id, 자세한 값.
없는 값은 '-'로 쓴다.
"""

from __future__ import annotations

import json
import re
from datetime import datetime, timedelta

from . import files
from .paths import AppFolder
from .redact import Redactor

KEEP_DAYS = 30

_NAME = re.compile(r"engine-(\d{8})\.log")


def write(folder: AppFolder, redactor: Redactor, result: dict, detail: dict) -> None:
    """로그를 쓰지 못해도 명령의 결과는 바뀌지 않는다."""
    if not folder.root.is_dir():
        return
    now = datetime.now().astimezone()
    fields = (
        now.isoformat(timespec="milliseconds"),
        result["command"] or "-",
        str(result["exitCode"]),
        result["reason"] or "-",
        result["historyId"] or "-",
        json.dumps(detail, ensure_ascii=False, default=str) if detail else "-",
    )
    line = "\t".join(re.sub(r"[\t\r\n]+", " ", redactor(value)) for value in fields)
    try:
        files.append_line(folder.logs / f"engine-{now:%Y%m%d}.log", line)
        _remove_old(folder, now)
    except OSError:
        pass


def _remove_old(folder: AppFolder, now: datetime) -> None:
    oldest = (now - timedelta(days=KEEP_DAYS)).strftime("%Y%m%d")
    for path in folder.logs.iterdir():
        match = _NAME.fullmatch(path.name)
        if match and match[1] < oldest:
            path.unlink(missing_ok=True)
