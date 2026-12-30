"""작업 기록의 값을 고른 언어의 문구로 바꾼다(V06-01 설계서). 기록 조회와 지원용 로그가 함께 쓴다."""

from __future__ import annotations

from datetime import datetime, timedelta

from . import history
from .language import Strings

_OUTCOME_KEYS = {
    "done": "common.status.done",
    "partial": "common.status.partial",
    "failed": "common.status.failed",
    "cancelled": "history.result.cancelled",
    "action-needed": "history.result.action",
    history.INTERRUPTED: "common.status.interrupted",
}
_STEP_KEYS = {
    "done": "common.status.done",
    "failed": "common.status.failed",
    "skipped": "common.status.skipped",
    "unknown": "common.status.unknown",
    "usercheck": "common.status.usercheck",
}


def phrase(strings: Strings, key: object, args: object = None, fallback: object = None) -> str:
    """기록에 남긴 키의 문구. 더 새로운 엔진이 남긴 값처럼 문구가 없으면 fallback을 그대로 보인다."""
    key = str(key)
    try:
        text = strings(key, **strings.resolve(args))
    except (AttributeError, TypeError):
        # 바깥에서 고친 기록은 인자의 형식이 틀릴 수 있다.
        text = strings(key)
    return str(fallback) if text == key and fallback is not None else text


def task(strings: Strings, record: dict) -> str:
    return phrase(strings, f"common.task.{record['task']}", record.get("taskArgs"), record["task"])


def source(strings: Strings, record: dict) -> str:
    return phrase(strings, f"history.source.{record['source']}", fallback=record["source"])


def outcome(strings: Strings, record: dict) -> str:
    value = record["outcome"]
    if value is None:
        # 아직 실행 중이다.
        return strings("history.step.unknown")
    return phrase(strings, _OUTCOME_KEYS.get(str(value), ""), fallback=value)


def step(strings: Strings, content: dict) -> tuple[str, str]:
    """단계의 이름과 상태. 시작만 남은 단계는 결과를 알 수 없다."""
    status = _STEP_KEYS.get(str(content["status"]), "history.step.unknown")
    return phrase(strings, content["nameKey"], content.get("args")), strings(status)


def duration(strings: Strings, record: dict) -> str | None:
    try:
        spent = datetime.fromisoformat(record["endedAt"]) - datetime.fromisoformat(record["startedAt"])
    except (TypeError, ValueError):
        return None
    minutes, seconds = divmod(max(0, spent // timedelta(seconds=1)), 60)
    hours, minutes = divmod(minutes, 60)
    if hours:
        return strings("history.duration.hours", hours=hours, minutes=minutes)
    if minutes:
        return strings("history.duration.minutes", minutes=minutes, seconds=seconds)
    return strings("history.duration.seconds", seconds=seconds)
