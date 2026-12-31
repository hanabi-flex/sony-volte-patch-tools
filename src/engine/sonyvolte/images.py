"""img 파일 검사. 파일을 읽기만 한다."""

from __future__ import annotations

import hashlib
from collections.abc import Callable, Iterator
from contextlib import contextmanager
from dataclasses import dataclass
from pathlib import Path
from typing import BinaryIO, TypeVar

from . import bootimage, tools, winapi
from .contract import EngineError, Exit
from .control import Control

T = TypeVar("T")

_CHUNK = 1024 * 1024


@dataclass(frozen=True)
class Image:
    size: int
    sha256: str
    is_boot_image: bool


@dataclass(frozen=True)
class Stock:
    """비교할 순정 이미지."""

    size: int
    sha1: str

    def is_origin(self, sha1: str | None) -> bool | None:
        """sha1이 이 이미지의 것인지. 읽지 못한 값이면 None이다."""
        return None if sha1 is None else sha1 == self.sha1


def read(path: Path, control: Control) -> Image:
    # 연결이 끊긴 네트워크 드라이브의 파일은 여는 데서 오래 멈출 수 있다.
    return control.run_blocking(lambda: _read(path, lambda stream: _measure(stream, control)))


def inspect(path: Path, control: Control) -> tuple[Image, bootimage.Details]:
    """부팅 이미지이면 안에 든 정보도 함께 읽는다."""

    def work(stream: BinaryIO) -> tuple[Image, bootimage.Details]:
        image = _measure(stream, control)
        return image, bootimage.read_details(stream, image.size) if image.is_boot_image else bootimage.Details()

    return control.run_blocking(lambda: _read(path, work))


def read_stock(path: Path, control: Control) -> Stock:
    """--stock의 파일. 어떤 까닭으로든 읽을 수 없으면 입력 오류다."""

    def measure() -> Stock:
        digest, size = hashlib.sha1(usedforsecurity=False), 0
        with open(path, "rb") as stream:
            while chunk := stream.read(_CHUNK):
                control.check()
                digest.update(chunk)
                size += len(chunk)
        return Stock(size, digest.hexdigest())

    try:
        return control.run_blocking(measure)
    except OSError:
        raise EngineError("file-missing", {"name": path.name}, Exit.INPUT_ERROR) from None


def read_stock_sha1(path: Path, control: Control) -> str | None:
    """작업 폴더의 부팅 이미지에 Magisk가 남긴 원본의 SHA-1. 취소되면 바로 지울 수 있게 파일을 닫은 뒤에 푼다."""
    with open(path, "rb") as stream:
        ramdisk = bootimage.read_ramdisk(stream, path.stat().st_size)
    return control.run_blocking(lambda: bootimage.find_stock_sha1(ramdisk)) if ramdisk else None


@contextmanager
def hold(path: Path, control: Control) -> Iterator[tuple[Image, str]]:
    """
    검사한 뒤 다 쓸 때까지 다른 프로그램이 파일을 바꾸지 못하게 한다. 함께 돌려주는 경로를 도구에 넘겨야 검사한 파일과
    기록하는 파일이 같다.
    """
    stream, target = control.run_blocking(lambda: _open(path, lambda: winapi.open_unchanging(str(path))))
    with stream:
        yield control.run_blocking(lambda: _open(path, lambda: _measure(stream, control))), target


def _read(path: Path, work: Callable[[BinaryIO], T]) -> T:
    def read() -> T:
        with open(path, "rb") as stream:
            return work(stream)

    return _open(path, read)


def _open(path: Path, work: Callable[[], T]) -> T:
    try:
        return work()
    except OSError as error:
        if not tools.exists(path):
            raise EngineError("file-missing", {"name": path.name}, Exit.INPUT_ERROR) from None
        raise EngineError("command-failed", {"command": path.name, "code": error.errno}) from error


def _measure(stream: BinaryIO, control: Control) -> Image:
    digest, size, head = hashlib.sha256(), 0, b""
    while chunk := stream.read(_CHUNK):
        control.check()
        head = head or chunk[: len(bootimage.MAGIC)]
        digest.update(chunk)
        size += len(chunk)
    return Image(size, digest.hexdigest(), head == bootimage.MAGIC)
