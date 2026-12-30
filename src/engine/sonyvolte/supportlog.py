"""
지원용 로그(V06-01-004). 작업 기록 여러 건을 고른 언어의 텍스트 하나로 만든다.

기록은 저장할 때 이미 가렸지만 남에게 보내는 파일이므로 다 만든 글 전체를 다시 가린다. 오래된 엔진이 남겼거나
바깥에서 고친 기록에는 가리지 않은 값이나 형식이 틀린 값이 있을 수 있다.
"""

from __future__ import annotations

import json
import os
import re
import winreg
from collections.abc import Iterable, Iterator
from contextlib import suppress
from datetime import datetime
from functools import partial
from pathlib import Path
from urllib.parse import quote

from . import __version__, dependencies, recordtext
from .context import Context
from .contract import EngineError
from .history import STEP_OPEN, STEP_UPLOAD, Record, serial_hash
from .language import Strings
from .records import CLI, local_now
from .redact import DOTS, USB_ID, Redactor

_TITLE = "SONY VoLTE Patch Tools"

_STEP_BACKUP = "common.step.efs.backup"
# 단계 이벤트가 없는 모뎀 데이터 백업의 단계 상태.
_BACKUP_STATUS = {"off": "skipped", "reused": "done"}

_STATE_KEYS = {
    dependencies.INSTALLED: "deps.status.installed",
    dependencies.MISSING: "common.status.none",
    dependencies.ERROR: "deps.status.error",
}

_WINDOWS_KEY = r"SOFTWARE\Microsoft\Windows NT\CurrentVersion"
_MACHINE_KEY = r"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"
_FIRST_WINDOWS_11 = 22000

_BAD_TIME = (TypeError, ValueError, OSError, OverflowError)

_TOKEN = re.compile(r"[0-9A-Za-z]+(?:[._:-][0-9A-Za-z]+)*")
_WORD = re.compile(r"[0-9A-Za-z]+")
_SERIAL = r"((?=\S*\d)[0-9A-Za-z][\w.:-]{5,})"
# 도구의 명령과 출력에서 시리얼이 오는 자리. 어느 기기의 것인지 몰라도 가린다.
_SERIAL_PLACES = (
    re.compile(r"\b(?:adb|fastboot)(?:\.exe)?\"?[ \t]+-s[ \t]+\"?" + _SERIAL, re.IGNORECASE),
    re.compile(r"serial(?:no|[ _-]?number)?\]?[ \t]*[:=][ \t]*\[?" + _SERIAL, re.IGNORECASE),
    re.compile(
        r"(?<!\S)"
        + _SERIAL
        + r"(?:\t| {2,})[ \t]*(?:device|unauthorized|authorizing|offline|recovery|sideload|fastbootd?)\b"
    ),
    re.compile(USB_ID + _SERIAL + r"(?<![.:])", re.IGNORECASE),
)

_HIDDEN_CODE = f"0x{DOTS}"
_UNLOCK = re.compile(r"(\boem[ \t]+unlock[ \t]+[\"']?)(0x\w+|[0-9a-f]{8,}\w*)", re.IGNORECASE)
_CODE = re.compile(r"\b0x[0-9a-f]{16}\b", re.IGNORECASE)

# 다른 계정이나 다른 PC의 폴더, 8.3 이름과 Git Bash 형식의 경로. 이름에 공백이 있을 수 있어 경로에 쓸 수 없는
# 글자가 나올 때까지를 이름으로 본다.
_USER_FOLDER = re.compile(
    r"(?:[a-z]:|(?:[\\/](?:mnt|cygdrive))?[\\/][a-z](?=[\\/]))?[\\/]+Users[\\/]+[^\\/:*?\"<>|\r\n]+", re.IGNORECASE
)
# PC의 경로. 드라이브, 네트워크 폴더, Git Bash 형식이나 기록할 때 이미 바꾼 사용자 폴더로 시작한다. 닫는 따옴표나
# 공백 뒤의 '/'부터는 기기의 경로일 수 있어 넣지 않는다.
_LOCAL_PATH = re.compile(
    r"((?<![a-z0-9])[a-z]:(?=[\\/])"
    r"|%USERPROFILE%"
    r"|(?<![:\w\\])\\{2,4}(?:[?.]\\{1,2}UNC\\{1,2})?(?=\w)"
    r"|(?:(?<![:\w/])|(?<=\bfile:))//(?=\w)"
    r"|(?<![\w./\\])(?:/mnt|/cygdrive)?/[a-z](?=/))"
    r"((?:(?![a-z]:[\\/]|'(?:[\s:;,.)\]]|$)|\s/)[^:*?\"<>|\r\n])*)",
    re.IGNORECASE | re.MULTILINE,
)


def build(context: Context, records: list[Record], pc: str | None) -> str:
    strings = context.strings
    app = context.folder.version or strings("common.device.model.unknown")
    versions = strings("history.version.value", app=app, engine=__version__)
    header = [
        f"{_TITLE} {strings('history.export.title')}",
        versions,
        strings("history.export.time", time=_date_time(strings, local_now())),
    ]
    if pc:
        header.append(pc)
    blocks = [header]
    for record in records:
        content = record.details()
        blocks += [
            list(_summary(strings, content, versions)),
            [" · ".join(recordtext.step(strings, step)) for step in _steps(content)],
            list(_log(strings, content, record.started_at)),
        ]
    text = "\n".join("".join(f"{line}\n" for line in block) for block in blocks if block)
    return hide(context.redactor, text, {str(record.device.get("serialHash")) for record in records})


def environment(context: Context) -> str:
    """Windows와 필수 프로그램의 버전. 설정한 도구의 경로는 넣지 않는다."""
    strings = context.strings
    # 상태와 버전만 쓰므로 설치 기록은 읽지 않는다.
    items = context.control.run_all(
        [partial(dependencies.check, context, item, {}, None) for item in dependencies.CATALOG]
    )
    programs = [(strings(item["nameKey"]), item["version"] or strings(_STATE_KEYS[item["state"]])) for item in items]
    return " · ".join([_windows_name(), *(f"{name}: {version}" for name, version in programs)])


def write(path: Path, text: str) -> None:
    """임시 이름으로 쓴 뒤 바꿔 넣는다. 같은 이름의 파일은 덮어쓴다."""
    temporary = path.parent / f"{path.name}.{os.getpid()}.tmp"
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        # 해석할 수 없는 파일 이름의 글자가 섞여 있어도 저장한다.
        temporary.write_bytes(text.encode("utf-8", "backslashreplace"))
        os.replace(temporary, path)
    except OSError as error:
        raise EngineError("save-failed") from error
    finally:
        with suppress(OSError):
            temporary.unlink(missing_ok=True)


def hide(redact: Redactor, text: str, serial_hashes: Iterable[str]) -> str:
    """시리얼, IMEI, 언락 코드와 사용자 폴더를 가린다."""
    hashes = set(serial_hashes)
    tokens = {*_TOKEN.findall(text), *_WORD.findall(text)}
    serials = [token for token in tokens if serial_hash(token) in hashes]
    serials += [serial for place in _SERIAL_PLACES for serial in place.findall(text)]
    for serial in serials:
        redact.add_serial(serial)

    # 도구가 받은 코드를 오류에 되풀이할 수 있으므로 명령에서 찾은 코드는 다른 자리에서도 가린다.
    codes = {code.lower().removeprefix("0x") for _, code in _UNLOCK.findall(text)}
    text = _UNLOCK.sub(rf"\g<1>{_HIDDEN_CODE}", text)
    for code in codes:
        if len(code) >= 8:
            text = re.sub(f"(?:0x)?{re.escape(code)}", _HIDDEN_CODE, text, flags=re.IGNORECASE)
    text = _CODE.sub(_HIDDEN_CODE, text)
    return _hide_user_names(redact.user_names, _USER_FOLDER.sub("%USERPROFILE%", redact(text)))


def _hide_user_names(names: Iterable[str], text: str) -> str:
    """사용자 폴더 밖의 경로에 든 PC 사용자 이름. 문서 폴더를 다른 드라이브로 옮긴 PC의 앱 폴더 등이다."""
    found = "|".join(re.escape(form) for form in sorted(_name_forms(names), key=len, reverse=True))
    if not found:
        return text
    # 이름 바로 뒤에 조사가 이어질 수 있어 영문자와 숫자만 이름의 일부로 본다.
    name = re.compile(rf"(?<![a-z0-9%])(?:{found})(?![a-z0-9])", re.IGNORECASE | re.ASCII)
    return _LOCAL_PATH.sub(lambda path: path[1] + name.sub("%USERNAME%", path[2]), text)


def _name_forms(names: Iterable[str]) -> Iterator[str]:
    """이름과, file: 주소와 8.3 이름에 쓰는 모양. 긴 것부터 찾아야 이름의 일부만 바뀌지 않는다."""
    for name in names:
        yield from {name, quote(name), name.replace(" ", "%20")}
        short = re.sub(r"[ .]", "", name)[:6]
        yield from (f"{short}~{number}" for number in range(1, 10))


def _summary(strings: Strings, content: dict, exporter_versions: str) -> Iterator[str]:
    yield f"{recordtext.task(strings, content)} ({content['id']})"
    result = [
        f"{strings('history.field.result')} {recordtext.outcome(strings, content)}",
        _exit_code(strings, content),
        _date_time(strings, content["startedAt"]),
        recordtext.duration(strings, content),
    ]
    yield " · ".join(part for part in result if part)

    device = content.get("device")
    if device:
        model = device.get("model") or strings("common.device.model.unknown")
        parts = [str(part) for part in (model, device.get("maskedSerial"), device.get("build")) if part]
        yield f"{strings('history.field.device')} {' · '.join(parts)}"
    if content.get("source") == CLI and content["task"] != CLI:
        # 스킬과 CLI가 VoLTE 패치의 작업 이름을 쓰면 이름으로는 실행 위치를 알 수 없다.
        yield f"{strings('history.field.source')} {recordtext.source(strings, content)}"
    versions = _as_dict(content.get("versions"))
    if versions.get("app") and versions.get("engine"):
        saved = strings("history.version.value", app=versions["app"], engine=versions["engine"])
        if saved != exporter_versions:
            yield f"{strings('history.field.version')} {saved}"

    for name, value in (content.get("inputs") or {}).items():
        if value not in (None, "", [], {}):
            label = recordtext.phrase(strings, f"history.field.input.{name}", fallback=name)
            yield f"{label}: {_input(strings, value)}"
    backup = _as_dict(content.get("backup"))
    if backup.get("path"):
        yield strings("common.efs.backup.log.location", path=backup["path"])

    error = _as_dict(content.get("error"))
    if error.get("messageKey"):
        message = _first_line(recordtext.phrase(strings, error["messageKey"], error.get("messageArgs"), ""))
        # 없어진 문구의 키는 보이지 않는다.
        if message:
            yield message


def _exit_code(strings: Strings, content: dict) -> str | None:
    """
    결과와 맞지 않는 종료 코드는 보이지 않는다. 실패하거나 멈춘 명령 없이 단계를 떠난 기록의 0과, 다시 시도해 마친
    기록에 남은 실패한 명령의 코드다.
    """
    code = content.get("exitCode")
    if code is None or (code == 0) != (content["outcome"] == "done"):
        return None
    return strings("common.log.exitcode", code=code)


def _input(strings: Strings, value: object) -> str:
    if isinstance(value, list):
        return ", ".join(_input(strings, item) for item in value)
    # 설치 항목은 이름의 문구 키다.
    return strings(value) if isinstance(value, str) else json.dumps(value, ensure_ascii=False)


def _steps(content: dict) -> list[dict]:
    steps = list(content.get("steps") or [])
    names = [step["nameKey"] for step in steps]
    status = _BACKUP_STATUS.get(str(_as_dict(content.get("backup")).get("state")))
    if status and _STEP_BACKUP not in names:
        after = (index for index, name in enumerate(names) if name in (STEP_OPEN, STEP_UPLOAD))
        steps.insert(next(after, len(steps)), {"nameKey": _STEP_BACKUP, "status": status})
    return steps


def _log(strings: Strings, content: dict, started_at: datetime) -> Iterator[str]:
    entries = content.get("log")
    for entry in entries if isinstance(entries, list) else []:
        if not isinstance(entry, dict):
            continue
        line = entry.get("line")
        prefix = recordtext.phrase(strings, f"common.log.prefix.{line}", fallback=line or "")
        if "text" in entry:
            body = " ".join(str(entry["text"]).splitlines())
        else:
            body = _first_line(recordtext.phrase(strings, entry.get("key") or "", entry.get("args")))
        time = _log_time(strings, entry.get("at"), started_at)
        yield " ".join(part for part in (time, prefix, body) if part)


def _log_time(strings: Strings, at: object, started_at: datetime) -> str:
    """시작한 날이 아니면 날짜도 적는다. 기록은 나중에 이어 쓸 수 있다."""
    try:
        local = datetime.fromisoformat(at).astimezone()
        is_same_day = local.date() == started_at.astimezone().date()
    except _BAD_TIME:
        return str(at or "")
    return f"{local:%H:%M:%S}" if is_same_day else _date_time(strings, at)


def _date_time(strings: Strings, value: str) -> str:
    try:
        local = datetime.fromisoformat(value).astimezone()
    except _BAD_TIME:
        return value
    return f"{strings.date(local)} {local:%H:%M:%S}"


def _first_line(message: str) -> str:
    """둘째 줄부터는 화면의 버튼을 누르라는 안내라 이 파일에는 맞지 않는다."""
    return message.partition("\n")[0]


def _as_dict(value: object) -> dict:
    return value if isinstance(value, dict) else {}


def _windows_name() -> str:
    """예: Windows 11 Pro 24H2 x64."""
    name = str(_registry(_WINDOWS_KEY, "ProductName") or "Windows")
    build = str(_registry(_WINDOWS_KEY, "CurrentBuildNumber") or "")
    if build.isdecimal() and int(build) >= _FIRST_WINDOWS_11:
        # Windows 11의 레지스트리에도 Windows 10으로 적혀 있다.
        name = name.replace("Windows 10", "Windows 11")
    # x64 엔진을 ARM64 PC에서 실행하면 환경 변수는 x64로 보인다.
    machine = str(_registry(_MACHINE_KEY, "PROCESSOR_ARCHITECTURE") or "").replace("AMD64", "x64")
    return " ".join(part for part in (name, _registry(_WINDOWS_KEY, "DisplayVersion"), machine) if part)


def _registry(key: str, name: str) -> object:
    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as opened:
            return winreg.QueryValueEx(opened, name)[0]
    except OSError:
        return None
