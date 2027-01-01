"""여러 엔진과 앱이 함께 쓰는 파일을 읽고 쓰는 방법."""

from __future__ import annotations

import hashlib
import json
import msvcrt
import os
import secrets
import shutil
import stat
import time
from collections.abc import Callable, Iterator
from contextlib import contextmanager
from pathlib import Path
from typing import IO, TypeVar

from .control import Control

T = TypeVar("T")

FORMAT_VERSION = 1

_LOCK_OFFSET = 0x7FFF0000
_READ_RETRY = 0.5
_CHUNK = 1024 * 1024


class Unreadable(Exception):
    """파일은 있지만 이 엔진이 아는 형식이 아니다."""

    def __init__(self, newer: bool = False):
        super().__init__()
        self.newer = newer


class AlreadyExists(Exception):
    """덮어쓰지 않는데 같은 이름의 파일이 있다."""


def read_json(path: Path) -> dict | None:
    """formatVersion이 있는 JSON 파일. 파일이 없으면 None이고, 있는데 열지 못하면 OSError다."""
    try:
        text = retry(path.read_bytes, _READ_RETRY)
    except (FileNotFoundError, NotADirectoryError):
        return None
    return parse_json(text)


def parse_json(text: bytes) -> dict:
    """formatVersion이 있는 JSON의 내용."""
    try:
        value = json.loads(text.decode("utf-8-sig"))
    except (ValueError, RecursionError):
        raise Unreadable from None
    version = value.get("formatVersion") if isinstance(value, dict) else None
    if type(version) is not int or version < 1:
        raise Unreadable
    if version > FORMAT_VERSION:
        raise Unreadable(newer=True)
    return value


def write_json(path: Path, value: dict, timeout: float = 3.0) -> None:
    """임시 파일에 쓴 뒤 바꿔 넣는다."""
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(f"{path.name}.{os.getpid()}.tmp")
    try:
        with open(temporary, "w", encoding="utf-8", newline="\n") as stream:
            json.dump(value, stream, ensure_ascii=False, indent=2)
            stream.write("\n")
            flush(stream)
        retry(lambda: os.replace(temporary, path), timeout)
    finally:
        temporary.unlink(missing_ok=True)


def flush(stream: IO) -> None:
    """파일을 옮긴 뒤 PC가 꺼져도 내용이 남게 한다."""
    stream.flush()
    os.fsync(stream.fileno())


def remove(path: Path, timeout: float = 1.0) -> None:
    """다른 엔진이 읽는 중이면 지울 수 없으므로 잠깐 다시 시도한다."""
    retry(lambda: path.unlink(missing_ok=True), timeout)


def remove_tree(folder: Path) -> None:
    """읽기 전용 파일도 지운다. 다른 프로그램이 잡고 있는 파일은 남긴다."""

    def allow(action: Callable, path: str, _: BaseException) -> None:
        try:
            os.chmod(path, stat.S_IWRITE)
            action(path)
        except OSError:
            pass

    shutil.rmtree(folder, onexc=allow)


def checksum(path: Path, control: Control | None = None) -> str | None:
    """파일의 SHA-256. 없거나 폴더이면 None이다."""
    if path.is_dir():
        return None
    digest = hashlib.sha256()
    try:
        with open(path, "rb") as stream:
            while chunk := stream.read(_CHUNK):
                if control:
                    control.check()
                digest.update(chunk)
    except FileNotFoundError:
        return None
    return digest.hexdigest()


def retry(action: Callable[[], T], timeout: float) -> T:
    """다른 프로세스가 파일을 읽거나 바꿔 넣는 순간에는 PermissionError가 난다."""
    until = time.monotonic() + timeout
    while True:
        try:
            return action()
        except PermissionError:
            if time.monotonic() >= until:
                raise
            time.sleep(0.02)


@contextmanager
def file_lock(path: Path, timeout: float) -> Iterator[None]:
    """
    프로세스 사이의 짧은 잠금. 프로세스가 갑자기 끝나도 Windows가 풀어 준다.
    timeout 안에 잡지 못하면 TimeoutError를 낸다.
    """
    path.parent.mkdir(parents=True, exist_ok=True)
    descriptor = os.open(path, os.O_RDWR | os.O_CREAT | os.O_BINARY | os.O_NOINHERIT)
    try:
        _lock(descriptor, timeout)
        try:
            yield
        finally:
            os.lseek(descriptor, _LOCK_OFFSET, os.SEEK_SET)
            msvcrt.locking(descriptor, msvcrt.LK_UNLCK, 1)
    finally:
        os.close(descriptor)


def append_line(path: Path, line: str, timeout: float = 0.5) -> None:
    """동시에 실행 중인 엔진의 줄과 섞이지 않게 한 줄을 이어 쓴다."""
    path.parent.mkdir(parents=True, exist_ok=True)
    descriptor = os.open(path, os.O_RDWR | os.O_CREAT | os.O_BINARY | os.O_NOINHERIT)
    try:
        # 내용이 없는 먼 자리를 잠그므로 다른 프로그램이 파일을 읽는 데는 영향을 주지 않는다.
        _lock(descriptor, timeout)
        os.lseek(descriptor, 0, os.SEEK_END)
        os.write(descriptor, (line + "\n").encode("utf-8", "replace"))
    finally:
        os.close(descriptor)


def _lock(descriptor: int, timeout: float) -> None:
    until = time.monotonic() + timeout
    while True:
        os.lseek(descriptor, _LOCK_OFFSET, os.SEEK_SET)
        try:
            msvcrt.locking(descriptor, msvcrt.LK_NBLCK, 1)
            return
        except OSError:
            if time.monotonic() >= until:
                raise TimeoutError from None
            time.sleep(0.02)


@contextmanager
def workspace(root: Path) -> Iterator[Path]:
    """작업 하나가 쓰는 새 임시 폴더(data\\work\\). 성공, 실패, 취소와 관계없이 끝나면 지운다."""
    # tempfile.mkdtemp는 만든 사용자만 쓸 수 있는 폴더를 만들고, 그 권한은 파일을 data의 다른 폴더로 옮겨도 남는다.
    folder = root / f"job-{secrets.token_hex(4)}"
    folder.mkdir(parents=True)
    try:
        yield folder
    finally:
        # 지우지 못해도 작업의 결과는 그대로다. 남은 폴더는 앱이 다음에 시작할 때 지운다.
        shutil.rmtree(folder, ignore_errors=True)


def save_as(source: Path, output: Path, overwrites: bool, control: Control) -> tuple[str, int]:
    """
    작업 폴더의 결과를 저장 위치에 넣고 SHA-256과 크기를 돌려준다. 덮어쓰지 않는데 같은 이름이 있으면
    AlreadyExists다.
    """
    output.parent.mkdir(parents=True, exist_ok=True)
    # 파일 이름은 255자까지라 긴 이름은 줄여야 뒤에 붙일 수 있다.
    temporary = output.with_name(f"{output.name[:200]}.{os.getpid()}.tmp")
    try:
        saved = copy(source, temporary, control)
        if overwrites:
            os.replace(temporary, output)
        else:
            _rename(temporary, output)
    finally:
        temporary.unlink(missing_ok=True)
    return saved


def _rename(temporary: Path, output: Path) -> None:
    try:
        # Windows에서는 같은 이름이 있으면 덮어쓰지 않고 실패한다.
        os.rename(temporary, output)
    except FileExistsError:
        raise AlreadyExists from None


def copy(source: Path, target: Path, control: Control) -> tuple[str, int]:
    """복사한 내용의 SHA-256과 크기."""
    digest, size = hashlib.sha256(), 0
    with open(source, "rb") as reader, open(target, "wb") as writer:
        while chunk := reader.read(_CHUNK):
            control.check()
            writer.write(chunk)
            digest.update(chunk)
            size += len(chunk)
    return digest.hexdigest(), size
