"""
드라이버가 없는 Bootloader와 Fastboot 기기를 찾고 Windows에 들어 있는 드라이버를 연결한다(docs/gui-planning.md
'드라이버 자동 연결').

장치 인스턴스 ID에는 전체 시리얼이 들어 있어 이 모듈 밖으로 내보내지 않는다.
"""

from __future__ import annotations

import ctypes
from collections.abc import Iterator
from contextlib import contextmanager
from ctypes import wintypes
from dataclasses import dataclass
from pathlib import Path

from . import winapi

BOOTLOADER = "bootloader"
FASTBOOTD = "fastbootd"

# USB 번호와 그 번호로 정한 모드. Fastboot의 번호는 다른 제조사의 Bootloader도 쓴다.
_MODES = {"USB\\VID_0FCE&PID_0DDE": BOOTLOADER, "USB\\VID_18D1&PID_4EE0": FASTBOOTD}
# fastboot가 쓰는 장치의 종류. 같은 번호를 쓰는 다른 장치에는 연결하지 않는다.
_FASTBOOT_CLASS = "USB\\CLASS_FF&SUBCLASS_42&PROT_03"
# winusb.inf에서 고를 항목. 이름은 Windows 표시 언어로 나오므로 번호로 찾는다.
_ADB_CLASS = "USB\\CLASS_FF&SUBCLASS_42&PROT_01"

# 장치 관리자의 문제 코드.
WORKING = 0
NO_DRIVER = 28

_DIGCF_PRESENT = 0x2
_DIGCF_ALLCLASSES = 0x4
_SPDRP_HARDWAREID = 0x1
_SPDRP_COMPATIBLEIDS = 0x2
_SPDIT_CLASSDRIVER = 0x1
_DI_ENUMSINGLEINF = 0x10000
_DI_QUIETINSTALL = 0x800000
_DI_FLAGSEX_ALLOWEXCLUDEDDRVS = 0x800
_ERROR_INSUFFICIENT_BUFFER = 122
_ERROR_NO_MORE_ITEMS = 259
_MAX_DEVICE_ID = 201
_INVALID_HANDLE = ctypes.c_void_p(-1).value


class _DeviceInfo(ctypes.Structure):
    _fields_ = (
        ("size", wintypes.DWORD),
        ("class_id", ctypes.c_byte * 16),
        ("instance", wintypes.DWORD),
        ("reserved", ctypes.c_void_p),
    )


class _InstallParams(ctypes.Structure):
    _fields_ = (
        ("size", wintypes.DWORD),
        ("flags", wintypes.DWORD),
        ("flags_ex", wintypes.DWORD),
        ("window", wintypes.HWND),
        ("handler", ctypes.c_void_p),
        ("handler_context", ctypes.c_void_p),
        ("file_queue", ctypes.c_void_p),
        ("class_install_reserved", ctypes.c_void_p),
        ("reserved", wintypes.DWORD),
        ("driver_path", wintypes.WCHAR * 260),
    )


class _DriverInfo(ctypes.Structure):
    _fields_ = (
        ("size", wintypes.DWORD),
        ("driver_type", wintypes.DWORD),
        ("reserved", ctypes.c_void_p),
        ("description", wintypes.WCHAR * 256),
        ("manufacturer", wintypes.WCHAR * 256),
        ("provider", wintypes.WCHAR * 256),
        ("date", wintypes.FILETIME),
        ("version", ctypes.c_ulonglong),
    )


class _DriverDetail(ctypes.Structure):
    _fields_ = (
        ("size", wintypes.DWORD),
        ("inf_date", wintypes.FILETIME),
        ("compatible_offset", wintypes.DWORD),
        ("compatible_length", wintypes.DWORD),
        ("reserved", ctypes.c_void_p),
        ("section", wintypes.WCHAR * 256),
        ("inf", wintypes.WCHAR * 260),
        ("description", wintypes.WCHAR * 256),
        ("hardware_id", wintypes.WCHAR * 1),
    )


_setupapi = ctypes.WinDLL("setupapi", use_last_error=True)
_cfgmgr32 = ctypes.WinDLL("cfgmgr32")
_handle, _info = wintypes.HANDLE, ctypes.POINTER(_DeviceInfo)
_setupapi.SetupDiGetClassDevsW.argtypes = (ctypes.c_void_p, wintypes.LPCWSTR, wintypes.HWND, wintypes.DWORD)
_setupapi.SetupDiGetClassDevsW.restype = _handle
_setupapi.SetupDiEnumDeviceInfo.argtypes = (_handle, wintypes.DWORD, _info)
_setupapi.SetupDiGetDeviceRegistryPropertyW.argtypes = (
    _handle,
    _info,
    wintypes.DWORD,
    ctypes.c_void_p,
    ctypes.c_void_p,
    wintypes.DWORD,
    ctypes.c_void_p,
)
_setupapi.SetupDiGetDeviceInstallParamsW.argtypes = (_handle, _info, ctypes.POINTER(_InstallParams))
_setupapi.SetupDiSetDeviceInstallParamsW.argtypes = (_handle, _info, ctypes.POINTER(_InstallParams))
_setupapi.SetupDiBuildDriverInfoList.argtypes = (_handle, _info, wintypes.DWORD)
_setupapi.SetupDiEnumDriverInfoW.argtypes = (
    _handle,
    _info,
    wintypes.DWORD,
    wintypes.DWORD,
    ctypes.POINTER(_DriverInfo),
)
_setupapi.SetupDiGetDriverInfoDetailW.argtypes = (
    _handle,
    _info,
    ctypes.POINTER(_DriverInfo),
    ctypes.c_void_p,
    wintypes.DWORD,
    ctypes.POINTER(wintypes.DWORD),
)
_setupapi.SetupDiDestroyDeviceInfoList.argtypes = (_handle,)
_cfgmgr32.CM_Get_Device_IDW.argtypes = (wintypes.DWORD, wintypes.LPWSTR, wintypes.ULONG, wintypes.ULONG)
_cfgmgr32.CM_Get_DevNode_Status.argtypes = (
    ctypes.POINTER(wintypes.ULONG),
    ctypes.POINTER(wintypes.ULONG),
    wintypes.DWORD,
    wintypes.ULONG,
)


@dataclass(frozen=True)
class UsbDevice:
    """Bootloader나 Fastboot 모드로 USB에 연결된 기기."""

    serial: str
    # USB 번호로 정한 모드.
    mode: str
    # 장치 관리자의 문제 코드. 읽지 못하면 None이다.
    problem: int | None


@dataclass(frozen=True)
class Result:
    """
    드라이버를 연결한 결과. problem은 연결한 뒤의 문제 코드이고, 연결할 드라이버나 장치를 찾지 못했으면 None이다.
    """

    problem: int | None
    needs_reboot: bool = False

    @property
    def is_connected(self) -> bool:
        return self.problem == WORKING and not self.needs_reboot


def find_missing() -> list[UsbDevice]:
    """드라이버가 없는 기기. 장치 목록을 읽지 못하면 OSError다. 아무것도 바꾸지 않는다."""
    with _usb_devices() as devices:
        return [device for device, _ in _find(devices) if device.problem == NO_DRIVER]


def connect(serial: str, mode: str) -> Result:
    """
    드라이버가 없는 그 기기에 winusb.inf의 ADB용 드라이버를 연결한다. 관리자 권한이 필요하고 도중에 멈출 수 없다.
    Windows가 실패를 알리면 OSError다.
    """
    with _usb_devices() as devices:
        for device, info in _find(devices):
            if (device.serial.casefold(), device.mode) != (serial.casefold(), mode):
                continue
            if device.problem != NO_DRIVER:
                # 승인하는 동안 다른 프로그램이 연결했으면 할 일이 없다.
                return Result(device.problem)
            driver = _choose_driver(devices, info)
            return Result(None) if driver is None else _install(devices, info, driver)
    return Result(None)


@contextmanager
def _usb_devices() -> Iterator[int]:
    devices = _setupapi.SetupDiGetClassDevsW(None, "USB", None, _DIGCF_PRESENT | _DIGCF_ALLCLASSES)
    if devices in (None, _INVALID_HANDLE):
        _fail()
    try:
        yield devices
    finally:
        _setupapi.SetupDiDestroyDeviceInfoList(devices)


def _find(devices: int) -> Iterator[tuple[UsbDevice, _DeviceInfo]]:
    index = 0
    while True:
        info = _DeviceInfo(size=ctypes.sizeof(_DeviceInfo))
        if not _setupapi.SetupDiEnumDeviceInfo(devices, index, ctypes.byref(info)):
            if ctypes.get_last_error() != _ERROR_NO_MORE_ITEMS:
                _fail()
            return
        index += 1
        hardware = _ids_of(devices, info, _SPDRP_HARDWAREID)
        mode = next((mode for name, mode in _MODES.items() if name in hardware), None)
        if mode is None or _FASTBOOT_CLASS not in _ids_of(devices, info, _SPDRP_COMPATIBLEIDS):
            continue
        serial = serial_in(_instance_id(info))
        if serial:
            yield UsbDevice(serial, mode, _problem_of(info)), info


def serial_in(instance_id: str) -> str | None:
    """인스턴스 ID의 끝에 있는 시리얼. 기기가 시리얼을 알리지 않으면 Windows가 `&`가 든 값을 만들어 넣는다."""
    last = instance_id.rpartition("\\")[2]
    return last if last and "&" not in last else None


def _instance_id(info: _DeviceInfo) -> str:
    buffer = ctypes.create_unicode_buffer(_MAX_DEVICE_ID)
    return "" if _cfgmgr32.CM_Get_Device_IDW(info.instance, buffer, len(buffer), 0) else buffer.value


def _ids_of(devices: int, info: _DeviceInfo, name: int) -> list[str]:
    """장치의 번호 목록. 없으면 빈 목록이다."""
    buffer = ctypes.create_unicode_buffer(4096)
    if not _setupapi.SetupDiGetDeviceRegistryPropertyW(
        devices, ctypes.byref(info), name, None, buffer, ctypes.sizeof(buffer) - 4, None
    ):
        return []
    return [text.upper() for text in buffer[:].split("\0\0")[0].split("\0") if text]


def _problem_of(info: _DeviceInfo) -> int | None:
    status, problem = wintypes.ULONG(), wintypes.ULONG()
    if _cfgmgr32.CM_Get_DevNode_Status(ctypes.byref(status), ctypes.byref(problem), info.instance, 0):
        return None
    return problem.value


def _choose_driver(devices: int, info: _DeviceInfo) -> _DriverInfo | None:
    """winusb.inf의 ADB 항목. 장치에는 아직 아무것도 하지 않는다."""
    windows = winapi.known_folder(winapi.WINDOWS)
    if windows is None:
        return None
    params = _InstallParams(size=ctypes.sizeof(_InstallParams))
    _check(_setupapi.SetupDiGetDeviceInstallParamsW(devices, ctypes.byref(info), ctypes.byref(params)))
    params.flags |= _DI_ENUMSINGLEINF | _DI_QUIETINSTALL
    params.flags_ex |= _DI_FLAGSEX_ALLOWEXCLUDEDDRVS
    params.driver_path = str(Path(windows, "INF", "winusb.inf"))
    _check(_setupapi.SetupDiSetDeviceInstallParamsW(devices, ctypes.byref(info), ctypes.byref(params)))
    _check(_setupapi.SetupDiBuildDriverInfoList(devices, ctypes.byref(info), _SPDIT_CLASSDRIVER))
    index = 0
    while True:
        driver = _DriverInfo(size=ctypes.sizeof(_DriverInfo))
        if not _setupapi.SetupDiEnumDriverInfoW(
            devices, ctypes.byref(info), _SPDIT_CLASSDRIVER, index, ctypes.byref(driver)
        ):
            if ctypes.get_last_error() != _ERROR_NO_MORE_ITEMS:
                _fail()
            return None
        index += 1
        if _ADB_CLASS in _driver_ids(devices, info, driver):
            return driver


def _driver_ids(devices: int, info: _DeviceInfo, driver: _DriverInfo) -> set[str]:
    """드라이버 항목이 지원하는 번호."""
    needed = wintypes.DWORD()
    _setupapi.SetupDiGetDriverInfoDetailW(
        devices, ctypes.byref(info), ctypes.byref(driver), None, 0, ctypes.byref(needed)
    )
    if ctypes.get_last_error() != _ERROR_INSUFFICIENT_BUFFER:
        _fail()
    buffer = ctypes.create_string_buffer(max(needed.value, ctypes.sizeof(_DriverDetail)))
    _DriverDetail.from_buffer(buffer).size = ctypes.sizeof(_DriverDetail)
    _check(
        _setupapi.SetupDiGetDriverInfoDetailW(
            devices, ctypes.byref(info), ctypes.byref(driver), buffer, len(buffer), None
        )
    )
    # 번호 목록은 구조체의 끝에서 버퍼의 끝까지 이어진다.
    offset = _DriverDetail.hardware_id.offset
    text = buffer.raw[offset : offset + (len(buffer) - offset) // 2 * 2].decode("utf-16-le", "replace")
    return {name.upper() for name in text.split("\0") if name}


def _install(devices: int, info: _DeviceInfo, driver: _DriverInfo) -> Result:
    # 연결할 때만 쓰므로 여기서 부른다.
    newdev = ctypes.WinDLL(str(Path(winapi.system_folder(), "newdev.dll")), use_last_error=True)
    newdev.DiInstallDevice.argtypes = (
        wintypes.HWND,
        _handle,
        _info,
        ctypes.POINTER(_DriverInfo),
        wintypes.DWORD,
        ctypes.POINTER(wintypes.BOOL),
    )
    needs_reboot = wintypes.BOOL()
    _check(
        newdev.DiInstallDevice(
            None, devices, ctypes.byref(info), ctypes.byref(driver), 0, ctypes.byref(needs_reboot)
        )
    )
    return Result(_problem_of(info), bool(needs_reboot.value))


def _check(succeeded: int) -> None:
    if not succeeded:
        _fail()


def _fail() -> None:
    raise ctypes.WinError(ctypes.get_last_error())
