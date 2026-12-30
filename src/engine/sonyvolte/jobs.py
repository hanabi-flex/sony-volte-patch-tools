"""
기기나 PC에 기록하는 명령이 함께 쓰는 순서(docs/gui-planning.md '실행 확인과 사용자 조작', '작업 기록 인수').

입력 검사(5) → 실행 확인(3) → 잠금(locked) → 기록 파일 만들기 → 재확인 → 실행. 입력 검사는 명령이 run을 부르기
전에 하고, 재확인부터는 run에 넘긴 body가 한다.
"""

from __future__ import annotations

import sys
import time
from collections.abc import Callable, Collection, Iterable, Iterator, Sequence
from contextlib import ExitStack, contextmanager
from pathlib import Path

from . import human, locks, winapi
from .context import Context
from .contract import EngineError, Exit, Outcome
from .control import Cancelled, TimedOut
from .devices import Device
from .process import Completed, ToolTimeout, stream
from .records import NONE, RecordWriter, open_record
from .steps import Step

COMMAND = "command"
OUTPUT = "output"
CHECK = "check"
VERDICT = "verdict"

NORMAL = "normal"
OK = "ok"
WARNING = "warning"
ERROR = "error"

READ = "read"
WRITE = "write"

DONE = "done"
FAILED = "failed"
SKIPPED = "skipped"
UNKNOWN = "unknown"
USER_CHECK = "usercheck"

# 기록하는 명령이 이 이유로 끝나면 적용됐는지 알 수 없다.
UNKNOWN_REASONS = ("timeout", "device-lost")

HISTORY_UNSAVED = "history-unsaved"

# 한글 입력 상태에서 y를 누르면 ㅛ가 들어온다.
_YES = ("y", "yes", "ㅛ")


class Job:
    """기록하는 명령 하나. 이벤트를 보내고 같은 내용을 작업 기록에 남긴다."""

    def __init__(self, context: Context, record: RecordWriter | None):
        self.context = context
        self._record = record
        self._has_announced = False
        self._has_written = False
        self._is_unsaved = False
        self._step: dict | None = None

    @property
    def record_id(self) -> str | None:
        return self._record.id if self._record else None

    @property
    def has_written(self) -> bool:
        """기록하는 단계를 시작했는지."""
        return self._has_written

    @property
    def earlier(self) -> tuple[list[dict], dict, list[dict]]:
        """이어 쓰는 기록에 앞서 남은 단계, 입력과 실행마다 올리기로 한 SIM."""
        return self._record.earlier if self._record else ([], {}, [])

    @property
    def warnings(self) -> list[str]:
        return [HISTORY_UNSAVED] if self._is_unsaved else []

    @property
    def stop_requested(self) -> bool:
        """취소를 받았는지. 기록 항목은 도중에 멈추지 않으므로 다음 항목을 시작하기 전에 본다."""
        return self.context.control.cancel_requested

    @contextmanager
    def step(self, step_id: str, name_key: str, kind: str = WRITE, **args: object) -> Iterator[Step]:
        """
        단계 하나. 끝날 때의 상태를 바꾸려면 돌려받은 단계의 status에 적는다. 예외로 끝나면 failed, 제한 시간을
        넘기거나 기기가 끊기면 unknown, 취소되면 skipped다. 단계 안에 다른 단계를 둘 수 있다.
        """
        fields = {"id": step_id, "kind": kind, "nameKey": name_key, "args": args}
        if self._record:
            self._record.start_step(**fields)
            # 기록을 시작하기 전에 남기지 못하면 기기와 PC를 바꾸지 않는다.
            try:
                self.save(is_required=kind == WRITE and not self._has_written)
            except EngineError:
                self._record.drop_step()
                raise
        if kind == WRITE:
            self._has_written = True
        outer, self._step = self._step, fields
        self._emit_step(fields, phase="start")
        status, found = FAILED, Step()
        try:
            yield found
            status = found.status
        except Cancelled:
            status = SKIPPED
            raise
        except (TimedOut, ToolTimeout):
            status = UNKNOWN if kind == WRITE else FAILED
            raise
        except EngineError as error:
            status = UNKNOWN if kind == WRITE and error.reason in UNKNOWN_REASONS else FAILED
            if error.exit_code == Exit.ACTION_NEEDED:
                status = SKIPPED
            raise
        finally:
            self._step = outer
            # 예외로 끝난 단계의 상태도 부른 쪽이 안다.
            found.status = status
            if self._record:
                self._record.end_step(status)
                self.save()
            self._emit_step(fields, phase="end", status=status)

    def skip(self, step_id: str, name_key: str, kind: str = WRITE, **args: object) -> None:
        """실행하지 않은 항목을 작업 기록에만 건너뜀으로 남긴다. 화면은 결과의 items로 안다."""
        self.leave(SKIPPED, step_id, name_key, kind, **args)

    def leave(self, status: str, step_id: str, name_key: str, kind: str, **args: object) -> None:
        """엔진이 실행하지 않는 항목의 상태를 작업 기록에만 남긴다."""
        if self._record:
            self._record.start_step(id=step_id, kind=kind, nameKey=name_key, args=args)
            self._record.end_step(status)
            self.save()

    def command(self, text: str) -> None:
        """실행하는 명령어. 보여 주는 데만 쓴다."""
        self._log(line=COMMAND, level=NORMAL, text=text)

    def output(self, text: str, level: str = NORMAL) -> None:
        """외부 도구가 출력한 원문. 여러 줄이면 줄마다 보낸다."""
        for line in text.splitlines():
            if line.strip():
                self._log(line=OUTPUT, level=level, text=line.rstrip())

    def exit_code(self, code: int, level: str = ERROR) -> None:
        self._log(line=OUTPUT, level=level, key="common.log.exitcode", args={"code": code})

    def check(self, key: str, level: str = NORMAL, **args: object) -> None:
        self._log(line=CHECK, level=level, key=key, args=args)

    def verdict(self, key: str, level: str = NORMAL, **args: object) -> None:
        self._log(line=VERDICT, level=level, key=key, args=args)

    def timeout_verdict(self, seconds: float) -> None:
        """지금 단계의 제한 시간 초과."""
        self._unknown_verdict("common.log.verdict.timeout", seconds=int(seconds))

    def lost_verdict(self) -> None:
        """지금 단계에서 기기 연결이 끊겼다."""
        if self._record:
            self._record.mark_lost()
        self._unknown_verdict("common.log.verdict.devicelost")

    def _unknown_verdict(self, key: str, **args: object) -> None:
        """적용 여부를 알 수 없다는 판정이므로 기록하는 단계에만 남긴다."""
        step = self._step
        if step and step["kind"] == WRITE:
            self.verdict(key, ERROR, step={"key": step["nameKey"], "args": step["args"]}, **args)

    def progress(self, step_id: str, value: float | None, current: int | None = None, total: int | None = None) -> None:
        self.context.output.event("progress", id=step_id, value=value, current=current, total=total)

    def action(self, action: str, **args: object) -> None:
        """
        사용자가 할 일이 생겼다. --json은 기다리지 않는다. 기록을 시작하기 전이면 3으로 끝나고, 시작한 뒤에
        부르는 명령은 스스로 그 대기를 실패로 처리해야 한다. usb-mode는 이미 하던 일의 안내라 --json이어도
        계속 기다린다.
        """
        self.context.output.event("action", action=action, args=args)

    def run_tool(
        self,
        executable: Path,
        arguments: Sequence[str],
        shown: str,
        idle_timeout: float | None,
        *,
        can_cancel: bool = False,
        activity: Callable[[], object] | None = None,
        counts_io: bool = False,
        is_error: Callable[[str], bool] = lambda line: False,
        is_warning: Callable[[str], bool] = lambda line: False,
        accepted: Collection[int] = (0,),
    ) -> Completed:
        """
        외부 도구를 실행하며 출력을 로그로 보낸다. 출력이 없는 채로 idle_timeout을 넘기면 ToolTimeout이다. 취소는
        can_cancel일 때만 도구를 멈춘다. accepted에 없는 종료 코드는 오류로 남기고 판정은 부르는 쪽이 한다.
        """
        self.command(shown)

        def show(line: str) -> None:
            self.output(line, ERROR if is_error(line) else WARNING if is_warning(line) else NORMAL)

        completed = stream(
            self.context.control,
            executable,
            arguments,
            show,
            idle_timeout,
            can_cancel=can_cancel,
            activity=activity,
            counts_io=counts_io,
        )
        if completed.exit_code not in accepted:
            self.exit_code(completed.exit_code)
        return completed

    def idle_limit(self, seconds: float) -> float | None:
        """변화가 없는 채로 기다리는 시간. --timeout을 주면 그 값이고 0은 제한 없음이다."""
        return self.context.options.get("--timeout", seconds) or None

    def add_inputs(self, **inputs: object) -> None:
        """실행하면서 정해진 입력(확정한 커밋 등)을 작업 기록에 더한다."""
        if self._record:
            self._record.add_inputs(inputs)

    def start_uploads(self, sims: dict[int, str], inputs: dict) -> None:
        """이번 실행에서 올릴 SIM을 남긴다. 첫 기록 단계를 시작하기 바로 전에 부른다."""
        if self._record:
            self._record.start_uploads(sims, inputs)

    def add_values(self, **values: object) -> None:
        """결과의 값 가운데 작업 기록에 남길 것."""
        if self._record:
            self._record.add_values(values)

    def keep_error(self) -> None:
        """이어서 정리할 일이 있다. 작업 기록의 오류 정보는 지금까지의 것으로 정한다."""
        if self._record:
            self._record.keep_error()

    def _emit_step(self, fields: dict, **more: object) -> None:
        # 결과 없이 끝나도 앱이 기록을 닫을 수 있게 첫 단계에 기록 id를 알린다.
        if not self._has_announced and self._record:
            more["historyId"] = self._record.id
        self._has_announced = True
        self.context.output.event("step", **fields, **more)
        if self.context.output.is_human and more["phase"] == "start":
            text = self.context.strings
            self.context.output.notice(text(fields["nameKey"], **text.resolve(fields["args"])))

    def _log(self, **fields: object) -> None:
        if "text" in fields:
            fields["text"] = self.context.redactor(str(fields["text"]))
        self.context.output.event("log", **fields)
        if self._record:
            self._record.add_log(fields)
        if self.context.output.is_human:
            self._print_log(fields)

    def _print_log(self, fields: dict) -> None:
        text = self.context.strings
        prefix = text(f"common.log.prefix.{fields['line']}")
        body = fields["text"] if "text" in fields else text(str(fields["key"]), **text.resolve(fields["args"]))
        self.context.output.notice(f"{prefix} {body}")

    def save(self, is_required: bool = False) -> None:
        try:
            self._record.save()
            self._is_unsaved = False
        except OSError as error:
            if is_required:
                raise EngineError("history-unwritable") from error
            self._is_unsaved = self._has_written


def run(
    context: Context,
    body: Callable[[Job], Outcome],
    *,
    plan: Callable[[Context], Outcome] | None = None,
    show_plan: Callable[[Context, Outcome], None] | None = None,
    lock: tuple[str, ...] = (),
    device: Device | None = None,
    inputs: dict | None = None,
    records: bool = True,
) -> Outcome:
    """
    plan을 주면 --yes가 있거나 터미널에서 승인해야 실행한다. lock은 잠글 대상이고 locks.DEVICE이면
    device를 잠근다. inputs는 작업 기록의 입력이다(V06-01 '작업별 입력'). records가 False이면 작업 기록을 남기지 않는다.
    """
    if plan and "--yes" not in context.options:
        refused = _confirm(context, plan, show_plan)
        if refused:
            return refused
    task = context.options.get("--task") or context.command
    serial = device.serial if device else None
    context.redactor.add_serial(serial)
    keeps_record = records and context.options.get("--history") != NONE
    # 앱 폴더에 쓸 수 없으면 기록보다 잠금에서 먼저 실패한다. 이유는 기록을 만들지 못한 때와 같아야 한다.
    unwritable = "history-unwritable" if keeps_record else "save-failed"
    with ExitStack() as held, winapi.stay_awake():
        for target in lock:
            of_device = serial if target == locks.DEVICE else None
            held.enter_context(locks.hold(context.folder, target, task, of_device, unwritable))
        record = open_record(context, device, inputs or {}) if keeps_record else None
        job = Job(context, record)
        for note in context.options.get("--note", ()):
            job.check(note)
        outcome = context.attempt(lambda: body(job))
        if record:
            outcome.history_id = record.id
            record.end_command(outcome, human.problem_message(outcome, context.command))
            job.save()
        outcome.warnings = [*outcome.warnings, *job.warnings]
        return outcome


def _confirm(
    context: Context, plan: Callable[[Context], Outcome], show_plan: Callable[[Context, Outcome], None] | None
) -> Outcome | None:
    """승인을 받았으면 None, 아니면 명령의 결과."""
    planned = plan(context)
    unanswered = Outcome(Exit.ACTION_NEEDED, "confirm-needed", data={"plan": planned.data}, warnings=planned.warnings)
    if not context.output.is_human or not sys.stdin.isatty():
        return unanswered
    if show_plan:
        show_plan(context, planned)
    context.output.notice(context.strings("cli.confirm.ask"))
    try:
        with context.control.paused():
            answer = context.control.run_blocking(sys.stdin.readline)
    except Cancelled:
        return Outcome(Exit.CANCELLED)
    if not answer and not context.control.cancel_requested:
        # Windows에서는 NUL도 isatty가 참이고 바로 입력의 끝을 돌려준다. Enter만 누른 답은 줄바꿈이 있다.
        return unanswered
    return None if answer.strip().lower() in _YES else Outcome(Exit.CANCELLED)


def item(step_id: str, name_key: str, status: str, reason: str | None = None, **args: object) -> dict:
    """결과의 items에 넣는 항목."""
    return {"id": step_id, "nameKey": name_key, "args": args, "status": status, "reason": reason}


def exit_code(items: Iterable[dict], is_cancelled: bool = False) -> Exit:
    """
    같은 종류의 항목을 여러 개 처리한 명령의 종료 코드. is_cancelled는 취소를 받아 실행하지 않고 남긴 항목이
    있다는 뜻이다.
    """
    statuses = [found["status"] for found in items]
    if is_cancelled and SKIPPED in statuses:
        return Exit.CANCELLED
    if all(status == DONE for status in statuses):
        return Exit.DONE
    return Exit.PARTIAL if DONE in statuses else Exit.FAILED


class IdleTimer:
    """지운 항목처럼 외부 도구가 아닌 일의 '변화가 없는 시간' 제한."""

    def __init__(self, seconds: float | None):
        self._seconds = seconds
        self._last = time.monotonic()

    def moved(self) -> None:
        self._last = time.monotonic()

    def check(self) -> None:
        if self._seconds is not None and time.monotonic() - self._last >= self._seconds:
            raise ToolTimeout
