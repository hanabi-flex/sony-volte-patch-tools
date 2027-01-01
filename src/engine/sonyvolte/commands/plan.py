"""plan으로 시작하는 명령. 표준 입력을 읽지 않고 기기와 PC에 아무것도 기록하지 않는다."""

from __future__ import annotations

import os
from pathlib import Path

from .. import dependencies, firmware, images, installers, models, plans, sin, tools, upload
from ..context import Context
from ..contract import EngineError, Exit, Outcome, invalid_args
from ..devices import ADB, BOOTLOADER, FASTBOOTD, MODE_LABELS, Device, DeviceScanner, choose
from ..driver_connection import connectable_modes
from ..github import GitHub, checked_format
from ..patches import SIMS, PatchCache, find_target, sim_path
from ..plans import Plan
from ..process import ToolTimeout
from ..table import write_table


def run_flash(context: Context) -> Outcome:
    # 기기를 찾기 전에 인수부터 검사한다.
    plans.flash_targets(context.options["--partition"], context.options.get("--slots", ()))
    return flash_plan(context, find_device(context, FASTBOOTD)).to_outcome()


def flash_plan(context: Context, device: Device) -> Plan:
    options = context.options
    partitions = plans.flash_targets(options["--partition"], options.get("--slots", ()))
    path = options["--file"]
    try:
        is_same = images.read(path, context.control).sha256 == options["--expect-sha256"]
    except EngineError as error:
        if error.reason != "file-missing":
            raise
        is_same = False
    if not is_same:
        raise _changed("file", name=path.name)
    return plans.flash(device, partitions, path.name, "--reboot-after" in options)


def image_flash(context: Context) -> Outcome:
    options = context.options
    partitions = plans.flash_targets(options["--partition"], options.get("--slots", ()))
    path = options["--file"]
    if not tools.exists(path):
        raise EngineError("file-missing", {"name": path.name}, Exit.INPUT_ERROR)
    return plans.flash(find_device(context, FASTBOOTD), partitions, path.name, reboot_after=False).to_outcome()


def unlock(context: Context) -> Outcome:
    if "--code-stdin" in context.options and context.options.get("--method") == plans.FLASHING:
        raise invalid_args("--code-stdin")
    return bootloader_plan(context, find_device(context, BOOTLOADER), plans.UNLOCK).to_outcome()


def lock(context: Context) -> Outcome:
    return bootloader_plan(context, find_device(context, BOOTLOADER), plans.LOCK).to_outcome()


def bootloader_plan(context: Context, device: Device, action: str) -> Plan:
    options = context.options
    method = options.get("--method", plans.OEM)
    return plans.bootloader(device, action, method, "--code-stdin" in options, "--reboot-after" in options)


def run_efs(context: Context) -> Outcome:
    carriers = chosen_sims(context.options)
    opens_diag = context.options.get("--open-diag", plans.AUTO) == plans.AUTO
    return _upload(context, carriers, opens_diag=opens_diag, closes_diag=True)


def efs_upload(context: Context) -> Outcome:
    return _upload(context, chosen_sims(context.options), opens_diag=False, closes_diag=False)


def chosen_sims(options: dict) -> dict[int, str]:
    """업로드할 SIM과 통신사. run efs와 efs upload의 인수를 함께 받는다."""
    if "--sim" in options:
        return {int(options["--sim"]): options["--carrier"]}
    carriers = {slot: options[f"--sim{slot}"] for slot in SIMS if f"--sim{slot}" in options}
    if not carriers:
        raise invalid_args("--sim1")
    if not {int(slot) for slot in options.get("--fixed", ())} <= carriers.keys():
        raise invalid_args("--fixed")
    return carriers


def _upload(context: Context, carriers: dict[int, str], *, opens_diag: bool, closes_diag: bool) -> Outcome:
    upload.verify_profiles(context, carriers)
    # EFS 패치의 옵션 확인 화면은 기기를 연결하기 전에 부르므로 기기를 찾지 못해도 계획을 돌려준다.
    device = try_find_device(context)
    return upload_plan(context, device, carriers, opens_diag=opens_diag, closes_diag=closes_diag).to_outcome()


def upload_plan(
    context: Context, device: Device | None, carriers: dict[int, str], *, opens_diag: bool, closes_diag: bool
) -> Plan:
    options = context.options
    opening = plans.open_diag(plans.AUTO, _is_mark4(device)) if opens_diag else []
    return plans.upload(
        device,
        {slot: (carrier, sim_path(carrier, slot)) for slot, carrier in carriers.items()},
        backs_up="--no-backup" not in options,
        diag=opening if closes_diag else None,
    )


def open_diag(context: Context) -> Outcome:
    variant = context.options.get("--variant", plans.AUTO)
    # 명령어를 고른 때는 기기에 따라 달라지지 않는다. 앱은 기기 없이도 명령어 상자를 채운다.
    device = try_find_device(context) if variant == plans.AUTO else None
    return open_diag_plan(variant, device).to_outcome()


def open_diag_plan(variant: str, device: Device | None) -> Plan:
    return Plan(
        commands=plans.open_diag(variant, _is_mark4(device)),
        targets=[plans.device_target(device)] if device else [],
    )


def close_diag(context: Context) -> Outcome:
    return plans.close_diag(try_find_device(context)).to_outcome()


def volte(context: Context) -> Outcome:
    options = context.options
    # 앱은 기기 없이도 명령어 상자를 채운다.
    return plans.volte(try_find_device(context), "--close-diag" in options, "--reboot-after" in options).to_outcome()


def convert_sin(context: Context) -> Outcome:
    source = context.options["--input"]
    output = sin.output_path(source, context.options["--output"])
    return Plan(
        commands=[],
        outputs=[{"path": str(output), "exists": os.path.lexists(output)}],
    ).to_outcome()


def prepare_update(context: Context) -> Outcome:
    cleanup = firmware.plan_from(context.options, context.settings, context.folder, context.control)
    cleanup.require(context.options.get("--expect-plan", cleanup.digest))
    return Plan(
        deletes=[
            {
                "path": deletion.item.path,
                "bytes": None if deletion.item.is_folder else deletion.item.size,
                "pattern": deletion.pattern,
            }
            for deletion in cleanup.deletions
        ],
        delete_files=cleanup.files,
        delete_folders=cleanup.folders,
        keeps=[{"pattern": pattern, "count": count} for pattern, count in cleanup.keeps.items()],
        digest=cleanup.digest,
    ).to_outcome()


def find_device(context: Context, mode: str) -> Device:
    """mode로 연결된 기기. --reboot-first이면 그 모드로 재부팅할 ADB 기기도 받는다."""
    scanner = DeviceScanner(context)
    scanner.require_fastboot()
    modes = (mode, ADB) if "--reboot-first" in context.options else (mode,)
    driverless = connectable_modes(context, (mode,))
    return scanner.describe(choose(scanner.scan(), modes, context.options.get("--serial"), driverless).require())


def try_find_device(context: Context) -> Device | None:
    try:
        scanner = DeviceScanner(context)
        device = scanner.find_adb(context.options.get("--serial")).target
        return scanner.describe(device) if device else None
    except (EngineError, ToolTimeout):
        return None


def _is_mark4(device: Device | None) -> bool:
    return device is not None and models.is_mark4(device.model_code)


def _changed(mismatch: str, **args: object) -> EngineError:
    """실행 직전의 재확인과 같은 이유로 끝낸다(gui-planning '묶음 실행 명령'의 재확인)."""
    return EngineError("recheck", args, data={"mismatch": mismatch})


def show(context: Context, outcome: Outcome) -> None:
    text, output, data = context.strings, context.output, outcome.data
    unknown = text("common.device.model.unknown")
    rows = [_target_row(context, target, unknown) for target in data["targets"]]
    rows += [_output_row(context, item) for item in data["outputs"]]
    if data.get("version"):
        rows.append((text("home.update.latest"), data["version"]))
    if data["planHash"]:
        rows.append(
            (
                text("tools.update.confirm.keeponly.delete"),
                text("tools.update.confirm.keeponly.delete.value", files=data["deleteFiles"], dirs=data["deleteDirs"]),
            )
        )
    rows += [
        (text("tools.update.confirm.keeponly.keep"), text("tools.update.confirm.keeponly.keep.value", **keep))
        for keep in data["keeps"]
    ]
    write_table(output, rows)
    for item in data["deletes"]:
        output.line(f"  {item['path']}")
    if data["commands"]:
        output.line(text("common.command.label"))
        for command in data["commands"]:
            output.line(f"  {command}")
    if data["wipesData"]:
        output.notice(text("adv.bootloader.confirm.wipe"))
    if plans.PARTITION_RISK in outcome.warnings:
        output.notice(text("adv.flash.confirm.risk"))


def _output_row(context: Context, item: dict) -> tuple[str, ...]:
    text, path = context.strings, Path(item["path"])
    if path.parent == context.folder.patch_cache:
        # 프로필은 커밋마다 새 폴더에 저장하므로 덮어쓰지 않는다.
        return text("cli.patches.commit"), path.name
    return text("history.field.input.file"), item["path"], text("adv.sin.overwrite.title") if item["exists"] else ""


def _target_row(context: Context, target: dict, unknown: str) -> tuple[str, str]:
    text = context.strings
    if target["kind"] == "device":
        name = target["modelName"] or target["modelCode"] or unknown
        value = text("adv.confirm.device.value", model=name, mode=MODE_LABELS[target["mode"]])
        return text("adv.confirm.device"), value
    if target["kind"] == "partition":
        return text("adv.flash.confirm.partition"), target["partition"]
    carrier = text(f"common.carrier.{target['carrier'].lower()}")
    return (
        text(f"common.efs.sim{target['slot']}"),
        text("efs.confirm.sim.value", carrier=carrier, path=target["path"]),
    )


def update_patches(context: Context) -> Outcome:
    options = context.options
    github = GitHub(context.control, context.settings["patches.repository"])
    with checked_format():
        target = find_target(github, options.get("--tag"), options.get("--expect-commit"))
    folder = context.folder.patch_cache / target.commit
    return Plan(outputs=[{"path": str(folder), "exists": os.path.lexists(folder)}]).to_outcome()


def clear_patches(context: Context) -> Outcome:
    try:
        entries = PatchCache(context.folder, context.control).entries()
        deletes = [
            {"path": path.name, "bytes": None if path.is_dir() else path.stat().st_size, "pattern": None}
            for path in entries
        ]
    except OSError as error:
        raise EngineError("command-failed", {"command": "patches cache clear", "code": error.winerror}) from error
    folders = sum(item["bytes"] is None for item in deletes)
    return Plan(deletes=deletes, delete_files=len(deletes) - folders, delete_folders=folders).to_outcome()


def install_dependencies(context: Context) -> Outcome:
    items = dependencies.select(context.values)
    return Plan(commands=installers.commands(context, installers.INSTALL, items)).to_outcome()


def remove_dependencies(context: Context) -> Outcome:
    items = dependencies.select(context.values)
    dependencies.require_removable(context, items)
    adb = context.folder.tools / installers.PLATFORM_TOOLS
    deletes = [
        {"path": str(adb.relative_to(context.folder.root)), "bytes": None, "pattern": None}
        for item in items
        if item.id == dependencies.ADB
    ]
    return Plan(
        commands=installers.commands(context, installers.REMOVE, items),
        deletes=deletes,
        delete_folders=len(deletes),
    ).to_outcome()
