from __future__ import annotations

from .. import connection, su
from ..context import Context
from ..contract import Exit, Outcome
from ..devices import DeviceScanner


def check(context: Context) -> Outcome:
    if context.control.timeout is None:
        context = context.with_control(connection.patient(context.control, 0))
    scanner = DeviceScanner(context)
    device = scanner.find_adb(context.options.get("--serial")).require()
    outcome = su.confirm(context, scanner, device)
    outcome.data = {"granted": outcome.exit_code == Exit.DONE, **outcome.data}
    return outcome


def show_check(context: Context, outcome: Outcome) -> None:
    context.output.line(context.strings("efs.root.ok.title"))
