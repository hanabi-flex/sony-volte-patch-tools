"""
기기, EFS 프로필 캐시, 필수 프로그램과 프로그램 업데이트의 잠금(docs/gui-planning.md '잠금').

잠금은 data\\locks\\의 JSON 파일이다. 잡은 프로세스가 끝났으면 파일이 남아 있어도 잠금이 없는 것으로 본다.
PID는 다시 쓰이고 data 폴더는 다른 PC로 옮길 수 있으므로 프로세스를 시작한 시각까지 비교한다.
"""

from __future__ import annotations

import hashlib
import os
from collections.abc import Iterator
from contextlib import contextmanager
from datetime import datetime, timezone
from pathlib import Path

from . import files, winapi
from .contract import EngineError, utc_now
from .paths import AppFolder

DEVICE = "device"
PATCHES = "patches"
DEPENDENCIES = "dependencies"
# 프로그램 파일을 바꾸는 동안 다른 작업을 모두 막는다.
UPDATE = "update"

_GUARD_TIMEOUT = 3.0


def active_locks(folder: AppFolder) -> list[dict]:
    """지금 잡힌 잠금. target, task, startedAt만 돌려준다."""
    try:
        paths = sorted(folder.locks.glob("*.json"))
    except OSError:
        return []
    found = []
    for path in paths:
        try:
            lock = _read_active(path)
        except OSError:
            lock = _unreadable(path)
        if lock:
            found.append({name: lock[name] for name in ("target", "task", "startedAt")})
    return found


@contextmanager
def hold(
    folder: AppFolder, target: str, task: str, serial: str | None = None, unwritable: str = "save-failed"
) -> Iterator[None]:
    """잠금을 잡고 끝날 때 놓는다. 이미 잡혀 있으면 locked, 잠금 파일을 쓰지 못하면 unwritable로 끝낸다."""
    path = folder.locks / f"{_file_name(target, serial)}.json"
    guard = folder.locks / "guard.lock"
    try:
        with files.file_lock(guard, _GUARD_TIMEOUT):
            try:
                is_held = _read_active(path) is not None
            except OSError:
                is_held = True
            if is_held or _is_excluded(folder, target):
                raise EngineError("locked")
            files.write_json(
                path,
                {
                    "formatVersion": files.FORMAT_VERSION,
                    "target": target,
                    "task": task,
                    "startedAt": utc_now(),
                    "pid": os.getpid(),
                    "processStart": winapi.process_start_id(os.getpid()),
                },
            )
    except OSError as error:
        # 잠금을 남기지 못하면 다른 엔진과 겹칠 수 있으므로 시작하지 않는다.
        raise EngineError(unwritable) from error
    try:
        yield
    finally:
        try:
            files.remove(path)
        except OSError:
            # 지우지 못해도 작업의 결과는 그대로다. 이 프로세스가 끝나면 잠금도 없는 것이 된다.
            pass


def _is_excluded(folder: AppFolder, target: str) -> bool:
    """
    프로그램 업데이트는 다른 어떤 작업과도 함께 하지 않는다. 파일을 바꾸다 멈춰 두 버전이 섞인 앱 폴더에서도 마칠
    때까지 다른 작업을 막는다.
    """
    is_unfinished = (folder.update / "apply.json").exists() and (folder.update / "old").exists()
    if is_unfinished and target != UPDATE:
        return True
    return any(UPDATE in (target, lock["target"]) for lock in active_locks(folder))


def _file_name(target: str, serial: str | None) -> str:
    # 파일 이름에 시리얼 원문을 남기지 않는다.
    return target if serial is None else f"{target}-{hashlib.sha256(serial.encode()).hexdigest()[:16]}"


def _read_active(path: Path) -> dict | None:
    """잡혀 있는 잠금. 파일을 열지 못하면 잡혔는지 알 수 없으므로 OSError를 그대로 낸다."""
    try:
        lock = files.read_json(path)
    except files.Unreadable:
        return None
    if lock is None or not all(isinstance(lock.get(name), str) for name in ("target", "task", "startedAt")):
        return None
    try:
        locked_at = datetime.fromisoformat(lock["startedAt"])
        return lock if is_running(lock.get("pid"), lock.get("processStart"), locked_at) else None
    except (TypeError, ValueError):
        return None


def is_running(pid: object, process_start: object, seen_at: datetime) -> bool:
    """파일에 적힌 프로세스가 아직 실행 중인지. seen_at은 그 프로세스가 실행 중이었던 때다."""
    started = winapi.process_start_id(pid) if type(pid) is int and pid > 0 else None
    if started == "":
        # 시작 시각을 읽을 수 없는 프로세스는 같은 프로세스로 보되, Windows를 다시 켰으면 다른 프로세스다.
        return seen_at >= winapi.boot_time()
    return started is not None and started == process_start


def _unreadable(path: Path) -> dict | None:
    """다른 프로그램이 파일을 붙잡고 있어 내용을 모르는 잠금. 잡힌 것으로 본다."""
    try:
        written = datetime.fromtimestamp(path.stat().st_mtime, timezone.utc)
    except OSError:
        return None
    return {"target": path.stem.partition("-")[0], "task": "", "startedAt": f"{written:%Y-%m-%dT%H:%M:%SZ}"}
