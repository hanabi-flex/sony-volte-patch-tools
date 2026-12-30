from __future__ import annotations

from collections.abc import Callable
from functools import partial

from .. import dependencies, installers, jobs, locks
from ..context import Context
from ..contract import Outcome
from ..table import write_table
from . import plan


def check(context: Context) -> Outcome:
    stage = context.options.get("--for")
    records = dependencies.installation_records(context)
    for item in dependencies.CATALOG:
        context.output.event(
            "step", id=item.id, phase="start", kind="read", nameKey=item.name_key, args={"kind": item.kind}
        )
    # 몇 항목이 함께 멈춰도 명령의 제한 시간 안에 나머지를 알린다.
    items = context.control.run_all(
        [partial(dependencies.check, context, item, records, stage) for item in dependencies.CATALOG]
    )
    problems = {item["id"]: item["reason"] or item["state"] for item in items if item["state"] != "installed"}
    if problems:
        context.log_detail["problems"] = problems
    return Outcome(items=items)


def show(context: Context, outcome: Outcome) -> None:
    text = context.strings
    rows = []
    for item in outcome.items:
        if item["required"] is False:
            continue
        rows.append((text(item["nameKey"]), text(_status_key(item)), item["version"] or "-", item["path"] or "-"))
    write_table(context.output, rows)


def _status_key(item: dict) -> str:
    if item["rebootPending"]:
        return "deps.status.reboot"
    if item["state"] == dependencies.INSTALLED:
        return "deps.status.installed"
    if item["state"] == dependencies.ERROR:
        return "deps.status.error"
    return "deps.status.required" if item["kind"] == dependencies.INSTALL else "wizard.deps.state.missingfile"


def install(context: Context) -> Outcome:
    return _change(context, installers.INSTALL, plan.install_dependencies)


def remove(context: Context) -> Outcome:
    return _change(context, installers.REMOVE, plan.remove_dependencies)


def _change(context: Context, action: str, make_plan: Callable[[Context], Outcome]) -> Outcome:
    items = dependencies.select(context.values)
    return jobs.run(
        context,
        lambda job: installers.run(job, action, items),
        plan=make_plan,
        show_plan=plan.show,
        lock=(locks.DEPENDENCIES,),
        inputs={"items": [item.name_key for item in items]},
    )
