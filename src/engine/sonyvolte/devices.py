"""ADB와 Fastboot에 연결된 기기 조회(docs/gui-planning.md '기기를 세는 기준'). 기기를 바꾸는 명령은 보내지 않는다."""

from __future__ import annotations

import re
import time
from dataclasses import dataclass, replace
from pathlib import Path

from . import bootimage, models, tools, usbdriver
from .context import Context
from .contract import EngineError, Exit
from .control import TimedOut
from .process import Completed, ToolTimeout
from .redact import mask_serial

ADB = "adb"
RECOVERY = "recovery"
BOOTLOADER = usbdriver.BOOTLOADER
FASTBOOTD = usbdriver.FASTBOOTD

# 문구의 {mode}에 넣는 표기.
MODE_LABELS = {ADB: "ADB", RECOVERY: "Recovery", BOOTLOADER: "Bootloader", FASTBOOTD: "Fastboot"}

DEVICE = "device"
UNAUTHORIZED = "unauthorized"
OFFLINE = "offline"
# Bootloader나 Fastboot로 연결됐지만 Windows 드라이버가 없어 fastboot에 보이지 않는다. mode는 USB 번호로 정한 임시 값이다.
NO_DRIVER = "no-driver"

ADB_LIST = ("devices", "-l")

# 서버를 새로 띄우는 첫 조회는 몇 초 걸린다.
_LIST_TIMEOUT = 20.0
_QUERY_TIMEOUT = 5.0
# 모든 기기의 current-slot을 합친 시간.
_SLOT_TIMEOUT = 2.0

_ADB_LINE = re.compile(
    r"(?P<serial>\S.*?)\s+(?P<state>device|unauthorized|authorizing|offline|connecting|recovery|sideload|rescue"
    r"|bootloader|host|unknown|no permissions)(?=[\s;]|$)(?P<rest>.*)"
)
_FASTBOOT_LINE = re.compile(r"(?P<serial>\S+)\s+(?P<mode>fastbootd?)(?=\s|$)")
_TRANSPORT = re.compile(r"\btransport_id:(\d+)")
_PRODUCT = re.compile(r"^(?:\(bootloader\)\s*)?product:\s*(\S+)\s*$", re.IGNORECASE | re.MULTILINE)
_CURRENT_SLOT = re.compile(r"^(?:\(bootloader\)\s*)?current-slot:\s*_?([ab])\s*$", re.MULTILINE)
_SLOT_SUFFIXES = {"_a": "a", "_b": "b"}
# product를 모르는 Bootloader도 remote 오류로는 답한다.
_PRODUCT_ANSWERED = re.compile(
    r"^(?:\(bootloader\)\s*)?product:|remote:|unknown variable", re.IGNORECASE | re.MULTILINE
)
_USERSPACE = re.compile(r"^is-userspace:\s*yes\s*$", re.MULTILINE)
# 이 변수가 없는 Bootloader는 remote 오류로 답한다.
_ANSWERED = re.compile(r"is-userspace:|remote:|unknown variable", re.IGNORECASE)
# 기기가 없으면 fastboot는 이 안내를 출력하고 나타날 때까지 기다렸다가 묻는다.
_WAITING = "< waiting for"
_PROPERTY = re.compile(r"^\[([^\]]+)\]: \[(.*)\]$", re.MULTILINE)


@dataclass(frozen=True)
class Device:
    serial: str
    mode: str
    state: str
    # 같은 기기를 다시 꽂으면 바뀌는 ADB 연결 번호.
    transport: str | None = None
    # 저장된 키로 인증하는 중. 이미 허용한 기기도 연결할 때 잠깐 거친다.
    is_authorizing: bool = False
    # Fastboot 기기가 두 모드 가운데 어느 것인지 답하지 않았으면 거짓이고 mode는 Bootloader다.
    is_mode_known: bool = True
    model_code: str | None = None
    build: str | None = None
    security_patch: str | None = None
    bootloader_locked: bool | None = None
    oem_unlock_allowed: bool | None = None
    # ADB이면 지금 부팅한 슬롯, Bootloader와 Fastboot이면 다음에 부팅할 슬롯(a, b).
    slot: str | None = None

    @property
    def masked_serial(self) -> str:
        return mask_serial(self.serial)

    @property
    def model_name(self) -> str | None:
        model = models.find(self.model_code)
        return model.name if model else None

    def is_same_connection(self, other: Device) -> bool:
        """그사이 끊어지거나 재부팅하지 않은 같은 연결인지."""
        return (
            self.serial == other.serial
            and self.mode == other.mode
            and self.transport == other.transport
            and self.state not in (OFFLINE, NO_DRIVER)
        )

    def fields(self) -> dict:
        model = models.find(self.model_code)
        return {
            "serial": self.serial,
            "maskedSerial": self.masked_serial,
            "mode": self.mode,
            "state": self.state,
            "modelCode": self.model_code,
            "modelName": self.model_name,
            "build": self.build,
            "expectedPartition": model.partition if model else None,
            "modelTraits": models.traits(self.model_code),
            "slot": self.slot,
        }

    def details(self) -> dict:
        return self.fields() | {
            "securityPatch": self.security_patch,
            "bootloaderLocked": self.bootloader_locked,
            "oemUnlockAllowed": self.oem_unlock_allowed,
        }


class _Detached(Exception):
    """조회하는 동안 기기가 끊겼다. 그사이 다시 연결됐어도 다음 조회에서 새로 찾는다."""


class DeviceScanner:
    def __init__(self, context: Context):
        self._context = context
        self._adb = tools.locate("adb", context.settings, context.folder).path
        self._fastboot = tools.fastboot_path(self._adb)
        if not tools.exists(self._adb):
            raise EngineError("tool-missing", {"name": self._adb.name})
        self._fastboot_modes: dict[str, str] = {}
        # getvar product에 답하지 않은 기기.
        self._silent: set[str] = set()

    def tool_for(self, device: Device) -> Path:
        """그 모드의 기기에 명령을 보내는 도구."""
        return self._fastboot if device.mode in (BOOTLOADER, FASTBOOTD) else self._adb

    def require_fastboot(self) -> None:
        if not tools.exists(self._fastboot):
            raise EngineError("tool-missing", {"name": self._fastboot.name})

    def scan(self, strict: bool = True) -> list[Device]:
        """
        보이는 기기를 모두 돌려준다. 모델과 빌드는 describe로 읽는다.
        strict가 거짓이면 Fastboot를 조회하지 못해도 ADB 기기만으로 계속한다.
        """
        found = self._scan_adb()
        try:
            found += self._scan_fastboot({device.serial for device in found})
        except (EngineError, ToolTimeout):
            if strict:
                raise
        found += self._scan_driverless({device.serial.casefold() for device in found})
        for device in found:
            self._context.redactor.add_serial(device.serial)
        return found

    def find_adb(self, serial: str | None) -> Choice:
        """ADB로 답을 읽을 기기. Fastboot 조회는 다른 모드로 연결됐는지 알리는 데만 쓴다."""
        return choose(self.scan(strict=False), (ADB,), serial)

    def shell(self, device: Device, arguments: tuple[str, ...], timeout: float) -> Completed:
        """기기를 바꾸지 않는 셸 명령."""
        return self._run(self._adb, ("-s", device.serial, "shell", *arguments), timeout)

    def describe(self, device: Device) -> Device:
        """승인된 ADB 기기의 속성과 Bootloader 기기의 모델을 읽는다. 읽지 못한 값은 None으로 둔다."""
        if device.state == NO_DRIVER:
            return device
        if device.mode == BOOTLOADER and device.is_mode_known:
            return replace(device, model_code=self._bootloader_model(device.serial))
        if device.mode != ADB or device.state != DEVICE:
            return device
        try:
            completed = self.shell(device, ("getprop",), _QUERY_TIMEOUT)
        except (EngineError, ToolTimeout):
            return device
        properties = dict(_PROPERTY.findall(completed.stdout))

        def text(name: str) -> str | None:
            return properties.get(name, "").strip() or None

        def flag(name: str) -> bool | None:
            return {"0": False, "1": True}.get(properties.get(name, "").strip())

        display_id = text("ro.build.display.id")
        return replace(
            device,
            model_code=text("ro.product.model"),
            build=bootimage.read_build(display_id) if display_id else None,
            security_patch=text("ro.build.version.security_patch"),
            bootloader_locked=flag("ro.boot.flash.locked"),
            oem_unlock_allowed=flag("sys.oem_unlock_allowed"),
            slot=_SLOT_SUFFIXES.get(text("ro.boot.slot_suffix") or ""),
        )

    def read_slots(self, found: list[Device]) -> list[Device]:
        """
        describe를 거친 기기에 Bootloader와 Fastboot의 부팅 슬롯을 더한다. 슬롯 때문에 목록이 늦거나 실패하지 않게
        정한 시간까지만 읽고 나머지는 None으로 둔다.
        """
        left = self._context.control.remaining()
        if left is not None and left < _SLOT_TIMEOUT:
            return found
        until = time.monotonic() + _SLOT_TIMEOUT
        return [
            replace(device, slot=self._fastboot_slot(device, until)) if self._has_slot(device) else device
            for device in found
        ]

    def _has_slot(self, device: Device) -> bool:
        """슬롯을 물어볼 Bootloader나 Fastboot 기기인지."""
        is_fastboot = device.mode in (BOOTLOADER, FASTBOOTD) and device.state == DEVICE
        return is_fastboot and device.is_mode_known and device.serial not in self._silent

    def _fastboot_slot(self, device: Device, until: float) -> str | None:
        left = until - time.monotonic()
        if left <= 0:
            return None
        try:
            completed = self._run(self._fastboot, ("-s", device.serial, "getvar", "current-slot"), left)
        except (EngineError, ToolTimeout, TimedOut):
            return None
        found = _CURRENT_SLOT.search(f"{completed.stderr}\n{completed.stdout}")
        return found[1] if found else None

    def _scan_adb(self) -> list[Device]:
        completed = self._run(self._adb, ADB_LIST, _LIST_TIMEOUT)
        if completed.exit_code != 0:
            raise EngineError("command-failed", {"command": "adb devices", "code": completed.exit_code})
        return parse_adb_devices(completed.stdout)

    def _scan_fastboot(self, seen: set[str]) -> list[Device]:
        self.require_fastboot()
        completed = self._run(self._fastboot, ("devices",), _LIST_TIMEOUT)
        if completed.exit_code != 0:
            raise EngineError("command-failed", {"command": "fastboot devices", "code": completed.exit_code})
        # 모드를 옮기는 순간에는 두 도구에 함께 보일 수 있다.
        listed = {serial: mode for serial, mode in parse_fastboot_devices(completed.stdout) if serial not in seen}
        modes = {}
        for serial, mode in listed.items():
            try:
                modes[serial] = self._fastboot_modes.get(serial) or mode or self._fastboot_mode(serial)
            except _Detached:
                continue
        # 답을 듣지 못한 기기는 다음 조회에서 다시 묻는다.
        self._fastboot_modes = {serial: mode for serial, mode in modes.items() if mode}
        return [
            Device(serial, mode or BOOTLOADER, DEVICE, is_mode_known=mode is not None) for serial, mode in modes.items()
        ]

    def _scan_driverless(self, seen: set[str]) -> list[Device]:
        """드라이버가 없는 Bootloader와 Fastboot 기기. 읽지 못하면 없는 것으로 본다."""
        try:
            missing = usbdriver.find_missing()
        except OSError:
            return []
        # Windows는 시리얼의 대소문자를 바꿔 알릴 수 있다.
        wanted = self._context.options.get("--serial") or ""
        return [
            Device(wanted if device.serial.casefold() == wanted.casefold() else device.serial, device.mode, NO_DRIVER)
            for device in missing
            if device.serial.casefold() not in seen
        ]

    def _fastboot_mode(self, serial: str) -> str | None:
        """기기가 답하지 않으면 None이고, 묻는 동안 끊겼으면 _Detached다."""
        try:
            completed = self._run(self._fastboot, ("-s", serial, "getvar", "is-userspace"), _QUERY_TIMEOUT)
        except (EngineError, ToolTimeout):
            return None
        # getvar의 답은 표준 오류로 나온다.
        answer = f"{completed.stderr}\n{completed.stdout}"
        if _WAITING in answer:
            raise _Detached
        if _USERSPACE.search(answer):
            return FASTBOOTD
        # 재부팅하는 중의 통신 실패를 Bootloader의 답으로 보지 않는다.
        return BOOTLOADER if _ANSWERED.search(answer) else None

    def _bootloader_model(self, serial: str) -> str | None:
        """
        Bootloader가 알리는 모델 코드. 모델 표에 없는 값은 다른 이름일 수 있어 쓰지 않는다. Fastboot 모드는 내부 이름을
        알리므로 묻지 않는다.
        """
        self._silent.add(serial)
        try:
            completed = self._run(self._fastboot, ("-s", serial, "getvar", "product"), _QUERY_TIMEOUT)
        except (EngineError, ToolTimeout):
            return None
        answer = f"{completed.stderr}\n{completed.stdout}"
        if _PRODUCT_ANSWERED.search(answer):
            self._silent.discard(serial)
        found = _PRODUCT.search(answer)
        return found[1] if found and models.find(found[1]) else None

    def _run(self, executable: Path, arguments: tuple[str, ...], timeout: float) -> Completed:
        return self._context.runner.run(executable, arguments, timeout)


def parse_adb_devices(output: str) -> list[Device]:
    found = []
    for line in output.splitlines():
        line = line.strip()
        match = _ADB_LINE.fullmatch(line)
        # '*'는 서버를 띄운다는 안내다.
        if not match or line.startswith(("*", "List of devices")):
            continue
        state, transport = match["state"], _TRANSPORT.search(match["rest"])
        found.append(
            Device(
                serial=match["serial"],
                mode=RECOVERY if state in ("recovery", "sideload", "rescue") else ADB,
                state=DEVICE
                if state in ("device", "recovery", "sideload", "rescue")
                else UNAUTHORIZED
                if state in ("unauthorized", "authorizing")
                else OFFLINE,
                transport=transport[1] if transport else None,
                is_authorizing=state == "authorizing",
            )
        )
    return found


def parse_fastboot_devices(output: str) -> list[tuple[str, str | None]]:
    """시리얼과 모드. 'fastboot'라고만 나오면 두 모드를 구분할 수 없어 None이다."""
    matches = (_FASTBOOT_LINE.match(line.strip()) for line in output.splitlines())
    return [(match["serial"], FASTBOOTD if match["mode"] == "fastbootd" else None) for match in matches if match]


@dataclass(frozen=True)
class Choice:
    """대상 기기. 정하지 못했으면 이유와 그 이유가 가리키는 기기들이다."""

    target: Device | None = None
    reason: str | None = None
    related: tuple[Device, ...] = ()

    def require(self) -> Device:
        """대상 기기. 정하지 못했으면 그 이유로 끝낸다."""
        if self.target is None:
            exit_code = Exit.INPUT_ERROR if self.reason == "device-multiple" else Exit.FAILED
            raise EngineError(self.reason or "device-not-found", exit_code=exit_code)
        return self.target


def choose(
    found: list[Device], modes: tuple[str, ...], serial: str | None, driverless: tuple[str, ...] = ()
) -> Choice:
    """driverless는 드라이버가 없어도 쓸 수 있는 기기로 볼 모드다."""
    if serial is not None:
        target = next((device for device in found if device.serial == serial), None)
        if target is None:
            return Choice(reason="device-other-serial" if found else "device-not-found")
        reason = _unusable_reason(target, modes, driverless)
        return Choice(target) if reason is None else Choice(reason=reason, related=(target,))

    usable = [device for device in found if _unusable_reason(device, modes, driverless) is None]
    if usable:
        return Choice(usable[0]) if len(found) == 1 else Choice(reason="device-multiple")
    for reason in ("unauthorized", "device-other-mode", "driver-missing", "device-not-found"):
        related = tuple(device for device in found if _unusable_reason(device, modes, driverless) == reason)
        if related:
            return Choice(reason=reason, related=related)
    return Choice(reason="device-not-found")


def _unusable_reason(device: Device, modes: tuple[str, ...], driverless: tuple[str, ...]) -> str | None:
    if device.state == NO_DRIVER:
        if device.mode in driverless:
            return None
        return "driver-missing" if device.mode in modes else "device-other-mode"
    if device.state == UNAUTHORIZED:
        return "unauthorized"
    if device.state == OFFLINE:
        return "device-not-found"
    return None if device.mode in modes else "device-other-mode"
