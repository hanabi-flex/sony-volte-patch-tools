"""필수 프로그램 설치와 제거(V02-01-010, V02-01-011). 관리자 권한이 필요한 명령은 elevation의 보조 프로세스가 실행한다."""

from __future__ import annotations

import contextlib
import os
import shutil
import socket
import time
from collections.abc import Callable, Iterator, Sequence
from dataclasses import dataclass
from pathlib import Path

from . import dependencies, drivers, elevation, files, jobs, tools, winapi
from .commandline import JSON
from .context import Context
from .contract import Exit, Outcome
from .control import Cancelled
from .dependencies import ADB, DRIVER, Item, RecordFile
from .elevation import Helper, HelperError, HelperLost, InstallerMissing, Refused
from .jobs import Job
from .process import ToolTimeout

INSTALL = "install"
REMOVE = "remove"

PLATFORM_TOOLS = "platform-tools"

# 항목의 이유 코드.
UAC = "uac"
VERIFY = "verify"
MISSING = "missing"
IN_USE = "inuse"
SAVE_FAILED = "save-failed"
COMMAND_FAILED = "command-failed"
TIMEOUT = "timeout"

# 다시 시작해야 설치나 제거가 끝난다.
_REBOOT_CODES = (3010, 1641)

_DEFAULT_ADB_PORT = 5037
# 서버가 답하지 않아도 폴더를 옮겨 보면 결과를 안다.
_KILL_SERVER_TIMEOUT = 10.0
# 끝난 서버가 파일을 놓기까지.
_RELEASE_TIMEOUT = 5.0

_REASON_KEYS = {
    VERIFY: "deps.reason.verify",
    MISSING: "deps.reason.missing",
    IN_USE: "deps.reason.inuse",
    SAVE_FAILED: "common.run.savefailed.body",
}


@dataclass(frozen=True)
class Change:
    """항목 하나를 설치하거나 제거한 결과. reason이 없으면 성공이다."""

    reason: str | None = None
    code: int | None = None
    needs_reboot: bool = False
    # 명령이 어디까지 했는지 알 수 없다.
    is_unknown: bool = False

    @property
    def status(self) -> str:
        if self.is_unknown:
            return jobs.UNKNOWN
        return jobs.FAILED if self.reason else jobs.DONE


Changer = Callable[[Job, Helper, RecordFile], Change]


def commands(context: Context, action: str, items: Sequence[Item]) -> list[str]:
    """실행할 명령어. 보여 주는 데만 쓴다."""
    found = []
    for item in items:
        if item.id == ADB:
            found.append(_copy_command(context) if action == INSTALL else "adb kill-server")
        elif action == INSTALL:
            found += map(_add_driver_command, drivers.DRIVERS)
        else:
            found += map(_delete_driver_command, drivers.removable())
    return found


def run(job: Job, action: str, items: Sequence[Item]) -> Outcome:
    context = job.context
    if action == REMOVE:
        # 여기서 취소하면 아래에서 모든 항목을 건너뛴다.
        with contextlib.suppress(Cancelled):
            dependencies.require_removable(context, items)
    if (
        context.output.mode == JSON
        and not winapi.is_admin()
        and any(item.needs_admin and (action == REMOVE or _has_drivers(context)) for item in items)
    ):
        return Outcome(Exit.ACTION_NEEDED, "user-action", {"action": elevation.CONSENT})

    records, results, is_stopped = RecordFile(context, items), [], False
    with Helper(job) as helper:
        for item in items:
            change = None
            if is_stopped or job.stop_requested:
                job.skip(item.id, _step_key(action), name={"key": item.name_key})
            else:
                change = _change(job, action, item, helper, records)
                is_stopped = change is not None and change.reason == TIMEOUT
            results.append(_result(item, change, records))
    return _outcome(job, results, is_stopped)


def _change(job: Job, action: str, item: Item, helper: Helper, records: RecordFile) -> Change | None:
    """항목 하나를 실행한다. 관리자 권한 승인을 기다리다 취소했으면 None이다."""
    try:
        with job.step(item.id, _step_key(action), name={"key": item.name_key}) as step:
            change = _attempt(job, _CHANGERS[action, item.id], helper, records)
            step.status = change.status
            _announce(job, action, change, dependencies.reboot_pending(records[item.id]))
            return change
    except Cancelled:
        return None
    except ToolTimeout:
        return Change(TIMEOUT, is_unknown=True)


def _attempt(job: Job, changer: Changer, helper: Helper, records: RecordFile) -> Change:
    try:
        return changer(job, helper, records)
    except Refused as error:
        return Change(UAC, error.code)
    except HelperError as error:
        return Change(COMMAND_FAILED, error.code, is_unknown=isinstance(error, HelperLost))
    except InstallerMissing:
        return Change(MISSING)
    except OSError:
        return Change(SAVE_FAILED)


def _announce(job: Job, action: str, change: Change, is_reboot_pending: bool) -> None:
    if change.reason is None:
        if change.needs_reboot or is_reboot_pending:
            job.verdict("deps.reason.reboot", jobs.WARNING)
        else:
            job.verdict("deps.reason.ok" if action == INSTALL else "deps.reason.remove.ok", jobs.OK)
    elif change.code is not None:
        job.verdict("common.log.verdict.exitcode", jobs.ERROR, code=change.code)
    elif change.reason in _REASON_KEYS:
        job.verdict(_REASON_KEYS[change.reason], jobs.ERROR)


def _result(item: Item, change: Change | None, records: RecordFile) -> dict:
    """결과의 항목. 실행하지 않은 항목은 change가 None이다."""
    args = {} if change is None or change.code is None else {"code": change.code}
    status, reason = (change.status, change.reason) if change else (jobs.SKIPPED, None)
    needs_reboot = change is not None and change.needs_reboot
    return jobs.item(item.id, item.name_key, status, reason, **args) | {
        "rebootPending": needs_reboot or dependencies.reboot_pending(records[item.id])
    }


def _outcome(job: Job, results: list[dict], is_stopped: bool) -> Outcome:
    code = jobs.exit_code(results, is_cancelled=job.stop_requested and not is_stopped)
    if code in (Exit.DONE, Exit.CANCELLED):
        return Outcome(code, items=results)
    # 제한 시간을 넘겼으면 그 이유로 멈춘 것이다.
    problem = next(item for item in results if item["reason"] and (not is_stopped or item["reason"] == TIMEOUT))
    args = {"command": f"{job.context.command} {problem['id']}", **problem["args"]}
    return Outcome(code, problem["reason"], args, items=results)


def _step_key(action: str) -> str:
    return "common.step.install" if action == INSTALL else "common.step.remove"


def _has_drivers(context: Context) -> bool:
    """드라이버 파일이 모두 있는지. 내용은 실행하기 직전에 보조 프로세스가 확인한다."""
    return all(tools.exists(driver.source(context.folder.installers)) for driver in drivers.DRIVERS)


def _is_installed(context: Context, item_id: str) -> bool:
    """설치한 뒤의 확인. 취소를 받았어도 하던 항목은 끝까지 확인한다."""
    item = next(item for item in dependencies.CATALOG if item.id == item_id)
    found = dependencies.check(context.uncancelled(), item, {}, None)
    return found["state"] == dependencies.INSTALLED


def _log_exit_code(job: Job, code: int, is_done: bool) -> None:
    if code != 0:
        job.exit_code(code, jobs.NORMAL if is_done else jobs.ERROR)


def _failure(code: int) -> Change:
    if code == 0:
        # 성공했다고 알리고도 제거하지 않았다.
        return Change(COMMAND_FAILED)
    return Change(UAC if code == winapi.ERROR_CANCELLED else COMMAND_FAILED, code)


# 드라이버


def _add_driver_command(driver: drivers.Driver) -> str:
    return f"pnputil /add-driver {driver.name} /install"


def _delete_driver_command(entry: dict) -> str:
    return f"pnputil /delete-driver {entry['inf']} /uninstall"


def _install_drivers(job: Job, helper: Helper, records: RecordFile) -> Change:
    if not _has_drivers(job.context):
        return Change(MISSING)
    needs_reboot, failure = False, None
    for driver in drivers.DRIVERS:
        before = drivers.registered(driver)
        try:
            code = helper.run(_add_driver_command(driver), elevation.INSTALL_DRIVER, path=driver.path)
        except (ToolTimeout, HelperLost):
            # 끝나지 않은 명령도 등록은 마쳤을 수 있다.
            with contextlib.suppress(OSError):
                _record_added(records, driver, drivers.registered(driver) - before, needs_reboot)
            raise
        after = drivers.registered(driver)
        # 기기가 연결돼 있지 않으면 등록하고도 0이 아닌 코드를 돌려주므로 등록됐는지로 판정한다.
        _log_exit_code(job, code, bool(after))
        needs_reboot |= code in _REBOOT_CODES
        if not after:
            failure = failure or Change(VERIFY, code or None)
        # 뒤의 드라이버에서 멈춰도 앞에서 등록한 것은 앱이 설치한 것으로 남게 하나씩 기록한다.
        _record_added(records, driver, after - before, needs_reboot)
    return failure or Change(needs_reboot=needs_reboot)


def _record_added(records: RecordFile, driver: drivers.Driver, added: set[str], needs_reboot: bool) -> None:
    """새로 등록된 이름(oem*.inf)을 앱이 설치한 것으로 적는다. 더는 맞지 않는 기록은 뺀다."""
    ours = drivers.recorded(records[DRIVER])
    ours = [entry for entry in ours if drivers.is_unchanged(entry) and entry["inf"] not in added]
    ours += [{"inf": name, "originalInf": driver.name} for name in sorted(added)]
    records.update(DRIVER, is_ours=bool(ours), needs_reboot=needs_reboot, drivers=ours)


def _remove_drivers(job: Job, helper: Helper, records: RecordFile) -> Change:
    needs_reboot, failure = False, None
    found, recorded = drivers.removable(), drivers.recorded(records[DRIVER])
    ours = [entry for entry in found if entry in recorded]
    for entry in found:
        code = helper.run(_delete_driver_command(entry), elevation.REMOVE_DRIVER, **entry)
        is_done = drivers.original_name(entry["inf"]) is None
        _log_exit_code(job, code, is_done)
        needs_reboot |= code in _REBOOT_CODES
        if is_done:
            ours = [other for other in ours if other != entry]
        else:
            failure = failure or _failure(code)
        records.update(DRIVER, is_ours=bool(ours), needs_reboot=needs_reboot, drivers=ours)
    return failure or Change(needs_reboot=needs_reboot)


# ADB


def _copy_command(context: Context) -> str:
    return f'copy {PLATFORM_TOOLS} "{context.folder.tools / PLATFORM_TOOLS}"'


def _install_adb(job: Job, helper: Helper, records: RecordFile) -> Change:
    folder = job.context.folder
    source, target = folder.installers / PLATFORM_TOOLS, folder.tools / PLATFORM_TOOLS
    adb = source / "adb.exe"
    if not tools.exists(adb) or not tools.exists(tools.fastboot_path(adb)):
        return Change(MISSING)
    job.command(_copy_command(job.context))
    with files.workspace(folder.work) as work:
        new, old = work / "new", work / "old"
        shutil.copytree(source, new)
        target.parent.mkdir(parents=True, exist_ok=True)
        if not _move(target, old, timeout=0.5):
            # 이 폴더의 ADB 서버가 파일을 쓰고 있을 때만 서버를 끝낸다. 다른 프로그램도 같은 서버를 쓴다.
            _kill_server(job, target)
            if not _move(target, old, _RELEASE_TIMEOUT):
                # inuse의 문구는 제거에만 맞다.
                return Change(SAVE_FAILED)
        is_placed = False
        try:
            is_placed = _move(new, target, _RELEASE_TIMEOUT)
        finally:
            if not is_placed:
                _move(old, target, _RELEASE_TIMEOUT)
        if not is_placed:
            return Change(SAVE_FAILED)
    return Change(None if _is_installed(job.context, ADB) else VERIFY)


def _remove_adb(job: Job, helper: Helper, records: RecordFile) -> Change:
    folder = job.context.folder
    target = folder.tools / PLATFORM_TOOLS
    _kill_server(job, target)
    with files.workspace(folder.work) as work:
        # 폴더를 통째로 옮긴 뒤 지워 일부만 지운 도구가 남지 않게 한다. 링크이면 링크만 옮기고 지운다.
        return Change(None if _move(target, work / "old", _RELEASE_TIMEOUT) else IN_USE)


def _kill_server(job: Job, folder: Path) -> None:
    """
    이 폴더의 adb.exe가 실행 중인 서버만 끝낸다. adb kill-server는 포트의 서버가 누구 것인지 가리지 않으므로, 연결한
    상대를 확인하고 같은 요청을 직접 보낸다.
    """
    servers = []
    with contextlib.suppress(OSError):
        servers = list(_find_servers(folder))
    for pid, port in servers:
        # 서버는 답한 뒤 바로 끝나므로 연결이 끊기는 오류가 난다. 그래도 다음 서버로 넘어간다.
        with contextlib.suppress(OSError):
            with socket.create_connection(("127.0.0.1", port), _KILL_SERVER_TIMEOUT) as server:
                ends = server.getpeername(), server.getsockname()
                if any((entry.local, entry.remote, entry.pid) == (*ends, pid) for entry in winapi.tcp_table()):
                    job.command("adb kill-server")
                    server.sendall(b"0009host:kill")
                    while server.recv(64):
                        pass


def _find_servers(folder: Path) -> Iterator[tuple[int, int]]:
    """이 폴더의 adb.exe로 실행한 서버의 PID와 포트. 폴더가 링크이면 링크만 바꾸거나 지우므로 찾지 않는다."""
    adb = os.path.normcase(os.path.join(os.path.realpath(folder.parent), folder.name, "adb.exe"))
    sockets = winapi.tcp_table()
    for pid, _, name in winapi.processes():
        path = winapi.process_path(pid) if name.lower() == "adb.exe" else None
        if path is None or os.path.normcase(os.path.realpath(path)) != adb:
            continue
        ports = {entry.local[1] for entry in sockets if entry.pid == pid and entry.state == winapi.TCP_LISTEN}
        if len(ports) > 1:
            # adb forward의 포트도 서버가 수신한다. 그 포트로 보내면 기기의 앱이 받는다.
            ports &= {_DEFAULT_ADB_PORT}
        yield from ((pid, port) for port in ports)


def _move(source: Path, target: Path, timeout: float) -> bool:
    """폴더를 옮긴다. 안의 파일을 다른 프로그램이 쓰고 있으면 그대로 두고 False다. 없는 폴더는 옮긴 것으로 본다."""
    until = time.monotonic() + timeout
    while True:
        try:
            os.rename(source, target)
            return True
        except FileNotFoundError:
            return True
        except PermissionError:
            if time.monotonic() >= until:
                return False
            time.sleep(0.05)


_CHANGERS: dict[tuple[str, str], Changer] = {
    (INSTALL, DRIVER): _install_drivers,
    (REMOVE, DRIVER): _remove_drivers,
    (INSTALL, ADB): _install_adb,
    (REMOVE, ADB): _remove_adb,
}
