"""
.sin 파일을 .img 파일로 바꾼다(V03-03-007). 작업 폴더에서 변환하고 성공했을 때만 저장 위치에 넣는다.

.sin은 서명(.cms)과 번호가 붙은 이미지 조각(.000, .001, ...)이 든 tar이고 gzip으로 압축된 것도 있다. 조각은 이미지를
차례로 나눈 것이거나 Android의 sparse 형식이다. sparse 조각은 저마다 이미지 전체를 나타내고 다른 조각이 맡은 자리는
비워 두므로, 이어 붙이지 않고 같은 이미지의 정해진 자리에 쓴다.
"""

from __future__ import annotations

import errno
import gzip
import io
import re
import shutil
import struct
import tarfile
import zlib
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path
from typing import BinaryIO

from . import bootimage, files, jobs, tools
from .contract import EngineError, Exit, invalid_args, output_exists
from .control import Control

FORMAT = "format"
PARTS = "parts"

_READ = "common.efs.backup.cause.read"
_DISK = "common.efs.backup.cause.disk"

_CHUNK = 1024 * 1024
_TAR_BLOCK = 512
_SIGNATURE = ".cms"
_PART_NAME = re.compile(r"(.+)\.([0-9]{1,5})", re.DOTALL)
# 손상된 파일이 디스크를 채우지 못하게 하는 상한. 지금까지 본 가장 큰 이미지(super)는 25GB다.
_MAX_IMAGE = 64 * 1024**3
_MAX_MEMBERS = 10_000

_SPARSE_MAGIC = b"\x3a\xff\x26\xed"
_SPARSE_HEADER = struct.Struct("<4s4H4I")
_CHUNK_HEADER = struct.Struct("<2H2I")
_RAW = 0xCAC1
_FILL = 0xCAC2
_SKIP = 0xCAC3
# Sony가 더한 종류. LZ4 블록 하나로 압축한 내용이다.
_LZ4 = 0xCAC5

# LZ4는 이만큼 앞의 내용까지 다시 쓴다.
_LZ4_WINDOW = 64 * 1024


class _Unusable(Exception):
    """변환할 수 없는 파일."""

    def __init__(self, cause: str = FORMAT):
        super().__init__(cause)
        self.cause = cause


class _Unreadable(Exception):
    """입력 파일을 읽지 못했다."""


@dataclass(frozen=True)
class _Part:
    """조각의 내용이 tar에 있는 자리."""

    offset: int
    size: int


@dataclass(frozen=True)
class _Sparse:
    header_size: int
    chunk_header_size: int
    block_size: int
    blocks: int
    chunks: int

    @property
    def size(self) -> int:
        return self.block_size * self.blocks


def output_path(source: Path, folder: Path) -> Path:
    """변환 결과의 위치. 변환할 수 없는 입력이면 입력 오류다."""
    if source.suffix.lower() != ".sin":
        raise invalid_args("--input")
    if not tools.exists(source):
        raise EngineError("file-missing", {"name": source.name}, Exit.INPUT_ERROR)
    return folder / f"{source.stem}.img"


def convert(job: jobs.Job, source: Path, output: Path, overwrites: bool) -> dict:
    control = job.context.control
    try:
        with files.workspace(job.context.folder.work) as folder:
            copied, image = folder / "image.sin", folder / "image.img"
            _copy(source, copied, control)
            with _Source(copied, control) as file:
                stream = _uncompressed(file)
                parts = _find_parts(stream)
                job.check("common.convert.log.source", file=source.name, count=len(parts))
                _write_image(stream, parts, image, control)
            is_avb_signed, avb_digest = bootimage.read_avb(image)
            digest, size = files.save_as(image, output, overwrites, control)
    except files.AlreadyExists:
        raise output_exists(output.name) from None
    # 압축이 손상됐을 때의 BadGzipFile은 OSError다.
    except (_Unusable, tarfile.HeaderError, gzip.BadGzipFile, zlib.error, EOFError) as error:
        cause = error.cause if isinstance(error, _Unusable) else FORMAT
        _announce_failure(job, source, f"common.convert.cause.{cause}")
        raise EngineError("command-failed", {"command": job.context.command, "cause": cause}) from error
    except (_Unreadable, OSError) as error:
        _announce_failure(job, source, _READ if isinstance(error, _Unreadable) else _DISK)
        raise EngineError("save-failed", {"name": output.name}) from error
    job.verdict("common.convert.log.ok", jobs.OK, file=output.name)
    return {
        "path": str(output),
        "sha256": digest,
        "bytes": size,
        "avbSigned": is_avb_signed,
        "avbDigest": avb_digest,
        # 결과의 경로에는 빌드 번호가 없다.
        "pathBuild": bootimage.find_build(source),
    }


def _announce_failure(job: jobs.Job, source: Path, cause: str) -> None:
    job.verdict("common.convert.log.failed", jobs.ERROR, file=source.name, cause={"key": cause, "args": {}})


def _copy(source: Path, target: Path, control: Control) -> None:
    try:
        files.copy(source, target, control)
    except OSError as error:
        if error.errno == errno.ENOSPC or error.filename == str(target):
            raise
        raise _Unreadable from error


class _Source(io.FileIO):
    """읽을 때마다 취소를 확인하는 파일."""

    def __init__(self, path: Path, control: Control):
        super().__init__(path)
        self._control = control

    def readinto(self, buffer) -> int:
        self._control.check()
        return super().readinto(buffer)


def _uncompressed(file: _Source) -> BinaryIO:
    stream = io.BufferedReader(file, _CHUNK)
    return gzip.GzipFile(fileobj=stream) if stream.peek(2)[:2] == b"\x1f\x8b" else stream


def _read(stream: BinaryIO, size: int) -> bytes:
    data = stream.read(size)
    if len(data) != size:
        raise _Unusable
    return data


def _find_parts(stream: BinaryIO) -> list[_Part]:
    """tar의 목록에서 찾은 이미지 조각을 번호 순서로. 이름은 번호를 읽는 데만 쓴다."""
    parts: dict[int, _Part] = {}
    names = set()
    offset = total = 0
    for _ in range(_MAX_MEMBERS):
        header = _read(stream, _TAR_BLOCK)
        offset += _TAR_BLOCK
        if header == bytes(_TAR_BLOCK):
            break
        member = tarfile.TarInfo.frombuf(header, "utf-8", "surrogateescape")
        total += member.size
        if member.type not in (tarfile.REGTYPE, tarfile.AREGTYPE) or member.size < 0 or total > _MAX_IMAGE:
            raise _Unusable
        if not member.name.lower().endswith(_SIGNATURE):
            match = _PART_NAME.fullmatch(member.name)
            if match is None or int(match[2]) in parts:
                raise _Unusable
            names.add(match[1])
            parts[int(match[2])] = _Part(offset, member.size)
        offset += -(-member.size // _TAR_BLOCK) * _TAR_BLOCK
        stream.seek(offset)
    else:
        raise _Unusable
    while stream.read(_CHUNK):
        # gzip은 끝까지 읽어야 손상됐는지 알 수 있다.
        pass
    if len(names) != 1:
        # 조각이 없거나 여러 이미지의 조각이 섞여 있다.
        raise _Unusable
    if max(parts) != len(parts) - 1:
        raise _Unusable(PARTS)
    return [parts[number] for number in sorted(parts)]


def _write_image(stream: BinaryIO, parts: list[_Part], image: Path, control: Control) -> None:
    sparse = [_read_sparse(stream, part) for part in parts]
    # sparse가 아닌 조각이 섞였거나 조각이 말하는 이미지의 크기가 다르면 어디에 쓸지 알 수 없다.
    if len({found and found.size for found in sparse}) != 1 and any(sparse):
        raise _Unusable
    size = sparse[0].size if sparse[0] else sum(part.size for part in parts)
    if not 0 < size <= _MAX_IMAGE:
        raise _Unusable
    if shutil.disk_usage(image.parent).free < size:
        raise OSError(errno.ENOSPC, "not enough space")

    with open(image, "wb") as writer:

        def put(data: bytes) -> None:
            control.check()
            writer.write(data)

        for part, found in zip(parts, sparse, strict=True):
            if found:
                _expand(stream, part, found, writer.seek, put)
            else:
                stream.seek(part.offset)
                _pass(stream, part.size, put)
        # 비워 둔 자리는 0이다. 끝이 비어 있어도 크기를 맞춘다.
        writer.truncate(size)


def _read_sparse(stream: BinaryIO, part: _Part) -> _Sparse | None:
    """조각의 sparse 머리글. sparse 형식이 아니면 None이다."""
    stream.seek(part.offset)
    head = _read(stream, min(part.size, _SPARSE_HEADER.size))
    if not head.startswith(_SPARSE_MAGIC):
        return None
    if len(head) < _SPARSE_HEADER.size:
        raise _Unusable
    _, major, _, header_size, chunk_header_size, block_size, blocks, chunks, _ = _SPARSE_HEADER.unpack(head)
    if major != 1 or header_size < _SPARSE_HEADER.size or chunk_header_size < _CHUNK_HEADER.size or block_size % 4:
        raise _Unusable
    return _Sparse(header_size, chunk_header_size, block_size, blocks, chunks)


def _expand(
    stream: BinaryIO, part: _Part, sparse: _Sparse, move: Callable[[int], object], put: Callable[[bytes], None]
) -> None:
    """sparse 조각을 풀어 이미지의 제자리에 쓴다. 적힌 크기가 하나라도 맞지 않으면 손상된 것이다."""
    offset, end, block = part.offset + sparse.header_size, part.offset + part.size, 0
    for _ in range(sparse.chunks):
        if offset + sparse.chunk_header_size > end:
            raise _Unusable
        stream.seek(offset)
        kind, _, blocks, total = _CHUNK_HEADER.unpack(_read(stream, _CHUNK_HEADER.size))
        body, size = total - sparse.chunk_header_size, blocks * sparse.block_size
        if body < 0 or offset + total > end or block + blocks > sparse.blocks:
            raise _Unusable
        stream.seek(offset + sparse.chunk_header_size)
        move(block * sparse.block_size)
        if kind == _RAW and body == size:
            _pass(stream, size, put)
        elif kind == _FILL and body == 4:
            _fill(_read(stream, 4), size, put)
        elif kind == _LZ4:
            _unpack(stream, body, size, put)
        elif kind != _SKIP or body:
            raise _Unusable
        offset += total
        block += blocks
    if offset != end or block != sparse.blocks:
        raise _Unusable


def _pass(stream: BinaryIO, size: int, put: Callable[[bytes], None]) -> None:
    while size:
        data = _read(stream, min(size, _CHUNK))
        put(data)
        size -= len(data)


def _fill(value: bytes, size: int, put: Callable[[bytes], None]) -> None:
    data = value * (_CHUNK // len(value))
    while size:
        put(data[:size])
        size -= min(size, _CHUNK)


def _unpack(stream: BinaryIO, packed: int, size: int, put: Callable[[bytes], None]) -> None:
    """
    LZ4 블록 하나(packed 바이트)를 풀어 size 바이트를 쓴다. 새 내용과 '앞의 내용 되풀이'가 번갈아 나오고 마지막은 새
    내용이다.
    """
    data, at = b"", 0
    out, written = bytearray(), 0

    def more() -> None:
        nonlocal data, at, packed
        added = _read(stream, min(packed, _CHUNK))
        packed -= len(added)
        data, at = data[at:] + added, 0

    def extend(length: int) -> int:
        """길이가 15 이상이면 뒤의 바이트를 255가 아닐 때까지 더한다."""
        nonlocal at
        while True:
            if at == len(data):
                more()
            value = data[at]
            at += 1
            length += value
            if value != 255:
                return length

    def flush(kept: int) -> None:
        nonlocal written
        written += len(out) - kept
        if written + kept > size:
            raise _Unusable
        put(out[: len(out) - kept])
        del out[: len(out) - kept]

    try:
        while True:
            if len(data) - at < 3 and packed:
                more()
            token = data[at]
            at += 1
            length = token >> 4
            if length == 15:
                length = extend(length)
            while length > len(data) - at:
                out += data[at:]
                length -= len(data) - at
                at = len(data)
                if not packed:
                    raise _Unusable
                more()
                if len(out) > _CHUNK:
                    flush(_LZ4_WINDOW)
            out += data[at : at + length]
            at += length
            if len(data) - at < 2:
                if not packed and at == len(data):
                    break
                more()
            distance = data[at] | data[at + 1] << 8
            at += 2
            length = token & 15
            if length == 15:
                length = extend(length)
            length += 4
            if not 0 < distance <= len(out):
                raise _Unusable
            while length:
                # 되풀이할 길이가 거리보다 길면 방금 쓴 것을 다시 되풀이한다.
                start = len(out) - distance
                piece = bytes(out[start : start + length])
                if length > distance:
                    piece = (piece * (min(length, _CHUNK) // distance + 1))[:length]
                out += piece
                length -= len(piece)
                if len(out) > _CHUNK:
                    flush(_LZ4_WINDOW)
    except IndexError:
        raise _Unusable from None
    flush(0)
    if written != size:
        raise _Unusable
