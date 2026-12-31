"""앱, CLI와 스킬이 함께 쓰는 결과 형식(docs/gui-planning.md '이벤트와 결과 형식')."""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime, timezone
from enum import IntEnum


class Exit(IntEnum):
    DONE = 0
    FAILED = 1
    PARTIAL = 2
    ACTION_NEEDED = 3
    CANCELLED = 4
    INPUT_ERROR = 5


STATUS = {
    Exit.DONE: "done",
    Exit.FAILED: "failed",
    Exit.PARTIAL: "partial",
    Exit.ACTION_NEEDED: "action-needed",
    Exit.CANCELLED: "cancelled",
    Exit.INPUT_ERROR: "input-error",
}


@dataclass
class Outcome:
    """명령 하나의 결과. 공통 필드로 바꾸는 일은 cli.build_result가 한다."""

    exit_code: Exit = Exit.DONE
    reason: str | None = None
    args: dict = field(default_factory=dict)
    data: dict = field(default_factory=dict)
    items: list = field(default_factory=list)
    warnings: list[str] = field(default_factory=list)
    history_id: str | None = None


class EngineError(Exception):
    """이유 코드가 정해진 실패."""

    def __init__(
        self,
        reason: str,
        args: dict | None = None,
        exit_code: Exit = Exit.FAILED,
        data: dict | None = None,
    ):
        super().__init__(reason)
        self.reason = reason
        self.details = args or {}
        self.exit_code = exit_code
        self.data = data or {}

    def to_outcome(self) -> Outcome:
        return Outcome(self.exit_code, self.reason, self.details, self.data)


def invalid_args(name: str, **details) -> EngineError:
    """받을 수 없는 인수나 값. name은 인수 이름이나 설정 키다."""
    return EngineError("invalid-args", {"name": name, **details}, Exit.INPUT_ERROR)


def output_exists(name: str) -> EngineError:
    """같은 이름의 결과 파일이 있는데 덮어쓰지 않는다."""
    return EngineError("output-exists", {"name": name}, Exit.INPUT_ERROR)


def utc_now() -> str:
    return utc_text(datetime.now(timezone.utc))


def utc_text(time: datetime) -> str:
    """이벤트와 결과에 넣는 시각의 형식. time은 UTC다."""
    return time.isoformat(timespec="milliseconds").replace("+00:00", "Z")
