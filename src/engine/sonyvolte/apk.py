"""APK의 패키지 이름과 버전을 읽는다. Android SDK 없이 바이너리 AndroidManifest.xml의 첫 요소만 해석한다."""

from __future__ import annotations

import struct
import zipfile
import zlib
from dataclasses import dataclass
from pathlib import Path

_MAX_MANIFEST = 8 * 1024 * 1024

_CHUNK_STRINGS = 0x0001
_CHUNK_XML = 0x0003
_CHUNK_START_ELEMENT = 0x0102
_CHUNK_RESOURCE_MAP = 0x0180

_ATTRIBUTE_VERSION_CODE = 0x0101021B
_ATTRIBUTE_VERSION_NAME = 0x0101021C

_TYPE_STRING = 0x03
_TYPE_INT_FIRST = 0x10
_TYPE_INT_LAST = 0x11

_NO_STRING = 0xFFFFFFFF


class NotApk(Exception):
    pass


@dataclass(frozen=True)
class ApkInfo:
    package: str
    version_name: str | None
    version_code: int | None


def read_info(path: Path) -> ApkInfo:
    try:
        with zipfile.ZipFile(path) as archive:
            entry = archive.getinfo("AndroidManifest.xml")
            if entry.file_size > _MAX_MANIFEST:
                raise NotApk
            manifest = archive.read(entry)
        return _parse(manifest)
    except (zipfile.BadZipFile, zlib.error, KeyError, NotImplementedError, RuntimeError, ValueError, EOFError) as error:
        raise NotApk from error
    except (struct.error, IndexError) as error:
        raise NotApk from error


def _parse(data: bytes) -> ApkInfo:
    kind, header_size, _ = struct.unpack_from("<HHI", data, 0)
    if kind != _CHUNK_XML:
        raise NotApk
    strings: list[str] = []
    resources: tuple[int, ...] = ()
    offset = header_size
    while offset < len(data):
        kind, header_size, size = struct.unpack_from("<HHI", data, offset)
        if size < 8:
            raise NotApk
        chunk = data[offset : offset + size]
        if kind == _CHUNK_STRINGS:
            strings = _strings(chunk, header_size)
        elif kind == _CHUNK_RESOURCE_MAP:
            resources = struct.unpack_from(f"<{(size - header_size) // 4}I", chunk, header_size)
        elif kind == _CHUNK_START_ELEMENT:
            return _manifest(chunk, header_size, strings, resources)
        offset += size
    raise NotApk


def _manifest(chunk: bytes, header_size: int, strings: list[str], resources: tuple[int, ...]) -> ApkInfo:
    _, name, start, attribute_size, count = struct.unpack_from("<IIHHH", chunk, header_size)
    if strings[name] != "manifest":
        raise NotApk
    package = version_name = version_code = None
    for index in range(count):
        position = header_size + start + index * attribute_size
        _, attribute, raw, _, _, value_type, value = struct.unpack_from("<IIIHBBI", chunk, position)
        resource = resources[attribute] if attribute < len(resources) else None
        text = strings[value] if value_type == _TYPE_STRING else strings[raw] if raw != _NO_STRING else None
        if resource == _ATTRIBUTE_VERSION_NAME:
            version_name = text or None
        elif resource == _ATTRIBUTE_VERSION_CODE:
            version_code = value if _TYPE_INT_FIRST <= value_type <= _TYPE_INT_LAST else None
        elif resource is None and strings[attribute] == "package":
            package = text
    if not package:
        raise NotApk
    return ApkInfo(package, version_name, version_code)


def _strings(chunk: bytes, header_size: int) -> list[str]:
    count, _, flags, start, _ = struct.unpack_from("<IIIII", chunk, 8)
    offsets = struct.unpack_from(f"<{count}I", chunk, header_size)
    decode = _utf8 if flags & 0x100 else _utf16
    return [decode(chunk, start + offset) for offset in offsets]


def _utf8(chunk: bytes, position: int) -> str:
    # 글자 수와 바이트 수가 차례로 있고, 0x80이 켜져 있으면 두 바이트다.
    position += 2 if chunk[position] & 0x80 else 1
    length = chunk[position]
    position += 1
    if length & 0x80:
        length = (length & 0x7F) << 8 | chunk[position]
        position += 1
    return chunk[position : position + length].decode("utf-8", "replace")


def _utf16(chunk: bytes, position: int) -> str:
    (length,) = struct.unpack_from("<H", chunk, position)
    position += 2
    if length & 0x8000:
        length = (length & 0x7FFF) << 16 | struct.unpack_from("<H", chunk, position)[0]
        position += 2
    return chunk[position : position + length * 2].decode("utf-16-le", "replace")
