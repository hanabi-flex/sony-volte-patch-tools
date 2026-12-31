from __future__ import annotations

from .. import devices
from ..connection import Replug, Waiter
from ..context import Context
from ..contract import Exit, Outcome, invalid_args
from ..control import Cancelled
from ..devices import ADB, DeviceScanner
from ..table import write_table


def list_devices(context: Context) -> Outcome:
    scanner = DeviceScanner(context)
    scanner.require_fastboot()
    found = [scanner.describe(device) for device in scanner.scan()]
    if "--no-slot" not in context.options:
        found = scanner.read_slots(found)
    context.log_detail["devices"] = len(found)
    return Outcome(data={"devices": [device.fields() for device in found]})


def info(context: Context) -> Outcome:
    scanner = DeviceScanner(context)
    device = scanner.find_adb(context.options.get("--serial")).require()
    return Outcome(data=scanner.describe(device).details())


def wait(context: Context) -> Outcome:
    scanner = DeviceScanner(context)
    modes, serial = context.options.get("--mode", (ADB,)), context.options.get("--serial")
    if modes != (ADB,):
        if "--reconnect" in context.options and ADB not in modes:
            # Fastboot는 연결 번호가 없어 다시 연결된 것을 가리지 못한다.
            raise invalid_args("--reconnect")
        scanner.require_fastboot()
    labels = ", ".join(devices.MODE_LABELS[mode] for mode in modes)
    step = {"id": "wait", "kind": "read", "nameKey": "common.step.wait", "args": {"mode": labels}}
    context.output.event("step", **step, phase="start")
    status = "failed"
    try:
        if context.output.is_human:
            context.output.notice(context.strings("common.step.wait", mode=labels))
        outcome = Waiter(
            context,
            scanner,
            modes,
            serial,
            departure=Replug(context, serial) if "--reconnect" in context.options else None,
            fails_on_other_mode="--fail-on-other-mode" in context.options,
            # 연결됐는지만 알린다. 드라이버는 이어서 부르는 명령이 연결한다.
            driverless=modes,
        ).run()
        if outcome.exit_code == Exit.DONE:
            status = "done"
        return outcome
    except Cancelled:
        status = "skipped"
        raise
    finally:
        context.output.event("step", **step, phase="end", status=status)


def show_list(context: Context, outcome: Outcome) -> None:
    if outcome.data["devices"]:
        _write_devices(context, outcome.data["devices"])
    else:
        context.output.line(context.strings("common.device.none"))


def show_info(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    unknown = text("common.device.model.unknown")

    def choose_text(value: bool | None, yes: str, no: str) -> str:
        return unknown if value is None else text(yes if value else no)

    write_table(
        context.output,
        [
            (text("common.device.col.model"), _model(data, unknown)),
            (text("common.device.col.serial"), data["serial"]),
            (text("cli.device.build"), data["build"] or unknown),
            (text("cli.device.patch"), data["securityPatch"] or unknown),
            (
                text("cli.device.bootloader"),
                choose_text(data["bootloaderLocked"], "cli.device.locked", "cli.device.unlocked"),
            ),
            (
                text("cli.device.oemunlock"),
                choose_text(data["oemUnlockAllowed"], "cli.device.allowed", "cli.device.notallowed"),
            ),
        ],
    )


def show_wait(context: Context, outcome: Outcome) -> None:
    device = outcome.data.get("device")
    if outcome.exit_code == Exit.DONE:
        context.output.line(context.strings("common.device.ok.title"))
    if outcome.data.get("devices"):
        _write_devices(context, outcome.data["devices"])
    elif device:
        _write_devices(context, [device])


def _write_devices(context: Context, found: list[dict]) -> None:
    text = context.strings
    unknown = text("common.device.model.unknown")
    header = [text(f"common.device.col.{name}") for name in ("serial", "mode", "state", "model")]
    rows = [
        # --serial에 그대로 쓸 수 있게 터미널에는 전체 시리얼을 보인다.
        (
            device["serial"],
            devices.MODE_LABELS[device["mode"]],
            device["state"],
            _model(device, unknown),
            device["build"] or unknown,
        )
        for device in found
    ]
    write_table(context.output, [(*header, text("cli.device.build")), *rows])


def _model(device: dict, unknown: str) -> str:
    name, code = device["modelName"], device["modelCode"]
    return f"{name} ({code})" if name else code or unknown
