"""기기가 고른 모드로 연결되기를 기다린다(docs/gui-planning.md '기기를 세는 기준', '대기 제한 시간')."""

from __future__ import annotations

import dataclasses
from collections.abc import Callable
from typing import Protocol

from . import devices, winapi
from .commandline import JSON
from .context import Context
from .contract import EngineError, Exit, Outcome
from .control import Cancelled, Control, TimedOut
from .devices import ADB, BOOTLOADER, FASTBOOTD, Choice, Device, DeviceScanner, choose
from .driver_connection import DriverConnector
from .process import ToolTimeout

_INTERVAL = 1.0
# 짧은 분리를 놓치지 않게 더 자주 본다.
_DEPARTURE_INTERVAL = 0.5

_CONSENT = "usb-debugging-consent"
_RECONNECT = "usb-reconnect"

_WAITING_DETACH = "waiting-detach"
_DETACHED = "detached"
_OTHER_DEVICE = "other-device"

_RECONNECT_TEXT = {
    _WAITING_DETACH: "cli.wait.detach",
    _DETACHED: "cli.wait.attach",
    _OTHER_DEVICE: "cli.wait.other",
}


def patient(control: Control, seconds: float) -> Control:
    """기기나 사용자를 seconds 동안 기다릴 Control. 0이면 제한이 없는 대신 엔진을 실행한 프로그램이 끝나면 취소로 본다."""
    if seconds:
        return control.limited(seconds)
    parent = winapi.ParentProcess()
    return control.limited(None, lambda: parent.has_exited)


class Departure(Protocol):
    """기다리기 전의 연결이 끝나야 새 연결로 볼 때 쓴다."""

    # Fastboot 목록을 읽지 못한 조회로는 연결이 끝났는지 알 수 없다.
    needs_fastboot: bool

    @property
    def problem(self) -> Outcome | None:
        """제한 시간까지 앞의 연결이 끝나지 않았을 때의 결과."""

    def has_left(self, found: list[Device]) -> bool:
        """앞의 연결이 끝났는지. 조회할 때마다 부른다."""


class Replug:
    """사용자가 USB 케이블을 뽑았다가 다시 꽂는 것. 상태가 바뀔 때마다 할 일을 알린다."""

    needs_fastboot = False

    def __init__(self, context: Context, serial: str):
        self._context = context
        self._serial = serial
        self._state: str | None = None
        self._first_transport: str | None = None

    @property
    def problem(self) -> Outcome | None:
        if self._state != _WAITING_DETACH:
            return None
        return Outcome(Exit.FAILED, "device-not-found", {"state": _WAITING_DETACH}, wait_data())

    def has_left(self, found: list[Device]) -> bool:
        target = next((device for device in found if device.serial == self._serial), None)
        if self._state is None and target and target.mode == ADB:
            self._first_transport = target.transport
            self._report(_WAITING_DETACH)
            return False
        if self._state == _WAITING_DETACH and target and target.mode == ADB:
            if target.transport == self._first_transport:
                return False
        if target is None:
            self._report(_OTHER_DEVICE if found else _DETACHED)
        else:
            # 맞는 기기가 다시 보이면 다른 기기라는 안내를 거둔다.
            self._report(_DETACHED, is_back=True)
        return True

    def _report(self, state: str, is_back: bool = False) -> None:
        """is_back이면 이미 다시 연결됐으므로 케이블을 연결하라고 말하지 않는다."""
        if state == self._state:
            return
        self._state = state
        self._context.output.event("action", action=_RECONNECT, args={"state": state})
        if self._context.output.is_human and not (state == _DETACHED and is_back):
            self._context.output.notice(self._context.strings.line(_RECONNECT_TEXT[state]))


class Restart:
    """재부팅 명령을 받은 기기의 연결이 끊어지는 것. 사용자가 할 일은 없다."""

    def __init__(self, device: Device):
        """device는 재부팅 명령을 보내기 전의 기기다."""
        self._device = device
        self._has_left = False
        self.needs_fastboot = device.mode in (BOOTLOADER, FASTBOOTD)

    @property
    def problem(self) -> Outcome | None:
        return None if self._has_left else Outcome(Exit.FAILED, "device-not-found", data=wait_data())

    def has_left(self, found: list[Device]) -> bool:
        # 끊어진 순간을 보지 못했어도 모드나 ADB의 연결 번호가 바뀌었으면 다시 연결된 것이다.
        self._has_left = self._has_left or not any(device.is_same_connection(self._device) for device in found)
        return self._has_left


class Waiter:
    def __init__(
        self,
        context: Context,
        scanner: DeviceScanner,
        modes: tuple[str, ...],
        serial: str | None = None,
        *,
        departure: Departure | None = None,
        fails_on_other_mode: bool = False,
        retries: bool = False,
        driverless: tuple[str, ...] = (),
        driver: DriverConnector | None = None,
        log: Callable[[str, str], None] | None = None,
    ):
        """
        retries이면 기기 목록을 읽지 못해도 제한 시간까지 다시 조회한다.
        driverless는 드라이버가 없어도 연결된 것으로 볼 모드이고, driver가 있으면 그 기기에 드라이버를 연결한 뒤에 끝난다.
        드라이버를 연결하지 못하면 DriverProblem이다.
        log는 로그 한 줄의 종류(command, output)와 내용을 받는다. 없으면 이벤트로만 알린다.
        """
        self._context = context
        self._scanner = scanner
        self._modes = modes
        self._serial = serial
        self._departure = departure
        self._fails_on_other_mode = fails_on_other_mode
        self._retries = retries
        self._driverless = driverless
        self._driver = driver
        self._write_log = log or self._emit_log
        # 제한 시간이 없으면 앱이 강제로 꺼졌을 때 엔진만 남을 수 있다.
        self._parent = winapi.ParentProcess() if context.control.timeout is None else None
        self._asked: set[str] = set()
        self._authorizing: set[str] = set()
        self._last_seen: list[Device] | None = None
        # 연결된 기기. run이 완료로 끝났을 때만 있다.
        self.device: Device | None = None

    def run(self) -> Outcome:
        """data는 devices wait의 결과와 같다."""
        choice = Choice(reason="device-not-found")
        try:
            while True:
                found = self._scan()
                if found is not None:
                    known = [self._hide_unknown(device) for device in found]
                    choice = choose(known, self._modes, self._serial, self._driverless)
                    outcome = self._judge(choice, found)
                    if outcome:
                        return outcome
                if self._parent and self._parent.has_exited:
                    raise Cancelled
                self._context.control.wait(_DEPARTURE_INTERVAL if self._departure else _INTERVAL)
        except TimedOut:
            if self._driver and (problem := self._driver.problem):
                raise problem from None
            # 연결을 기다린 시간에는 timeout을 쓰지 않고 마지막으로 본 상태를 알린다.
            return (self._departure and self._departure.problem) or self._failed(choice)

    def _scan(self) -> list[Device] | None:
        """보이는 기기. 읽지 못해 다음 조회로 넘어가면 None이다."""
        try:
            found = self._scanner.scan(strict=bool(self._departure and self._departure.needs_fastboot))
        except (EngineError, ToolTimeout) as error:
            if not self._retries or (isinstance(error, EngineError) and error.reason != "command-failed"):
                raise
            return None
        self._log(found)
        return found

    def _judge(self, choice: Choice, found: list[Device]) -> Outcome | None:
        """기다리는 일을 끝낼 때만 결과를 돌려준다."""
        if self._departure:
            is_unknown = any(not device.is_mode_known and device.serial == self._serial for device in found)
            if is_unknown or not self._departure.has_left(found):
                return None
        if self._driver:
            if choice.target and choice.target.state == devices.NO_DRIVER:
                self._driver.see(choice.target, self._context.control)
                return None
            self._driver.lose()
        if choice.target:
            self.device = self._describe(choice.target)
            return Outcome(data=wait_data(self.device))
        if choice.reason == "device-multiple":
            return Outcome(
                Exit.INPUT_ERROR,
                choice.reason,
                data=wait_data(choices=[self._describe(device) for device in found]),
            )
        if choice.reason == "device-other-mode" and self._fails_on_other_mode and (self._serial or len(found) == 1):
            return self._failed(choice)
        return self._ask_consent(found) if ADB in self._modes else None

    def _hide_unknown(self, device: Device) -> Device:
        """Bootloader와 Fastboot 가운데 하나만 기다리면 모드를 답할 때까지 쓸 수 없는 기기로 본다."""
        if device.is_mode_known or (BOOTLOADER in self._modes) == (FASTBOOTD in self._modes):
            return device
        return dataclasses.replace(device, state=devices.OFFLINE)

    def _ask_consent(self, found: list[Device]) -> Outcome | None:
        waiting = {
            device.serial: device
            for device in found
            if device.state == devices.UNAUTHORIZED and self._serial in (None, device.serial)
        }
        # 인증하는 중인 기기는 다음 조회에서도 그대로일 때만 허용을 요청한다.
        authorizing = {serial for serial, device in waiting.items() if device.is_authorizing}
        for serial in authorizing - self._authorizing:
            del waiting[serial]
        self._authorizing = authorizing
        if waiting and self._context.output.mode == JSON:
            # --json은 할 일을 알릴 수 없으므로 기다리지 않는다.
            return Outcome(Exit.ACTION_NEEDED, "user-action", {"action": _CONSENT}, wait_data())
        for serial in waiting.keys() - self._asked:
            args = {"serial": serial, "maskedSerial": waiting[serial].masked_serial}
            self._context.output.event("action", action=_CONSENT, args=args)
            if self._context.output.is_human:
                self._context.output.notice(self._context.strings.line("cli.wait.consent", device=serial))
        self._asked = set(waiting)
        return None

    def _failed(self, choice: Choice) -> Outcome:
        related = [device for device in choice.related if device.is_mode_known or device.state != devices.OFFLINE]
        other_mode = related[0].mode if choice.reason == "device-other-mode" else None
        if len(related) == 1:
            return Outcome(Exit.FAILED, choice.reason, data=wait_data(related[0], other_mode))
        return Outcome(Exit.FAILED, choice.reason, data=wait_data(None, other_mode, related))

    def _describe(self, device: Device) -> Device:
        try:
            return self._scanner.describe(device)
        except TimedOut:
            # 기다리던 연결은 확인했으므로 모델을 읽지 못해도 실패로 바꾸지 않는다.
            return device

    def _log(self, found: list[Device]) -> None:
        if self._last_seen is None:
            self._write_log("command", " ".join(("adb", *devices.ADB_LIST)))
        if found != (self._last_seen or []):
            for device in found:
                self._write_log("output", f"{device.masked_serial} {device.mode} {device.state}")
        self._last_seen = found

    def _emit_log(self, line: str, text: str) -> None:
        self._context.output.event("log", line=line, level="normal", text=text)


def wait_data(device: Device | None = None, other_mode: str | None = None, choices: list[Device] | None = None) -> dict:
    return {
        "device": device.fields() if device else None,
        "otherMode": other_mode,
        "devices": [choice.fields() for choice in choices or []],
    }
