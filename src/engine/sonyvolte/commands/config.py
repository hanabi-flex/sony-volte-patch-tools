from __future__ import annotations

import os
import re
import time
from datetime import datetime

from .. import language, locks, tools
from ..commandline import not_empty
from ..context import Context
from ..contract import EngineError, Exit, Outcome, invalid_args
from ..patches import CHANNELS, LAB, LAB_SUFFIX
from ..settings import KEYS, READ_ONLY_KEYS, TOOL_KEYS, Setting
from ..table import write_table

# 도구를 몇 개 바꾸든 검사는 모두 합쳐 이 시간 안에 끝낸다(V07-01 설계서).
_TOOL_TIMEOUT = 10.0

_REPOSITORY = re.compile(r"[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9._-]+")
_COMMIT = re.compile(r"[0-9a-fA-F]{40}")


def show_settings(context: Context) -> Outcome:
    return Outcome(
        data={
            "values": [_value(setting) for setting in context.settings.all()],
            "locks": locks.active_locks(context.folder),
        }
    )


def set_settings(context: Context) -> Outcome:
    changes = _read_changes(context)
    tool_changes = [key for key in changes if key in TOOL_KEYS]

    def require_unlocked() -> None:
        # 실행 중인 작업이 쓰는 도구를 바꾸지 않는다.
        if tool_changes and locks.active_locks(context.folder):
            raise EngineError("locked", {"key": tool_changes[0]})

    def before_write() -> None:
        require_unlocked()
        context.control.check()

    require_unlocked()
    versions = _inspect_tools(context, {key: changes[key] for key in tool_changes if changes[key]})
    context.settings.save(changes, before_write)
    return Outcome(
        data={
            "values": [
                _value(context.settings.get(key)) | ({"version": versions.get(key)} if key in TOOL_KEYS else {})
                for key in changes
            ]
        }
    )


def _value(setting: Setting) -> dict:
    return {"key": setting.key, "value": setting.value, "isDefault": setting.is_default}


def _read_changes(context: Context) -> dict[str, str]:
    words = context.values
    if not words:
        raise invalid_args("key")
    changes: dict[str, str] = {}
    for index in range(0, len(words), 2):
        key = words[index]
        if key not in KEYS or key in READ_ONLY_KEYS or key in changes or index + 1 == len(words):
            raise _invalid(key)
        changes[key] = _normalize(context, key, words[index + 1])
    _require_matching_channel(context, changes)
    return changes


def _normalize(context: Context, key: str, value: str) -> str:
    """저장할 값. 빈 값은 기본값으로 되돌리기라 검사하지 않는다."""
    if value == "":
        return value
    try:
        if any(ord(character) < 0x20 for character in not_empty(value)):
            raise ValueError
        if key == "language":
            locale = value if value == language.SYSTEM_LANGUAGE else context.languages.find(value)
            if locale is None:
                raise ValueError
            return locale
        if key == "agreement.acceptedAt" and datetime.fromisoformat(value).tzinfo is None:
            raise ValueError
        if key == "patches.repository" and not _REPOSITORY.fullmatch(value):
            raise ValueError
        if key == "patches.channel" and value not in CHANNELS:
            raise ValueError
        if key == "patches.labTag" and not value.endswith(LAB_SUFFIX):
            raise ValueError
        if key == "patches.labCommit":
            if not _COMMIT.fullmatch(value):
                raise ValueError
            return value.lower()
    except ValueError:
        raise _invalid(key) from None
    # 앱과 CLI는 다른 폴더에서 실행되므로 상대 경로를 저장하지 않는다.
    return os.path.abspath(value) if key in TOOL_KEYS else value


def _require_matching_channel(context: Context, changes: dict[str, str]) -> None:
    """실험 채널은 태그와 그 태그를 고를 때의 커밋이 함께 있어야 한다."""
    if ("patches.labTag" in changes) != ("patches.labCommit" in changes):
        raise _invalid("patches.labCommit" if "patches.labTag" in changes else "patches.labTag")
    if not {"patches.channel", "patches.labTag"} & changes.keys():
        return
    after = context.settings.preview(changes)
    if after["patches.channel"] == LAB:
        for key in ("patches.labTag", "patches.labCommit"):
            if not after[key]:
                raise _invalid(key)


def _inspect_tools(context: Context, paths: dict[str, str]) -> dict[str, str | None]:
    until = time.monotonic() + _TOOL_TIMEOUT
    versions = {}
    for key, path in paths.items():
        tool = key.removeprefix("tools.")
        found = tools.inspect(tool, context.folder.root / path, context.control, max(0.0, until - time.monotonic()))
        if found.problem:
            raise EngineError(found.problem, {"key": key}, Exit.INPUT_ERROR)
        versions[key] = found.display_version
    return versions


def _invalid(key: str) -> EngineError:
    return invalid_args(key, key=key)


def show(context: Context, outcome: Outcome) -> None:
    write_table(context.output, [(value["key"], value["value"] or "-") for value in outcome.data["values"]])
    for lock in outcome.data.get("locks", []):
        started = datetime.fromisoformat(lock["startedAt"]).astimezone()
        when = {"date": context.strings.date(started), "time": f"{started:%H:%M}"}
        context.output.line(context.strings("cli.config.lock", target=lock["target"], **when))
