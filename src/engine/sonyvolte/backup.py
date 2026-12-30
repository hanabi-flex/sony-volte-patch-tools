"""
모뎀 데이터 백업(docs/gui-planning.md '모뎀 데이터 백업').

기기에 임시 파일을 만들지 않고 파티션의 내용을 바로 PC에 저장한다. backup.json은 네 파티션을 모두 확인한 뒤에 쓰므로
이 파일이 없는 폴더는 완성되지 않은 백업이다.
"""

from __future__ import annotations

import hashlib
import os
import re
import shutil
import time
from datetime import datetime
from pathlib import Path

from . import files, history, jobs, plans, winapi
from .context import Context
from .contract import EngineError, Exit
from .control import Control
from .device_work import ROOT_REFUSED, DeviceTool
from .devices import Device
from .paths import AppFolder
from .process import Completed, ToolTimeout, capture
from .records import local_now
from .su import Root

SAVED = "saved"
REUSED = "reused"
OFF = "off"
FAILED = "failed"

STEP = "backup"

LIST_FILE = "backup.json"

_PARTITION = "partition"
_READ = "read"
_MISMATCH = "mismatch"
_DISK = "disk"
_TIMEOUT = "timeout"
_LOST = "device-lost"

# 실패한 이유마다 로그에 보일 문구.
_CAUSE_KEYS = {
    cause: f"common.efs.backup.cause.{cause.replace('-', '')}"
    for cause in (_PARTITION, _READ, _MISMATCH, _DISK, _TIMEOUT, _LOST)
}

_LIMIT = 60.0
_ATTEMPTS = 2

_NOT_FOUND = re.compile(r"no such file", re.IGNORECASE)
_SHA256 = re.compile(r"^([0-9a-f]{64})\b", re.MULTILINE)
_UNSAFE = re.compile(r"[^A-Za-z0-9-]")


class _Failed(Exception):
    def __init__(self, cause: str):
        super().__init__()
        self.cause = cause


def is_off() -> dict:
    return _result(OFF)


def find_saved(folder: AppFolder, record_id: str | None, serial: str, control: Control) -> dict | None:
    """같은 작업 기록에서 만든 백업. 파일이 그대로일 때만 돌려준다."""
    if record_id is None:
        return None
    for path in _folders(folder):
        try:
            content = files.read_json(path / LIST_FILE)
        except (OSError, files.Unreadable):
            continue
        if not content or (content.get("historyId"), content.get("serialHash")) != (
            record_id,
            history.serial_hash(serial),
        ):
            continue
        listed = content.get("files")
        if _is_whole(path, listed, control):
            return _result(REUSED, path, listed)
    return None


def create(job: jobs.Job, tool: DeviceTool, root: Root) -> dict:
    """네 파티션을 저장한다. 실패하거나 취소하면 만들던 폴더를 지운다."""
    context, folder = job.context, job.context.folder
    path = None
    with job.step(STEP, "common.step.efs.backup", jobs.READ):
        partition = plans.MODEM_PARTITIONS[0]
        try:
            try:
                root.require()
            except EngineError as error:
                raise _Failed(_LOST) if error.reason == "device-lost" else error
            try:
                _delete_unfinished(folder)
                path = _new_folder(folder, tool.device)
            except OSError:
                raise _Failed(_DISK) from None
            job.check("common.efs.backup.log.folder", path=str(path.relative_to(folder.root)))
            saved, total = [], len(plans.MODEM_PARTITIONS)
            for number, partition in enumerate(plans.MODEM_PARTITIONS, 1):
                job.progress(STEP, (number - 1) / total, number, total)
                saved.append(_Reader(job, tool, partition, path).save())
                job.verdict("common.efs.backup.log.saved", jobs.OK, partition=partition)
            try:
                files.write_json(path / LIST_FILE, _list_file(tool.device, job.record_id, saved))
            except OSError:
                raise _Failed(_DISK) from None
            context.control.check()
            job.progress(STEP, 1.0, total, total)
        except _Failed as error:
            cause = {"key": _CAUSE_KEYS[error.cause], "args": {}}
            job.verdict("common.efs.backup.log.failed", jobs.ERROR, partition=partition, cause=cause)
            _delete(path)
            raise EngineError("backup-failed", data={"cause": error.cause, "backup": _result(FAILED)}) from None
        except EngineError as error:
            _delete(path)
            if error.exit_code == Exit.FAILED:
                error.data |= {"backup": _result(FAILED)}
            raise
        except BaseException:
            _delete(path)
            raise
    return _result(SAVED, path, saved)


class _Reader:
    """파티션 하나를 저장한다. 다시 읽는 것까지 합쳐 _LIMIT 안에 끝낸다."""

    def __init__(self, job: jobs.Job, tool: DeviceTool, partition: str, folder: Path):
        self._job = job
        self._tool = tool
        self._name = partition
        self._device_path = f"/dev/block/by-name/{partition}"
        self._output = folder / f"{partition}.img"
        self._until = time.monotonic() + _LIMIT

    def save(self) -> dict:
        try:
            size = self._read_size()
            for _ in range(_ATTEMPTS):
                read = self._copy(size)
                if read == (size, self._read_digest()):
                    return {"name": self._output.name, "size": size, "sha256": read[1]}
        except ToolTimeout:
            raise _Failed(_LOST if self._is_lost() else _TIMEOUT) from None
        raise _Failed(_LOST if self._is_lost() else _MISMATCH)

    def _read_size(self) -> int:
        completed = self._shell(f"blockdev --getsize64 {self._device_path}")
        text = completed.stdout.strip()
        if completed.exit_code == 0 and text.isascii() and text.isdigit() and int(text) > 0:
            return int(text)
        raise self._problem(completed)

    def _read_digest(self) -> str:
        completed = self._shell(f"sha256sum {self._device_path}")
        match = _SHA256.search(completed.stdout)
        if completed.exit_code == 0 and match:
            return match[1]
        raise self._problem(completed)

    def _copy(self, size: int) -> tuple[int, str]:
        self._job.command(plans.backup_command(self._name))
        digest, received = hashlib.sha256(), 0
        try:
            with open(self._output, "wb") as stream:

                def write(chunk: bytes) -> None:
                    nonlocal received
                    received += len(chunk)
                    # 파티션보다 긴 출력은 파티션의 내용이 아니다.
                    if received <= size:
                        digest.update(chunk)
                        stream.write(chunk)

                arguments = ("-s", self._tool.device.serial, "exec-out", f'su -c "cat {self._device_path}"')
                capture(self._job.context.control, self._tool.executable, arguments, write, self._left())
                stream.flush()
                os.fsync(stream.fileno())
        except OSError:
            raise _Failed(_DISK) from None
        return received, digest.hexdigest()

    def _shell(self, command: str) -> Completed:
        shown = f'su -c "{command}"'
        self._job.command(f"adb shell {shown}")
        arguments = ("-s", self._tool.device.serial, "shell", shown)
        completed = self._job.context.runner.run(self._tool.executable, arguments, self._left())
        self._job.output(completed.stdout + completed.stderr)
        return completed

    def _problem(self, completed: Completed) -> Exception:
        if self._is_lost():
            return _Failed(_LOST)
        output = completed.stdout + completed.stderr
        if _NOT_FOUND.search(output):
            return _Failed(_PARTITION)
        return EngineError("root-denied") if ROOT_REFUSED.search(output) else _Failed(_READ)

    def _is_lost(self) -> bool:
        return not self._tool.is_connected()

    def _left(self) -> float:
        left = self._until - time.monotonic()
        if left <= 0:
            raise ToolTimeout
        return left


def _result(state: str, path: Path | None = None, listed: list[dict] | None = None) -> dict:
    return {"state": state, "path": str(path) if path else None, "files": listed or []}


def _list_file(device: Device, record_id: str | None, saved: list[dict]) -> dict:
    return {
        "formatVersion": files.FORMAT_VERSION,
        "model": device.model_name or device.model_code,
        "modelCode": device.model_code,
        "build": device.build,
        "maskedSerial": device.masked_serial,
        "serialHash": history.serial_hash(device.serial),
        "createdAt": local_now(),
        "historyId": record_id,
        "files": saved,
    }


def _new_folder(folder: AppFolder, device: Device) -> Path:
    serial = _UNSAFE.sub("", device.serial)
    # 짧은 시리얼은 앞뒤만 남겨도 원문이 드러난다.
    masked = f"{serial[:4]}xxxx{serial[-2:]}" if len(serial) > 6 else "xxxx"
    model = _UNSAFE.sub("", device.model_code or "") or "Xperia"
    name = f"{model}_{masked}_{datetime.now():%Y%m%d-%H%M%S}"
    folder.backup.mkdir(parents=True, exist_ok=True)
    number = 1
    while True:
        path = folder.backup / (name if number == 1 else f"{name}-{number}")
        try:
            path.mkdir()
            return path
        except FileExistsError:
            number += 1


def _folders(folder: AppFolder) -> list[Path]:
    """백업 폴더. 링크는 엔진이 만든 것이 아니다."""
    try:
        found = [path for path in folder.backup.iterdir() if path.is_dir()]
        return [path for path in found if not path.is_symlink() and not path.is_junction()]
    except OSError:
        return []


def _is_whole(path: Path, listed: object, control: Control) -> bool:
    try:
        if [item["name"] for item in listed] != [f"{name}.img" for name in plans.MODEM_PARTITIONS]:
            return False
        for item in listed:
            digest, size = hashlib.sha256(), 0
            with open(path / item["name"], "rb") as stream:
                while chunk := stream.read(1024 * 1024):
                    control.check()
                    digest.update(chunk)
                    size += len(chunk)
            if (size, digest.hexdigest()) != (item["size"], item["sha256"]):
                return False
        return True
    except (KeyError, OSError, TypeError):
        return False


def _delete_unfinished(folder: AppFolder) -> None:
    """앞서 갑자기 끝난 엔진이 남긴 폴더를 지운다. 다른 엔진이 백업을 만드는 중일 수 있으면 다음 때로 미룬다."""
    unfinished = [path for path in _folders(folder) if _is_unfinished(path)]
    if unfinished and not _has_other_engine(folder):
        for path in unfinished:
            _delete(path)


def _is_unfinished(path: Path) -> bool:
    """엔진이 만든 파일만 있고 목록이 없는 폴더. 사용자가 넣은 것이 있으면 지우지 않는다."""
    names = {f"{name}.img" for name in plans.MODEM_PARTITIONS}
    try:
        entries = list(path.iterdir())
    except OSError:
        return False
    return all(entry.is_file() and (entry.name in names or _is_temporary(entry.name)) for entry in entries)


def _is_temporary(name: str) -> bool:
    return name.startswith(f"{LIST_FILE}.") and name.endswith(".tmp")


def _has_other_engine(folder: AppFolder) -> bool:
    """
    다른 엔진이 실행 중인지. 앱(SonyVoLTE.exe)은 엔진과 이름의 대소문자만 달라 폴더로 구분한다. 같은 폴더도 다른
    경로로 보일 수 있어 다른 앱 폴더의 엔진도 센다. 경로를 읽지 못하면 실행 중인 것으로 본다.
    """
    for pid, _, name in winapi.processes():
        if pid == os.getpid() or name.lower() != folder.cli.name.lower():
            continue
        path = winapi.process_path(pid)
        if path is None or Path(path).parent.name.lower() == folder.cli.parent.name.lower():
            return True
    return False


def _delete(path: Path | None) -> None:
    if path:
        shutil.rmtree(path, ignore_errors=True)
