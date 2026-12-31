"""표준 라이브러리에 없는 Windows 기능."""

from __future__ import annotations

import _winapi
import ctypes
import msvcrt
import os
import socket
import struct
import subprocess
import uuid
import winreg
from collections.abc import Callable, Iterator, Sequence
from contextlib import contextmanager
from ctypes import wintypes
from dataclasses import dataclass
from datetime import date, datetime, timedelta, timezone
from typing import BinaryIO


class _SystemTime(ctypes.Structure):
    _fields_ = [
        (name, wintypes.WORD)
        for name in ("year", "month", "weekday", "day", "hour", "minute", "second", "milliseconds")
    ]


class _ShellExecuteInfo(ctypes.Structure):
    _fields_ = [
        ("size", wintypes.DWORD),
        ("mask", wintypes.ULONG),
        ("window", wintypes.HWND),
        ("verb", wintypes.LPCWSTR),
        ("file", wintypes.LPCWSTR),
        ("parameters", wintypes.LPCWSTR),
        ("directory", wintypes.LPCWSTR),
        ("show", ctypes.c_int),
        ("instance", wintypes.HINSTANCE),
        ("id_list", ctypes.c_void_p),
        ("class_name", wintypes.LPCWSTR),
        ("class_key", wintypes.HKEY),
        ("hot_key", wintypes.DWORD),
        ("icon", wintypes.HANDLE),
        ("process", wintypes.HANDLE),
    ]


class _SecurityAttributes(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("descriptor", ctypes.c_void_p), ("inherits", wintypes.BOOL)]


class _DeviceInfo(ctypes.Structure):
    _fields_ = (
        ("size", wintypes.DWORD),
        ("class_id", ctypes.c_byte * 16),
        ("instance", wintypes.DWORD),
        ("reserved", ctypes.c_void_p),
    )


class _ProcessEntry(ctypes.Structure):
    _fields_ = [
        ("size", wintypes.DWORD),
        ("usage", wintypes.DWORD),
        ("pid", wintypes.DWORD),
        ("heap", ctypes.c_size_t),
        ("module", wintypes.DWORD),
        ("threads", wintypes.DWORD),
        ("parent", wintypes.DWORD),
        ("priority", wintypes.LONG),
        ("flags", wintypes.DWORD),
        ("name", wintypes.WCHAR * 260),
    ]


_kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
_version = ctypes.WinDLL("version", use_last_error=True)
_shell32 = ctypes.WinDLL("shell32", use_last_error=True)
_ole32 = ctypes.WinDLL("ole32")
_advapi32 = ctypes.WinDLL("advapi32", use_last_error=True)
_setupapi = ctypes.WinDLL("setupapi", use_last_error=True)
_cfgmgr32 = ctypes.WinDLL("cfgmgr32")
_iphlpapi = ctypes.WinDLL("iphlpapi")

_PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
_SYNCHRONIZE = 0x00100000
_ERROR_ACCESS_DENIED = 5
_ERROR_NO_MORE_ITEMS = 259
_STILL_ACTIVE = 259
_WAIT_OBJECT_0 = 0
_ES_SYSTEM_REQUIRED = 0x1
_ES_CONTINUOUS = 0x80000000
_MUI_LANGUAGE_NAME = 0x8
_LOCALE_PARENT = 0x6D
# 사용자가 제어판에서 바꾼 형식은 쓰지 않는다.
_DATE_SHORT = 0x1 | 0x80000000
_LOCALE_NAME_MAX_LENGTH = 85
_SHARE_ALL = 0x7
_OPEN_EXISTING = 3
# 폴더를 열거나 링크 자체를 여는 데 필요하다.
_OPEN_FLAGS = 0x02000000 | 0x00200000
_ERROR_WRITE_PROTECT = 19
_INVALID_HANDLE = ctypes.c_void_p(-1).value
_FILE_READ_ATTRIBUTES = 0x80
_FILE_ATTRIBUTE_DIRECTORY = 0x10
# 심볼릭 링크와 정션. OneDrive 파일 같은 다른 재분석 지점은 링크가 아니다.
_LINK_TAGS = (0xA000000C, 0xA0000003)
# FILE_INFO_BY_HANDLE_CLASS.
_DISPOSITION_INFO = 4
_ATTRIBUTE_TAG_INFO = 9
_DISPOSITION_INFO_EX = 21
# 삭제, 다른 프로그램이 열고 있어도 이름을 바로 없앰, 읽기 전용 속성 무시.
_DELETE_NOW = 0x1 | 0x2 | 0x10
# 바로 위 삭제 방식을 모르는 파일 시스템(exFAT, 네트워크)의 오류.
_UNSUPPORTED_ERRORS = (1, 50, 87, 124)
_ERROR_FILE_INVALID = 1006

_GENERIC_READ = 0x80000000
_SHARE_READ = 0x1
_MAX_PATH = 32768
_SNAPSHOT_PROCESSES = 0x2
_ERROR_INSUFFICIENT_BUFFER = 122
# TCP_TABLE_OWNER_PID_ALL.
_TCP_TABLE = 5
TCP_LISTEN = 2

# 장치 설치 클래스 '포트(COM & LPT)'.
_PORTS_CLASS = "{4D36E978-E325-11CE-BFC1-08002BE10318}"
_DIGCF_PRESENT = 0x2
_SPDRP_DEVICE_DESCRIPTION = 0x0
_SPDRP_FRIENDLY_NAME = 0xC
_DICS_FLAG_GLOBAL = 0x1
_DIREG_DEVICE = 0x1
_KEY_READ = 0x20019
_MAX_DEVICE_ID = 201

_RUN_AS_ADMIN = "runas"
# 프로세스 핸들을 받고, 메시지 루프가 없는 스레드에서 부르며, 오류 창을 띄우지 않는다.
_SHELL_FLAGS = 0x40 | 0x100 | 0x400
_COINIT_FLAGS = 0x2 | 0x4
_PIPE_PREFIX = "\\\\.\\pipe\\"
_PIPE_BUFFER = 65536
_PIPE_REJECT_REMOTE_CLIENTS = 0x8
# 만든 사용자(OWNER RIGHTS)와 관리자만 연다. 표준 사용자는 다른 관리자 계정으로 UAC를 승인한다.
_PIPE_ACCESS = "D:P(A;;GA;;;OW)(A;;GA;;;BA)"
# 상대가 이 프로세스의 권한을 빌려 쓰지 못하고 누구인지만 알 수 있다.
_IDENTIFICATION_ONLY = 0x00100000 | 0x00010000

ERROR_CANCELLED = 1223

FILE_ADD_FILE = 0x2
DELETE = 0x10000

# KNOWNFOLDERID.
WINDOWS = "F38BF404-1D43-42F2-9305-67DE0B28FC23"
PROGRAM_FILES = "905E63B6-C1BF-494E-B29C-65B732D3D21A"
PROGRAM_FILES_X86 = "7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E"
PROGRAM_FILES_X64 = "6D809377-6AF0-444B-8957-A3773F02200E"
PROFILE = "5E6C858F-0E22-4760-9AFE-EA3317B67173"
DESKTOP = "B4BFCC3A-DB2C-424C-B029-7FE99A87C641"
DOCUMENTS = "FDD39AD0-238F-46AF-ADB4-6C85480369C7"
DOWNLOADS = "374DE290-123F-4565-9164-39C4925E467B"
PICTURES = "33E28130-4E1E-4676-835A-98395C3BC3BB"
MUSIC = "4BD8D571-6D19-48D3-BE97-422220080E43"
VIDEOS = "18989B1D-99B5-455B-841C-AB7C74E4DDFC"
ONEDRIVE = "A52BBA46-E9E1-435F-B3D9-28DAA648C0F6"
LOCAL_APP_DATA = "F1B32785-6FBA-4FCF-9D55-7B8E7F157091"
ROAMING_APP_DATA = "3EB685DB-65F9-4CF6-A03A-E3EF65729F3D"
PUBLIC = "DFDF76A2-C82A-4D63-906A-5644AC457385"

_kernel32.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
_kernel32.OpenProcess.restype = wintypes.HANDLE
_kernel32.CloseHandle.argtypes = (wintypes.HANDLE,)
_kernel32.GetExitCodeProcess.argtypes = (wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD))
_kernel32.GetProcessTimes.argtypes = (wintypes.HANDLE, *[ctypes.POINTER(wintypes.FILETIME)] * 4)
_kernel32.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
_kernel32.WaitForSingleObject.restype = wintypes.DWORD
_kernel32.GetTickCount64.restype = ctypes.c_ulonglong
_kernel32.SetThreadExecutionState.argtypes = (wintypes.DWORD,)
_kernel32.CreateFileW.argtypes = (
    wintypes.LPCWSTR,
    wintypes.DWORD,
    wintypes.DWORD,
    ctypes.c_void_p,
    wintypes.DWORD,
    wintypes.DWORD,
    wintypes.HANDLE,
)
_kernel32.CreateFileW.restype = wintypes.HANDLE
_kernel32.GetFinalPathNameByHandleW.argtypes = (wintypes.HANDLE, wintypes.LPWSTR, wintypes.DWORD, wintypes.DWORD)
_kernel32.GetFinalPathNameByHandleW.restype = wintypes.DWORD
_kernel32.GetFileSizeEx.argtypes = (wintypes.HANDLE, ctypes.POINTER(ctypes.c_longlong))
for _function in (_kernel32.GetFileInformationByHandleEx, _kernel32.SetFileInformationByHandle):
    _function.argtypes = (wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD)
_shell32.SHGetKnownFolderPath.argtypes = (
    ctypes.c_char_p,
    wintypes.DWORD,
    wintypes.HANDLE,
    ctypes.POINTER(ctypes.c_void_p),
)
_shell32.SHGetKnownFolderPath.restype = ctypes.c_long
_ole32.CoTaskMemFree.argtypes = (ctypes.c_void_p,)
_kernel32.GetUserPreferredUILanguages.argtypes = (
    wintypes.DWORD,
    ctypes.POINTER(wintypes.ULONG),
    wintypes.LPWSTR,
    ctypes.POINTER(wintypes.ULONG),
)
_kernel32.GetLocaleInfoEx.argtypes = (wintypes.LPCWSTR, wintypes.DWORD, wintypes.LPWSTR, ctypes.c_int)
_kernel32.GetDateFormatEx.argtypes = (
    wintypes.LPCWSTR,
    wintypes.DWORD,
    ctypes.POINTER(_SystemTime),
    wintypes.LPCWSTR,
    wintypes.LPWSTR,
    ctypes.c_int,
    wintypes.LPCWSTR,
)
_kernel32.QueryFullProcessImageNameW.argtypes = (
    wintypes.HANDLE,
    wintypes.DWORD,
    wintypes.LPWSTR,
    ctypes.POINTER(wintypes.DWORD),
)
_kernel32.GetSystemDirectoryW.argtypes = (wintypes.LPWSTR, wintypes.UINT)
_kernel32.GetProcessId.argtypes = (wintypes.HANDLE,)
_kernel32.GetProcessId.restype = wintypes.DWORD
_kernel32.GetNamedPipeClientProcessId.argtypes = (wintypes.HANDLE, ctypes.POINTER(wintypes.ULONG))
_kernel32.CreateToolhelp32Snapshot.argtypes = (wintypes.DWORD, wintypes.DWORD)
_kernel32.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
_kernel32.Process32FirstW.argtypes = (wintypes.HANDLE, ctypes.POINTER(_ProcessEntry))
_kernel32.Process32NextW.argtypes = (wintypes.HANDLE, ctypes.POINTER(_ProcessEntry))
_kernel32.LocalFree.argtypes = (ctypes.c_void_p,)
_kernel32.LocalFree.restype = ctypes.c_void_p
_shell32.ShellExecuteExW.argtypes = (ctypes.POINTER(_ShellExecuteInfo),)
_ole32.CoInitializeEx.argtypes = (ctypes.c_void_p, wintypes.DWORD)
_ole32.CoInitializeEx.restype = ctypes.c_long
_advapi32.ConvertStringSecurityDescriptorToSecurityDescriptorW.argtypes = (
    wintypes.LPCWSTR,
    wintypes.DWORD,
    ctypes.POINTER(ctypes.c_void_p),
    ctypes.c_void_p,
)
_setupapi.SetupGetInfDriverStoreLocationW.argtypes = (
    wintypes.LPCWSTR,
    ctypes.c_void_p,
    wintypes.LPCWSTR,
    wintypes.LPWSTR,
    wintypes.DWORD,
    ctypes.POINTER(wintypes.DWORD),
)
_ole32.CLSIDFromString.argtypes = (wintypes.LPCWSTR, ctypes.c_void_p)
_setupapi.SetupDiGetClassDevsW.argtypes = (ctypes.c_void_p, wintypes.LPCWSTR, wintypes.HWND, wintypes.DWORD)
_setupapi.SetupDiGetClassDevsW.restype = wintypes.HANDLE
_setupapi.SetupDiEnumDeviceInfo.argtypes = (wintypes.HANDLE, wintypes.DWORD, ctypes.POINTER(_DeviceInfo))
_setupapi.SetupDiGetDeviceRegistryPropertyW.argtypes = (
    wintypes.HANDLE,
    ctypes.POINTER(_DeviceInfo),
    wintypes.DWORD,
    ctypes.c_void_p,
    ctypes.c_void_p,
    wintypes.DWORD,
    ctypes.c_void_p,
)
_setupapi.SetupDiOpenDevRegKey.argtypes = (
    wintypes.HANDLE,
    ctypes.POINTER(_DeviceInfo),
    wintypes.DWORD,
    wintypes.DWORD,
    wintypes.DWORD,
    wintypes.DWORD,
)
_setupapi.SetupDiOpenDevRegKey.restype = ctypes.c_void_p
_setupapi.SetupDiDestroyDeviceInfoList.argtypes = (wintypes.HANDLE,)
_cfgmgr32.CM_Get_Parent.argtypes = (ctypes.POINTER(wintypes.DWORD), wintypes.DWORD, wintypes.ULONG)
_cfgmgr32.CM_Get_Device_IDW.argtypes = (wintypes.DWORD, wintypes.LPWSTR, wintypes.ULONG, wintypes.ULONG)
_version.GetFileVersionInfoSizeW.argtypes = (wintypes.LPCWSTR, ctypes.POINTER(wintypes.DWORD))
_version.GetFileVersionInfoSizeW.restype = wintypes.DWORD
_version.GetFileVersionInfoW.argtypes = (wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p)
_version.VerQueryValueW.argtypes = (
    ctypes.c_void_p,
    wintypes.LPCWSTR,
    ctypes.POINTER(ctypes.c_void_p),
    ctypes.POINTER(wintypes.UINT),
)


def process_start_id(pid: int) -> str | None:
    """
    실행 중인 프로세스를 시작한 시각. PID는 다시 쓰이므로 함께 비교한다.
    끝난 프로세스는 None, 있지만 읽을 수 없는 프로세스는 빈 문자열이다.
    """
    handle = _kernel32.OpenProcess(_PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not handle:
        return "" if ctypes.get_last_error() == _ERROR_ACCESS_DENIED else None
    try:
        code = wintypes.DWORD()
        if _kernel32.GetExitCodeProcess(handle, ctypes.byref(code)) and code.value != _STILL_ACTIVE:
            return None
        created, exited, kernel, user = (wintypes.FILETIME() for _ in range(4))
        if not _kernel32.GetProcessTimes(handle, *map(ctypes.byref, (created, exited, kernel, user))):
            return ""
        return str(created.dwHighDateTime << 32 | created.dwLowDateTime)
    finally:
        _kernel32.CloseHandle(handle)


class ParentProcess:
    """이 엔진을 실행한 프로세스."""

    def __init__(self) -> None:
        self._handle = _kernel32.OpenProcess(_SYNCHRONIZE, False, os.getppid())
        # 엔진이 준비하는 사이 이미 끝났으면 열 수 없다.
        self._is_gone = not self._handle and ctypes.get_last_error() != _ERROR_ACCESS_DENIED

    @property
    def has_exited(self) -> bool:
        if self._handle:
            return _kernel32.WaitForSingleObject(self._handle, 0) == _WAIT_OBJECT_0
        return self._is_gone


@contextmanager
def stay_awake() -> Iterator[None]:
    """기록하는 동안 PC가 스스로 절전에 들어가지 않게 한다. 화면은 꺼질 수 있다."""
    _kernel32.SetThreadExecutionState(_ES_CONTINUOUS | _ES_SYSTEM_REQUIRED)
    try:
        yield
    finally:
        _kernel32.SetThreadExecutionState(_ES_CONTINUOUS)


def boot_time() -> datetime:
    """Windows를 켠 시각. 빠른 시작으로 끄고 켜면 바뀌지 않고 다시 시작하면 바뀐다."""
    return datetime.now(timezone.utc) - timedelta(milliseconds=_kernel32.GetTickCount64())


def known_folder(folder_id: str) -> str | None:
    """사용자가 다른 곳으로 옮긴 문서 폴더 같은 Windows 기본 폴더의 위치. 없으면 None이다."""
    pointer = ctypes.c_void_p()
    try:
        if _shell32.SHGetKnownFolderPath(uuid.UUID(folder_id).bytes_le, 0, None, ctypes.byref(pointer)):
            return None
        return ctypes.wstring_at(pointer)
    finally:
        _ole32.CoTaskMemFree(pointer)


def is_denied(path: str, access: int) -> bool:
    """파일이나 폴더를 access로 여는 것이 권한이나 쓰기 금지로 막히는지. 아무것도 쓰지 않는다."""
    handle = _kernel32.CreateFileW(path, access, _SHARE_ALL, None, _OPEN_EXISTING, _OPEN_FLAGS, None)
    if handle not in (None, _INVALID_HANDLE):
        _kernel32.CloseHandle(handle)
        return False
    return ctypes.get_last_error() in (_ERROR_ACCESS_DENIED, _ERROR_WRITE_PROTECT)


@dataclass(frozen=True)
class OpenedItem:
    """열어 둔 파일, 폴더나 링크. path는 링크를 모두 풀어 낸 실제 위치이고 `\\\\?\\`로 시작한다."""

    path: str
    is_folder: bool
    is_link: bool
    size: int


def extended_path(path: str) -> str:
    """길이 제한이 없고 이름 끝의 점과 공백을 떼지 않는 형식의 전체 경로."""
    if path.startswith("\\\\?\\"):
        return path
    return f"\\\\?\\UNC\\{path[2:]}" if path.startswith("\\\\") else f"\\\\?\\{path}"


def delete_if(path: str, is_expected: Callable[[OpenedItem], bool]) -> None:
    """
    is_expected가 참인 항목만 지운다. 확인한 핸들로 바로 지우므로 그사이 경로가 다른 곳을 가리키게 바뀌어도 다른
    파일을 지우지 않는다. 링크는 링크만 지우고, 비어 있지 않은 폴더는 지우지 못한다. 지우지 못하면 OSError다.
    """
    access = DELETE | _FILE_READ_ATTRIBUTES
    handle = _kernel32.CreateFileW(extended_path(path), access, _SHARE_ALL, None, _OPEN_EXISTING, _OPEN_FLAGS, None)
    if handle in (None, _INVALID_HANDLE):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        if not is_expected(_describe(handle)):
            raise file_changed()
        _mark_deleted(handle)
    finally:
        _kernel32.CloseHandle(handle)


def file_changed() -> OSError:
    """그사이 다른 파일로 바뀌었다."""
    return ctypes.WinError(_ERROR_FILE_INVALID)


def _describe(handle: int) -> OpenedItem:
    length = _kernel32.GetFinalPathNameByHandleW(handle, None, 0, 0)
    path = ctypes.create_unicode_buffer(length + 1)
    # 속성과 재분석 태그.
    tag_info = (wintypes.DWORD * 2)()
    size = ctypes.c_longlong()
    if (
        not length
        or not _kernel32.GetFinalPathNameByHandleW(handle, path, len(path), 0)
        or not _kernel32.GetFileInformationByHandleEx(
            handle, _ATTRIBUTE_TAG_INFO, ctypes.byref(tag_info), ctypes.sizeof(tag_info)
        )
    ):
        raise ctypes.WinError(ctypes.get_last_error())
    attributes, tag = tag_info
    is_folder = bool(attributes & _FILE_ATTRIBUTE_DIRECTORY)
    if not is_folder and not _kernel32.GetFileSizeEx(handle, ctypes.byref(size)):
        raise ctypes.WinError(ctypes.get_last_error())
    return OpenedItem(path.value, is_folder, tag in _LINK_TAGS, size.value)


def _mark_deleted(handle: int) -> None:
    flags = wintypes.DWORD(_DELETE_NOW)
    if _kernel32.SetFileInformationByHandle(
        handle, _DISPOSITION_INFO_EX, ctypes.byref(flags), ctypes.sizeof(flags)
    ):
        return
    error = ctypes.get_last_error()
    if error in _UNSUPPORTED_ERRORS:
        deletes = ctypes.c_ubyte(1)
        if _kernel32.SetFileInformationByHandle(
            handle, _DISPOSITION_INFO, ctypes.byref(deletes), ctypes.sizeof(deletes)
        ):
            return
        error = ctypes.get_last_error()
    raise ctypes.WinError(error)


def ui_languages() -> list[str]:
    """Windows 표시 언어의 코드. 먼저 쓰는 것이 앞에 온다."""
    count, size = wintypes.ULONG(), wintypes.ULONG()
    if not _kernel32.GetUserPreferredUILanguages(_MUI_LANGUAGE_NAME, ctypes.byref(count), None, ctypes.byref(size)):
        return []
    buffer = ctypes.create_unicode_buffer(size.value)
    if not _kernel32.GetUserPreferredUILanguages(_MUI_LANGUAGE_NAME, ctypes.byref(count), buffer, ctypes.byref(size)):
        return []
    return [name for name in buffer[: size.value].split("\0") if name]


def parent_language(name: str) -> str:
    """한 단계 넓은 언어 코드. zh-TW는 zh-Hant, zh-Hant는 zh이고 더 없으면 빈 문자열이다."""
    buffer = ctypes.create_unicode_buffer(_LOCALE_NAME_MAX_LENGTH)
    if _kernel32.GetLocaleInfoEx(name, _LOCALE_PARENT, buffer, len(buffer)):
        return buffer.value
    return name.rpartition("-")[0]


def short_date(locale: str, day: date) -> str | None:
    """그 언어의 짧은 날짜 형식."""
    value = _SystemTime(year=day.year, month=day.month, day=day.day)
    buffer = ctypes.create_unicode_buffer(80)
    if not _kernel32.GetDateFormatEx(locale, _DATE_SHORT, ctypes.byref(value), None, buffer, len(buffer), None):
        return None
    return buffer.value


def file_version(path: str) -> str | None:
    """실행 파일의 제품 버전(없으면 파일 버전). 파일을 실행하지 않는다."""
    size = _version.GetFileVersionInfoSizeW(path, None)
    if not size:
        return None
    block = ctypes.create_string_buffer(size)
    if not _version.GetFileVersionInfoW(path, 0, size, block):
        return None

    def query(name: str) -> bytes | None:
        pointer, length = ctypes.c_void_p(), wintypes.UINT()
        if not _version.VerQueryValueW(block, name, ctypes.byref(pointer), ctypes.byref(length)) or not length.value:
            return None
        # 문자열은 글자 수, 그 밖의 값은 바이트 수를 돌려준다.
        return ctypes.string_at(pointer, length.value * (2 if name.startswith("\\StringFileInfo") else 1))

    translation = query("\\VarFileInfo\\Translation")
    if not translation or len(translation) < 4:
        return None
    language, codepage = translation[0:2][::-1].hex(), translation[2:4][::-1].hex()
    for name in ("ProductVersion", "FileVersion"):
        value = query(f"\\StringFileInfo\\{language}{codepage}\\{name}")
        text = value.decode("utf-16-le", "replace").split("\0")[0].strip() if value else ""
        if text:
            return text
    return None


def system_folder() -> str:
    """System32. 환경 변수는 사용자가 바꿀 수 있으므로 관리자 권한으로 실행할 파일은 이 값으로 찾는다."""
    buffer = ctypes.create_unicode_buffer(_MAX_PATH)
    if not _kernel32.GetSystemDirectoryW(buffer, len(buffer)):
        raise ctypes.WinError(ctypes.get_last_error())
    return buffer.value


def open_unchanging(path: str) -> tuple[BinaryIO, str]:
    """
    닫을 때까지 다른 프로세스가 고치거나 지우거나 다른 파일로 바꾸지 못하게 연다. 함께 돌려주는 경로는 링크를 모두
    따라간 실제 위치라, 확인한 파일과 실행할 파일이 같다.
    """
    handle = _kernel32.CreateFileW(path, _GENERIC_READ, _SHARE_READ, None, _OPEN_EXISTING, 0, None)
    if handle in (None, _INVALID_HANDLE):
        raise ctypes.WinError(ctypes.get_last_error())
    stream = os.fdopen(msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_NOINHERIT), "rb")
    buffer = ctypes.create_unicode_buffer(_MAX_PATH)
    if not _kernel32.GetFinalPathNameByHandleW(handle, buffer, len(buffer), 0):
        error = ctypes.WinError(ctypes.get_last_error())
        stream.close()
        raise error
    if buffer.value.startswith("\\\\?\\UNC\\"):
        return stream, "\\\\" + buffer.value[8:]
    return stream, buffer.value.removeprefix("\\\\?\\")


def driver_store_path(inf: str) -> str | None:
    """등록된 드라이버(INF 폴더의 oem*.inf)의 저장소 안 위치. 그 파일 이름이 원본 INF 이름이다. 없으면 None이다."""
    buffer = ctypes.create_unicode_buffer(_MAX_PATH)
    if not _setupapi.SetupGetInfDriverStoreLocationW(inf, None, None, buffer, len(buffer), None):
        return None
    return buffer.value


def processes() -> list[tuple[int, int, str]]:
    """실행 중인 프로세스의 PID, 부모 PID와 실행 파일 이름."""
    snapshot = _kernel32.CreateToolhelp32Snapshot(_SNAPSHOT_PROCESSES, 0)
    if snapshot in (None, _INVALID_HANDLE):
        return []
    try:
        entry = _ProcessEntry(size=ctypes.sizeof(_ProcessEntry))
        found, has_more = [], _kernel32.Process32FirstW(snapshot, ctypes.byref(entry))
        while has_more:
            found.append((entry.pid, entry.parent, entry.name))
            has_more = _kernel32.Process32NextW(snapshot, ctypes.byref(entry))
        return found
    finally:
        _kernel32.CloseHandle(snapshot)


def process_path(pid: int) -> str | None:
    """실행 파일의 전체 경로. 끝났거나 읽을 수 없으면 None이다."""
    handle = _kernel32.OpenProcess(_PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not handle:
        return None
    try:
        buffer = ctypes.create_unicode_buffer(_MAX_PATH)
        size = wintypes.DWORD(len(buffer))
        return buffer.value if _kernel32.QueryFullProcessImageNameW(handle, 0, buffer, ctypes.byref(size)) else None
    finally:
        _kernel32.CloseHandle(handle)


@dataclass(frozen=True)
class TcpEntry:
    state: int
    local: tuple[str, int]
    remote: tuple[str, int]
    pid: int


def tcp_table() -> list[TcpEntry]:
    """이 PC의 IPv4 TCP 소켓. 한 PC 안의 연결은 양쪽 소켓이 따로 나온다. 읽지 못하면 OSError다."""
    size, table = wintypes.DWORD(), None
    while error := _iphlpapi.GetExtendedTcpTable(table, ctypes.byref(size), False, socket.AF_INET, _TCP_TABLE, 0):
        if error != _ERROR_INSUFFICIENT_BUFFER:
            raise ctypes.WinError(error)
        # 다시 읽기 전에 연결이 늘 수 있다.
        size.value += 4096
        table = ctypes.create_string_buffer(size.value)

    def address(ip: bytes, port: bytes) -> tuple[str, int]:
        return socket.inet_ntoa(ip), int.from_bytes(port[:2], "big")

    # 앞의 4바이트는 줄의 개수다(MIB_TCPTABLE_OWNER_PID).
    count = struct.unpack_from("<I", table)[0]
    rows = (struct.unpack_from("<I4s4s4s4sI", table, 4 + 24 * number) for number in range(count))
    return [TcpEntry(row[0], address(*row[1:3]), address(*row[3:5]), row[5]) for row in rows]


@dataclass(frozen=True)
class SerialPort:
    # 장치 관리자의 이름.
    label: str
    # COM5 같은 이름. 읽지 못하면 None이다.
    name: str | None
    # 상위 장치의 인스턴스 ID. 한 기기가 포트를 여러 개 만들면 모두 같다.
    parent: str


def serial_ports() -> list[SerialPort]:
    """지금 연결된 COM 포트. 포트를 열지 않는다. 목록을 읽지 못하면 OSError다."""
    class_id = (ctypes.c_byte * 16)()
    _ole32.CLSIDFromString(_PORTS_CLASS, class_id)
    devices = _setupapi.SetupDiGetClassDevsW(class_id, None, None, _DIGCF_PRESENT)
    if devices in (None, _INVALID_HANDLE):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        found = []
        info = _DeviceInfo(size=ctypes.sizeof(_DeviceInfo))
        while _setupapi.SetupDiEnumDeviceInfo(devices, len(found), ctypes.byref(info)):
            label = _device_text(devices, info, _SPDRP_FRIENDLY_NAME)
            label = label or _device_text(devices, info, _SPDRP_DEVICE_DESCRIPTION)
            found.append(SerialPort(label, _port_name(devices, info), _parent_id(info.instance)))
        if ctypes.get_last_error() != _ERROR_NO_MORE_ITEMS:
            raise ctypes.WinError(ctypes.get_last_error())
        return found
    finally:
        _setupapi.SetupDiDestroyDeviceInfoList(devices)


def _device_text(devices: int, info: _DeviceInfo, name: int) -> str:
    buffer = ctypes.create_unicode_buffer(1024)
    if not _setupapi.SetupDiGetDeviceRegistryPropertyW(
        devices, ctypes.byref(info), name, None, buffer, ctypes.sizeof(buffer) - 2, None
    ):
        return ""
    return buffer.value


def _port_name(devices: int, info: _DeviceInfo) -> str | None:
    key = _setupapi.SetupDiOpenDevRegKey(
        devices, ctypes.byref(info), _DICS_FLAG_GLOBAL, 0, _DIREG_DEVICE, _KEY_READ
    )
    if key in (None, _INVALID_HANDLE):
        return None
    try:
        return str(winreg.QueryValueEx(key, "PortName")[0])
    except OSError:
        return None
    finally:
        winreg.CloseKey(key)


def _parent_id(instance: int) -> str:
    """상위 장치를 읽지 못하면 다른 기기와 섞이지 않게 장치마다 다른 값을 돌려준다."""
    parent, buffer = wintypes.DWORD(), ctypes.create_unicode_buffer(_MAX_DEVICE_ID)
    if _cfgmgr32.CM_Get_Parent(ctypes.byref(parent), instance, 0) or _cfgmgr32.CM_Get_Device_IDW(
        parent, buffer, len(buffer), 0
    ):
        return f"#{instance}"
    return buffer.value


def cpu_time(pid: int) -> int:
    """프로세스가 지금까지 쓴 CPU 시간. 읽을 수 없으면 0이다."""
    handle = _kernel32.OpenProcess(_PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not handle:
        return 0
    try:
        created, exited, kernel, user = (wintypes.FILETIME() for _ in range(4))
        if not _kernel32.GetProcessTimes(handle, *map(ctypes.byref, (created, exited, kernel, user))):
            return 0
        return sum(time.dwHighDateTime << 32 | time.dwLowDateTime for time in (kernel, user))
    finally:
        _kernel32.CloseHandle(handle)


def transferred(handle: int) -> int:
    """프로세스가 지금까지 읽고 쓴 바이트 수. 읽을 수 없으면 0이다."""
    counters = (ctypes.c_ulonglong * 6)()
    if not _kernel32.GetProcessIoCounters(wintypes.HANDLE(handle), counters):
        return 0
    return sum(counters[3:])


def is_admin() -> bool:
    """이 프로세스가 관리자 권한으로 실행 중인지."""
    return bool(_shell32.IsUserAnAdmin())


def run_as_admin(executable: str, arguments: Sequence[str], folder: str) -> int:
    """
    관리자 권한으로 실행하고 프로세스 핸들을 돌려준다. 사용자가 UAC 창에서 고를 때까지 돌아오지 않는다. 거부하면
    winerror가 ERROR_CANCELLED인 OSError다.
    """
    info = _ShellExecuteInfo(
        size=ctypes.sizeof(_ShellExecuteInfo),
        mask=_SHELL_FLAGS,
        verb=_RUN_AS_ADMIN,
        file=executable,
        parameters=subprocess.list2cmdline(arguments),
        directory=folder,
    )
    has_com = _ole32.CoInitializeEx(None, _COINIT_FLAGS) >= 0
    try:
        if not _shell32.ShellExecuteExW(ctypes.byref(info)):
            raise ctypes.WinError(ctypes.get_last_error())
    finally:
        if has_com:
            _ole32.CoUninitialize()
    return info.process


def process_id(handle: int) -> int:
    return _kernel32.GetProcessId(handle)


def exit_code(handle: int, seconds: float) -> int | None:
    """프로세스의 종료 코드. seconds 동안 기다려도 끝나지 않으면 None이다."""
    if _winapi.WaitForSingleObject(handle, int(seconds * 1000)) != _WAIT_OBJECT_0:
        return None
    return _winapi.GetExitCodeProcess(handle)


def close_handle(handle: int) -> None:
    _kernel32.CloseHandle(handle)


def create_pipe(name: str) -> int:
    """이 PC의 같은 사용자나 관리자만 한 번 연결할 수 있는 새 파이프. 같은 이름이 이미 있으면 OSError다."""
    descriptor = ctypes.c_void_p()
    if not _advapi32.ConvertStringSecurityDescriptorToSecurityDescriptorW(
        _PIPE_ACCESS, 1, ctypes.byref(descriptor), None
    ):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        security = _SecurityAttributes(ctypes.sizeof(_SecurityAttributes), descriptor, False)
        return _winapi.CreateNamedPipe(
            _PIPE_PREFIX + name,
            _winapi.PIPE_ACCESS_DUPLEX | _winapi.FILE_FLAG_OVERLAPPED | _winapi.FILE_FLAG_FIRST_PIPE_INSTANCE,
            _winapi.PIPE_TYPE_MESSAGE | _winapi.PIPE_READMODE_MESSAGE | _PIPE_REJECT_REMOTE_CLIENTS,
            1,
            _PIPE_BUFFER,
            _PIPE_BUFFER,
            0,
            ctypes.addressof(security),
        )
    finally:
        _kernel32.LocalFree(descriptor)


def open_pipe(name: str) -> int:
    """create_pipe로 만든 파이프에 연결한다."""
    handle = _winapi.CreateFile(
        _PIPE_PREFIX + name,
        _winapi.GENERIC_READ | _winapi.GENERIC_WRITE,
        0,
        _winapi.NULL,
        _winapi.OPEN_EXISTING,
        _winapi.FILE_FLAG_OVERLAPPED | _IDENTIFICATION_ONLY,
        _winapi.NULL,
    )
    _winapi.SetNamedPipeHandleState(handle, _winapi.PIPE_READMODE_MESSAGE, None, None)
    return handle


def wait_for_client(handle: int):
    """파이프에 연결하기를 기다리기 시작한다. 연결됐는지는 돌려받은 값을 is_connected에 넣어 본다."""
    return _winapi.ConnectNamedPipe(handle, overlapped=True)


def is_connected(waiting, seconds: float) -> bool:
    return _winapi.WaitForSingleObject(waiting.event, int(seconds * 1000)) == _WAIT_OBJECT_0


def pipe_client(handle: int) -> int:
    """파이프에 연결한 프로세스의 PID."""
    pid = wintypes.ULONG()
    if not _kernel32.GetNamedPipeClientProcessId(handle, ctypes.byref(pid)):
        raise ctypes.WinError(ctypes.get_last_error())
    return pid.value
