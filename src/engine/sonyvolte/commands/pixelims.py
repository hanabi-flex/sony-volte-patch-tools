"""Pixel IMS를 쓸 준비. 두 앱을 내려받아 설치하고, Shizuku를 시작하고, Pixel IMS를 연다."""

from __future__ import annotations

import re
from collections.abc import Iterator
from contextlib import contextmanager
from pathlib import Path

from .. import files, jobs, pixelims, plans, shizuku, tools
from ..context import Context
from ..contract import EngineError, Exit, Outcome
from ..control import Cancelled, Control, TimedOut
from ..device_work import DeviceTool, Task, find, run, run_steps
from ..devices import Device, DeviceScanner
from ..github import Downloader
from ..pixelims import Apk, State
from ..plans import Plan, device_target
from ..process import Completed, ToolTimeout
from ..table import write_table
from . import plan
from .apps import install_task
from .shizuku import find_service, start_service

_START_LIMIT = 30.0
_OPEN_LIMIT = 30.0
# 새로 시작한 Shizuku가 설치된 앱들에 연결을 보낼 때까지 기다리는 시간. 그 전에 열린 Pixel IMS는 권한을 묻지 않는다.
_OPEN_DELAY = 3.0
# 끝난 뒤의 상태를 읽는 시간.
_READ_LIMIT = 10.0

# am은 열지 못해도 0으로 끝날 수 있다.
_NOT_OPENED = re.compile(r"^\s*(?:Error\b|Exception\b|java\.lang\.)", re.MULTILINE)


def status(context: Context) -> Outcome:
    scanner, device = find(context)
    return Outcome(data=_data(device, pixelims.query(scanner, device, context.settings)))


def show_status(context: Context, outcome: Outcome) -> None:
    text, service, app = context.strings, outcome.data["shizuku"], outcome.data["pixelIms"]
    if app["installed"] and app["version"]:
        key = "newer" if app["state"] == pixelims.NEWER else "version"
        shown = text(f"common.pixelims.state.{key}", version=app["version"], expected=app["expected"])
    else:
        shown = _installed(context, app)
    rows = [
        (text("common.pixelims.row.shizuku"), _installed(context, service), service["version"] or ""),
        (
            text("common.pixelims.row.service"),
            text(f"tools.shizuku.service.{'running' if service['running'] else 'stopped'}"),
        ),
        (text("common.pixelims.row.app"), shown),
    ]
    write_table(context.output, rows)


def _installed(context: Context, app: dict) -> str:
    return context.strings(f"tools.shizuku.app.{'installed' if app['installed'] else 'missing'}")


def _data(device: Device, state: State) -> dict:
    return {"device": device.fields(), **state.fields()}


def setup(context: Context) -> Outcome:
    def make_plan(scanner: DeviceScanner, device: Device) -> Plan:
        try:
            return _plan(context, scanner, device)
        except ToolTimeout:
            raise _unread() from None

    return run(
        context,
        _set_up,
        make_plan,
        plan.show,
        inputs={"shizukuVersion": None, "pixelImsVersion": None},
    )


def plan_setup(context: Context) -> Outcome:
    return _plan(context, *find(context)).to_outcome()


def _plan(context: Context, scanner: DeviceScanner, device: Device) -> Plan:
    state = pixelims.query(scanner, device, context.settings)
    tasks = [_install_task(apk, Path(apk.file_name)) for apk in _needed(context, state)]
    commands = [task.shown for task in tasks]
    if not state.shizuku.is_running:
        # 설치하기 전에는 앱에 든 시작 프로그램의 위치를 모른다.
        commands.append(shizuku.command(state.shizuku.start))
    return Plan(commands=[*commands, _open_task().shown], targets=[device_target(device)])


def _needed(context: Context, state: State) -> list[Apk]:
    """설치할 앱. 이미 있는 Shizuku는 버전과 관계없이 쓴다."""
    settings = context.settings
    return [
        *([] if state.shizuku.is_installed else [pixelims.shizuku_apk(settings)]),
        *([pixelims.pixelims_apk(settings)] if state.needs_pixelims else []),
    ]


def _download_task(apk: Apk) -> Task:
    return Task(f"download-{apk.id}", "common.step.pixelims.download", (), "", {"name": apk.name})


def _install_task(apk: Apk, path: Path) -> Task:
    def check() -> EngineError | None:
        return None if tools.exists(path) else EngineError("file-missing", {"name": path.name})

    return install_task(f"install-{apk.id}", path, apk.name, check)


def _start_task() -> Task:
    return Task("shizuku", "common.step.shizuku", (), "")


def _open_task() -> Task:
    arguments = (pixelims.OPEN,)
    return Task(
        "open",
        "common.step.pixelims.open",
        ("shell", *arguments),
        plans.shell(arguments),
        limit=_OPEN_LIMIT,
        is_done=_is_opened,
        is_error=lambda line: _NOT_OPENED.search(line) is not None,
    )


def _is_opened(completed: Completed) -> bool:
    return completed.exit_code == 0 and not _NOT_OPENED.search(completed.stdout)


def _set_up(tool: DeviceTool, job: jobs.Job) -> Outcome:
    settings = job.context.settings
    apks = (pixelims.shizuku_apk(settings), pixelims.pixelims_apk(settings))
    planned = [
        *map(_download_task, apks),
        *(_install_task(apk, Path(apk.file_name)) for apk in apks),
        _start_task(),
        _open_task(),
    ]
    outcome = run_steps(job, planned, lambda items: _Setup(tool, job, items).run(apks))
    installs = [item for item in outcome.items if item["id"].startswith("install-")]
    if outcome.exit_code == Exit.FAILED and any(item["status"] == jobs.DONE for item in installs):
        outcome.exit_code = Exit.PARTIAL
    outcome.data = _read_again(tool, job)
    return outcome


def _read_again(tool: DeviceTool, job: jobs.Job) -> dict:
    """끝난 뒤의 상태. 취소를 받았어도 읽고, 읽지 못했으면 비어 있다."""
    context = job.context.with_control(Control(_READ_LIMIT))
    try:
        return _data(tool.device, pixelims.query(DeviceScanner(context), tool.device, context.settings))
    except (EngineError, TimedOut, ToolTimeout):
        return {}


class _Setup:
    """단계를 차례로 한다. 실패하면 예외로 끝나고 남은 단계는 하지 않는다."""

    def __init__(self, tool: DeviceTool, job: jobs.Job, items: list[dict]):
        self._tool = tool
        self._job = job
        self._items = items

    def run(self, apks: tuple[Apk, Apk]) -> Outcome:
        job, state = self._job, self._read_state()
        needed = _needed(job.context, state)
        kept = {"shizuku": state.shizuku.version, "pixelims": state.version}
        shizuku_version, pixelims_version = (apk.version if apk in needed else kept[apk.id] for apk in apks)
        job.add_inputs(shizukuVersion=shizuku_version, pixelImsVersion=pixelims_version)
        if state.comparison == pixelims.NEWER:
            key = "common.pixelims.state.newer"
            job.check(key, jobs.WARNING, version=state.version, expected=state.expected)
        try:
            with files.workspace(job.context.folder.work) as folder:
                # 두 앱을 모두 확인한 뒤에 설치한다.
                for work in (self._download, self._install):
                    for apk in apks:
                        work(apk, folder / apk.file_name, apk in needed)
        except OSError as error:
            raise EngineError("save-failed") from error
        self._start(state.shizuku.is_running)
        if not state.shizuku.is_running:
            job.context.control.wait(_OPEN_DELAY)
        self._open()
        return Outcome()

    def _read_state(self) -> State:
        context = self._job.context
        try:
            return pixelims.query(DeviceScanner(context), self._tool.device, context.settings)
        except ToolTimeout:
            raise _unread() from None
        except EngineError:
            self._tool.require_connection()
            raise

    def _download(self, apk: Apk, path: Path, is_needed: bool) -> None:
        task, job = _download_task(apk), self._job
        if not is_needed:
            self._skip(task)
            return
        shown = -1

        def show(received: int) -> None:
            nonlocal shown
            percent = min(received * 100 // max(apk.size, 1), 100)
            if percent != shown:
                shown = percent
                job.progress(task.step_id, percent / 100)

        with self._step(task):
            content = Downloader(job.context.control).download(apk.url, apk.size, apk.sha256, show)
            path.write_bytes(content)

    def _install(self, apk: Apk, path: Path, is_needed: bool) -> None:
        task = _install_task(apk, path)
        if not is_needed:
            self._skip(task)
            return
        self._check_stop()
        item, problem = self._tool.send(task)
        self._items.append(item)
        if problem:
            raise problem

    def _start(self, is_running: bool) -> None:
        if is_running:
            self._skip(_start_task())
            return
        self._check_stop()
        # 시작하는 도중에는 멈추지 않는다.
        context = self._job.context.with_control(Control(self._job.idle_limit(_START_LIMIT)))
        with self._step(_start_task()):
            try:
                service = find_service(self._tool, context)
            except (TimedOut, ToolTimeout):
                raise _unread() from None
            start_service(self._tool, context, service, limit=_START_LIMIT)

    def _open(self) -> None:
        """열지 못해도 사용자가 직접 열 수 있으므로 실패로 끝내지 않는다."""
        self._check_stop()
        task, reason = _open_task(), None
        with self._job.step(task.step_id, task.name_key) as step:
            try:
                self._tool.call(task)
            except (EngineError, ToolTimeout) as error:
                step.status, reason = jobs.FAILED, _reason(error)
        self._items.append(jobs.item(task.step_id, task.name_key, step.status, reason))

    def _check_stop(self) -> None:
        if self._job.stop_requested:
            raise Cancelled

    def _skip(self, task: Task) -> None:
        """이미 갖춘 항목."""
        self._job.skip(task.step_id, task.name_key, **task.args)
        self._items.append(jobs.item(task.step_id, task.name_key, jobs.SKIPPED, **task.args))

    @contextmanager
    def _step(self, task: Task) -> Iterator[None]:
        """기기 명령 하나로 끝나지 않는 단계. 어떻게 끝나든 결과의 항목에 넣는다."""
        step = reason = None
        try:
            with self._job.step(task.step_id, task.name_key, **task.args) as step:
                yield
        except (EngineError, TimedOut, ToolTimeout, OSError) as error:
            reason = _reason(error)
            raise
        finally:
            if step:
                self._items.append(jobs.item(task.step_id, task.name_key, step.status, reason, **task.args))


def _unread() -> EngineError:
    """상태를 읽다가 시간을 넘겼다. 아직 바꾼 것이 없으므로 적용 여부를 모른다는 timeout을 쓰지 않는다."""
    return EngineError("command-failed", {"command": "adb shell"})


def _reason(error: Exception) -> str:
    if isinstance(error, EngineError):
        return error.reason
    return "save-failed" if isinstance(error, OSError) else "timeout"
