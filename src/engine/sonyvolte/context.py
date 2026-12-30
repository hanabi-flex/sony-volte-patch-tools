"""명령 하나가 실행되는 동안 함께 쓰는 것."""

from __future__ import annotations

import dataclasses
import traceback
from collections.abc import Callable
from dataclasses import dataclass, field
from pathlib import Path

from .contract import EngineError, Exit, Outcome
from .control import Cancelled, Control, TimedOut
from .language import LanguageCatalog, Strings
from .output import Output
from .paths import AppFolder
from .process import Runner, ToolTimeout
from .redact import Redactor
from .settings import Settings
from .standard_input import Inbox


@dataclass
class Context:
    folder: AppFolder
    settings: Settings
    languages: LanguageCatalog
    strings: Strings
    output: Output
    redactor: Redactor
    control: Control
    command: str = ""
    options: dict = field(default_factory=dict)
    values: list[str] = field(default_factory=list)
    # 결과에는 넣지 않고 엔진 실행 로그에만 남기는 값.
    log_detail: dict = field(default_factory=dict)
    inbox: Inbox = field(init=False)

    def __post_init__(self) -> None:
        self.inbox = Inbox(self.control)

    @property
    def runner(self) -> Runner:
        return Runner(self.control)

    def with_control(self, control: Control) -> Context:
        context = dataclasses.replace(self, control=control)
        context.inbox = self.inbox
        return context

    def uncancelled(self) -> Context:
        """기록을 시작한 뒤의 확인에 쓴다. 취소를 받았어도 끝까지 확인한다."""
        return self.with_control(Control())

    def attempt(self, work: Callable[[], Outcome]) -> Outcome:
        """work의 결과. 어떤 예외로 끝나도 이유 코드가 있는 결과로 바꾼다."""
        try:
            return work()
        except EngineError as error:
            return error.to_outcome()
        except Cancelled:
            return Outcome(Exit.CANCELLED)
        except (TimedOut, ToolTimeout):
            return Outcome(Exit.FAILED, "timeout")
        except Exception as error:  # noqa: BLE001 - 어떤 오류에도 결과를 한 번 낸다.
            self._record_crash(error)
            return Outcome(Exit.FAILED, "engine-exit")

    def _record_crash(self, error: Exception) -> None:
        frames = traceback.extract_tb(error.__traceback__)
        self.log_detail["error"] = type(error).__name__
        self.log_detail["at"] = [f"{Path(frame.filename).name}:{frame.lineno}" for frame in frames[-4:]]
        self.output.notice(self.redactor("".join(traceback.format_exception(error))).rstrip())
