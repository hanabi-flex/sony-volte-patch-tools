"""명령 하나를 실행하고 결과를 한 번 낸다."""

from __future__ import annotations

import json
import os
import signal
import sys
import unicodedata
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path

from . import bootcheck, dependencies, elevation, enginelog, history as history_files, human
from . import standard_input, updater, winapi
from .commandline import HELP, Option, Parsed, Syntax, list_of, matching, not_empty, one_of, output_mode, parse, seconds
from .commands import (
    apps,
    boot,
    bootloader,
    config,
    device,
    devices,
    efs,
    firmware,
    flash,
    history,
    image,
    patched,
    patches,
    pixelims,
    plan,
    root,
    shizuku,
    transfer,
    update,
    version,
    volte,
)
from .commands import dependencies as dependency_commands
from .context import Context
from .contract import STATUS, EngineError, Exit, Outcome, invalid_args, utc_now
from .control import Control
from .devices import ADB, BOOTLOADER, FASTBOOTD
from .language import SYSTEM_LANGUAGE, LanguageCatalog, Strings
from .output import Output
from .patches import CARRIERS, CHANNELS
from .paths import find_app_folder
from .plans import AUTO, FLASHING, MARK4, NEVER, OEM, STANDARD, partition_names
from .records import FINISHED, NEW, NONE, SOURCES
from .redact import Redactor
from .settings import Settings

QUERY_TIMEOUT = 30.0
CONNECT_TIMEOUT = 60.0
ROOT_TIMEOUT = 60.0
DETECT_TIMEOUT = 10.0
PULL_CONNECT_TIMEOUT = 30.0


@dataclass(frozen=True)
class Command:
    run: Callable[[Context], Outcome]
    show: Callable[[Context, Outcome], None]
    syntax: Syntax = Syntax()
    usage: str = ""
    timeout: float | None = QUERY_TIMEOUT
    # 실패해도 결과에 보일 값(고를 기기 목록 등)이 있는 명령.
    shows_failure: bool = False
    # 기록하는 명령은 도중에 끊지 않는다. --timeout은 명령이 변화가 없는 시간의 제한으로 쓴다.
    is_write: bool = False
    # 취소할 수 있지만 --timeout은 기록하는 명령처럼 변화가 없는 시간의 제한이다.
    limits_idle: bool = False


def _path(text: str) -> Path:
    return Path(os.path.abspath(not_empty(text)))


# 제어 문자, 줄 나눔과 UTF-8로 쓸 수 없는 문자. 전각 공백은 파일 이름에 쓰인다.
_CONTROL = {"Cc", "Cs", "Zl", "Zp"}


def _device_path(text: str) -> str:
    """기기의 /sdcard 아래 경로."""
    path = text.rstrip("/")
    names = path.split("/")
    categories = {unicodedata.category(character) for character in path}
    if names[:2] != ["", "sdcard"] or _CONTROL & categories or {"", ".", ".."} & set(names[1:]):
        raise ValueError
    return path


def _patched_name(text: str) -> str:
    if not patched.is_patched_name(text):
        raise ValueError
    return text


def _hex(length: int) -> Callable[[str], str]:
    matches = matching(rf"[0-9a-fA-F]{{{length}}}")
    return lambda text: matches(text).lower()


def _json_object(text: str) -> dict:
    value = json.loads(text)
    if not isinstance(value, dict):
        raise ValueError
    return value


def _history(text: str) -> str:
    if text not in (NEW, NONE) and not history_files.is_id(text):
        raise ValueError
    return text


# 작업 기록을 남기는 명령이 함께 받는 인수(gui-planning '작업 기록 인수').
_RECORD = (
    Option("--task", matching("[a-z0-9.]+")),
    Option("--source", one_of(*SOURCES)),
    Option("--group", matching("[A-Za-z0-9_-]{1,64}")),
    Option("--note", matching("[a-z0-9.]+"), repeats=True),
    Option("--history", _history),
)
_CONFIRMED = (Option("--yes"), *_RECORD)

_SERIAL = Option("--serial", not_empty)
_FOLDER = Option("--folder", _path)
_COMMIT = Option("--commit", _hex(40))
_CARRIER = Option("--carrier", one_of(*CARRIERS))
_SIM = Option("--sim", one_of("1", "2"))
_METHOD = Option("--method", one_of(OEM, FLASHING))
_REBOOTS = (Option("--reboot-first"), Option("--reboot-after"))
_WAIT_ROOT = Option("--wait-root", seconds)
_UPLOAD = (
    Option("--no-backup"),
    Option("--bandset", one_of("global")),
    _WAIT_ROOT,
)
_IMAGES = list_of("modem", "dsp")
_CONVERT = (Option("--input", _path), Option("--output", _path), Option("--overwrite"))
_PREPARE = (
    _FOLDER,
    Option("--keep-data"),
    Option("--exclude", _IMAGES),
    Option("--keep-only", _IMAGES),
    Option("--expect-plan", _hex(64)),
    Option("--newflasher"),
)
# 앱이 닫히기를 기다렸다가 업데이트한 뒤 앱을 다시 시작한다.
_RESTART = Option("--restart")
_UPDATE = (Option("--tag", not_empty), Option("--expect-commit", _hex(40)))

_REBOOT = (
    _SERIAL,
    # '-'로 시작하면 fastboot가 옵션으로 읽는다. 'fastboot reboot -w'는 데이터를 지운다.
    Option("--to", matching("[a-z0-9_][a-z0-9_-]{0,31}")),
    Option("--wait", seconds),
)
_PUSH = (_SERIAL, Option("--file", _path), Option("--to", _device_path))
_PULL = (_SERIAL, Option("--from", _device_path), Option("--to", _path), Option("--overwrite"))
_PULL_PATCHED = Syntax(
    (_SERIAL, Option("--to", _path), Option("--stock", _path), Option("--name", _patched_name)),
    required=("--to",),
)
_INSTALL = (_SERIAL, Option("--file", _path, repeats=True))
_PACKAGE = (_SERIAL, Option("--package", matching("[A-Za-z][A-Za-z0-9_]*([.][A-Za-z][A-Za-z0-9_]*)+")))

_UNLOCK = (_SERIAL, _METHOD, Option("--code-stdin"))
# 부팅 이미지를 확인하지 않은 채 락하는 것을 받아들인다.
_LOCK = (_SERIAL, _METHOD, Option("--allow-unverified"))
_FLASH = (
    _SERIAL,
    Option("--partition", partition_names),
    Option("--slots", list_of("a", "b")),
    Option("--file", _path),
)
_RUN_UNLOCK = Syntax((*_UNLOCK, *_REBOOTS))
_RUN_LOCK = Syntax((*_LOCK, *_REBOOTS))
_RUN_FLASH = Syntax(
    (*_FLASH, Option("--expect-sha256", _hex(64)), *_REBOOTS),
    required=("--partition", "--file", "--expect-sha256"),
)

_UNLOCK_USAGE = "[--method oem|flashing] [--code-stdin] [--serial S]"
_LOCK_USAGE = "[--method oem|flashing] [--allow-unverified] [--serial S]"
_FLASH_USAGE = "--partition P[,P...] [--slots a,b] --file F [--serial S]"
_RUN_UNLOCK_USAGE = f"[--reboot-first] [--reboot-after] {_UNLOCK_USAGE}"
_RUN_LOCK_USAGE = f"[--reboot-first] [--reboot-after] {_LOCK_USAGE}"
_RUN_FLASH_USAGE = (
    "--partition P[,P...] [--slots a,b] --file F --expect-sha256 H [--reboot-first] [--reboot-after] [--serial S]"
)

_OPEN_DIAG = (_SERIAL, Option("--variant", one_of(AUTO, STANDARD, MARK4)), Option("--wait"), _WAIT_ROOT)
_RUN_VOLTE = (
    _SERIAL,
    Option("--close-diag"),
    _WAIT_ROOT,
    Option("--reboot-after"),
    Option("--reconnect-timeout", seconds),
)

_OPEN_DIAG_USAGE = "[--variant auto|standard|mark4] [--wait] [--wait-root N] [--serial S]"
_RUN_VOLTE_USAGE = "[--close-diag] [--wait-root N] [--reboot-after] [--reconnect-timeout N] [--serial S]"

_RUN_EFS = Syntax(
    (
        _SERIAL,
        Option("--sim1", one_of(*CARRIERS)),
        Option("--sim2", one_of(*CARRIERS)),
        _COMMIT,
        *_UPLOAD,
        Option("--fixed", list_of("1", "2")),
        Option("--open-diag", one_of(AUTO, NEVER)),
        Option("--diag-timeout", seconds),
        Option("--restart"),
    ),
    required=("--commit",),
)
_EFS_UPLOAD = Syntax(
    (_SERIAL, _SIM, _CARRIER, _COMMIT, *_UPLOAD, Option("--fixed")),
    required=("--sim", "--carrier", "--commit"),
)

_RUN_EFS_USAGE = (
    "[--sim1 C] [--sim2 C] --commit SHA [--no-backup] [--bandset global] [--fixed 1,2]"
    " [--open-diag auto|never] [--diag-timeout N] [--wait-root N] [--restart] [--serial S]"
)
_EFS_UPLOAD_USAGE = (
    "--sim 1|2 --carrier C --commit SHA [--no-backup] [--bandset global] [--fixed]"
    " [--wait-root N] [--serial S]"
)

_CONVERT_USAGE = "--input F --output D [--overwrite]"
_PREPARE_USAGE = (
    "--folder D [--keep-data] [--exclude modem,dsp] [--keep-only modem,dsp] [--expect-plan H] [--newflasher]"
)
_UPDATE_USAGE = "[--tag T] [--expect-commit SHA]"
_REBOOT_USAGE = "--to system|bootloader|fastboot|recovery|<name> [--wait N] [--serial S]"
_PUSH_USAGE = f"--file F [--to {transfer.DEFAULT_FOLDER}] [--serial S]"
_PULL_USAGE = "--from P --to D [--overwrite] [--serial S]"
_PULL_PATCHED_USAGE = "--to D [--stock F] [--name N] [--serial S]"
_INSTALL_USAGE = "--file F [--file F ...] [--serial S]"
_PACKAGE_USAGE = "--package P [--serial S]"
_ITEMS_USAGE = "|".join(item.id for item in dependencies.CATALOG if item.kind == dependencies.INSTALL) + " ..."

_PLANS = {
    "run unlock": (plan.unlock, _RUN_UNLOCK, _RUN_UNLOCK_USAGE),
    "run lock": (plan.lock, _RUN_LOCK, _RUN_LOCK_USAGE),
    "run flash": (plan.run_flash, _RUN_FLASH, _RUN_FLASH_USAGE),
    "bootloader unlock": (plan.unlock, Syntax(_UNLOCK), _UNLOCK_USAGE),
    "bootloader lock": (plan.lock, Syntax(_LOCK), _LOCK_USAGE),
    "image flash": (plan.image_flash, Syntax(_FLASH, required=("--partition", "--file")), _FLASH_USAGE),
    "run efs": (plan.run_efs, _RUN_EFS, _RUN_EFS_USAGE),
    "efs upload": (plan.efs_upload, _EFS_UPLOAD, _EFS_UPLOAD_USAGE),
    "efs open-diag": (
        plan.open_diag,
        Syntax(_OPEN_DIAG),
        _OPEN_DIAG_USAGE,
    ),
    "efs close-diag": (plan.close_diag, Syntax((_SERIAL,)), "[--serial S]"),
    "run volte": (plan.volte, Syntax(_RUN_VOLTE), _RUN_VOLTE_USAGE),
    "volte enable": (plan.volte, Syntax((_SERIAL,)), "[--serial S]"),
    "firmware convert-sin": (
        plan.convert_sin,
        Syntax(_CONVERT, required=("--input", "--output")),
        _CONVERT_USAGE,
    ),
    "firmware prepare-update": (
        plan.prepare_update,
        Syntax(_PREPARE, required=("--folder",)),
        _PREPARE_USAGE,
    ),
    "patches update": (plan.update_patches, Syntax(_UPDATE), _UPDATE_USAGE),
    "patches cache clear": (plan.clear_patches, Syntax(), ""),
    "update install": (update.plan_install, Syntax((_RESTART,)), "[--restart]"),
    "dependencies install": (plan.install_dependencies, Syntax(takes_values=True), _ITEMS_USAGE),
    "dependencies remove": (plan.remove_dependencies, Syntax(takes_values=True), _ITEMS_USAGE),
    "device reboot": (device.plan_reboot, Syntax(_REBOOT, required=("--to",)), _REBOOT_USAGE),
    "files push": (transfer.plan_push, Syntax(_PUSH, required=("--file",)), _PUSH_USAGE),
    "files pull": (transfer.plan_pull, Syntax(_PULL, required=("--from", "--to")), _PULL_USAGE),
    "files pull-patched": (patched.plan_pull, _PULL_PATCHED, _PULL_PATCHED_USAGE),
    "apk install": (apps.plan_install, Syntax(_INSTALL, required=("--file",)), _INSTALL_USAGE),
    "apk uninstall": (apps.plan_uninstall, Syntax(_PACKAGE, required=("--package",)), _PACKAGE_USAGE),
    "tools optimize-apps": (apps.plan_optimize, Syntax((_SERIAL,)), "[--serial S]"),
    "tools shizuku-start": (shizuku.plan_start, Syntax((_SERIAL,)), "[--serial S]"),
    "tools pixelims-setup": (pixelims.plan_setup, Syntax((_SERIAL,)), "[--serial S]"),
}


def _device_command(
    run: Callable[[Context], Outcome],
    syntax: Syntax,
    usage: str,
    show: Callable[[Context, Outcome], None] | None = None,
) -> Command:
    """대상 기기를 바꾸는 명령."""
    options = Syntax((*syntax.options, *_CONFIRMED), required=syntax.required)
    return Command(
        run,
        show or human.show_items,
        options,
        f"{usage} [--yes]",
        None,
        # 항목마다 결과가 있는 명령만 실패해도 보인다.
        shows_failure=show is None,
        is_write=True,
    )


COMMANDS = {
    "version": Command(version.run, version.show),
    "config show": Command(config.show_settings, config.show),
    # 도구 검사에만 제한이 있고 저장은 끝까지 한다.
    "config set": Command(
        config.set_settings, config.show, Syntax(takes_values=True), "<key> <value> [<key> <value> ...]", None
    ),
    "devices list": Command(
        devices.list_devices, devices.show_list, Syntax((Option("--no-slot"),)), "[--no-slot]"
    ),
    "devices info": Command(devices.info, devices.show_info, Syntax((_SERIAL,)), "[--serial S]"),
    "devices wait": Command(
        devices.wait,
        devices.show_wait,
        Syntax(
            (
                _SERIAL,
                Option("--mode", list_of(ADB, BOOTLOADER, FASTBOOTD)),
                Option("--reconnect"),
                Option("--fail-on-other-mode"),
            )
        ),
        "[--mode adb|bootloader|fastbootd[,...]] [--serial S] [--reconnect] [--fail-on-other-mode]",
        CONNECT_TIMEOUT,
        shows_failure=True,
    ),
    "device reboot": _device_command(device.reboot, Syntax(_REBOOT, required=("--to",)), _REBOOT_USAGE),
    "run unlock": _device_command(bootloader.run_unlock, _RUN_UNLOCK, _RUN_UNLOCK_USAGE),
    "run lock": _device_command(bootloader.run_lock, _RUN_LOCK, _RUN_LOCK_USAGE),
    "run flash": _device_command(flash.run_flash, _RUN_FLASH, _RUN_FLASH_USAGE),
    "bootloader unlock": _device_command(bootloader.unlock, Syntax(_UNLOCK), _UNLOCK_USAGE),
    "bootloader lock": _device_command(bootloader.lock, Syntax(_LOCK), _LOCK_USAGE),
    "image flash": _device_command(flash.flash, Syntax(_FLASH, required=("--partition", "--file")), _FLASH_USAGE),
    "dependencies check": Command(
        dependency_commands.check,
        dependency_commands.show,
        Syntax((Option("--for", one_of(*dependencies.STAGES)),)),
        f"[--for {'|'.join(dependencies.STAGES)}]",
    ),
    "dependencies install": Command(
        dependency_commands.install,
        human.show_items,
        Syntax(_CONFIRMED, takes_values=True),
        f"{_ITEMS_USAGE} [--yes]",
        None,
        shows_failure=True,
        is_write=True,
    ),
    "dependencies remove": Command(
        dependency_commands.remove,
        human.show_items,
        Syntax(_CONFIRMED, takes_values=True),
        f"{_ITEMS_USAGE} [--yes]",
        None,
        shows_failure=True,
        is_write=True,
    ),
    "patches list": Command(
        patches.list_versions,
        patches.show_list,
        Syntax((Option("--channel", one_of(*CHANNELS)),)),
        f"[--channel {'|'.join(CHANNELS)}]",
    ),
    "patches update": Command(
        patches.update,
        patches.show_status,
        Syntax((*_UPDATE, *_CONFIRMED)),
        f"{_UPDATE_USAGE} [--yes]",
        # 받는 동안에는 제한이 없고 취소로 멈춘다.
        None,
    ),
    "patches cache clear": Command(
        patches.clear_cache, human.show_done, Syntax((Option("--yes"),)), "[--yes]", None, is_write=True
    ),
    "patches status": Command(patches.status, patches.show_status),
    "patches verify": Command(
        patches.verify,
        patches.show_verify,
        Syntax((_CARRIER, _SIM, _COMMIT), required=("--carrier", "--sim")),
        f"--carrier {'|'.join(CARRIERS)} --sim 1|2 [--commit SHA]",
        shows_failure=True,
    ),
    "update check": Command(update.check, update.show),
    "update install": Command(
        update.install, update.show, Syntax((_RESTART, Option("--yes"))), "[--restart] [--yes]", None
    ),
    "firmware inspect-folder": Command(
        firmware.inspect_folder, firmware.show_folder, Syntax((_FOLDER,), required=("--folder",)), "--folder D"
    ),
    "firmware convert-sin": Command(
        firmware.convert_sin,
        firmware.show_converted,
        Syntax((*_CONVERT, *_RECORD), required=("--input", "--output")),
        _CONVERT_USAGE,
        None,
    ),
    "firmware prepare-update": Command(
        firmware.prepare_update,
        firmware.show_prepared,
        Syntax((*_PREPARE, *_CONFIRMED), required=("--folder",)),
        f"{_PREPARE_USAGE} [--yes]",
        None,
        shows_failure=True,
        is_write=True,
    ),
    "image inspect": Command(
        image.inspect,
        image.show,
        Syntax((Option("--file", _path), Option("--stock", _path)), required=("--file",)),
        "--file F [--stock F]",
    ),
    "files push": _device_command(transfer.push, Syntax(_PUSH, required=("--file",)), _PUSH_USAGE),
    "files pull": Command(
        transfer.pull,
        transfer.show_pulled,
        Syntax((*_PULL, *_RECORD), required=("--from", "--to")),
        _PULL_USAGE,
        None,
        limits_idle=True,
    ),
    "files pull-patched": Command(
        patched.pull,
        patched.show_pulled,
        Syntax((*_PULL_PATCHED.options, *_RECORD), required=_PULL_PATCHED.required),
        _PULL_PATCHED_USAGE,
        # 기기의 연결을 기다리는 시간이다.
        PULL_CONNECT_TIMEOUT,
        shows_failure=True,
    ),
    "apk install": _device_command(apps.install, Syntax(_INSTALL, required=("--file",)), _INSTALL_USAGE),
    "apk uninstall": _device_command(apps.uninstall, Syntax(_PACKAGE, required=("--package",)), _PACKAGE_USAGE),
    "apk status": Command(apps.status, apps.show_status, Syntax(_PACKAGE, required=("--package",)), _PACKAGE_USAGE),
    "tools optimize-apps": _device_command(apps.optimize, Syntax((_SERIAL,)), "[--serial S]"),
    "tools shizuku-status": Command(shizuku.status, shizuku.show_status, Syntax((_SERIAL,)), "[--serial S]"),
    "tools shizuku-start": Command(
        shizuku.start, shizuku.show_started, Syntax((_SERIAL, *_CONFIRMED)), "[--serial S] [--yes]"
    ),
    "tools pixelims-status": Command(pixelims.status, pixelims.show_status, Syntax((_SERIAL,)), "[--serial S]"),
    "tools pixelims-setup": _device_command(pixelims.setup, Syntax((_SERIAL,)), "[--serial S]"),
    "root check": Command(root.check, root.show_check, Syntax((_SERIAL,)), "[--serial S]", ROOT_TIMEOUT),
    "boot check": Command(
        boot.check,
        boot.show_check,
        Syntax((_SERIAL, Option("--wait", seconds))),
        "[--wait N] [--serial S]",
        bootcheck.LIMIT,
    ),
    "boot inspect": Command(boot.inspect, boot.show_inspect, Syntax((_SERIAL,)), "[--serial S]", ROOT_TIMEOUT),
    "run efs": _device_command(efs.run_efs, _RUN_EFS, _RUN_EFS_USAGE),
    "run volte": _device_command(volte.run_volte, Syntax(_RUN_VOLTE), _RUN_VOLTE_USAGE),
    "efs diag-status": Command(efs.diag_status, efs.show_diag_status),
    "efs diag-setting": Command(
        efs.diag_setting, efs.show_diag_setting, Syntax((_SERIAL,)), "[--serial S]", DETECT_TIMEOUT
    ),
    "efs open-diag": _device_command(efs.open_diag, Syntax(_OPEN_DIAG), _OPEN_DIAG_USAGE, efs.show_opened),
    "efs upload": _device_command(efs.upload_sim, _EFS_UPLOAD, _EFS_UPLOAD_USAGE),
    "efs close-diag": _device_command(efs.close_diag, Syntax((_SERIAL,)), "[--serial S]"),
    "volte enable": _device_command(volte.enable, Syntax((_SERIAL,)), "[--serial S]"),
    "history list": Command(history.list_records, history.print_list),
    "history show": Command(history.show_record, history.print_record, Syntax(takes_values=True), "<id>"),
    "history finish": Command(
        history.finish_record,
        human.show_done,
        Syntax(
            (
                Option("--outcome", one_of(*FINISHED)),
                Option("--message-key", matching("[a-z0-9.]+")),
                Option("--message-args", _json_object),
            ),
            takes_values=True,
            required=("--outcome",),
        ),
        f"<id> --outcome {'|'.join(FINISHED)} [--message-key K] [--message-args JSON]",
    ),
    "history export": Command(
        history.export_records,
        history.show_exported,
        Syntax((Option("--output", _path), Option("--include-env")), takes_values=True, required=("--output",)),
        "<id> [<id> ...] --output F [--include-env]",
    ),
    "history efs-status": Command(
        history.efs_status, history.print_efs_status, Syntax((_SERIAL,), required=("--serial",)), "--serial S"
    ),
    **{f"plan {name}": Command(run, plan.show, syntax, usage) for name, (run, syntax, usage) in _PLANS.items()},
}


def main(argv: list[str]) -> int:
    output = Output(output_mode(argv))
    folder = find_app_folder()
    settings, languages = Settings(folder), LanguageCatalog(folder.lang)
    parsed, problem = Parsed(), None
    try:
        parse(argv, {name: command.syntax for name, command in COMMANDS.items()}, parsed)
        locale = parsed.options.get("--lang", SYSTEM_LANGUAGE)
        if locale != SYSTEM_LANGUAGE and not languages.find(locale):
            raise invalid_args("--lang")
        if "--reconnect" in parsed.options and not {"--serial", HELP} & parsed.options.keys():
            raise invalid_args("--serial")
        if parsed.command.startswith("run ") and "--timeout" in parsed.options:
            # 단계마다 제한 시간이 다르다.
            raise invalid_args("--timeout")
    except EngineError as error:
        problem = error

    command = COMMANDS.get(parsed.command)
    timeout = parsed.options.get("--timeout", command.timeout if command else None)
    context = Context(
        folder=folder,
        settings=settings,
        languages=languages,
        strings=Strings(languages, parsed.options.get("--lang", settings["language"]), winapi.ui_languages()),
        output=output,
        redactor=Redactor(),
        # 0은 제한 없음이다.
        control=Control(None if command and (command.is_write or command.limits_idle) else timeout or None),
        command=parsed.command,
        options=parsed.options,
        values=parsed.values,
    )
    if settings.unreadable:
        context.log_detail["unreadable"] = settings.unreadable
    context.redactor.add_serial(parsed.options.get("--serial"))
    if output.is_human and folder.has_unsafe_characters:
        output.notice(context.strings("cli.warning.path", path=folder.root))

    if problem:
        outcome = problem.to_outcome()
    elif HELP in parsed.options:
        outcome = Outcome()
    else:
        _listen(context)
        outcome = context.attempt(lambda: command.run(context))

    # 화면에 보인 뒤에 남겨야 로그가 느려도 앱이 기다리지 않는다.
    result = _build_result(context, parsed.command, outcome)
    if output.is_human:
        _show(context, command, outcome, wants_help=problem is None and HELP in parsed.options)
    else:
        output.result(result)
    enginelog.write(folder, context.redactor, result, _log_detail(context, outcome))
    return int(outcome.exit_code)


def _listen(context: Context) -> None:
    signal.signal(signal.SIGINT, lambda *_: context.control.cancel())
    if not context.output.is_human:
        standard_input.listen(context.inbox)


def _build_result(context: Context, command: str, outcome: Outcome) -> dict:
    return {
        "type": "result",
        "time": utc_now(),
        "command": command,
        "exitCode": int(outcome.exit_code),
        "status": STATUS[outcome.exit_code],
        "reason": outcome.reason,
        "args": outcome.args,
        "items": outcome.items,
        "cancelRequested": context.control.cancel_requested,
        # 조회와 설정 변경은 작업 기록을 만들지 않는다.
        "historyId": outcome.history_id,
        "warnings": [*(["path-chars"] if context.folder.has_unsafe_characters else []), *outcome.warnings],
        "data": outcome.data,
    }


def _show(context: Context, command: Command | None, outcome: Outcome, wants_help: bool) -> None:
    if wants_help:
        human.show_help(context, {name: item.usage for name, item in COMMANDS.items()})
        return
    if command is None and not outcome.args.get("command") and outcome.args.get("name") == "command":
        # 명령 없이 실행했다. 표준 출력을 받는 스크립트에는 결과가 없어야 하므로 표준 오류로 안내한다.
        context.output.notice(context.strings("cli.help.usage"))
        context.output.notice(context.strings("cli.error.usage"))
        return
    if command and (outcome.exit_code == Exit.DONE or (command.shows_failure and (outcome.data or outcome.items))):
        command.show(context, outcome)
    if outcome.exit_code != Exit.DONE:
        human.show_problem(context, outcome)


def _log_detail(context: Context, outcome: Outcome) -> dict:
    # 틀린 인수에는 잘못 붙여 넣은 언락 코드가 있을 수 있어 남기지 않는다.
    args = {} if outcome.reason == "invalid-args" else outcome.args
    return context.log_detail | args


def run() -> None:
    """프로그램 진입점."""
    if sys.argv[1:2] == [elevation.ARGUMENT]:
        os._exit(elevation.serve(sys.argv[2:]))
    if sys.argv[1:2] == [updater.ARGUMENT]:
        os._exit(updater.serve())
    code = main(sys.argv[1:])
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.flush()
        except (OSError, ValueError):
            pass
    # 표준 입력이나 네트워크를 기다리는 스레드가 남아 있어도 바로 끝낸다.
    os._exit(code)
