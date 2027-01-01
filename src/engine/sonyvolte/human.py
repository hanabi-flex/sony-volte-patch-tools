"""사람이 읽는 도움말과 오류. 문구는 앱과 같은 언어 파일에서 읽는다."""

from __future__ import annotations

from .context import Context
from .contract import Exit, Outcome
from .devices import ADB
from .settings import TOOL_KEYS
from .table import write_table

_USAGE_WIDTH = 80

_ERROR_KEYS = {
    "invalid-args": "cli.error.args",
    "timeout": "cli.error.timeout",
    "command-failed": "cli.error.command",
    "output-error": "cli.error.command",
    "network": "cli.error.network",
    "http": "cli.error.http",
    "ratelimit": "common.profile.error.ratelimit",
    "device-not-found": "cli.error.nodevice",
    "device-other-mode": "cli.error.othermode",
    "device-other-serial": "cli.error.otherserial",
    "device-multiple": "cli.error.multiple",
    "unauthorized": "cli.error.unauthorized",
    "driver-failed": "common.run.driver.body",
    "driver-missing": "cli.error.driver",
    "tool-missing": "common.run.toolmissing.body",
    "file-missing": "common.file.missing",
    "fastboot-missing": "settings.tools.nofastboot",
    "locked": "settings.error.locked",
    "save-failed": "common.run.savefailed.body",
    "history-unreadable": "history.detail.error",
    "root-denied": "adv.error.root",
    "device-lost": "cli.error.nodevice",
    "integrity": "adv.efs.error.cache",
    "cache-missing": "adv.efs.error.cache",
    "plan-changed": "tools.update.error.changed",
    "confirm-needed": "cli.error.confirm",
    "history-unwritable": "common.run.history.body",
    "output-exists": "cli.error.exists",
    "file-multiple": "cli.error.pullmultiple",
    "stock-mismatch": "cli.error.pullmismatch",
    "patch-unfinished": "cli.error.pullunfinished",
    "storage-locked": "cli.error.pulllocked",
    "notfound": "cli.error.notfound",
    "tag-moved": "cli.error.tagmoved",
    "uac": "deps.reason.uac",
    "verify": "deps.reason.verify",
    "missing": "deps.reason.missing",
    "inuse": "deps.reason.inuse",
    "user-action": "cli.error.consent",
    "diag-not-found": "adv.diag.error.port",
    "diag-multiple": "common.efs.diagmultiple.body",
    "diag-open-failed": "common.efs.diagopen.body",
    "backup-failed": "common.efs.backup.failed.body",
    "partition-check": "common.flash.error.partition",
    "boot-modified": "common.run.bootmodified.body",
    "boot-unverified": "cli.error.bootunverified",
    "app-archived": "tools.optimize.error.archived",
    "app-unreadable": "tools.optimize.error.package",
    "update-unsupported": "settings.about.manual",
    "app-running": "cli.error.apprunning",
}

_BOOTLOADER_COMMANDS = ("run unlock", "run lock", "bootloader unlock", "bootloader lock")

# 작업 중에 드라이버를 연결하는 명령. 필수 프로그램의 문구에 나오는 버튼은 터미널에 없다.
_CONNECTING_COMMANDS = ("run unlock", "run lock", "run flash", "device reboot")

# 이유가 같아도 명령에 따라 다른 문구.
_COMMAND_KEYS = {
    ("save-failed", "config set"): "settings.error.save",
    ("integrity", "patches update"): "common.profile.error.integrity.download",
    ("integrity", "update install"): "settings.about.error.integrity",
    ("locked", "update install"): "settings.about.error.locked",
    # 자세한 까닭은 로그에 있다.
    ("command-failed", "firmware convert-sin"): "adv.sin.error.convert",
    ("tool-missing", "firmware prepare-update"): "tools.update.error.newflasher.missing",
    ("recheck", "dependencies remove"): "cli.error.notremovable",
    ("recheck", "plan dependencies remove"): "cli.error.notremovable",
    ("output-exists", "files pull"): "cli.error.pullexists",
    ("not-applied", "tools shizuku-start"): "tools.shizuku.error.start",
    ("not-applied", "tools pixelims-setup"): "tools.shizuku.error.start",
    ("integrity", "tools pixelims-setup"): "common.pixelims.error.hash",
    **{
        (reason, "tools pixelims-setup"): "common.pixelims.error.download"
        for reason in ("network", "http", "ratelimit")
    },
    ("not-applied", "efs close-diag"): "efs.diag.log.resetfailed",
    **{("uac", command): "cli.error.consent" for command in _CONNECTING_COMMANDS},
    **{("device-not-found", command): "adv.bootloader.error.wait" for command in _BOOTLOADER_COMMANDS},
    **{("not-applied", command): "adv.bootloader.error.rejected" for command in _BOOTLOADER_COMMANDS},
}

# 재확인에서 기기가 달라졌다.
_MISMATCH_KEYS = {"serial": "cli.error.otherserial", "mode": "cli.error.othermode"}

# 기기를 바꾸는 명령이 도중에 끊기면 적용됐는지 알 수 없다고 알린다.
_FASTBOOT_COMMANDS = (*_BOOTLOADER_COMMANDS, "run flash", "image flash")
_DEVICE_COMMANDS = (
    *("device reboot", "files push", "apk install", "apk uninstall", "tools optimize-apps", "tools pixelims-setup"),
    *_BOOTLOADER_COMMANDS,
    *("run flash", "image flash", "run efs", "efs upload", "efs open-diag", "efs close-diag"),
    *("run volte", "volte enable"),
)
# 기기에 드라이버를 연결하지 못한 이유.
_DRIVER_REASONS = ("uac", "driver-failed", "driver-missing", "locked")
_UNKNOWN_KEYS = {"timeout": "common.run.timeout.body", "device-lost": "common.run.devicelost.body"}

# 이유 하나에 문구가 여럿이면 cause로 고른다.
_CAUSE_KEYS = {
    ("history-unreadable", "folder"): "history.error.body",
    ("folder-unusable", "nosin"): "tools.update.folder.nosin",
    ("folder-unusable", "readonly"): "tools.update.folder.readonly",
    ("folder-unusable", "unsafe"): "tools.update.folder.unsafe",
    ("folder-unusable", "images"): "tools.update.opt.keeponly.missing",
    ("folder-unusable", "tadump"): "tools.update.opt.keeponly.tadump",
    ("folder-unusable", "missing"): "tools.update.folder.failed",
    ("folder-unusable", "read"): "tools.update.folder.failed",
}


def show_help(context: Context, usages: dict[str, str]) -> None:
    """usages는 명령 이름과 인수 표기다."""
    text, output = context.strings, context.output
    output.line(text("cli.help.usage"))
    output.line()
    rows: list[tuple[str, ...]] = []
    for command, usage in usages.items():
        syntax, description = f"  {command} {usage}".rstrip(), text(f"cli.help.{command.replace(' ', '.')}")
        # 인수가 긴 명령은 설명을 다음 줄에 두어 다른 명령의 설명이 밀려나지 않게 한다.
        rows += [(syntax, description)] if len(syntax) <= _USAGE_WIDTH else [(syntax,), ("", description)]
    write_table(output, rows)
    output.line()
    output.line(text("cli.help.options"))
    options = {"json": "", "events": "", "timeout": " N", "lang": " ko-KR", "help": ""}
    write_table(output, [(f"  --{name}{value}", text(f"cli.help.option.{name}")) for name, value in options.items()])


def show_problem(context: Context, outcome: Outcome) -> None:
    key, args = problem_message(outcome, context.command) or ("cli.error.engine", {})
    message = context.strings(key, **context.strings.resolve(args))
    # 앱 화면의 문구에서 둘째 줄은 앱의 버튼을 누르라는 안내다.
    is_app_only = outcome.reason == "recheck" and not key.startswith("cli.")
    waits_other_mode = ADB not in context.options.get("--mode", (ADB,)) or context.command in _FASTBOOT_COMMANDS
    if key == "cli.error.othermode" and waits_other_mode:
        # Android가 아닌 모드를 기다렸으므로 Android로 재부팅하라는 둘째 줄은 맞지 않는다.
        is_app_only = True
    context.output.notice(message.partition("\n")[0] if is_app_only else message)
    if outcome.reason == "invalid-args":
        context.output.notice(context.strings("cli.error.usage"))


def problem_message(outcome: Outcome, command: str) -> tuple[str, dict] | None:
    """실패와 취소를 알리는 문구의 키와 인자. 완료이면 None이다."""
    if outcome.exit_code == Exit.CANCELLED:
        return "cli.cancelled", {}
    if outcome.exit_code == Exit.DONE:
        return None
    if command == "device reboot" and outcome.exit_code == Exit.PARTIAL and outcome.reason != "unauthorized":
        # 재부팅은 했다.
        return f"adv.reboot.result.{'driver' if outcome.reason in _DRIVER_REASONS else 'timeout'}", {}
    if command in _DEVICE_COMMANDS and outcome.reason in _UNKNOWN_KEYS:
        return _UNKNOWN_KEYS[outcome.reason], {}
    if outcome.reason is None and outcome.exit_code == Exit.PARTIAL:
        # 앞서 실패한 SIM이 남은 채로 이번 실행은 마쳤다.
        return "common.status.partial", {}
    if (outcome.reason, outcome.args.get("cause")) == ("not-applied", "missing"):
        return "tools.shizuku.need.app", {}
    if own_key := _COMMAND_KEYS.get((outcome.reason, command)):
        return own_key, {}
    key = outcome.args.get("key")
    if outcome.reason == "tool-invalid":
        if key == "tools.magisk":
            return "settings.tools.invalid.apk", {}
        if key == "tools.newflasher":
            return "tools.update.newflasher.invalid", {}
        return "settings.tools.invalid", {"name": {"key": f"settings.{key}"} if key in TOOL_KEYS else key}
    if outcome.reason == "recheck" and (changed := _MISMATCH_KEYS.get(outcome.data.get("mismatch"))):
        return changed, {}
    if outcome.reason == "recheck":
        return "adv.efs.error.cache" if "carrier" in outcome.args else "adv.flash.error.file", {}
    if (outcome.reason, outcome.args.get("action")) == ("user-action", "root-consent"):
        return "adv.error.root", {}
    args = dict(outcome.args)
    if args.get("command") and outcome.reason == "invalid-args":
        # 모르는 명령은 인수 이름 대신 입력한 말을 보인다.
        args["name"] = args["command"]
    if package := args.get("package"):
        args["app"] = f"{args['name']} ({package})" if args.get("name") else package
    problem = _CAUSE_KEYS.get((outcome.reason, args.get("cause"))) or _ERROR_KEYS.get(outcome.reason or "")
    return problem or "cli.error.engine", args


def show_done(context: Context, outcome: Outcome) -> None:
    context.output.line(context.strings("common.status.done"))


def show_items(context: Context, outcome: Outcome) -> None:
    """항목마다 이름과 결과."""
    text = context.strings
    write_table(
        context.output,
        [
            (text(item["nameKey"], **text.resolve(item["args"])), text(f"common.status.{item['status']}"))
            for item in outcome.items
        ],
    )
