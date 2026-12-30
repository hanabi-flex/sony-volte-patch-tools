"""지금 부팅한 이미지가 순정인지 보는 명령(docs/gui-planning.md '부팅 이미지 확인'). 기기를 바꾸지 않는다."""

from __future__ import annotations

from .. import bootcheck, bootimage, bootread, connection, stock, su
from ..bootcheck import BUILD, DIGEST, MODIFIED, REPLACEABLE, REQUIRED, ROOTED, STOCK, UNKNOWN, VBMETA_DIGEST
from ..context import Context
from ..contract import EngineError, Exit, Outcome
from ..control import TimedOut
from ..devices import ADB, MODE_LABELS, Choice, Device, DeviceScanner
from ..process import ToolTimeout
from ..steps import read_step
from ..table import write_table

_INTERVAL = 1.0
_QUERY_TIMEOUT = 5.0


def check(context: Context) -> Outcome:
    limit = context.control.timeout or 0
    device = None
    if "--wait" in context.options:
        choice = _wait(context, context.options["--wait"])
        serial, device = context.options.get("--serial") or bootcheck.serial_of(choice), choice.target
        if device is None:
            return Outcome(data=bootcheck.unknown(context, serial, bootcheck.NOT_CONNECTED).fields())
    # 기다린 시간은 확인의 제한 시간에 넣지 않는다.
    limited = context.with_control(connection.patient(context.control, limit))
    return Outcome(data=bootcheck.run(limited, device).fields())


def _wait(context: Context, seconds: float) -> Choice:
    """기기가 ADB로 연결되기를 기다린다. --json이어도 USB 디버깅 승인까지 기다린다. seconds가 0이면 제한이 없다."""
    limited = context.with_control(connection.patient(context.control, seconds))
    choice, mode = Choice(), MODE_LABELS[ADB]
    scanner = DeviceScanner(limited)
    with read_step(context, "wait", "common.step.wait", mode=mode) as step:
        if context.output.is_human:
            context.output.notice(context.strings("common.step.wait", mode=mode))
        try:
            while True:
                try:
                    choice = scanner.find_adb(context.options.get("--serial"))
                except ToolTimeout:
                    pass
                except EngineError as error:
                    if error.reason == "tool-missing":
                        raise
                if choice.target or choice.reason == "device-multiple":
                    break
                limited.control.wait(_INTERVAL)
        except TimedOut:
            step.status = "failed"
    return choice


def inspect(context: Context) -> Outcome:
    if context.control.timeout is None:
        context = context.with_control(connection.patient(context.control, 0))
    scanner = DeviceScanner(context)
    device = scanner.find_adb(context.options.get("--serial")).require()
    properties = _read_properties(scanner, device)
    build, suffix = properties.get(BUILD), properties.get("ro.boot.slot_suffix", "")
    data = {
        "partitions": [],
        "build": build,
        "securityPatch": properties.get("ro.build.version.security_patch"),
        "slot": {"_a": "a", "_b": "b"}.get(suffix),
        "referenceSaved": False,
        "denial": None,
    }
    outcome = su.confirm(context, scanner, device)
    outcome.data = data | outcome.data
    if outcome.exit_code != Exit.DONE:
        return outcome
    # 슬롯을 모르면 어느 파티션으로 부팅했는지 알 수 없다.
    can_read = bool(properties) and suffix in ("", "_a", "_b")
    found = bootread.read(context, device, suffix) if can_read else bootread.Found()
    outcome.data["partitions"] = [
        {"partition": name, "state": state, "expected": found.expected.get(name)}
        for name, state in found.states.items()
    ]
    outcome.data["referenceSaved"] = _save(context, device.serial, properties, found)
    return outcome


def _read_properties(scanner: DeviceScanner, device: Device) -> dict[str, str]:
    try:
        completed = scanner.shell(device, ("getprop",), _QUERY_TIMEOUT)
    except ToolTimeout:
        return {}
    return bootcheck.parse_properties(completed.stdout) if completed.exit_code == 0 else {}


def _save(context: Context, serial: str, properties: dict[str, str], found: bootread.Found) -> bool:
    """기준과 순정이 아닌 파티션을 저장하고 기준을 저장했는지 돌려준다."""
    build = properties.get(BUILD)
    conditions = _conditions(properties, found)
    if found.vbmeta_digest and found.vbmeta_digest != properties.get(VBMETA_DIGEST, "").lower():
        context.log_detail["vbmetaDigest"] = "mismatch"
    is_met = all(conditions.values())
    is_refused = False in conditions.values()
    if not is_met:
        context.log_detail["unmet"] = [name for name, value in conditions.items() if not value]

    def change(saved: dict) -> dict:
        changed = [name for name, state in found.states.items() if state == MODIFIED]
        # 이번에 읽지 못한 파티션은 앞서 순정이 아니었으면 그대로 둔다.
        changed += [
            name for name in stock.modified_in(saved, build)
            if name not in changed and found.states.get(name, UNKNOWN) == UNKNOWN
        ]  # fmt: skip
        known_build = build or (saved["modified"] or {}).get("build")
        saved = saved | {"modified": {"build": known_build, "partitions": changed} if changed else None}
        if is_met:
            saved["reference"] = {
                "build": build,
                "vbmetaDigest": found.vbmeta_digest,
                "partitions": found.expected,
                "unread": [name for name, state in found.states.items() if state == UNKNOWN],
            }
        elif is_refused:
            saved["reference"] = None
        return saved

    return stock.update(context, serial, change) and is_met


def _conditions(properties: dict[str, str], found: bootread.Found) -> dict[str, bool | None]:
    """기준을 저장할 조건. 읽지 못해 확인하지 못한 것은 None이다. 하나라도 거짓이면 있던 기준도 지운다."""
    build, states = properties.get(BUILD), found.vbmetas.values()
    if MODIFIED in states:
        is_signed = False
    else:
        is_signed = None if UNKNOWN in states or found.vbmeta_digest is None else True
    return {
        "build": None if build is None else bootimage.is_build(build),
        "vbmeta": is_signed,
        "digest": _matches_bootloader(properties, found, is_signed) if properties else None,
    }


def _matches_bootloader(properties: dict[str, str], found: bootread.Found, is_signed: bool | None) -> bool | None:
    """부트로더가 알린 해시가 루트로 읽어 계산한 값과 같고 빠진 것이 없는지."""
    reported = bootcheck.boot_digests(properties)
    if any(name in found.expected and name not in reported for name in REQUIRED):
        return False
    is_known = is_signed is not None
    for name, digest in reported.items():
        if name in REPLACEABLE:
            continue
        if name in found.actual:
            if found.actual[name] != digest:
                return False
        elif is_signed and name not in found.states:
            # vbmeta를 모두 읽었는데 기대값이 없는 파티션이다.
            return False
        else:
            is_known = False
    return True if is_known else None


def show_check(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    if data["state"] == STOCK:
        line = text("common.boot.stock")
    elif data["cause"] == ROOTED:
        line = text("common.lock.rooted.title")
    elif data["cause"] == DIGEST:
        line = text("cli.boot.modified", partitions=", ".join(data["partitions"]))
    else:
        line = text("cli.boot.unknown")
    context.output.line(line)


def show_inspect(context: Context, outcome: Outcome) -> None:
    text = context.strings
    write_table(
        context.output,
        [(item["partition"], text(f"cli.boot.state.{item['state']}")) for item in outcome.data["partitions"]],
    )
