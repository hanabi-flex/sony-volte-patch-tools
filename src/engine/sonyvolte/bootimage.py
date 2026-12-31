"""
부팅 이미지(boot, init_boot)에 든 정보. 루팅과 언루팅에서 순정 이미지인지, 고른 파티션에 맞는지와 다른 펌웨어의
이미지인지 볼 때 쓴다(V03-03, V03-05).

어떤 파일이 와도 예외를 내지 않는다. 형식이 다르거나 확실하지 않은 값은 None이다. Xperia 1 VIII의 init_boot(부팅 헤더
v4, LZ4 legacy)와 램디스크가 없는 boot로 확인했고, 다른 기종은 공개된 형식대로 만들었을 뿐 실제 파일로 확인하지 않았다.
"""

from __future__ import annotations

import hashlib
import re
import struct
import time
import zlib
from collections.abc import Callable, Iterator
from dataclasses import dataclass
from pathlib import Path
from typing import BinaryIO, TypeVar

from . import avb

T = TypeVar("T")

MAGIC = b"ANDROID!"
_PAGE_SIZES = (2048, 4096, 8192, 16384)

_HASH_CHUNK = 1024 * 1024
_PATCH_PROPERTY = re.compile(rb"com\.android\.build\.(\w+)\.security_patch")
_DATE = re.compile(r"\d{4}-(?:0[1-9]|1[0-2])-(?:0[1-9]|[12]\d|3[01])", re.ASCII)

# 69.1.A.2.78 같은 Sony의 빌드 번호. 앞뒤가 이어지는 다른 이름의 일부는 아니어야 한다.
_BUILD = re.compile(r"(?<![0-9A-Za-z.])\d{2}\.\d{1,2}\.[A-Z]\.\d{1,3}\.\d{1,4}(?![0-9A-Za-z]|\.\d)", re.ASCII)

_GZIP = b"\x1f\x8b"
_LZ4_LEGACY = b"\x02\x21\x4c\x18"
# LZ4 legacy는 이 크기로 나눠 압축한다.
_LZ4_BLOCK = 8 * 1024 * 1024
# cpio(newc)의 항목 머리글. 이름과 내용의 길이는 16진수 글자다.
_CPIO = re.compile(rb"07070[12][0-9A-Fa-f]{104}")
_CPIO_MAGIC = (b"070701", b"070702")
_CPIO_HEADER_SIZE = 110
_CPIO_END = "TRAILER!!!"
_ZEROS = re.compile(rb"\0*")
_MAX_RAMDISK = 128 * 1024 * 1024
# LZ4는 Python으로 풀어 느리고, 손상된 파일은 작은 묶음이 수없이 이어질 수 있다. 해시 계산과 합쳐 오래 걸리면 모르는
# 것으로 두어 image inspect가 제한 시간 안에 끝나게 한다.
_TIMEOUT = 10.0

# Magisk가 램디스크에 넣는 항목. magiskboot가 이미 패치한 이미지인지 볼 때 찾는 이름과 실행 파일의 폴더다.
_MAGISK_ENTRIES = {".backup/.magisk", "init.magisk.rc", "overlay/init.magisk.rc"}
_MAGISK_PREFIX = "overlay.d/sbin/magisk"
# Magisk의 설정. 패치하기 전 파일의 SHA-1이 SHA1= 뒤에 있다.
_MAGISK_CONFIG = ".backup/.magisk"
_STOCK_SHA1 = re.compile(rb"^SHA1=([^\r\n]*)", re.MULTILINE)
_SHA1 = re.compile(rb"[0-9A-Fa-f]{40}")


class _Unknown(Exception):
    """확실하게 읽을 수 없다."""


@dataclass(frozen=True)
class Details:
    # 램디스크에 Magisk의 항목이 있는지.
    has_magisk: bool | None = None
    # YYYY-MM-DD.
    security_patch: str | None = None
    # 커널이 든 boot인지. init_boot에는 커널이 없다.
    has_kernel: bool | None = None
    # AVB에 적힌 해시와 내용이 같은지.
    matches_avb_hash: bool | None = None
    # AVB의 서명이 이미지에 든 공개 키로 맞는지. 다른 키로 다시 서명한 이미지는 가리지 못한다.
    is_avb_signed: bool | None = None
    # AVB에 적힌 순정 내용의 SHA-256.
    avb_digest: str | None = None
    # Magisk가 남긴 패치하기 전 파일의 SHA-1.
    stock_sha1: str | None = None


def read_details(stream: BinaryIO, size: int) -> Details:
    """부팅 이미지의 정보. 파일을 읽지 못한 OSError만 그대로 낸다."""
    until = time.monotonic() + _TIMEOUT
    vbmeta = _attempt(_read_vbmeta, stream, size)
    expected = _find_hash(vbmeta) if vbmeta else None
    # 해시는 빨리 계산하므로 오래 걸릴 수 있는 램디스크보다 먼저 본다.
    matches_avb_hash = _attempt(_matches_hash, stream, size, expected, until) if expected else None
    ramdisk = read_ramdisk(stream, size)
    archive = _attempt(_unpack, ramdisk, until) if ramdisk else None
    return Details(
        _attempt(_has_magisk, archive, until) if archive else None,
        _attempt(_security_patch, vbmeta) if vbmeta else None,
        _attempt(_has_kernel, stream, size),
        matches_avb_hash,
        avb.verify_signature(vbmeta) if vbmeta else None,
        expected.digest.hex() if expected else None,
        _attempt(_find_stock_sha1, archive, until) if archive else None,
    )


def read_ramdisk(stream: BinaryIO, size: int) -> bytes | None:
    """부팅 이미지에 든 압축한 램디스크."""
    return _attempt(_read_ramdisk, stream, size)


def find_stock_sha1(ramdisk: bytes) -> str | None:
    """램디스크에 Magisk가 남긴 패치하기 전 파일의 SHA-1. read_details의 stock_sha1과 같다."""
    until = time.monotonic() + _TIMEOUT
    archive = _attempt(_unpack, ramdisk, until)
    return _attempt(_find_stock_sha1, archive, until) if archive else None


def read_avb(path: Path) -> tuple[bool | None, str | None]:
    """부팅 이미지의 is_avb_signed와 avb_digest만 읽는다. 내용의 해시를 계산하지 않는다."""
    with open(path, "rb") as stream:
        size = path.stat().st_size
        if stream.read(len(MAGIC)) != MAGIC or not (vbmeta := _attempt(_read_vbmeta, stream, size)):
            return None, None
    expected = _find_hash(vbmeta)
    return avb.verify_signature(vbmeta), expected.digest.hex() if expected else None


def find_build(path: Path) -> str | None:
    """파일이 든 폴더의 이름에 있는 Sony 빌드 번호. 가까운 폴더부터 보고, 한 폴더에 여럿이면 모르는 것으로 둔다."""
    for folder in path.parents:
        found = set(_BUILD.findall(folder.name))
        if found:
            return found.pop() if len(found) == 1 else None
    return None


def is_build(text: str) -> bool:
    """Sony의 빌드 번호 형식인지."""
    return _BUILD.fullmatch(text) is not None


def read_build(display_id: str) -> str:
    """
    기기가 알린 ro.build.display.id에서 읽은 빌드 번호. Sony의 펌웨어는 번호 뒤에 ` release-keys`를 붙인다. 다른
    형식이면 받은 그대로다.
    """
    number, _, keys = display_id.partition(" ")
    return number if keys == "release-keys" and is_build(number) else display_id


def _attempt(read: Callable[..., T], *arguments: object) -> T | None:
    try:
        return read(*arguments)
    except (_Unknown, avb.AvbError, struct.error, zlib.error, IndexError, ValueError):
        return None


def _read(stream: BinaryIO, offset: int, length: int, size: int) -> bytes:
    """파일 안에 모두 들어 있는 부분만 읽는다."""
    if offset < 0 or length <= 0 or offset + length > size:
        raise _Unknown
    stream.seek(offset)
    data = stream.read(length)
    if len(data) != length:
        raise _Unknown
    return data


def _check_time(until: float) -> None:
    if time.monotonic() > until:
        raise _Unknown


# AVB


def _read_vbmeta(stream: BinaryIO, size: int) -> avb.Vbmeta:
    footer = avb.parse_footer(_read(stream, size - avb.FOOTER_SIZE, avb.FOOTER_SIZE, size))
    if not footer:
        raise _Unknown
    return avb.parse_vbmeta(_read(stream, footer.offset, footer.length, size))


def _find_hash(vbmeta: avb.Vbmeta) -> avb.HashDescriptor | None:
    """해시 서술자가 하나이고 sha256일 때 그 서술자."""
    if len(vbmeta.hashes) != 1:
        return None
    [found] = vbmeta.hashes
    return found if found.algorithm == "sha256" and len(found.digest) == hashlib.sha256().digest_size else None


def _matches_hash(stream: BinaryIO, size: int, expected: avb.HashDescriptor, until: float) -> bool:
    """서술자에 적힌 값이 salt와 이미지의 내용으로 계산한 값과 같은지."""
    left = expected.image_size
    if not 0 < left <= size:
        raise _Unknown
    digest = hashlib.sha256(expected.salt)
    stream.seek(0)
    while left:
        _check_time(until)
        chunk = stream.read(min(left, _HASH_CHUNK))
        if not chunk:
            raise _Unknown
        digest.update(chunk)
        left -= len(chunk)
    return digest.digest() == expected.digest


def _security_patch(vbmeta: avb.Vbmeta) -> str | None:
    """
    AVB 속성의 보안 패치 날짜. 부팅 헤더에도 연월이 있지만 기기의 날짜와 같은지 확인하지 않아 쓰지 않는다. 다른
    파티션의 날짜가 함께 있으면 이 이미지의 파티션 것을 쓴다.
    """
    dates = {}
    for key, value in vbmeta.properties:
        if match := _PATCH_PROPERTY.fullmatch(key):
            dates[match[1].decode("ascii")] = value.decode("utf-8")
    own = [dates[item.partition] for item in vbmeta.hashes if item.partition in dates]
    found = set(own or dates.values())
    if len(found) != 1:
        return None
    date = found.pop()
    return date if _DATE.fullmatch(date) else None


# 부팅 헤더


def _read_header(stream: BinaryIO, size: int) -> tuple[int, int, int]:
    """커널, 램디스크와 페이지의 크기."""
    header = _read(stream, 0, 48, size)
    [version] = struct.unpack_from("<I", header, 40)
    if version <= 2:
        kernel, ramdisk, page = (struct.unpack_from("<I", header, offset)[0] for offset in (8, 16, 36))
    elif version <= 4:
        (kernel, ramdisk), page = struct.unpack_from("<II", header, 8), 4096
    else:
        raise _Unknown
    if header[: len(MAGIC)] != MAGIC or page not in _PAGE_SIZES:
        raise _Unknown
    return kernel, ramdisk, page


def _has_kernel(stream: BinaryIO, size: int) -> bool:
    return _read_header(stream, size)[0] != 0


# 램디스크


def _has_magisk(archive: bytes, until: float) -> bool:
    """램디스크를 끝까지 읽었는데 Magisk의 항목이 없을 때만 거짓이다."""
    for name, _, _ in _entries(archive, until):
        if name in _MAGISK_ENTRIES or name.startswith(_MAGISK_PREFIX):
            return True
    return False


def _find_stock_sha1(archive: bytes, until: float) -> str:
    """값이 하나가 아니면 어느 것이 맞는지 알 수 없으므로 끝까지 읽는다."""
    found = {
        value.strip()
        for name, start, size in _entries(archive, until)
        if name == _MAGISK_CONFIG
        for value in _STOCK_SHA1.findall(archive[start : start + size])
    }
    if len(found) != 1 or not _SHA1.fullmatch(value := found.pop()):
        raise _Unknown
    return value.decode("ascii").lower()


def _read_ramdisk(stream: BinaryIO, size: int) -> bytes:
    kernel, ramdisk, page = _read_header(stream, size)
    if ramdisk > _MAX_RAMDISK:
        raise _Unknown
    # 헤더가 한 페이지이고 커널도 페이지 단위로 채운다. 램디스크가 없으면 읽을 것이 없어 모르는 것이다.
    return _read(stream, page + -(-kernel // page) * page, ramdisk, size)


def _unpack(data: bytes, until: float) -> bytes:
    """압축을 푼 cpio. 압축한 cpio 여러 개를 이어 붙인 램디스크도 있다."""
    unpacked = bytearray()
    while data := data.lstrip(b"\0"):
        _check_time(until)
        if data.startswith(_CPIO_MAGIC):
            return bytes(unpacked) + data
        if data.startswith(_GZIP):
            stream = zlib.decompressobj(wbits=31)
            unpacked += stream.decompress(data, _MAX_RAMDISK)
            if not stream.eof:
                raise _Unknown
            data = stream.unused_data
        elif data.startswith(_LZ4_LEGACY):
            data = _unpack_lz4(data, unpacked, until)
        else:
            raise _Unknown
        if len(unpacked) > _MAX_RAMDISK:
            raise _Unknown
    return bytes(unpacked)


def _unpack_lz4(data: bytes, unpacked: bytearray, until: float) -> bytes:
    """LZ4 legacy 하나를 풀어 unpacked에 더하고 남은 내용을 돌려준다."""
    position = len(_LZ4_LEGACY)
    while position < len(data) and not data.startswith(_LZ4_LEGACY, position):
        [length] = struct.unpack_from("<I", data, position)
        if length == 0:
            break
        block = data[position + 4 : position + 4 + length]
        if len(block) != length or len(unpacked) > _MAX_RAMDISK:
            raise _Unknown
        _check_time(until)
        unpacked += _unpack_lz4_block(block)
        position += 4 + length
    return data[position:]


def _unpack_lz4_block(data: bytes) -> bytearray:
    out, position, end = bytearray(), 0, len(data)
    while True:
        token = data[position]
        position += 1
        length = token >> 4
        if length == 15:
            while (more := data[position]) == 255:
                length += 255
                position += 1
            length += more
            position += 1
        if position + length > end:
            raise _Unknown
        out += data[position : position + length]
        position += length
        if position == end:
            # 마지막 묶음은 그대로 쓴 바이트로 끝난다.
            return out
        distance = data[position] | data[position + 1] << 8
        position += 2
        length = token & 15
        if length == 15:
            while (more := data[position]) == 255:
                length += 255
                position += 1
            length += more
            position += 1
        length += 4
        start = len(out) - distance
        if distance == 0 or start < 0 or len(out) + length > _LZ4_BLOCK:
            raise _Unknown
        if distance >= length:
            out += out[start : start + length]
        else:
            # 방금 쓴 바이트를 되풀이한다.
            out += (out[start:] * (length // distance + 1))[:length]


def _entries(archive: bytes, until: float) -> Iterator[tuple[str, int, int]]:
    """cpio에 든 항목의 경로와 내용의 위치, 크기. 끝 표시까지 읽지 못하면 _Unknown이다."""
    position, is_ended = 0, False
    while True:
        _check_time(until)
        if is_ended:
            # 끝 표시 뒤는 0으로 채우거나 다른 cpio가 이어진다.
            position = _ZEROS.match(archive, position).end()
            if position == len(archive):
                return
        header = _CPIO.match(archive, position)
        if not header:
            raise _Unknown
        fields = header[0]
        size, name_size = int(fields[54:62], 16), int(fields[94:102], 16)
        name_start = position + _CPIO_HEADER_SIZE
        name_end = name_start + name_size
        # 이름과 내용의 뒤를 4바이트 단위로 채운다. 이어 붙인 cpio도 앞의 끝에서 맞추므로 전체의 위치로 센다.
        start = _align(name_end)
        position = _align(start + size)
        if name_size == 0 or name_end > len(archive) or start + size > len(archive):
            raise _Unknown
        name = archive[name_start : name_end - 1].decode("utf-8", "replace")
        is_ended = name == _CPIO_END
        if not is_ended:
            yield name.removeprefix("./"), start, size


def _align(position: int) -> int:
    return -(-position // 4) * 4
