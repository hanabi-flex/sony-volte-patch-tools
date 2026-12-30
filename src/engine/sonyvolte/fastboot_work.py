"""
Bootloader와 Fastboot 모드에서 기록하는 묶음 명령의 연결 대기와 재확인(docs/gui-planning.md '묶음 실행 명령').

앱은 기기가 아직 그 모드로 재부팅하는 중일 때 부르므로, 시리얼을 받았으면 보이지 않아도 시작해 기다린다.
"""

from __future__ import annotations

import dataclasses
from collections.abc import Callable

from . import device_work, jobs, locks
from .commands.device import SYSTEM, reboot_task
from .commands.plan import find_device
from .connection import Restart, Waiter
from .context import Context
from .contract import EngineError, Exit, Outcome
from .device_work import DeviceTool, Task, run_steps
from .devices import ADB, BOOTLOADER, MODE_LABELS, OFFLINE, Device, DeviceScanner, choose
from .driver_connection import DriverConnector, connectable_modes
from .plans import Plan
from .process import ToolTimeout
from .steps import read_step

WAIT_LIMIT = 60.0

_WAIT = "common.step.wait"
_REBOOT_NAMES = {BOOTLOADER: "bootloader"}

# 시험이 짧게 바꾼다.
_wait_limit = WAIT_LIMIT


def run(
    context: Context,
    mode: str,
    make_plan: Callable[[Device], Plan],
    show_plan: Callable[[Context, Outcome], None],
    *,
    planned: Callable[[Device], list[Task]],
    work: Callable[[Session, list[dict]], Outcome],
    inputs: dict,
    can_hold: bool = False,
    before_reboot: Callable[[Device], None] | None = None,
) -> Outcome:
    """
    work는 Session.connect로 기기를 기다린 뒤 기록한다. planned는 그 모드의 기기에 실행할 단계다. 그 가운데 하지 않은
    단계는 건너뜀으로 남는다. can_hold이면 앱이 이동을 묻는 동안(hold) 기록을 미룬다. before_reboot은 --reboot-first로
    재부팅하기 직전에 부르고, 예외를 내면 재부팅하지 않고 끝난다.
    """
    device, is_found = _target(context, mode)

    def body(job: jobs.Job) -> Outcome:
        session = Session(job, device, mode, is_found, can_hold, before_reboot)
        in_mode = dataclasses.replace(device, mode=mode)
        return run_steps(job, planned(in_mode), lambda items: work(session, items))

    return jobs.run(
        context,
        body,
        plan=lambda _: make_plan(device).to_outcome(),
        show_plan=show_plan,
        lock=(locks.DEVICE,),
        device=device,
        inputs=inputs,
    )


def _target(context: Context, mode: str) -> tuple[Device, bool]:
    """잠글 기기와, 그 모드로 연결된 것을 이미 확인했는지."""
    options = context.options
    if "--yes" not in options:
        # 계획을 보이려면 모드와 모델을 알아야 한다. 승인을 받는 동안 바뀔 수 있으므로 다시 기다린다.
        return _find(context, mode), False
    DeviceScanner(context).require_fastboot()
    serial = options.get("--serial")
    if serial or "--reboot-first" in options:
        try:
            # 재부팅하기 전에 작업 기록에 남길 모델을 읽는다.
            return _find(context, mode), False
        except EngineError as error:
            if not serial and error.reason not in ("device-not-found", "device-other-mode"):
                raise
        if serial:
            return Device(serial, mode, OFFLINE), False
    # 시리얼을 모르면 잠글 수 없으므로 잠그기 전에 기다린다.
    with read_step(context, "wait", _WAIT, mode=MODE_LABELS[mode]):
        return _wait(context, mode, driver=DriverConnector(context, None)), True


def _find(context: Context, mode: str) -> Device:
    try:
        return find_device(context, mode)
    except ToolTimeout:
        # 아직 아무 명령도 보내지 않았으므로 적용 여부를 모른다는 timeout을 쓰지 않는다.
        raise EngineError("command-failed", {"command": "adb devices"}) from None


def _wait(
    context: Context, mode: str, serial: str | None = None, *, driver: DriverConnector, **waiter: object
) -> Device:
    limited = context.with_control(context.control.limited(_wait_limit))
    scanner = DeviceScanner(limited)
    scanner.require_fastboot()
    driverless = connectable_modes(context, (mode,))
    found = Waiter(
        limited, scanner, (mode,), serial, retries=True, driverless=driverless, driver=driver, **waiter
    ).run()
    if found.exit_code == Exit.INPUT_ERROR:
        raise EngineError(found.reason, found.args, found.exit_code, found.data)
    device = found.data["device"] if found.exit_code == Exit.DONE else None
    if device is None:
        # 앱은 이 실패를 모두 '그 모드의 기기를 찾지 못함'으로 보인다. 다른 기기만 보인 것만 구분한다.
        raise EngineError("device-other-serial" if found.reason == "device-other-serial" else "device-not-found")
    return Device(device["serial"], mode, device["state"])


class Session:
    """명령 하나가 기기를 기다리고, 기록하기 직전에 다시 확인하는 일."""

    def __init__(
        self,
        job: jobs.Job,
        device: Device,
        mode: str,
        is_found: bool,
        can_hold: bool,
        before_reboot: Callable[[Device], None] | None = None,
    ):
        self._job = job
        self._context = job.context
        self._device = device
        self._mode = mode
        self._is_found = is_found
        self._can_hold = can_hold
        self._before_reboot = before_reboot
        # Fastboot에서는 읽을 수 없으므로 재부팅하기 전에 ADB로 읽은 값이다.
        self.build = device.build

    def connect(self, items: list[dict], check: Callable[[DeviceTool], None] = lambda tool: None) -> DeviceTool:
        """기록할 준비를 마친 기기. check는 기기를 확인한 뒤 같은 단계에서 할 검사다."""
        departure = self._reboot(items) if "--reboot-first" in self._context.options else None
        if not self._is_found:
            with self._job.step("wait", _WAIT, jobs.READ, mode=MODE_LABELS[self._mode]):
                self._device = _wait(
                    self._context,
                    self._mode,
                    self._device.serial,
                    driver=DriverConnector(self._context, self._job, can_hold=self._can_hold),
                    departure=departure,
                    log=self._log,
                )
                self._wait_until_released()
        while True:
            tool = device_work.recheck(self._job, self._device.serial, self._mode, check)
            self._context.control.check()
            if not (self._can_hold and self._context.inbox.is_held):
                return tool
            with self._job.step("wait", _WAIT, jobs.READ, mode=MODE_LABELS[self._mode]):
                self._wait_until_released()

    def _wait_until_released(self) -> None:
        if self._can_hold:
            self._context.inbox.wait_until_released()

    def has_left(self, tool: DeviceTool) -> bool:
        """기기가 그 모드를 떠났는지. 조회하지 못했으면 떠난 것으로 보지 않는다."""
        try:
            found = DeviceScanner(self._context.uncancelled()).scan()
        except (EngineError, ToolTimeout):
            return False
        return not any(device.serial == tool.device.serial and device.mode == self._mode for device in found)

    def finish(self, tool: DeviceTool, items: list[dict]) -> Outcome:
        """기록을 모두 마쳤다. --reboot-after이면 Android로 재부팅한다."""
        if "--reboot-after" not in self._context.options:
            return Outcome()
        if self._job.stop_requested:
            return Outcome(Exit.CANCELLED)
        item, problem = tool.send(reboot_task(tool.device, SYSTEM))
        items.append(item)
        return Outcome(Exit.PARTIAL, problem.reason, problem.details) if problem else Outcome()

    def leave_to_user(self, step_id: str, name_key: str) -> dict:
        """사용자가 기기에서 확인할 항목."""
        self._job.leave(jobs.USER_CHECK, step_id, name_key, jobs.READ)
        return jobs.item(step_id, name_key, jobs.USER_CHECK)

    def _reboot(self, items: list[dict]) -> Restart | None:
        """ADB로 연결되어 있으면 기록할 모드로 재부팅한다."""
        scanner = DeviceScanner(self._context)
        try:
            found = choose(scanner.scan(strict=False), (ADB,), self._device.serial).target
        except ToolTimeout:
            raise EngineError("command-failed", {"command": "adb devices"}) from None
        if found is None:
            return None
        if self._before_reboot:
            self._before_reboot(found)
        self._context.control.check()
        target = _REBOOT_NAMES.get(self._mode, "fastboot")
        task = dataclasses.replace(reboot_task(found, target), step_id="reboot-first")
        item, problem = DeviceTool(self._job, scanner, found).send(task)
        items.append(item)
        if problem:
            raise problem
        self._context.control.check()
        return Restart(found)

    def _log(self, line: str, text: str) -> None:
        self._job.command(text) if line == jobs.COMMAND else self._job.output(text)
