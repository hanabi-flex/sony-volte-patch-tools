from __future__ import annotations

from .. import history, records, recordtext, supportlog
from ..context import Context
from ..contract import Outcome, invalid_args
from ..history import History
from ..table import write_table

_REASON_KEYS = {
    history.DISCONNECTED: "unroot.efscheck.body",
    history.INTERRUPTED: "unroot.efscheck.body.interrupted",
}
_INPUTS = ("partition", "file", "sim1", "sim2", "source", "items")


def list_records(context: Context) -> Outcome:
    found, unreadable = History(context.folder, context.control).load_all()
    # 아직 실행 중인 작업은 결과가 없어 넣지 않는다(V06-01 '기록 단위와 저장 항목').
    shown = [record.fields() for record in found if record.outcome]
    context.log_detail["records"] = len(shown)
    return Outcome(data={"records": shown, "unreadable": unreadable})


def show_record(context: Context) -> Outcome:
    if len(context.values) != 1 or not history.is_id(context.values[0]):
        raise invalid_args("id")
    return Outcome(data=History(context.folder, context.control).load(context.values[0]).details())


def efs_status(context: Context) -> Outcome:
    known, _ = History(context.folder, context.control).load_all()
    found = history.find_efs_problem(known, context.options["--serial"])
    if found is None:
        return Outcome(data={"record": None})
    record, reason = found
    return Outcome(
        data={
            "record": {
                "id": record.id,
                "model": record.device.get("model"),
                "maskedSerial": record.device.get("maskedSerial"),
                "startedAt": record.fields()["startedAt"],
                "reason": reason,
            }
        }
    )


def finish_record(context: Context) -> Outcome:
    if len(context.values) != 1 or not history.is_id(context.values[0]):
        raise invalid_args("id")
    options = context.options
    key = options.get("--message-key")
    if "--message-args" in options and not key:
        raise invalid_args("--message-args")
    message = (key, options.get("--message-args", {})) if key else None
    records.finish(context, context.values[0], options["--outcome"], message)
    return Outcome(history_id=context.values[0])


def export_records(context: Context) -> Outcome:
    if not context.values or not all(history.is_id(value) for value in context.values):
        raise invalid_args("id")
    known = History(context.folder, context.control)
    # 실행 중인 기록도 지금까지 저장한 내용을 내보낸다.
    chosen = [known.load(record_id) for record_id in dict.fromkeys(context.values)]
    chosen.sort(key=lambda record: (record.started_at, record.id))
    pc = supportlog.environment(context) if "--include-env" in context.options else None
    supportlog.write(context.options["--output"], supportlog.build(context, chosen, pc))
    return Outcome()


def show_exported(context: Context, outcome: Outcome) -> None:
    context.output.line(context.strings("history.export.saved", path=context.options["--output"]))


def print_list(context: Context, outcome: Outcome) -> None:
    text, found = context.strings, outcome.data["records"]
    if found:
        rows = [
            (
                record["id"],
                text.date_time(record["startedAt"]),
                recordtext.outcome(text, record),
                recordtext.task(text, record),
            )
            for record in found
        ]
        write_table(context.output, rows)
    else:
        context.output.line(text("history.empty.list"))
    if outcome.data["unreadable"]:
        context.output.notice(f"{text('history.error.title')}: {outcome.data['unreadable']}")


def print_record(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    context.output.line(recordtext.task(text, data))
    rows = [
        (text("history.field.result"), recordtext.outcome(text, data)),
        (text("history.field.started"), text.date_time(data["startedAt"])),
        (text("history.field.source"), recordtext.source(text, data)),
    ]
    duration = recordtext.duration(text, data)
    if duration:
        rows.append((text("history.field.duration"), duration))
    if data.get("exitCode") is not None:
        rows.append((text("history.field.exitcode"), data["exitCode"]))
    device = data.get("device")
    if device:
        model = device.get("model") or text("common.device.model.unknown")
        rows.append((text("history.field.device"), f"{model} {device.get('maskedSerial') or ''}"))
    inputs = data.get("inputs") or {}
    for name in _INPUTS:
        if inputs.get(name):
            values = inputs[name] if isinstance(inputs[name], list) else [inputs[name]]
            rows.append((text(f"history.field.input.{name}"), ", ".join(text(str(value)) for value in values)))
    write_table(context.output, rows)

    if data.get("steps"):
        context.output.line()
        context.output.line(text("history.steps.title"))
        steps = [recordtext.step(text, step) for step in data["steps"]]
        write_table(context.output, [(f"  {name}", status) for name, status in steps])
    _print_error(context, data.get("error"))


def print_efs_status(context: Context, outcome: Outcome) -> None:
    text, record = context.strings, outcome.data["record"]
    if record is None:
        context.output.line(text("common.status.none"))
        return
    unknown = text("common.device.model.unknown")
    rows = [
        (text("unroot.efscheck.device"), f"{record['model'] or unknown} {record['maskedSerial'] or ''}"),
        (text("unroot.efscheck.time"), text.date_time(record["startedAt"])),
        ("id", record["id"]),
    ]
    write_table(context.output, rows)
    context.output.line(text(_REASON_KEYS[record["reason"]]))


def _print_error(context: Context, error: dict | None) -> None:
    if not error:
        return
    text = context.strings
    if error.get("messageKey"):
        context.output.line()
        context.output.line(text(error["messageKey"], **text.resolve(error.get("messageArgs"))).partition("\n")[0])
    if error.get("command"):
        context.output.line(f"{text('history.field.command')}: {error['command']}")
    for line in error.get("output") or []:
        context.output.line(f"  {line}")
