from __future__ import annotations

import re
import sys

from .. import bootcheck, device_work, fastboot_work, jobs, plans
from ..commandline import JSON
from ..context import Context
from ..contract import EngineError, Exit, Outcome, invalid_args
from ..control import Cancelled, Control, TimedOut
from ..device_work import DeviceTool, Task, conclude, run_steps
from ..devices import ADB, BOOTLOADER, Device, DeviceScanner, choose
from ..driver_connection import connectable_modes
from ..plans import LOCK, UNLOCK
from ..process import Completed, ToolTimeout
from ..redact import DOTS
from ..standard_input import parse
from . import plan
from .device import SYSTEM, reboot_task

_CONSENT = "device-confirm"
_ALREADY_UNLOCKED = "adv.bootloader.result.already"
_LIMITS = {plans.OEM: 120.0, plans.FLASHING: 300.0}
# 언락 명령을 보내기 직전에 이미 언락됐는지 읽는 시간.
_STATE_TIMEOUT = 5.0
_VERIFY_LIMIT = 10.0
_VERIFY_INTERVAL = 1.0

_CODE = re.compile(r"[0-9a-fA-F]{16}")
_UNLOCKED = re.compile(r"^(?:\(bootloader\)\s*)?unlocked:\s*(yes|no|true|false)\s*$", re.IGNORECASE | re.MULTILINE)
# 이 변수가 없는 Bootloader는 remote 오류로 답한다. 어느 것도 없으면 통신 실패다.
_ANSWERED = re.compile(r"^(?:\(bootloader\)\s*)?unlocked:|remote:|unknown variable", re.IGNORECASE | re.MULTILINE)
_FAILED = re.compile(r"^\s*(?:FAILED\b|error:|fastboot: error)", re.IGNORECASE)


def run_unlock(context: Context) -> Outcome:
    return _run(context, UNLOCK)


def run_lock(context: Context) -> Outcome:
    return _run(context, LOCK)


def unlock(context: Context) -> Outcome:
    return _change(context, UNLOCK)


def lock(context: Context) -> Outcome:
    return _change(context, LOCK)


def _run(context: Context, action: str) -> Outcome:
    """기기가 Bootloader 모드로 연결되기를 기다렸다가 언락하거나 락한다."""
    method, code = _check(context, action)
    before_reboot = None
    if action == LOCK and not _require_stock(context):
        # 처음에는 보이지 않던 기기가 ADB로 나타나면 재부팅하기 직전에 확인한다.
        before_reboot = lambda device: _judge(context, _check_device(context, device))  # noqa: E731

    def tasks(device: Device) -> list[Task]:
        reboots = [reboot_task(device, SYSTEM)] if "--reboot-after" in context.options else []
        return [_task(action, method), *reboots]

    def work(session: fastboot_work.Session, items: list[dict]) -> Outcome:
        code.read()
        state = _State(context, action)
        # 읽는 동안 취소하거나 이동을 물을 수 있으므로 connect가 둘을 마지막으로 확인하기 전에 읽는다.
        tool = session.connect(items, check=state.read)
        if state.is_already_unlocked:
            items.append(tool.skip(_task(action, method), _ALREADY_UNLOCKED))
            outcome = session.finish(tool, items)
            outcome.data = {"alreadyUnlocked": True}
            return outcome
        item, problem = _send(context, tool, action, method, code)
        items.append(item)
        if problem:
            return Outcome(Exit.FAILED, problem.reason, problem.details)
        if (method == plans.FLASHING or item["status"] == jobs.UNKNOWN) and session.has_left(tool):
            # 기기가 스스로 재부팅했다. 없는 기기에 보내면 fastboot가 나타날 때까지 기다린다.
            return Outcome()
        return session.finish(tool, items)

    return fastboot_work.run(
        context,
        BOOTLOADER,
        lambda device: plan.bootloader_plan(context, device, action),
        plan.show,
        planned=tasks,
        work=work,
        inputs={"method": method},
        can_hold=True,
        before_reboot=before_reboot,
    )


def _change(context: Context, action: str) -> Outcome:
    """이미 Bootloader 모드인 기기를 바로 언락하거나 락한다."""
    method, code = _check(context, action)
    if action == LOCK:
        _require_stock(context)

    def work(tool: DeviceTool, items: list[dict]) -> Outcome:
        code.read()
        state = _State(context, action)
        state.read(tool)
        context.control.check()
        if state.is_already_unlocked:
            items.append(tool.skip(_task(action, method), _ALREADY_UNLOCKED))
            return Outcome(data={"alreadyUnlocked": True})
        item, problem = _send(context, tool, action, method, code)
        items.append(item)
        return conclude(Exit.FAILED if problem else Exit.DONE, items, [problem] if problem else [])

    return device_work.run(
        context,
        lambda tool, job: run_steps(job, [_task(action, method)], lambda items: work(tool, items)),
        lambda _, device: plan.bootloader_plan(context, device, action),
        plan.show,
        modes=(BOOTLOADER,),
        inputs={"method": method},
    )


def _check(context: Context, action: str) -> tuple[str, _Code]:
    """기기를 찾기 전에 할 입력 검사."""
    options = context.options
    method, needs_code = options.get("--method", plans.OEM), "--code-stdin" in options
    if needs_code and method == plans.FLASHING:
        raise invalid_args("--code-stdin")
    code = _Code(context, needs_code)
    if "--yes" in options:
        code.read()
        if method == plans.FLASHING and context.output.mode == JSON:
            # 기기 화면에서 골라야 끝나는데 --json은 할 일을 알릴 수 없다.
            raise EngineError("user-action", {"action": _CONSENT}, Exit.ACTION_NEEDED)
    return method, code


def _require_stock(context: Context) -> bool:
    """
    락하면 부팅되지 않을 기기를 막고, 기기에서 확인했는지 돌려준다. 실행을 승인받거나 작업 기록을 만들기 전에 부른다.
    """
    # Bootloader 모드에서는 순정인지 확인할 방법이 없다.
    found = _check_boot(context) if "--reboot-first" in context.options else None
    _judge(context, found)
    return found is not None


def _judge(context: Context, found: bootcheck.Result | None) -> None:
    """순정이 아닌 것을 확인했으면 --allow-unverified로도 넘기지 못한다."""
    if found and found.state == bootcheck.MODIFIED:
        raise EngineError("boot-modified", {"cause": found.cause, "partitions": list(found.partitions)})
    if (found is None or found.state != bootcheck.STOCK) and "--allow-unverified" not in context.options:
        raise EngineError("boot-unverified", {"cause": found.cause} if found else {})


def _check_boot(context: Context) -> bootcheck.Result | None:
    """boot check와 같은 확인. 기기가 ADB로 연결되어 있지 않거나 찾지 못했으면 None이다."""
    DeviceScanner(context).require_fastboot()
    limited = context.with_control(context.control.limited(bootcheck.LIMIT))
    try:
        # 이어서 기기를 찾을 때와 같은 기준으로 고른다.
        choice = choose(
            DeviceScanner(limited).scan(strict=False),
            (BOOTLOADER, ADB),
            context.options.get("--serial"),
            connectable_modes(context, (BOOTLOADER,)),
        )
    except (TimedOut, ToolTimeout):
        return None
    except EngineError as error:
        if error.reason == "tool-missing":
            raise
        return None
    if choice.reason == "device-multiple":
        choice.require()
    if choice.target is None or choice.target.mode != ADB:
        return None
    # 확인한 기기가 아닌 기기를 락하지 않는다.
    context.options["--serial"] = choice.target.serial
    return bootcheck.run(limited, choice.target)


def _check_device(context: Context, device: Device) -> bootcheck.Result:
    return bootcheck.run(context.with_control(context.control.limited(bootcheck.LIMIT)), device)


class _State:
    """
    이미 언락된 기기인지. 다시 언락하면 데이터가 지워질 수 있어 언락 명령을 보내지 않는다. 루팅을 숨긴 기기는
    Android에서 락된 것으로 보이므로 Bootloader에서 읽는다.
    """

    def __init__(self, context: Context, action: str):
        self._context = context
        self._action = action
        self.is_already_unlocked = False

    def read(self, tool: DeviceTool) -> None:
        """
        락할 때는 읽지 않는다. 답을 받지 못하면 실패로 끝내 언락 명령을 보내지 않는다. 답했지만 언락됐는지 알 수 없으면
        이 변수를 모르는 기기로 보고 보낸다. 이미 언락된 것을 읽었으면 다시 읽지 못해도 그 값을 쓴다.
        """
        if self._action != UNLOCK:
            return
        try:
            answer = tool.read_variable("unlocked", _STATE_TIMEOUT)
        except ToolTimeout:
            answer = ""
        except EngineError:
            if self.is_already_unlocked:
                return
            raise
        is_unlocked = _find_state(answer)
        if is_unlocked is not None:
            self.is_already_unlocked = is_unlocked
        elif not self.is_already_unlocked and not _ANSWERED.search(answer):
            # 읽는 동안 취소했으면 실패가 아니라 취소다.
            self._context.control.check()
            tool.fail_check("adv.bootloader.error.state")
            raise EngineError("device-not-found")


class _Code:
    """표준 입력으로 받는 언락 코드. 값은 명령에만 쓰고 결과, 로그와 작업 기록에 남기지 않는다."""

    def __init__(self, context: Context, is_needed: bool):
        self._context = context
        self._is_needed = is_needed
        self.value: str | None = None
        self.mask = ""

    def read(self) -> None:
        """
        한 번만 읽는다. 실행을 승인받아야 하면 승인을 받은 뒤에 부른다. 승인받지 못할 실행이 보내지 않은 코드를
        기다리지 않게 하기 위해서다.
        """
        if not self._is_needed or self.value is not None:
            return
        value = self._read_line() if self._context.output.is_human else self._context.inbox.wait_for_code()
        if not isinstance(value, str) or not _CODE.fullmatch(value):
            raise invalid_args("--code-stdin")
        # 화면마다 정한 표기다(V03-02-012, V04-01-006).
        is_wizard = self._context.options.get("--source") == "wizard"
        self.mask = "*" * len(value) if is_wizard else DOTS
        self._context.redactor.add_code(value, self.mask)
        self.value = value

    def _read_line(self) -> object:
        line = self._context.control.run_blocking(sys.stdin.readline)
        message = parse(line.encode("utf-8", "replace")) or {}
        return message.get("code") if message.get("type") == "unlock-code" else None


def _task(action: str, method: str, code: _Code | None = None, **more: object) -> Task:
    has_code = code is not None and code.value is not None
    return Task(
        action,
        f"common.step.{action}",
        (method, action, *([f"0x{code.value}"] if has_code else ())),
        " ".join(("fastboot", method, action, *([f"0x{code.mask}"] if has_code else ()))),
        limit=_LIMITS[method],
        is_done=_is_done,
        is_error=lambda line: bool(_FAILED.search(line)),
        **more,
    )


def _is_done(completed: Completed) -> bool:
    return completed.exit_code == 0 and not any(_FAILED.search(line) for line in completed.stdout.splitlines())


def _send(
    context: Context, tool: DeviceTool, action: str, method: str, code: _Code
) -> tuple[dict, EngineError | None]:
    if method != plans.FLASHING:
        return tool.send(_task(action, method, code))

    def ask() -> None:
        context.output.event("action", action=_CONSENT, args={})
        if context.output.is_human:
            context.output.notice(context.strings(f"adv.bootloader.run.device.{action}"))

    return tool.send(
        _task(action, method, find_problem=ask, verify=lambda: _verify(context, tool, action == UNLOCK))
    )


def _is_unlocked(tool: DeviceTool, timeout: float) -> bool | None:
    """Bootloader가 알리는 언락 상태. 답이 없으면 None이다."""
    return _find_state(tool.read_variable("unlocked", timeout))


def _find_state(answer: str) -> bool | None:
    match = _UNLOCKED.search(answer)
    return match[1].lower() in ("yes", "true") if match else None


def _verify(context: Context, tool: DeviceTool, expects_unlocked: bool) -> str | None:
    """
    기기 화면에서 고르기 전에 명령이 끝나는 기기가 있다. 아직 Bootloader 모드이면 고른 상태가 될 때까지 _VERIFY_LIMIT
    동안 읽는다.
    """
    control = Control(_VERIFY_LIMIT)
    scanner = DeviceScanner(context.with_control(control))
    while True:
        try:
            found = next((device for device in scanner.scan() if device.serial == tool.device.serial), None)
            if found is None or found.mode != BOOTLOADER or not found.is_mode_known:
                return "unverified"
            is_unlocked = _is_unlocked(tool, control.remaining())
        except (Cancelled, EngineError, TimedOut, ToolTimeout):
            return "unverified"
        if is_unlocked is None:
            return "unverified"
        if is_unlocked == expects_unlocked:
            return None
        # 한 번 더 읽을 시간이 남지 않았다.
        if control.remaining() <= 2 * _VERIFY_INTERVAL:
            return "not-applied"
        Control().wait(_VERIFY_INTERVAL)
