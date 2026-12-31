"""
Magisk로 패치한 파일을 기기의 Download 폴더에서 찾아 PC에 저장한다. 고르는 규칙은 V03-03의 '기기에서 가져오기', 명령의
처리와 결과는 docs/gui-planning.md의 '패치한 파일 가져오기'에 있다. 기기에는 아무것도 쓰지 않는다.
"""

from __future__ import annotations

import os
import re
from contextlib import suppress
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from pathlib import Path

from .. import connection, files, images, jobs, plans
from ..context import Context
from ..contract import EngineError, Exit, Outcome, utc_text
from ..device_work import DeviceTool, Task
from ..devices import ADB, MODE_LABELS, Device, DeviceScanner
from ..process import ToolTimeout
from ..steps import read_step
from ..table import write_table
from . import devices, plan
from .transfer import DEFAULT_FOLDER, pull_command

_LIST_TIMEOUT = 10.0
# 마치지 않은 파일이 기기의 시각에서 앞뒤로 이만큼 안에 바뀌었으면 아직 패치하는 중일 수 있다. 이보다 더 뒤의 시각이
# 있으면 기기의 시계가 바뀐 것이다.
_RECENT = 600

# Windows에서 쓸 수 없는 문자, 제어 문자와 기기가 알린 이름을 해석하지 못한 자리(U+FFFD)는 받지 않는다.
_NAME = re.compile(r'magisk[^/\\<>:"|?*\x00-\x1f\x7f-\x9f\ufffd]*\.img', re.IGNORECASE | re.ASCII)
_ANY_NAME = "magisk*.img"

# 폴더의 상태.
_FOUND = "folder"
_NONE = "none"
_LOCKED = "locked"

# 이름에는 '/'가 들 수 없다. 앞에 폴더를, 뒤에 '/'를 붙여 두면 줄바꿈이 든 이름이 다른 파일로 보이지 않는다.
# 마지막 줄의 수와 비교해 stat의 출력을 읽지 못한 것을 파일이 없는 것으로 보지 않는다.
_LIST = (
    "date +%s; "
    f"if ls {DEFAULT_FOLDER}/ >/dev/null 2>&1; then echo {_FOUND}; "
    f"elif ls /sdcard/ >/dev/null 2>&1; then echo {_NONE}; else echo {_LOCKED}; fi; "
    f"n=0; for f in {DEFAULT_FOLDER}/[Mm][Aa][Gg][Ii][Ss][Kk]*.[Ii][Mm][Gg]; do "
    """if [ -f "$f" ]; then n=$((n+1)); stat -c '%s %Y %n/' "$f"; fi; done; echo end $n"""
)
_ENTRY_START = re.compile(rf"(\d{{1,18}}) (-?\d{{1,18}})(?:\.\d+)? {DEFAULT_FOLDER}/", re.ASCII)
_ENTRY = re.compile(rf"{_ENTRY_START.pattern}([^/]*)/", re.ASCII)
_END = re.compile(r"end (\d{1,9})", re.ASCII)
# 이름에 든 제어 문자는 터미널과 로그에 그대로 내보내지 않는다.
_CONTROL = re.compile(r"[\x00-\x09\x0b\x0c\x0e-\x1f\x7f-\x9f]")

_EMPTY = {
    "device": None,
    "path": None,
    "name": None,
    "bytes": None,
    "sha256": None,
    "modifiedAt": None,
    "stockMatch": None,
    "count": 0,
    "candidates": [],
    "excluded": 0,
    "isTimeReliable": False,
}


def is_patched_name(name: str) -> bool:
    return _NAME.fullmatch(name) is not None


@dataclass(frozen=True)
class DeviceFile:
    name: str
    size: int
    # 1970년부터의 초.
    modified: int

    def is_whole(self, stock: images.Stock | None) -> bool:
        """
        받아 보지 않아도 마친 것으로 볼 크기인지. Magisk는 결과 파일을 먼저 만들고 패치를 마친 뒤에 내용을 쓴다. 비어
        있지 않은 작은 파일은 다른 파티션의 이미지를 패치한 것일 수 있어 원본을 읽어야 안다.
        """
        return self.size > 0 and (stock is None or self.size >= stock.size)

    @property
    def modified_at(self) -> str | None:
        """날짜로 바꿀 수 없는 값이면 None이다."""
        try:
            return utc_text(datetime(1970, 1, 1, tzinfo=timezone.utc) + timedelta(seconds=self.modified))
        except OverflowError:
            return None

    def fields(self) -> dict:
        return {"name": self.name, "bytes": self.size, "modifiedAt": self.modified_at}


@dataclass(frozen=True)
class Listing:
    state: str
    # 기기의 시각. 읽지 못했으면 None이다.
    now: int | None
    # 최근 것부터이고 시각이 같으면 이름 순서다.
    files: tuple[DeviceFile, ...]

    def find(self, name: str) -> DeviceFile | None:
        return next((file for file in self.files if file.name == name), None)

    def is_recent(self, file: DeviceFile) -> bool:
        """기기의 시각을 모르면 아직 패치하는 중일 수 있는 것으로 본다."""
        return self.now is None or abs(self.now - file.modified) <= _RECENT

    @property
    def is_time_reliable(self) -> bool:
        """수정 시각으로 방금 만든 파일을 가려도 되는지."""
        return self.now is not None and all(file.modified - self.now <= _RECENT for file in self.files)


def parse_listing(output: str) -> Listing | None:
    """_LIST의 출력. 약속한 모양이 아니면 None이다."""
    lines = [line.removesuffix("\r") for line in output.split("\n")]
    while lines and not lines[-1].strip():
        lines.pop()
    end = _END.fullmatch(lines.pop()) if lines else None
    position = next((index for index, line in enumerate(lines) if line in (_FOUND, _NONE, _LOCKED)), None)
    if end is None or position is None:
        return None
    entries = lines[position + 1 :]
    if sum(_ENTRY_START.match(line) is not None for line in entries) != int(end[1]):
        return None
    times = [line for line in lines[:position] if re.fullmatch(r"\d{1,18}", line, re.ASCII)]
    found = [DeviceFile(match[3], int(match[1]), int(match[2])) for match in map(_ENTRY.fullmatch, entries) if match]
    return Listing(
        # 파일이 보였으면 폴더를 읽은 것이다.
        _FOUND if int(end[1]) else lines[position],
        int(times[-1]) if times else None,
        tuple(sorted((file for file in found if is_patched_name(file.name)), key=lambda f: (-f.modified, f.name))),
    )


def pull(context: Context) -> Outcome:
    # --timeout은 연결을 기다리는 시간에만 쓴다.
    seconds = context.control.timeout or 0
    context = context.with_control(context.control.limited(None))
    data = dict(_EMPTY)
    outcome = context.attempt(lambda: _pull(context, seconds, data))
    outcome.data = data
    return outcome


def _pull(context: Context, seconds: float, data: dict) -> Outcome:
    options = context.options
    stock = images.read_stock(options["--stock"], context.control) if "--stock" in options else None
    waited, device = _connect(context, seconds)
    if device is None:
        # 정하지 못한 기기는 devices wait와 같이 알린다.
        data |= {name: waited.data[name] for name in ("device", "devices")}
        return waited
    data["device"] = device.fields()

    def receive(job: jobs.Job) -> Outcome:
        with job.step("pull", "common.step.push", jobs.READ):
            _Fetch(job, device, stock, data).run()
        return Outcome()

    return jobs.run(context, receive, device=device)


def _connect(context: Context, seconds: float) -> tuple[Outcome, Device | None]:
    limited = context.with_control(connection.patient(context.control, seconds))
    mode = MODE_LABELS[ADB]
    with read_step(context, "wait", "common.step.wait", mode=mode) as step:
        if context.output.is_human:
            context.output.notice(context.strings("common.step.wait", mode=mode))
        waiter = connection.Waiter(
            limited, DeviceScanner(limited), (ADB,), context.options.get("--serial"), fails_on_other_mode=True
        )
        try:
            outcome = waiter.run()
        except ToolTimeout:
            raise EngineError("command-failed", {"command": "adb devices"}) from None
        if waiter.device is None:
            step.status = "failed"
    return outcome, waiter.device


class _Fetch:
    """연결된 기기에서 파일 하나를 골라 저장한다. 결과의 값은 data에 넣는다."""

    def __init__(self, job: jobs.Job, device: Device, stock: images.Stock | None, data: dict):
        self._job = job
        self._context = job.context
        self._scanner = DeviceScanner(job.context)
        self._tool = DeviceTool(job, self._scanner, device)
        self._stock = stock
        self._data = data
        self._output = job.context.options["--to"]

    def run(self) -> None:
        self._job.command(plans.shell((_LIST,)))
        listing = self._list(logs=True)
        targets = self._choose(listing)
        try:
            with files.workspace(self._context.folder.work) as folder:
                self._receive_first(targets, listing, folder)
        except OSError as error:
            raise EngineError("save-failed", {"name": self._output.name}) from error

    def _choose(self, listing: Listing) -> list[DeviceFile]:
        """받아서 볼 파일을 최근 것부터 돌려준다."""
        # 작은 파일은 원본이 다른 것을 확인한 때에 더한다.
        self._data["count"] = sum(file.is_whole(self._stock) for file in listing.files)
        self._data["isTimeReliable"] = listing.is_time_reliable
        name = self._context.options.get("--name")
        if name is not None:
            chosen = listing.find(name)
            if chosen is None:
                raise EngineError("file-missing", {"name": name})
            if not chosen.size:
                raise _unfinished(chosen)
            return [chosen]
        if not listing.files:
            raise EngineError("file-missing", {"name": _ANY_NAME})
        targets = [file for file in listing.files if file.size]
        running = next((file for file in listing.files if not file.size and listing.is_recent(file)), None)
        if running or not targets:
            raise _unfinished(running or listing.files[0])
        if self._stock is None and len(targets) > 1:
            raise self._undecided(targets)
        return targets

    def _list(self, logs: bool = False) -> Listing:
        try:
            completed = self._scanner.shell(self._tool.device, (_LIST,), _LIST_TIMEOUT)
        except ToolTimeout:
            self._tool.require_connection()
            raise EngineError("command-failed", {"command": "adb shell"}) from None
        if logs:
            self._job.output(_CONTROL.sub("?", f"{completed.stdout}\n{completed.stderr}"))
        listing = parse_listing(completed.stdout) if completed.exit_code == 0 else None
        if listing is None:
            self._tool.require_connection()
            raise EngineError("command-failed", {"command": "adb shell", "code": completed.exit_code})
        if listing.state == _LOCKED:
            raise EngineError("storage-locked")
        return listing

    def _receive_first(self, targets: list[DeviceFile], listing: Listing, folder: Path) -> None:
        """원본이 같은 첫 파일을 저장한다. 없으면 원본을 확인할 수 없는 파일이 하나일 때만 그 파일을 저장한다."""
        is_named = "--name" in self._context.options
        unknown: list[DeviceFile] = []
        # 원본이 다른 것을 확인한 파일의 수.
        excluded = 0
        kept = None
        for number, file in enumerate(targets, 1):
            self._job.progress("pull", None, number, len(targets))
            received = folder / str(number)
            self._receive(file, received)
            is_match = None
            if self._stock:
                is_match = self._stock.is_origin(images.read_stock_sha1(received, self._context.control))
            if not file.is_whole(self._stock):
                if is_match is not False:
                    if is_named or listing.is_recent(file):
                        raise _unfinished(file)
                    _discard(received)
                    continue
                self._data["count"] += 1
            if is_match or is_named:
                self._save(file, received, is_match)
                return
            if is_match is None:
                unknown.append(file)
                if len(unknown) == 1:
                    kept = received
                    continue
                # 둘 이상이면 사용자가 고른 뒤에 다시 받는다.
                _discard(kept)
            else:
                excluded += 1
            _discard(received)
        if not unknown:
            raise EngineError("stock-mismatch") if excluded else _unfinished(targets[0])
        if len(unknown) > 1:
            raise self._undecided(unknown, excluded)
        self._save(unknown[0], kept, None)

    def _receive(self, file: DeviceFile, received: Path) -> None:
        """파일 하나를 받는다. 받는 동안 바뀌었으면 patch-unfinished다."""
        source = f"{DEFAULT_FOLDER}/{file.name}"
        task = Task(
            "pull",
            "common.step.push",
            ("pull", source, str(received)),
            pull_command(source, file.name),
            counts_io=True,
            has_fixed_limit=True,
        )
        try:
            self._tool.call(task, can_cancel=True)
        except EngineError as error:
            if error.reason == "command-failed" and self._list().find(file.name) is None:
                raise EngineError("file-missing", {"name": file.name}) from None
            raise
        if received.stat().st_size != file.size or self._list().find(file.name) != file:
            raise _unfinished(file)

    def _save(self, file: DeviceFile, received: Path, is_match: bool | None) -> None:
        output = self._output / file.name
        try:
            digest, size = files.save_as(received, output, True, self._context.control)
        except OSError as error:
            raise EngineError("save-failed", {"name": file.name}) from error
        self._data |= file.fields() | {"path": str(output), "bytes": size, "sha256": digest, "stockMatch": is_match}
        self._job.add_inputs(file=file.name, sha256=digest, stockMatch=is_match)

    def _undecided(self, candidates: list[DeviceFile], excluded: int = 0) -> EngineError:
        self._data |= {"candidates": [file.fields() for file in candidates], "excluded": excluded}
        return EngineError("file-multiple", exit_code=Exit.INPUT_ERROR)


def _unfinished(file: DeviceFile) -> EngineError:
    return EngineError("patch-unfinished", {"name": file.name})


def _discard(received: Path | None) -> None:
    """쓰지 않을 파일. 지우지 못해도 작업 폴더와 함께 지운다."""
    if received:
        with suppress(OSError):
            received.unlink(missing_ok=True)


def plan_pull(context: Context) -> Outcome:
    options = context.options
    if "--stock" in options:
        images.read_stock(options["--stock"], context.control)
    name = options.get("--name")
    shown = name or "<파일 이름>"
    # 명령은 기기에 따라 달라지지 않으므로 기기가 없어도 계획을 돌려준다.
    device = plan.try_find_device(context)
    output = options["--to"] / name if name else None
    return plans.Plan(
        commands=[plans.shell((_LIST,)), pull_command(f"{DEFAULT_FOLDER}/{shown}", shown)],
        targets=[plans.device_target(device)] if device else [],
        outputs=[{"path": str(output), "exists": os.path.lexists(output)}] if output else [],
    ).to_outcome()


def show_pulled(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    if data.get("devices"):
        devices.show_wait(context, outcome)
    if data["candidates"]:
        header = [text(f"root.fetch.select.col.{name}") for name in ("name", "time", "size")]
        rows = [
            (file["name"], text.date_time(file["modifiedAt"] or "-"), f"{file['bytes']:,} B")
            for file in data["candidates"]
        ]
        write_table(context.output, [header, *rows])
    if data["path"] is None:
        return
    context.output.line(text("common.status.done"))
    context.output.line(data["path"])
    if data["stockMatch"] is False:
        context.output.notice(text("root.patched.check.mismatch"))
    elif data["stockMatch"] is None and "--name" not in context.options:
        context.output.notice(text("root.fetch.unverified.body"))
