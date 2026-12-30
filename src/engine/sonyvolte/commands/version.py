from __future__ import annotations

from functools import partial

from .. import __version__, tools
from ..context import Context
from ..contract import Outcome
from ..table import write_table

# 앱이 이 명령을 10초로 부르므로 모든 도구가 멈춰도 그 안에 답하도록 함께 검사한다.
_TOOL_TIMEOUT = 5.0


def run(context: Context) -> Outcome:
    folder = context.folder
    app = folder.version
    found = context.control.run_all([partial(_tool, context, tool_id) for tool_id in tools.IDS])
    return Outcome(
        data={
            "app": app,
            "engine": __version__,
            "cli": __version__,
            "compatible": app == __version__,
            "tools": found,
            "cliPath": str(folder.cli) if folder.cli.is_file() else None,
            "skillPath": str(folder.skill) if folder.skill.is_dir() else None,
        }
    )


def _tool(context: Context, tool_id: str) -> dict:
    if tool_id == "newflasher" and not context.settings["tools.newflasher"]:
        # 앱이 넣은 것이 없어 고르지 않았으면 볼 파일도 없다.
        return {"id": tool_id, "path": None, "version": None, "state": "none", "reason": None}
    tool = tools.locate(tool_id, context.settings, context.folder)
    inspection = tools.inspect(tool_id, tool.path, context.control, _TOOL_TIMEOUT)
    return {
        "id": tool_id,
        "path": str(tool.path),
        "version": inspection.display_version,
        "state": {None: "ok", tools.FILE_MISSING: "missing"}.get(inspection.problem, "invalid"),
        "reason": "timeout" if inspection.timed_out else inspection.problem,
    }


def show(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    unknown = text("common.device.model.unknown")
    rows = [
        (text("settings.version.app"), data["app"] or unknown),
        (text("settings.version.engine"), data["engine"]),
        (text("settings.version.cli"), data["cli"]),
    ]
    rows += [
        (text(f"settings.tools.{tool['id']}"), _tool_text(context, tool, unknown), tool["path"] or "")
        for tool in data["tools"]
    ]
    rows += [
        (text("cli.version.clipath"), data["cliPath"] or text("common.status.none")),
        (text("settings.skill.path"), data["skillPath"] or text("common.status.none")),
    ]
    write_table(context.output, rows)
    if not data["compatible"]:
        context.output.notice(text("cli.version.mismatch"))


def _tool_text(context: Context, tool: dict, unknown: str) -> str:
    if tool["state"] == "ok":
        return tool["version"] or unknown
    if tool["state"] == "none":
        return context.strings("common.status.none")
    return context.strings("cli.tool.missing" if tool["state"] == "missing" else "cli.tool.invalid")
