"""작업 기록 쓰기(V06-01 '기록 파일의 형식'). 읽기는 history가 한다."""

from __future__ import annotations

import os
import secrets
import time
from collections.abc import Callable
from datetime import datetime, timezone

from . import __version__, files, history, winapi
from .context import Context
from .contract import EngineError, Exit, Outcome, invalid_args
from .devices import Device
from .locks import is_running

NEW = "new"
NONE = "none"
CLI = "cli"

SOURCES = ("wizard", "adv", "tools", "deps", "home", CLI)

# 종료 코드로 정하는 결과. 입력 오류도 실패로 남긴다.
OUTCOMES = ("done", "failed", "partial", "action-needed", "cancelled", "failed")
# 앱이 기록을 닫으며 정하는 결과.
FINISHED = ("done", "partial", "failed", "cancelled")

# 앞의 값이 바뀌면 뒤의 값은 다른 파일의 것이다.
_FILE_INPUTS = ("file", "sha256", "stockMatch")

_ERROR_OUTPUT_LINES = 20
_BUSY_LIMIT = 2.0


def local_now() -> str:
    return datetime.now().astimezone().isoformat(timespec="milliseconds")


class RecordWriter:
    """기록 한 건의 내용. save를 부를 때마다 파일 전체를 바꿔 넣는다."""

    def __init__(self, context: Context, content: dict, closes: bool):
        self._path = context.folder.history / f"{content['id']}.json"
        self._redact = context.redactor
        self._content = content
        self._closes = closes
        self._inputs_before = dict(content["inputs"])
        self._uploads_before = list(content["uploads"])
        self._undo: dict | None = None
        # 끝나지 않은 단계. 단계 안에 다른 단계를 둘 수 있다.
        self._open: list[dict] = []
        self._earlier = len(content["steps"])
        self._failed_step: str | None = None
        self._command: str | None = None
        self._output: list[str] = []
        self._kept_error: dict | None = None

    @property
    def id(self) -> str:
        return self._content["id"]

    @property
    def earlier(self) -> tuple[list[dict], dict, list[dict]]:
        """이어 쓰기 전의 단계, 입력과 실행마다 올리기로 한 SIM."""
        return self._content["steps"][: self._earlier], self._inputs_before, self._uploads_before

    def add_inputs(self, inputs: dict) -> None:
        known, new = self._content["inputs"], _clean(self._redact, inputs)
        for index, name in enumerate(_FILE_INPUTS):
            if name in new and new[name] != known.get(name):
                for later in _FILE_INPUTS[index + 1 :]:
                    known.pop(later, None)
                break
        known |= new

    def start_uploads(self, sims: dict[int, str], inputs: dict) -> None:
        """바로 뒤에 첫 기록 단계를 시작한다. 그 단계를 남기지 못하면 drop_step이 되돌린다."""
        content = self._content
        self._undo = {name: content[name] for name in ("inputs", "uploads")}
        content["inputs"] = content["inputs"] | _clean(self._redact, inputs)
        chosen = [{"slot": slot, "carrier": carrier} for slot, carrier in sims.items()]
        run = {"startedAt": local_now(), "step": len(content["steps"]), "sims": chosen}
        content["uploads"] = [*content["uploads"], run]

    def drop_step(self) -> None:
        """시작을 저장하지 못해 실행하지 않은 단계를 뺀다."""
        self._open.pop()
        self._content["steps"].pop()
        self._content |= self._undo or {}

    def start_step(self, **fields: object) -> None:
        step = _clean(self._redact, fields) | {
            "status": "started",
            "startedAt": local_now(),
            "endedAt": None,
            "connectionLost": False,
        }
        self._content["steps"].append(step)
        self._open.append(step)

    def end_step(self, status: str) -> None:
        step = self._open.pop()
        step["status"] = status
        step["endedAt"] = local_now()
        if status in ("failed", "unknown"):
            self._failed_step = step["id"]

    def mark_lost(self) -> None:
        """실행 중인 기록 단계에서 기기 연결이 끊겼다."""
        for step in self._open:
            step["connectionLost"] = step["kind"] == "write"

    def add_values(self, values: dict) -> None:
        """결과의 값을 같은 이름으로 남긴다."""
        self._content |= _clean(self._redact, values)

    def add_log(self, fields: dict) -> None:
        entry = _clean(self._redact, fields)
        self._content["log"].append({"at": local_now(), **entry})
        if fields["line"] == "command":
            self._command, self._output = entry["text"], []
        elif fields["line"] == "output" and "text" in entry:
            self._output = [*self._output, entry["text"]][-_ERROR_OUTPUT_LINES:]

    def keep_error(self) -> None:
        """결과를 정한 뒤에 하는 정리가 오류 정보를 덮어쓰지 않게 지금까지의 것을 쓴다."""
        self._kept_error = self._last_error()

    def _last_error(self) -> dict:
        return {"stepId": self._failed_step, "command": self._command, "output": self._output}

    def end_command(self, outcome: Outcome, message: tuple[str, dict] | None) -> None:
        """명령이 끝났다. 앱이 열어 둔 기록이 아니면 종료 코드로 결과를 정해 닫는다."""
        content, code = self._content, int(outcome.exit_code)
        if self._closes or code or content["exitCode"] is None:
            content["exitCode"] = code
        if code:
            key, args = message or (None, {})
            message_fields = {"messageKey": key, "messageArgs": _clean(self._redact, args)}
            error = self._kept_error or self._last_error()
            if outcome.reason is None and code != Exit.CANCELLED and error["stepId"] is None:
                # 이번 실행은 모두 마쳤고 앞서 실패한 일이 남아 있다.
                nothing = {"stepId": None, "command": None, "output": []}
                content["error"] = content.get("error") or nothing | message_fields
            else:
                content["error"] = error | message_fields
        if self._closes:
            _close(content, OUTCOMES[code])

    def save(self) -> None:
        self._content["savedAt"] = local_now()
        files.write_json(self._path, self._content)


def open_record(context: Context, device: Device | None, inputs: dict) -> RecordWriter:
    """--history대로 기록을 만들거나 이어 쓴다. 첫 명령을 보내기 전에 파일까지 만든다."""
    options = context.options
    source, target = options.get("--source", CLI), options.get("--history")
    try:
        if target in (None, NEW):
            content = _new_content(context, source)
        else:
            content = _continued_content(context, target, device)
        _set_owners(content, source)
        if device:
            # Fastboot에서는 모델과 빌드를 읽을 수 없으므로 앞서 ADB로 읽은 값을 남긴다.
            read = {name: value for name, value in _device_fields(device).items() if value is not None}
            content["device"] = _device_fields(device) | (content["device"] or {}) | read
        writer = RecordWriter(context, content, closes=target is None or source == CLI)
        writer.add_inputs(inputs)
        writer.save()
    except OSError as error:
        raise EngineError("history-unwritable") from error
    return writer


def finish(context: Context, record_id: str, outcome: str, message: tuple[str, dict] | None) -> None:
    """앱이 열어 둔 기록을 닫는다."""
    content = _load_idle(context, record_id)
    if message:
        key, args = message
        error = content.get("error") or {"stepId": None, "command": None, "output": []}
        content["error"] = error | {"messageKey": key, "messageArgs": _clean(context.redactor, args)}
    if outcome == "done":
        content["error"] = None
    if content.get("exitCode") is None:
        content["exitCode"] = 0
    _close(content, outcome)
    content["savedAt"] = content["endedAt"]
    try:
        files.write_json(context.folder.history / f"{record_id}.json", content)
    except OSError as error:
        raise EngineError("history-unwritable") from error


def _new_content(context: Context, source: str) -> dict:
    options = context.options
    now = datetime.now(timezone.utc)
    task = options.get("--task", CLI)
    return {
        "formatVersion": files.FORMAT_VERSION,
        "id": f"{now:%Y%m%dT%H%M%SZ}-{secrets.token_hex(3)}",
        "group": options.get("--group"),
        "task": task,
        "taskArgs": {"command": context.command} if task == CLI else {},
        "source": source,
        "startedAt": local_now(),
        "endedAt": None,
        "savedAt": None,
        "outcome": None,
        "exitCode": None,
        "interruptedAt": None,
        "device": None,
        "versions": {"app": context.folder.version, "engine": __version__},
        "inputs": {},
        "steps": [],
        "uploads": [],
        "error": None,
        "log": [],
        "owner": None,
        "engine": None,
    }


def _continued_content(context: Context, record_id: str, device: Device | None) -> dict:
    content = _load_idle(context, record_id)
    known = content.get("device") or {}
    if device and known and known.get("serialHash") != history.serial_hash(device.serial):
        raise invalid_args("--history")
    if history.Record(content, record_id).outcome == history.INTERRUPTED:
        content["interruptedAt"] = content.get("savedAt") or content["startedAt"]
    for name in ("steps", "uploads", "log"):
        content[name] = content.get(name) or []
    content["inputs"] = content.get("inputs") or {}
    content |= {"endedAt": None, "outcome": None}
    content.setdefault("device", None)
    content.setdefault("exitCode", None)
    content.setdefault("error", None)
    return content


def _load_idle(context: Context, record_id: str) -> dict:
    """
    기록 파일의 내용. 다른 엔진이 아직 쓰고 있으면 잠깐 기다리고, 그래도 끝나지 않으면 locked다. 앱이 취소한
    엔진은 결과를 낸 뒤 조금 늦게 끝날 수 있다.
    """
    path = context.folder.history / f"{record_id}.json"
    until = time.monotonic() + _BUSY_LIMIT
    while True:
        try:
            content = files.read_json(path)
        except (OSError, files.Unreadable):
            raise EngineError("history-unreadable") from None
        if content is None:
            raise invalid_args("--history" if "--history" in context.options else "id")
        try:
            history.Record(content, record_id)
        except history.InvalidRecord:
            raise EngineError("history-unreadable") from None
        engine = content.get("engine") or {}
        if engine.get("pid") == os.getpid() or not _is_running(engine, content):
            return content
        if time.monotonic() >= until:
            raise EngineError("locked")
        context.control.wait(0.05)


def _is_running(process: dict, content: dict) -> bool:
    if content.get("endedAt"):
        return False
    seen_at = datetime.fromisoformat(content.get("savedAt") or content["startedAt"])
    return is_running(process.get("pid"), process.get("startedAt"), seen_at)


def _set_owners(content: dict, source: str) -> None:
    engine = _process(os.getpid())
    content["engine"] = engine
    # CLI로 실행했으면 이 엔진이 기록을 연 프로세스다.
    content["owner"] = engine if source == CLI else _process(os.getppid())


def _process(pid: int) -> dict:
    return {"pid": pid, "startedAt": winapi.process_start_id(pid) or ""}


def _device_fields(device: Device) -> dict:
    fields = device.fields()
    return {
        "model": fields["modelName"] or fields["modelCode"],
        "maskedSerial": device.masked_serial,
        "build": device.build,
        "serialHash": history.serial_hash(device.serial),
    }


def _close(content: dict, outcome: str) -> None:
    content["outcome"] = outcome
    content["endedAt"] = local_now()
    if outcome == "done":
        content["error"] = None


def _clean(redact: Callable[[str], str], value: object) -> object:
    """기록에 남기는 값에서 시리얼, IMEI와 사용자 폴더를 가린다."""
    if isinstance(value, str):
        # 파일 이름에는 UTF-8로 저장할 수 없는 글자(짝이 없는 서로게이트)가 있을 수 있다.
        return redact(value).encode("utf-8", "replace").decode("utf-8")
    if isinstance(value, dict):
        return {name: _clean(redact, inner) for name, inner in value.items()}
    if isinstance(value, (list, tuple)):
        return [_clean(redact, inner) for inner in value]
    return value
