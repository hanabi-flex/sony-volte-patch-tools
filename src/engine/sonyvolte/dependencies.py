"""필수 프로그램 점검과 설치 기록(V02-01 설계서). 점검은 파일을 바꾸지 않는다."""

from __future__ import annotations

import os
from collections.abc import Callable, Iterable, Sequence
from dataclasses import dataclass
from datetime import datetime
from functools import partial

from . import drivers, files, tools, winapi
from .context import Context
from .contract import EngineError, invalid_args, utc_now
from .process import ToolTimeout

DRIVER = "driver"
ADB = "adb"

INSTALL = "install"
BUNDLED = "bundled"

INSTALLED = "installed"
MISSING = "missing"
ERROR = "error"

# 외부 명령 하나의 제한. 한 항목이 멈춰도 다른 항목의 결과는 돌려준다.
_COMMAND_TIMEOUT = 8.0


@dataclass(frozen=True)
class Finding:
    state: str
    version: str | None = None
    path: str | None = None
    source: str = "bundle"
    removable: bool = False
    # 제거하면 이 앱 폴더에 설치 기록이 없는 것도 지운다.
    unrecorded: bool = False
    reason: str | None = None


@dataclass(frozen=True)
class Item:
    id: str
    kind: str
    needs_admin: bool
    required_for: frozenset[str]
    check: Callable[[Context, dict], Finding]

    @property
    def name_key(self) -> str:
        return f"deps.item.{self.id}.name"


def installation_records(context: Context) -> dict:
    """
    앱이 설치한 항목의 기록(data\\dependencies.json).

    {"formatVersion": 1, "items": {"driver": {"installedAt": ..., "rebootPendingAt": ...,
                                              "drivers": [{"inf": "oem42.inf", "originalInf": "a.inf"}]}}}
    읽을 수 없으면 기록이 없는 것으로 본다. 그러면 제거하기 전에 다른 프로그램이 설치한 것일 수 있다고 알린다.
    """
    try:
        content = files.read_json(context.folder.dependencies) or {}
    except (OSError, files.Unreadable):
        context.log_detail["records"] = "unreadable"
        return {}
    items = content.get("items")
    return {key: value for key, value in items.items() if isinstance(value, dict)} if isinstance(items, dict) else {}


class RecordFile:
    """설치하거나 제거하면서 고치는 설치 기록. 필수 프로그램 잠금을 잡은 동안만 쓴다."""

    def __init__(self, context: Context, items: Iterable[Item]):
        """고칠 수 없는 파일이면 save-failed다. 기록하지 못할 설치를 시작하지 않도록 실행 전에 만든다."""
        self._path = context.folder.dependencies
        self._log_detail = context.log_detail
        self._content = {"formatVersion": files.FORMAT_VERSION, "items": {}}
        if not any(item.needs_admin for item in items):
            # 앱 폴더 안의 ADB는 기록하지 않으므로 기록 파일의 상태와 관계없이 설치하고 제거한다.
            return
        try:
            self._content = self._read() or self._content
        except OSError as error:
            raise EngineError("save-failed") from error

    def __getitem__(self, item_id: str) -> dict:
        record = self._content["items"].get(item_id)
        return record if isinstance(record, dict) else {}

    def update(self, item_id: str, *, is_ours: bool, needs_reboot: bool, **more: object) -> None:
        """
        실행한 결과를 남긴다. is_ours는 앱이 설치한 항목인지다. 이미 바꾼 PC를 되돌릴 수는 없으므로 저장하지 못해도
        작업의 결과는 그대로 둔다.
        """
        before, now = self[item_id], utc_now()
        record = {"installedAt": now, **more} if is_ours else {}
        if needs_reboot:
            record["rebootPendingAt"] = now
        elif reboot_pending(before):
            record["rebootPendingAt"] = before["rebootPendingAt"]
        if record:
            self._content["items"][item_id] = record
        else:
            self._content["items"].pop(item_id, None)
        try:
            files.write_json(self._path, self._content)
        except OSError:
            self._log_detail["records"] = "unsaved"

    def _read(self) -> dict | None:
        try:
            content = files.read_json(self._path)
            if content is not None and not isinstance(content.get("items"), dict):
                raise files.Unreadable
        except files.Unreadable as error:
            if error.newer:
                # 더 새로운 버전이 쓴 기록은 덮어쓰지 않는다.
                raise OSError("newer records format") from None
            # 설정 파일처럼 손상된 기록은 이름을 바꿔 남겨 둔다.
            os.replace(self._path, self._path.with_name("dependencies.damaged.json"))
            return None
        return content


def reboot_pending(record: dict) -> bool:
    """재부팅 대기를 기록한 뒤 Windows를 다시 켰으면 대기가 끝난 것이다."""
    try:
        return winapi.boot_time() < datetime.fromisoformat(record["rebootPendingAt"])
    except (KeyError, TypeError, ValueError):
        return False


def check(context: Context, item: Item, records: dict, stage: str | None) -> dict:
    record = records.get(item.id, {})
    try:
        finding = item.check(context, record)
    except ToolTimeout:
        finding = Finding(ERROR, reason="timeout")
    except EngineError as error:
        finding = Finding(ERROR, reason=error.reason)
    return {
        "id": item.id,
        "nameKey": item.name_key,
        "args": {},
        "status": "failed" if finding.state == ERROR else "done",
        "reason": finding.reason,
        "kind": item.kind,
        "required": None if stage is None else stage in item.required_for,
        "state": finding.state,
        "version": finding.version,
        "path": finding.path,
        "source": finding.source,
        "needsAdmin": item.needs_admin,
        "removable": finding.removable,
        "unrecorded": finding.unrecorded,
        "rebootPending": reboot_pending(record),
    }


def select(names: Sequence[str]) -> list[Item]:
    """설치하거나 제거할 항목. 준 순서와 관계없이 목록 순서다."""
    if not names:
        raise invalid_args("items")
    known = {item.id: item for item in CATALOG if item.kind == INSTALL}
    for index, name in enumerate(names):
        if name not in known or name in names[:index]:
            raise invalid_args(name)
    return [item for item in known.values() if item.id in names]


def require_removable(context: Context, items: Iterable[Item]) -> None:
    """앱의 것이 아니거나 그사이 없어진 항목이 있으면 아무것도 제거하지 않는다."""
    records = installation_records(context)
    found = context.control.run_all([partial(check, context, item, records, None) for item in items])
    if not all(item["removable"] for item in found):
        raise EngineError("recheck", data={"mismatch": "file"})


def _check_driver(context: Context, record: dict) -> Finding:
    is_installed = all(drivers.registered(driver) for driver in drivers.DRIVERS)
    # 일부만 제거하고 실패한 뒤에도 남은 것을 다시 제거할 수 있어야 한다.
    found, recorded = drivers.removable(), drivers.recorded(record)
    return Finding(
        INSTALLED if is_installed else MISSING,
        removable=bool(found),
        unrecorded=any(entry not in recorded for entry in found),
    )


def _check_adb(context: Context, record: dict) -> Finding:
    tool = tools.locate("adb", context.settings, context.folder)
    found = tools.inspect("adb", tool.path, context.control, _COMMAND_TIMEOUT)
    source = "custom" if tool.is_custom else "bundle"
    if found.problem in (tools.FILE_MISSING, tools.FASTBOOT_MISSING):
        return Finding(MISSING, path=str(tool.path), source=source, reason=found.problem)
    if found.problem:
        reason = "timeout" if found.timed_out else found.problem
        return Finding(ERROR, path=str(tool.path), source=source, reason=reason)
    return Finding(INSTALLED, found.version, str(tool.path), source, removable=not tool.is_custom)


def _check_bundled(tool_id: str) -> Callable[[Context, dict], Finding]:
    def body(context: Context, record: dict) -> Finding:
        tool = tools.locate(tool_id, context.settings, context.folder)
        source = "custom" if tool.is_custom else "bundle"
        found = tools.inspect(tool_id, tool.path, context.control, _COMMAND_TIMEOUT)
        if found.problem == tools.FILE_MISSING:
            return Finding(MISSING, path=str(tool.path), source=source, reason=found.problem)
        if found.timed_out:
            return Finding(ERROR, path=str(tool.path), source=source, reason="timeout")
        # 번들 도구는 파일이 있는지만 본다. 버전을 읽지 못해도 설치된 것이다.
        return Finding(INSTALLED, found.version, str(tool.path), source)

    return body


# Bootloader와 Fastboot에는 작업 중에 Windows의 드라이버를 연결하므로 필수 드라이버는 진단 포트에만 필요하다.
# 화면의 목록과 설치 순서. 결과의 items도 항상 이 순서다.
CATALOG = (
    Item(DRIVER, INSTALL, True, frozenset({"efs", "adv"}), _check_driver),
    Item(ADB, INSTALL, False, frozenset({"unlock", "root", "efs", "unroot", "lock", "adv", "tools"}), _check_adb),
    Item("efstools", BUNDLED, False, frozenset({"efs", "adv"}), _check_bundled("efstools")),
    Item("magisk", BUNDLED, False, frozenset({"root"}), _check_bundled("magisk")),
)

STAGES = ("unlock", "root", "efs", "unroot", "lock", "adv", "tools")
