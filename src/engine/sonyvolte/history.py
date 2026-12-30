"""
작업 기록 읽기(V06-01 '기록 파일의 형식').

기록 한 건은 data\\history\\<id>.json이다. 읽지 못하는 파일도 지우거나 고치지 않는다.
"""

from __future__ import annotations

import hashlib
import math
import re
from collections.abc import Iterable, Iterator
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path

from . import files, locks
from .contract import EngineError
from .control import Control
from .paths import AppFolder

INTERRUPTED = "interrupted"
DISCONNECTED = "disconnected"

UNROOT = "unroot"

STEP_OPEN = "common.step.diag.open"
STEP_CLOSE = "common.step.diag.close"
STEP_UPLOAD = "common.step.efs.upload"
# v0.29까지의 기록에만 있다. SIM 하나를 여러 번 올릴 때 그 SIM의 단계 안에 둔 회차.
STEP_ROUND = "common.step.efs.round"
STEP_FLASH = "common.step.flash"

LIST_FIELDS = ("id", "task", "source", "group", "startedAt", "endedAt", "outcome", "taskArgs")

_ID = re.compile(r"\d{8}T\d{6}Z-[0-9a-f]{6}")
_SLOTS = ("1", "2")


def is_id(text: str) -> bool:
    """기록 id의 형식. 파일 이름으로 쓰므로 다른 폴더를 가리키는 값을 받지 않는다."""
    return _ID.fullmatch(text) is not None


def serial_hash(serial: str) -> str:
    """기록에 시리얼 원문 대신 남기는 같은 기기 판별용 해시."""
    return hashlib.sha256(serial.encode()).hexdigest()


class InvalidRecord(Exception):
    """파일이 손상되었거나 이 엔진이 모르는 형식이다."""


# 시각이 같은 단계는 기록에 적힌 순서로 가린다.
_Order = tuple[datetime, float]


@dataclass(frozen=True)
class _Step:
    name: str
    status: str
    slot: str | None
    order: _Order
    lost: bool
    # 건너뛰지 않았거나, v0.29까지의 기록에서 회차를 하나라도 시작하고 중지했다.
    has_run: bool


class Record:
    def __init__(self, content: dict, record_id: str):
        self._content = content
        self.id = record_id
        self.task = content.get("task")
        self.group = content.get("group")
        try:
            if content.get("id") != record_id or not isinstance(self.task, str):
                raise ValueError
            self.started_at = _time(content["startedAt"])
            self._saved_at = _time(content.get("savedAt") or content["startedAt"])
            interrupted_at = content.get("interruptedAt")
            self._interrupted_at = _time(interrupted_at) if interrupted_at else None
            steps = content.get("steps") or []
            self._steps = [_read_step(steps, index, self.started_at) for index in range(len(steps))]
            # 첫 기록 단계를 시작한 실행마다 시작한 때와 고른 SIM.
            self._uploads = [
                (_time(run["startedAt"]), {str(sim["slot"]) for sim in run["sims"]})
                for run in content.get("uploads") or []
            ]
            for name in ("device", "inputs", "taskArgs", "owner", "engine"):
                if not isinstance(content.get(name) or {}, dict):
                    raise ValueError
        except (AttributeError, KeyError, TypeError, ValueError):
            raise InvalidRecord from None
        self.is_closed = bool(content.get("outcome")) and bool(content.get("endedAt"))
        # 기록을 연 프로세스와 쓰던 엔진 가운데 하나라도 실행 중이면 끝난 기록이 아니다.
        self.is_running = not self.is_closed and any(
            locks.is_running(process.get("pid"), process.get("startedAt"), self._saved_at)
            for process in (content.get("owner") or {}, content.get("engine") or {})
        )

    @property
    def outcome(self) -> str | None:
        if self.is_closed:
            return self._content["outcome"]
        return None if self.is_running else INTERRUPTED

    @property
    def device(self) -> dict:
        return self._content.get("device") or {}

    def fields(self) -> dict:
        return {name: self._content.get(name) for name in LIST_FIELDS} | {"outcome": self.outcome}

    def details(self) -> dict:
        content = {name: value for name, value in self._content.items() if name not in ("owner", "engine", "uploads")}
        if content.get("device"):
            content["device"] = {name: value for name, value in self.device.items() if name != "serialHash"}
        return self.fields() | content | {"outcome": self.outcome}

    def upload_slots(self) -> set[str]:
        """이 기록에서 올리기로 한 SIM. 입력에 있거나 업로드 단계를 시작했다. 고르지 않게 된 SIM은 입력에서 지워져 있다."""
        inputs = self._content.get("inputs") or {}
        chosen = {slot for slot in _SLOTS if inputs.get(f"sim{slot}")}
        started = {step.slot for step in self._steps if step.name == STEP_UPLOAD and step.has_run}
        return chosen | (started - {None})

    def chosen_slots(self, at: _Order) -> set[str]:
        """at의 실행이 올리기로 한 SIM. 그 뒤에 처음 고른 SIM은 넣지 않는다."""
        runs = [slots for started_at, slots in self._uploads if started_at <= at[0]]
        return runs[-1] if runs else self.upload_slots()

    def steps(self) -> Iterator[_Step]:
        return iter(self._steps)

    def problems(self) -> Iterator[tuple[str, _Order]]:
        """EFS 업로드 중의 연결 끊김과 중단. 이유와 그 뒤의 단계를 가리는 기준이다."""
        for step in self._steps:
            if step.lost and step.name in (STEP_OPEN, STEP_UPLOAD, STEP_CLOSE):
                yield DISCONNECTED, step.order
        # 중단된 뒤 이어 쓴 기록은 닫혔어도 이어 쓰기 전의 단계로 판정한다.
        for at in (self._interrupted_at, self._saved_at if self.outcome == INTERRUPTED else None):
            if at and _is_left_open(self._steps, (at, math.inf)):
                yield INTERRUPTED, (at, math.inf)


class History:
    def __init__(self, folder: AppFolder, control: Control):
        self._folder = folder.history
        self._control = control

    def load(self, record_id: str) -> Record:
        """기록 하나. 읽지 못하면 history-unreadable이다."""
        try:
            return self._read(self._folder / f"{record_id}.json")
        except InvalidRecord:
            raise EngineError("history-unreadable") from None

    def load_all(self) -> tuple[list[Record], int]:
        """읽은 기록과 읽지 못한 파일의 수. 최근에 시작한 기록이 앞에 온다."""
        try:
            paths = [path for path in self._folder.iterdir() if path.suffix.lower() == ".json"]
        except FileNotFoundError:
            return [], 0
        except OSError as error:
            raise EngineError("history-unreadable", {"cause": "folder"}) from error
        records, unreadable = [], 0
        for path in paths:
            self._control.check()
            try:
                records.append(self._read(path))
            except InvalidRecord:
                unreadable += 1
        records.sort(key=lambda record: (record.started_at, record.id), reverse=True)
        return records, unreadable

    def _read(self, path: Path) -> Record:
        try:
            content = files.read_json(path)
        except (OSError, files.Unreadable):
            raise InvalidRecord from None
        if content is None:
            raise InvalidRecord
        return Record(content, path.stem)


def find_efs_problem(records: Iterable[Record], serial: str) -> tuple[Record, str] | None:
    """
    그 기기의 해결되지 않은 EFS 업로드 연결 끊김이나 중단 가운데 가장 최근 기록과 이유
    (gui-planning 'v0.14 흐름 결정', 'v0.15 흐름 결정').
    """
    same_device = [record for record in records if record.device.get("serialHash") == serial_hash(serial)]
    same_device.sort(key=lambda record: (record.started_at, record.id), reverse=True)
    for record in same_device:
        # 진단 포트만 여는 작업은 EFS 업로드가 아니다.
        if not record.upload_slots():
            continue
        reasons = {reason for reason, at in record.problems() if not _is_resolved(record, at, same_device)}
        if reasons:
            return record, INTERRUPTED if INTERRUPTED in reasons else DISCONNECTED
    return None


def _is_resolved(record: Record, at: _Order, records: list[Record]) -> bool:
    finished = {}
    for step in sorted(record.steps(), key=lambda step: step.order):
        if step.name == STEP_UPLOAD and step.slot and step.has_run and step.order <= at:
            finished[step.slot] = step.status == "done"
    # 앞의 실행에서 올리다 만 SIM도 센다. 그 뒤에 빼 놓고 이어 한 SIM은 세지 않는다.
    chosen = (record.chosen_slots(at) | finished.keys()) & record.upload_slots()
    unfinished = {slot for slot in chosen if not finished.get(slot)}

    later = sorted(
        ((step, other) for other in records for step in other.steps() if step.order > at),
        key=lambda pair: pair[0].order,
    )
    if any(_is_unroot_flash(step, other) for step, other in later):
        # 언루팅을 시작한 기기는 EFS 패치로 돌아가지 않고 언루팅을 마쳐야 한다.
        return True
    uploaded = {step.slot for step, _ in later if step.name == STEP_UPLOAD and step.status == "done"}
    closings = [step.status for step, _ in later if step.name == STEP_CLOSE and step.status != "skipped"]
    return unfinished <= uploaded and closings[-1:] == ["done"]


def _is_unroot_flash(step: _Step, record: Record) -> bool:
    if record.task != UNROOT or step.name != STEP_FLASH:
        return False
    # 시작만 남은 기록 단계는 적용되었는지 알 수 없는 것으로 본다.
    return step.status in ("done", "unknown") or (step.status == "started" and not record.is_running)


def _is_left_open(steps: list[_Step], at: _Order) -> bool:
    """at까지의 단계에서 마지막 개방이나 업로드 뒤에 진단 포트 설정을 되돌린 결과가 없는지."""
    is_open = False
    for step in steps:
        if step.order > at:
            continue
        if step.name in (STEP_OPEN, STEP_UPLOAD) and step.has_run:
            is_open = True
        elif step.name == STEP_CLOSE and step.status not in ("started", "skipped"):
            is_open = False
    return is_open


def _read_step(steps: list[dict], index: int, record_started_at: datetime) -> _Step:
    content, following = steps[index], steps[index + 1 : index + 2]
    args = content.get("args") or {}
    started_at = content.get("startedAt")
    slot = args.get("slot")
    return _Step(
        name=str(content["nameKey"]),
        status=str(content["status"]),
        slot=None if slot is None else str(slot),
        # 실행하지 않고 건너뛴 단계에는 시각이 없을 수 있다.
        order=(_time(started_at) if started_at else record_started_at, index),
        lost=content.get("connectionLost") is True,
        # 회차의 단계는 그 SIM의 단계 바로 뒤에 온다.
        has_run=content["status"] != "skipped"
        or (content["nameKey"] == STEP_UPLOAD and any(step["nameKey"] == STEP_ROUND for step in following)),
    )


def _time(text: str) -> datetime:
    value = datetime.fromisoformat(text)
    if value.tzinfo is None:
        raise ValueError
    return value
