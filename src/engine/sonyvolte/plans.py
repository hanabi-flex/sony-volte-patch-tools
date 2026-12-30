"""
기기와 PC를 바꾸지 않고 실행할 명령과 바뀔 항목을 정한다(docs/gui-planning.md의 'plan').

명령 문자열은 보여 주는 데만 쓰고 실행에는 쓰지 않는다.
"""

from __future__ import annotations

import re
from collections.abc import Iterable
from dataclasses import dataclass, field

from .contract import Outcome, invalid_args
from .devices import ADB, Device
from .redact import DOTS

PARTITION_RISK = "partition-risk"

STANDARD = "standard"
MARK4 = "mark4"
AUTO = "auto"
NEVER = "never"

UNLOCK = "unlock"
LOCK = "lock"

OEM = "oem"
FLASHING = "flashing"

# 재부팅해도 남는 진단 포트 설정.
DIAG_SETTING = "persist.usb.eng"

# 백업하는 모뎀 데이터.
MODEM_PARTITIONS = ("fsc", "fsg", "modemst1", "modemst2")
_BOOT_PARTITIONS = ("boot", "init_boot", "vendor_boot")
_PARTITION = re.compile(r"[a-z0-9_]{1,36}")
_SLOT_SUFFIX = re.compile(r"_[ab]$")

# 표준 명령어를 보내고 이만큼 지나도 진단 포트가 열리지 않았으면 기기가 USB 연결 모드를 바꿨다가 되돌린다.
SWITCH_AFTER = 10
# 진단 포트가 열리면 USB 제조사 번호가 바뀌는 것으로 보고 Sony의 번호가 남아 있을 때만 바꾼다. 이 조건은 실기기에서
# 확인하는 중이다(docs/실기기 확인.md의 E7). 포트를 여는 동안 ADB가 끊기므로 기기 안에서 뒤에 남겨 실행한다.
_SWITCH = (
    f'nohup sh -c "sleep {SWITCH_AFTER}; grep -q 0x0fce /config/usb_gadget/g1/idVendor'
    ' && svc usb setFunctions mtp && sleep 5 && svc usb setFunctions" >/dev/null 2>&1 &'
)
_DIAG_CONFIG = "setprop sys.usb.config diag,diag_mdm,diag_mdm2,qdss,qdss_mdm,serial_cdev,dpl,rmnet,adb"

# adb shell에 넘기는 인수. 표준 명령어는 기기의 셸이 나누도록 문자열 하나로 넘긴다.
OPEN_DIAG = {
    STANDARD: (f"su -c '{_SWITCH} {_DIAG_CONFIG}'",),
    MARK4: ("su", "-c", "setprop", DIAG_SETTING, "1"),
}
CLOSE_DIAG = ("su", "-c", "setprop", DIAG_SETTING, "0")
VOLTE = tuple(
    ("su", "-c", "setprop", f"persist.dbg.{name}_avail_ovr", "1") for name in ("ims", "volte", "vt", "wfc")
)

# 언락 코드는 받지도 보이지도 않는다.
_HIDDEN_CODE = f"0x{DOTS}"


@dataclass
class Plan:
    commands: list[str] = field(default_factory=list)
    targets: list[dict] = field(default_factory=list)
    outputs: list[dict] = field(default_factory=list)
    deletes: list[dict] = field(default_factory=list)
    delete_files: int = 0
    delete_folders: int = 0
    keeps: list[dict] = field(default_factory=list)
    digest: str | None = None
    needs_reboot: bool = False
    wipes_data: bool = False
    warnings: list[str] = field(default_factory=list)

    def to_outcome(self) -> Outcome:
        data = {
            "commands": self.commands,
            "targets": self.targets,
            "outputs": self.outputs,
            "deletes": self.deletes,
            "deleteFiles": self.delete_files,
            "deleteDirs": self.delete_folders,
            "keeps": self.keeps,
            "planHash": self.digest,
            "needsReboot": self.needs_reboot,
            "wipesData": self.wipes_data,
        }
        return Outcome(data=data, warnings=self.warnings)


def shell(arguments: tuple[str, ...]) -> str:
    """화면에 보이는 셸 명령. 공백이 든 인수는 하나로 보이게 큰따옴표로 묶는다."""
    return " ".join(("adb shell", *map(_quote, arguments)))


def _quote(argument: str) -> str:
    if " " not in argument:
        return argument
    escaped = argument.replace('"', '\\"')
    return f'"{escaped}"'


def backup_command(partition: str) -> str:
    return f'adb exec-out su -c "cat /dev/block/by-name/{partition}"'


def upload_command(path: str) -> str:
    return f'EfsTools uploadDirectory -i "{path}" -o / -v --verify'


def device_target(device: Device) -> dict:
    return {"kind": "device", **device.fields()}


def partition_names(text: str) -> tuple[str, ...]:
    """--partition의 값. 형식이 다르거나 겹치면 ValueError다."""
    names = tuple(text.split(","))
    if len(set(names)) != len(names) or not all(_PARTITION.fullmatch(name) for name in names):
        raise ValueError
    return names


def flash_targets(partitions: tuple[str, ...], slots: tuple[str, ...]) -> list[str]:
    """기록할 파티션 이름을 기록하는 순서대로."""
    if not slots:
        return list(partitions)
    if any(_SLOT_SUFFIX.search(name) for name in partitions):
        raise invalid_args("--slots")
    return [f"{name}_{slot}" for name in partitions for slot in slots]


def flash_command(partition: str, file_name: str) -> str:
    return f'fastboot flash {partition} "{file_name}"'


def flash(device: Device, partitions: Iterable[str], file_name: str, reboot_after: bool) -> Plan:
    names = list(partitions)
    is_risky = any(_SLOT_SUFFIX.sub("", name) not in _BOOT_PARTITIONS for name in names)
    return Plan(
        commands=[
            *(["adb reboot fastboot"] if device.mode == ADB else []),
            *(flash_command(name, file_name) for name in names),
            *(["fastboot reboot"] if reboot_after else []),
        ],
        targets=[device_target(device), *({"kind": "partition", "partition": name} for name in names)],
        needs_reboot=device.mode == ADB or reboot_after,
        warnings=[PARTITION_RISK] if is_risky else [],
    )


def bootloader(device: Device, action: str, method: str, has_code: bool, reboot_after: bool) -> Plan:
    """action은 UNLOCK이나 LOCK이다."""
    command = f"fastboot {method} {action}"
    return Plan(
        commands=[
            *(["adb reboot bootloader"] if device.mode == ADB else []),
            f"{command} {_HIDDEN_CODE}" if has_code else command,
            *(["fastboot reboot"] if reboot_after else []),
        ],
        targets=[device_target(device)],
        needs_reboot=device.mode == ADB or reboot_after,
        wipes_data=True,
    )


def open_diag(variant: str, is_mark4: bool) -> list[str]:
    """실행될 수 있는 명령. auto는 Xperia 1 IV와 5 IV에서만 전용 명령어를 이어서 실행한다."""
    return [shell(OPEN_DIAG[name]) for name in open_variants(variant, is_mark4)]


def open_variants(variant: str, is_mark4: bool) -> list[str]:
    if variant == AUTO:
        return [STANDARD, *([MARK4] if is_mark4 else [])]
    return [variant]


def upload(
    device: Device | None, sims: dict[int, tuple[str, str]], *, backs_up: bool, diag: list[str] | None
) -> Plan:
    """
    sims는 SIM 번호마다 통신사와 저장소 경로다. diag는 진단 포트를 여는 명령이고, None이면 이 실행이
    진단 포트 설정을 바꾸거나 되돌리지 않는다.
    """
    commands = [backup_command(name) for name in (MODEM_PARTITIONS if backs_up else ())]
    commands += diag or []
    commands += [upload_command(path) for _, path in sims.values()]
    if diag is not None:
        commands.append(shell(CLOSE_DIAG))
    targets = [
        {"kind": "efs", "slot": slot, "carrier": carrier, "path": f"{path}/"} for slot, (carrier, path) in sims.items()
    ]
    return Plan(commands=commands, targets=[*([device_target(device)] if device else []), *targets])


def close_diag(device: Device | None) -> Plan:
    return Plan(commands=[shell(CLOSE_DIAG)], targets=[device_target(device)] if device else [])


def volte(device: Device | None, closes_diag: bool, reboot_after: bool) -> Plan:
    return Plan(
        commands=[
            *([shell(CLOSE_DIAG)] if closes_diag else []),
            *map(shell, VOLTE),
            *(["adb reboot"] if reboot_after else []),
        ],
        targets=[device_target(device)] if device else [],
        needs_reboot=reboot_after,
    )
