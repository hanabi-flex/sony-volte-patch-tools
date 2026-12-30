from __future__ import annotations

import os

from .. import firmware, human, jobs, sin, tools
from ..context import Context
from ..contract import EngineError, Exit, Outcome, output_exists
from ..process import ToolTimeout
from . import plan

_DELETE_LIMIT = 120.0

_CHECK_TEXT = {
    firmware.NO_SIN: "tools.update.folder.nosin",
    firmware.READ_ONLY: "tools.update.folder.readonly",
    firmware.UNSAFE: "tools.update.folder.unsafe",
}


def inspect_folder(context: Context) -> Outcome:
    found = firmware.inspect(context.options["--folder"], context.folder, context.control)
    return Outcome(
        data={
            "check": found.check,
            "sinCount": found.count(firmware.SIN),
            "modemCount": found.count(firmware.MODEM),
            "dspCount": found.count(firmware.DSP),
            "hasTaDump": found.has_ta_dump,
        }
    )


def show_folder(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    if data["check"] in _CHECK_TEXT:
        context.output.line(text(_CHECK_TEXT[data["check"]]))
    else:
        context.output.line(text("tools.update.folder.summary", count=data["sinCount"]))


def convert_sin(context: Context) -> Outcome:
    options = context.options
    source, overwrites = options["--input"], "--overwrite" in options
    output = sin.output_path(source, options["--output"])
    if not overwrites and os.path.lexists(output):
        raise output_exists(output.name)

    def convert(job: jobs.Job) -> Outcome:
        with job.step("convert", "common.step.convert", jobs.READ):
            job.progress("convert", None)
            return Outcome(data=sin.convert(job, source, output, overwrites))

    return jobs.run(context, convert, inputs={"file": source.name, "output": output.name})


def show_converted(context: Context, outcome: Outcome) -> None:
    context.output.line(context.strings("adv.sin.result.ok", file=outcome.data["path"]))


def prepare_update(context: Context) -> Outcome:
    options = context.options
    planned = plan.prepare_update(context)

    def prepare(job: jobs.Job) -> Outcome:
        cleanup = firmware.plan_from(options, context.settings, context.folder, context.control)
        # --expect-plan이 없어도 방금 보이거나 검사한 목록과 같아야 한다.
        cleanup.require(planned.data["planHash"])
        return _Preparation(job, cleanup).run()

    chosen = [name for name in ("--keep-data", "--exclude", "--keep-only", "--newflasher") if name in options]
    return jobs.run(
        context,
        prepare,
        plan=lambda _: planned,
        show_plan=plan.show,
        inputs={
            "folder": str(options["--folder"]),
            "options": [f"{name} {','.join(options[name])}" if options[name] is not True else name for name in chosen],
        },
    )


class _Preparation:
    """검사를 마친 폴더의 정리와 newflasher 준비 한 번."""

    def __init__(self, job: jobs.Job, cleanup: firmware.Cleanup):
        self._job = job
        self._cleanup = cleanup
        options = job.context.options
        self._keeps_only = "--keep-only" in options
        self._has_newflasher = "--newflasher" in options
        self._newflasher: bytes | EngineError = b""
        # 삭제 항목의 id와 패턴. 모뎀 정리는 전체가 한 항목이다.
        self._groups: dict[str, tuple[str, ...]] = {"delete": ()} if self._keeps_only else {}
        if "--keep-data" in options:
            self._groups["keep-data"] = firmware.KEEP_DATA
        for name, pattern in firmware.IMAGES.items():
            if name in options.get("--exclude", ()):
                self._groups[name] = (pattern,)
        # 진행률은 옵션으로, 모뎀 정리는 파일로 센다.
        self._total = (cleanup.files if self._keeps_only else len(self._groups)) + self._has_newflasher
        self._finished = 0
        self._limit = job.idle_limit(_DELETE_LIMIT)
        self._timer = jobs.IdleTimer(self._limit)
        self._items: list[dict] = []
        self._deleted: list[firmware.Deletion] = []
        self._run_patterns: list[str] = []
        self._left_files, self._left_folders = cleanup.files, cleanup.folders
        self._is_stopped = False
        self._problem: EngineError | None = None

    def run(self) -> Outcome:
        if self._has_newflasher:
            # 정리하는 동안 zip이 없어지거나 바뀔 수 있어 먼저 읽는다. 읽지 못했으면 정리를 마친 뒤 알린다.
            self._read_newflasher()
            # 읽는 시간은 지운 항목이 없는 시간에 넣지 않는다.
            self._timer.moved()
        for step_id, patterns in self._groups.items():
            self._clean(step_id, patterns)
        if self._has_newflasher:
            self._prepare_newflasher()
        code = jobs.exit_code(self._items, self._is_stopped)
        if code in (Exit.PARTIAL, Exit.FAILED):
            # 맞는 파일이 없던 옵션만 마쳤으면 바뀐 것이 없으므로 실패다.
            code = Exit.PARTIAL if self._has_changed else Exit.FAILED
        problem = self._problem if code in (Exit.PARTIAL, Exit.FAILED) else None
        return Outcome(
            code,
            problem.reason if problem else None,
            problem.details if problem else {},
            data=self._data(),
            items=self._items,
        )

    @property
    def _has_changed(self) -> bool:
        return bool(self._deleted) or any(
            item["id"] == "newflasher" and item["status"] == jobs.DONE for item in self._items
        )

    def _data(self) -> dict:
        folders = sum(1 for deletion in self._deleted if deletion.item.is_folder)
        return {
            "deleted": [
                {"pattern": pattern, "count": sum(1 for deletion in self._deleted if deletion.pattern == pattern)}
                for pattern in self._run_patterns
            ],
            "kept": [{"pattern": pattern, "count": count} for pattern, count in self._cleanup.keeps.items()],
            "deletedFiles": len(self._deleted) - folders,
            "deletedDirs": folders,
            # 파일을 모두 지웠는데 폴더만 남았으면 그 수라도 알린다.
            "remaining": self._left_files or self._left_folders,
        }

    def _clean(self, step_id: str, patterns: tuple[str, ...]) -> None:
        name_key = "common.step.prepare.delete" if patterns else "common.step.prepare"
        args = {"pattern": ", ".join(patterns)} if patterns else {}
        if self._skips(step_id, name_key, args):
            return
        self._run_patterns += patterns
        with self._job.step(step_id, name_key, **args) as step:
            try:
                step.status = self._delete_all(step_id, patterns)
            except ToolTimeout:
                self._job.timeout_verdict(self._limit)
                step.status = jobs.UNKNOWN
                self._problem = EngineError("timeout")
        reason = {jobs.FAILED: "command-failed", jobs.UNKNOWN: "timeout"}.get(step.status)
        self._items.append(jobs.item(step_id, name_key, step.status, reason, **args))
        if not self._keeps_only and step.status != jobs.UNKNOWN:
            self._advance(step_id)

    def _delete_all(self, step_id: str, patterns: tuple[str, ...]) -> str:
        status = jobs.DONE
        for deletion in self._cleanup.deletions:
            if patterns and deletion.pattern not in patterns:
                continue
            if self._keeps_only and self._job.stop_requested:
                self._is_stopped = True
                return jobs.SKIPPED
            self._timer.check()
            if not self._delete(deletion):
                status = jobs.FAILED
            if self._keeps_only and not deletion.item.is_folder:
                self._advance(step_id)
        return status

    def _delete(self, deletion: firmware.Deletion) -> bool:
        """지우지 못한 항목은 로그에 남기고 넘어간다."""
        item = deletion.item
        try:
            firmware.delete(self._cleanup.root, item)
        except FileNotFoundError:
            # 그사이 다른 프로그램이 지웠다. 남은 것도 우리가 지운 것도 아니다.
            pass
        except OSError as error:
            self._job.output(f"{item.path}: {error.strerror}", jobs.ERROR)
            details = {"command": "firmware prepare-update", "code": error.winerror}
            self._problem = self._problem or EngineError("command-failed", details)
            return False
        else:
            self._deleted.append(deletion)
            self._job.output(item.path)
            self._timer.moved()
        if item.is_folder:
            self._left_folders -= 1
        else:
            self._left_files -= 1
        return True

    def _read_newflasher(self) -> None:
        context = self._job.context
        try:
            self._newflasher = firmware.read_newflasher(context.settings, context.folder)
        except EngineError as error:
            self._newflasher = error

    def _prepare_newflasher(self) -> None:
        step_id, name_key = "newflasher", "common.step.prepare.newflasher"
        if self._skips(step_id, name_key, {}):
            return
        reason = None
        with self._job.step(step_id, name_key) as step:
            try:
                if isinstance(self._newflasher, EngineError):
                    raise self._newflasher
                firmware.put_newflasher(self._newflasher, self._cleanup.root)
                self._job.output(tools.NEWFLASHER_NAME)
            except EngineError as error:
                self._job.verdict("tools.update.error.newflasher.missing", jobs.ERROR)
                step.status, reason = jobs.FAILED, error.reason
                self._problem = self._problem or error
            except OSError as error:
                self._job.output(f"{tools.NEWFLASHER_NAME}: {error.strerror}", jobs.ERROR)
                step.status, reason = jobs.FAILED, "command-failed"
                details = {"command": tools.NEWFLASHER_NAME, "code": error.winerror}
                self._problem = self._problem or EngineError(reason, details)
        self._items.append(jobs.item(step_id, name_key, step.status, reason))
        self._advance(step_id)

    def _skips(self, step_id: str, name_key: str, args: dict) -> bool:
        """앞에서 멈췄거나 취소를 받았으면 이 항목을 건너뜀으로 남긴다."""
        statuses = [item["status"] for item in self._items]
        is_blocked = jobs.UNKNOWN in statuses or (self._keeps_only and any(status != jobs.DONE for status in statuses))
        if not is_blocked:
            if not self._job.stop_requested:
                return False
            self._is_stopped = True
        self._job.skip(step_id, name_key, **args)
        self._items.append(jobs.item(step_id, name_key, jobs.SKIPPED, **args))
        return True

    def _advance(self, step_id: str) -> None:
        self._finished += 1
        self._job.progress(step_id, self._finished / self._total, self._finished, self._total)


def show_prepared(context: Context, outcome: Outcome) -> None:
    text, output, data = context.strings, context.output, outcome.data
    if not outcome.items:
        # 확인이 필요해 실행하지 않았다.
        return
    human.show_items(context, outcome)
    for row in data["deleted"]:
        output.line(text("tools.update.result.item", **row))
    for row in data["kept"]:
        output.line(text("tools.update.result.kept", **row))
    if data["kept"]:
        output.line(text("tools.update.result.deleted", files=data["deletedFiles"], dirs=data["deletedDirs"]))
    if data["remaining"]:
        output.line(text("tools.update.result.remain", count=data["remaining"]))
