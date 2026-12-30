"""
Android 확인된 부팅(AVB)의 vbmeta 해석과 서명 확인. 이미지 파일과 기기의 파티션에서 읽은 바이트를 함께 다룬다.

형식은 external/avb의 avb_footer.h와 avb_vbmeta_image.h를 따르고 숫자는 모두 큰 끝 순서다. 공개 키가 Sony의 것인지는
알 수 없다.
"""

from __future__ import annotations

import hashlib
import struct
from collections.abc import Iterator, Mapping
from dataclasses import dataclass

FOOTER_SIZE = 64
HEADER_SIZE = 256
# libavb가 받는 vbmeta의 상한.
MAX_VBMETA = 64 * 1024

_FOOTER_MAGIC = b"AVBf"
_MAGIC = b"AVB0"
_PROPERTY = 0
_HASH = 2
_CHAIN = 4
# 서술자의 본문에서 파티션 이름이 시작하는 곳.
_HASH_NAME = 116
_CHAIN_NAME = 76

_EXPONENT = 65537
# 알고리즘의 번호마다 해시와 RSA 키의 비트 수.
_ALGORITHMS = {
    1: ("sha256", 2048),
    2: ("sha256", 4096),
    3: ("sha256", 8192),
    4: ("sha512", 2048),
    5: ("sha512", 4096),
    6: ("sha512", 8192),
}
# PKCS#1 v1.5에서 해시 앞에 붙이는 DigestInfo.
_DIGEST_INFO = {
    "sha256": bytes.fromhex("3031300d060960864801650304020105000420"),
    "sha512": bytes.fromhex("3051300d060960864801650304020305000440"),
}


class AvbError(Exception):
    """AVB의 형식이 아니거나 손상됐다."""


@dataclass(frozen=True)
class Footer:
    """파티션에서 vbmeta가 있는 자리."""

    offset: int
    length: int


@dataclass(frozen=True)
class HashDescriptor:
    partition: str
    image_size: int
    # sha256처럼 적힌 그대로의 이름.
    algorithm: str
    salt: bytes
    digest: bytes


@dataclass(frozen=True)
class ChainDescriptor:
    partition: str
    public_key: bytes


@dataclass(frozen=True)
class Vbmeta:
    # 헤더, 인증 블록과 보조 블록. 뒤의 빈 부분은 없다.
    data: bytes
    algorithm: int
    flags: int
    # 인증 블록에 적힌 해시와 서명.
    digest: bytes
    signature: bytes
    public_key: bytes
    hashes: tuple[HashDescriptor, ...]
    chains: tuple[ChainDescriptor, ...]
    properties: tuple[tuple[bytes, bytes], ...]


def parse_footer(data: bytes) -> Footer | None:
    """이미지나 파티션의 끝부분에서 읽은 footer. footer가 없으면 None이고, 있는데 손상됐으면 AvbError다."""
    footer = data[-FOOTER_SIZE:]
    if len(footer) != FOOTER_SIZE:
        raise AvbError
    if not footer.startswith(_FOOTER_MAGIC):
        return None
    offset, length = struct.unpack_from(">QQ", footer, 20)
    if not HEADER_SIZE <= length <= MAX_VBMETA:
        raise AvbError
    return Footer(offset, length)


def parse_vbmeta(data: bytes) -> Vbmeta:
    """vbmeta로 시작하는 바이트. 뒤에 다른 내용이 더 있어도 된다. 해석하지 못하면 AvbError다."""
    try:
        return _parse_vbmeta(data)
    except (struct.error, UnicodeDecodeError) as error:
        raise AvbError from error


def verify_signature(vbmeta: Vbmeta) -> bool | None:
    """서명이 vbmeta에 든 공개 키로 맞는지. 서명하지 않았거나 모르는 알고리즘이면 None이다."""
    if vbmeta.algorithm not in _ALGORITHMS:
        return None
    name, bits = _ALGORITHMS[vbmeta.algorithm]
    size = bits // 8
    [authentication] = struct.unpack_from(">Q", vbmeta.data, 12)
    signed = vbmeta.data[:HEADER_SIZE] + vbmeta.data[HEADER_SIZE + authentication :]
    digest = hashlib.new(name, signed).digest()
    # 공개 키는 비트 수, n0inv, 모듈러스와 rr의 순서다.
    key = vbmeta.public_key
    if vbmeta.digest != digest or len(vbmeta.signature) != size or len(key) != 8 + 2 * size:
        return False
    modulus = int.from_bytes(key[8 : 8 + size], "big")
    if int.from_bytes(key[:4], "big") != bits or modulus == 0:
        return False
    message = pow(int.from_bytes(vbmeta.signature, "big"), _EXPONENT, modulus).to_bytes(size, "big")
    info = _DIGEST_INFO[name] + digest
    return message == b"\0\1" + b"\xff" * (size - 3 - len(info)) + b"\0" + info


def vbmeta_digest(top: Vbmeta, chained: Mapping[str, Vbmeta]) -> str | None:
    """
    부트로더가 ro.boot.vbmeta.digest로 알리는 값. chained는 체인 서술자의 파티션 이름마다 읽은 vbmeta이고, 하나라도
    없으면 None이다.
    """
    digest = hashlib.sha256(top.data)
    for chain in top.chains:
        if chain.partition not in chained:
            return None
        digest.update(chained[chain.partition].data)
    return digest.hexdigest()


def _parse_vbmeta(data: bytes) -> Vbmeta:
    if not data.startswith(_MAGIC):
        raise AvbError
    fields = struct.unpack_from(">2QI10Q", data, 12)
    authentication, auxiliary, algorithm = fields[:3]
    # 해시, 서명, 공개 키, 공개 키 메타데이터와 서술자의 위치와 길이.
    digest, signature, key, _, descriptors = zip(fields[3::2], fields[4::2], strict=True)
    [flags] = struct.unpack_from(">I", data, 120)
    size = HEADER_SIZE + authentication + auxiliary
    if size > min(len(data), MAX_VBMETA):
        raise AvbError
    data = data[:size]
    signing, signed = data[HEADER_SIZE : HEADER_SIZE + authentication], data[HEADER_SIZE + authentication :]
    hashes, chains, properties = [], [], []
    for tag, body in _descriptors(_cut(signed, *descriptors)):
        if tag == _HASH:
            hashes.append(_parse_hash(body))
        elif tag == _CHAIN:
            _, name_size, key_size = struct.unpack_from(">3I", body)
            name, public_key = _split(body, _CHAIN_NAME, name_size, key_size)
            chains.append(ChainDescriptor(name.decode("ascii"), public_key))
        elif tag == _PROPERTY:
            # 이름과 값의 뒤에 0이 하나씩 있다.
            name_size, value_size = struct.unpack_from(">QQ", body)
            name, _, value = _split(body, 16, name_size, 1, value_size)
            properties.append((name, value))
    return Vbmeta(
        data,
        algorithm,
        flags,
        _cut(signing, *digest),
        _cut(signing, *signature),
        _cut(signed, *key),
        tuple(hashes),
        tuple(chains),
        tuple(properties),
    )


def _parse_hash(body: bytes) -> HashDescriptor:
    image_size, algorithm, name_size, salt_size, digest_size = struct.unpack_from(">Q32s3I", body)
    name, salt, digest = _split(body, _HASH_NAME, name_size, salt_size, digest_size)
    return HashDescriptor(name.decode("ascii"), image_size, algorithm.rstrip(b"\0").decode("ascii"), salt, digest)


def _descriptors(data: bytes) -> Iterator[tuple[int, bytes]]:
    """서술자의 종류와 본문."""
    position = 0
    while position < len(data):
        tag, following = struct.unpack_from(">QQ", data, position)
        body = _cut(data, position + 16, following)
        yield tag, body
        position += 16 + following


def _split(data: bytes, position: int, *sizes: int) -> list[bytes]:
    """이어 적은 값들."""
    parts = []
    for size in sizes:
        parts.append(_cut(data, position, size))
        position += size
    return parts


def _cut(data: bytes, offset: int, size: int) -> bytes:
    if offset + size > len(data):
        raise AvbError
    return data[offset : offset + size]
