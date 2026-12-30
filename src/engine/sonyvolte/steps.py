"""명령 안의 단계를 step 이벤트로 알린다(docs/gui-planning.md '이벤트와 결과 형식')."""

from __future__ import annotations

from collections.abc import Iterator
from contextlib import contextmanager
from dataclasses import dataclass

from .context import Context
from .control import Cancelled


@dataclass
class Step:
    status: str = "done"


@contextmanager
def read_step(context: Context, step_id: str, name_key: str, **args: object) -> Iterator[Step]:
    """조회·대기 단계. 끝날 때의 상태를 바꾸려면 돌려받은 단계의 status에 적는다."""
    fields = {"id": step_id, "kind": "read", "nameKey": name_key, "args": args}
    context.output.event("step", **fields, phase="start")
    step = Step("failed")
    try:
        found = Step()
        yield found
        step = found
    except Cancelled:
        step = Step("skipped")
        raise
    finally:
        context.output.event("step", **fields, phase="end", status=step.status)
