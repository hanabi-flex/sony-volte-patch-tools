"""
기기마다 저장한 순정 기준과 마지막 언루팅 기록(docs/gui-planning.md '부팅 이미지 확인'의 data\\stock\\).

내용은 reference(기준), modified(순정이 아니었던 파티션)와 unrooted(마지막 언루팅)이고 없으면 None이다. 저장하지 못해도
명령의 결과는 바뀌지 않는다.
"""

from __future__ import annotations

import re
from collections.abc import Callable, Iterable
from pathlib import Path

from . import files, history
from .context import Context
from .paths import AppFolder
from .records import local_now

# 이 파티션에 기록하면 앞서 한 언루팅이 더는 지금 상태를 뜻하지 않는다.
_ROOTABLE = ("boot", "init_boot", "vendor_boot", "vendor_kernel_boot")

# 1 IV와 5 IV는 다른 펌웨어의 것으로 바꿔 쓰므로 순정이 아니라고 하지 않는다.
REPLACEABLE = ("modem", "dsp")

_TEXT_OR_NONE = (str, type(None))
_SECTIONS: dict[str, dict] = {
    "reference": {"build": str, "vbmetaDigest": str, "partitions": dict, "unread": list},
    "modified": {"build": _TEXT_OR_NONE, "partitions": list},
    "unrooted": {"partition": str, "at": str, "build": _TEXT_OR_NONE},
}
_LOCK_TIMEOUT = 3.0
_SLOT_SUFFIX = re.compile(r"_[ab]$")


def load(folder: AppFolder, serial: str) -> dict:
    """저장된 내용. 파일이 없거나 읽을 수 없으면 모두 None이다."""
    try:
        return _read(_path(folder, serial))
    except (OSError, files.Unreadable):
        return _nothing()


def update(context: Context, serial: str, change: Callable[[dict], dict]) -> bool:
    """파일을 잠그고 다시 읽은 내용을 change가 돌려준 것으로 바꾼다. 저장하지 못했으면 엔진 로그에 남기고 거짓이다."""
    path = _path(context.folder, serial)
    try:
        with files.file_lock(context.folder.stock / "guard.lock", _LOCK_TIMEOUT):
            try:
                saved = _read(path)
            except files.Unreadable as error:
                if error.newer:
                    raise
                saved = _nothing()
            changed = change(saved)
            if changed != saved:
                files.write_json(path, {"formatVersion": files.FORMAT_VERSION, **changed})
            return True
    except files.Unreadable:
        context.log_detail["stockFile"] = "newer"
    except OSError as error:
        context.log_detail["stockFile"] = type(error).__name__
    return False


def is_same_build(first: str | None, second: str | None) -> bool:
    """둘 가운데 하나라도 모르면 같은 것으로 본다."""
    return first is None or second is None or first == second


def modified_in(saved: dict, build: str | None) -> list[str]:
    """그 빌드에서 순정이 아니었던 파티션."""
    modified = saved["modified"]
    return modified["partitions"] if modified and is_same_build(modified["build"], build) else []


def note_write(context: Context, serial: str, partition: str) -> None:
    """파티션에 기록하기 직전에 부른다. 마지막 언루팅을 지우고, 그 파티션을 순정으로 읽어 둔 것도 더는 믿지 않는다."""
    name = _SLOT_SUFFIX.sub("", partition)

    def change(saved: dict) -> dict:
        reference = saved["reference"]
        if reference and name in reference["partitions"] and name not in (*REPLACEABLE, *reference["unread"]):
            # 부팅 해시로 알 수 있는 파티션이면 그 값이 기준과 같을 때 다시 순정으로 본다.
            reference = reference | {"unread": [*reference["unread"], name]}
        return saved | {"reference": reference, "unrooted": None if name in _ROOTABLE else saved["unrooted"]}

    update(context, serial, change)


def save_unrooted(context: Context, serial: str, partitions: Iterable[str], build: str | None) -> None:
    """두 슬롯의 언루팅을 마쳤다. build는 플래싱하기 전에 ADB로 읽은 값이고 모르면 None이다."""
    names = [_SLOT_SUFFIX.sub("", name) for name in partitions]
    unrooted = {"partition": ", ".join(names), "at": local_now(), "build": build}

    def change(saved: dict) -> dict:
        modified = saved["modified"]
        left = [name for name in modified["partitions"] if name not in names] if modified else []
        return saved | {"modified": modified | {"partitions": left} if left else None, "unrooted": unrooted}

    update(context, serial, change)


def _path(folder: AppFolder, serial: str) -> Path:
    return folder.stock / f"{history.serial_hash(serial)}.json"


def _nothing() -> dict:
    return dict.fromkeys(_SECTIONS)


def _read(path: Path) -> dict:
    content = files.read_json(path) or {}
    found = {name: content.get(name) for name in _SECTIONS}
    if not all(section is None or _is_whole(section, _SECTIONS[name]) for name, section in found.items()):
        raise files.Unreadable
    return found


def _is_whole(section: object, fields: dict) -> bool:
    if not isinstance(section, dict) or not fields.keys() <= section.keys():
        return False
    if not all(isinstance(section[name], kind) for name, kind in fields.items()):
        return False
    lists = [value for value in section.values() if isinstance(value, list)]
    return all(isinstance(name, str) for value in lists for name in value)
