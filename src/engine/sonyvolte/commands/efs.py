from __future__ import annotations

from contextlib import suppress
from pathlib import Path

from .. import backup, device_work, diag, files, jobs, locks, plans, upload
from ..context import Context
from ..contract import EngineError, Exit, Outcome
from ..control import Cancelled, TimedOut
from ..device_work import DeviceTool
from ..devices import ADB, Device, DeviceScanner
from ..diag import DiagPort
from ..patches import SIMS, PatchCache, extended, sim_path
from ..process import ToolTimeout
from ..su import Root
from ..table import write_table
from ..upload import Sim, Uploader
from . import plan

ON = "on"
OFF = "off"


def diag_status(context: Context) -> Outcome:
    ports = diag.find_ports()
    return Outcome(data={"port": ports.state, "portName": ports.name})


def show_diag_status(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    rows = [(text("adv.diag.state.label"), text(f"adv.diag.state.{data['port']}"), data["portName"] or "")]
    write_table(context.output, rows)


def diag_setting(context: Context) -> Outcome:
    """루트 권한을 요청하지 않고 재부팅해도 남는 진단 포트 설정이 켜져 있는지만 본다."""
    setting = None
    try:
        scanner = DeviceScanner(context)
        choice = scanner.find_adb(context.options.get("--serial"))
        if choice.reason == "device-multiple":
            choice.require()
        if choice.target:
            setting = diag.read_setting(scanner, choice.target)
    except (TimedOut, ToolTimeout):
        pass
    except EngineError as error:
        if error.reason in ("tool-missing", "device-multiple"):
            raise
    return Outcome(data={"setting": diag.UNKNOWN if setting is None else ON if setting == "1" else OFF})


def show_diag_setting(context: Context, outcome: Outcome) -> None:
    context.output.line(f"{plans.DIAG_SETTING}: {outcome.data['setting']}")


def open_diag(context: Context) -> Outcome:
    options = context.options
    variant = options.get("--variant", plans.AUTO)
    # auto는 포트를 기다려 봐야 다음 명령어로 넘어갈지 정할 수 있다.
    waits = "--wait" in options or variant == plans.AUTO

    def body(tool: DeviceTool, job: jobs.Job) -> Outcome:
        root = Root(job, tool)
        if "--wait-root" in options:
            root.wait(options["--wait-root"])
        else:
            root.require()
        context.control.check()
        port = DiagPort(job, tool, root)
        name = None

        def work() -> Outcome:
            nonlocal name
            name = port.open(variant, options.get("--timeout", diag.WAIT_LIMIT) if waits else None)
            return Outcome()

        outcome = context.attempt(work)
        outcome.data |= {"variant": port.variant, "portName": name}
        return outcome

    return device_work.run(
        context,
        body,
        lambda _, device: plan.open_diag_plan(variant, device),
        plan.show,
        inputs={"variant": variant},
    )


def show_opened(context: Context, outcome: Outcome) -> None:
    name = outcome.data["portName"]
    text = context.strings
    context.output.line(text("efs.diag.log.found", port=name) if name else text("common.status.done"))


def close_diag(context: Context) -> Outcome:
    def body(tool: DeviceTool, job: jobs.Job) -> Outcome:
        root = Root(job, tool)
        root.wait()
        context.control.check()
        port = DiagPort(job, tool, root)
        item = port.close(context.options.get("--timeout"))
        job.add_values(diagReset=port.reset)
        outcome = Outcome(data={"diagReset": port.reset}, items=[item])
        if port.close_problem:
            outcome.exit_code, outcome.reason = Exit.FAILED, port.close_problem.reason
            outcome.args = port.close_problem.details
        return outcome

    return device_work.run(context, body, lambda _, device: plans.close_diag(device), plan.show)


def run_efs(context: Context) -> Outcome:
    """모뎀 데이터 백업, 진단 포트 개방, 업로드와 진단 포트 설정 되돌리기를 이어서 한다."""
    opens = context.options.get("--open-diag", plans.AUTO) == plans.AUTO
    return _upload(context, opens_diag=opens, closes_diag=True)


def upload_sim(context: Context) -> Outcome:
    """SIM 하나를 올린다. 진단 포트를 열거나 되돌리지 않는다."""
    return _upload(context, opens_diag=False, closes_diag=False)


def _upload(context: Context, *, opens_diag: bool, closes_diag: bool) -> Outcome:
    options, carriers = context.options, plan.chosen_sims(context.options)
    if "--yes" not in options:
        # 계획을 보고 승인하기 전에 올릴 수 없는 파일을 먼저 알린다.
        upload.verify_profiles(context, carriers)
    fixed = list(carriers) if "--sim" in options and "--fixed" in options else map(int, options.get("--fixed", ()))
    inputs = {
        **{f"sim{slot}": f"{sim_path(carrier, slot)}/" for slot, carrier in carriers.items()},
        "commit": options["--commit"],
        "bandset": "--bandset" in options,
        "fixed": list(fixed),
        "openDiag": opens_diag,
        "backup": "--no-backup" not in options,
    }

    def body(job: jobs.Job, device: Device) -> Outcome:
        try:
            with files.workspace(extended(context.folder.work)) as work:
                run = _Upload(job, device, carriers, inputs, work, opens_diag=opens_diag, is_batch=closes_diag)
                return run.execute()
        except OSError as error:
            raise EngineError("save-failed") from error

    return device_work.run_batch(
        context,
        body,
        lambda device: plan.upload_plan(context, device, carriers, opens_diag=opens_diag, closes_diag=closes_diag),
        plan.show,
        inputs=inputs,
        lock=(locks.DEVICE, locks.PATCHES),
    )


class _Upload:
    """run efs나 efs upload의 실행 한 번."""

    def __init__(
        self,
        job: jobs.Job,
        device: Device,
        carriers: dict[int, str],
        inputs: dict,
        work: Path,
        *,
        opens_diag: bool,
        is_batch: bool,
    ):
        self._job = job
        self._context = job.context
        self._device = device
        self._carriers = carriers
        self._inputs = inputs
        self._work = work
        self._opens_diag = opens_diag
        # run efs인지. 앞의 결과에 이어 하고 진단 포트 설정을 되돌린다.
        self._is_batch = is_batch
        self._sims = self._read_sims()
        self._backup: dict | None = None
        self._variant: str | None = None
        self._port: DiagPort | None = None
        self._uploader: Uploader | None = None
        self._folders: dict[int, Path] = {}
        self._has_started = False

    def _read_sims(self) -> dict[int, Sim]:
        earlier = upload.find_earlier(*self._job.earlier) if self._is_batch else {}
        if "--restart" in self._context.options:
            for slot in self._carriers:
                earlier.pop(slot, None)
        for slot, carrier in self._carriers.items():
            if slot not in earlier or earlier[slot].status == upload.WAITING:
                earlier[slot] = Sim(slot, carrier, upload.WAITING)
        return {slot: earlier.get(slot) or Sim(slot) for slot in SIMS}

    def execute(self) -> Outcome:
        job, outcome = self._job, self._context.attempt(self._run)
        reset = None
        has_written = job.has_written
        if has_written:
            for slot in self._carriers:
                if self._sims[slot].status == upload.WAITING:
                    job.skip(f"sim{slot}", upload.STEP, slot=slot, carrier=self._carriers[slot])
        else:
            self._sims = self._read_sims()
        if has_written and self._is_batch:
            job.keep_error()
            self._port.close()
            reset = self._port.reset
        chosen = [self._sims[slot] for slot in self._carriers]
        if has_written and self._backup["state"] in (backup.SAVED, backup.REUSED):
            if all(sim.status == jobs.DONE for sim in chosen):
                path = Path(self._backup["path"]).relative_to(self._context.folder.root)
                job.check("common.efs.backup.log.location", path=str(path))
        failed_backup, cause = outcome.data.pop("backup", None), outcome.data.pop("cause", None)
        self._backup = self._backup or failed_backup
        reason = outcome.reason
        # 이번에 고른 SIM을 모두 끝냈으면 중지해도 남긴 일이 없다.
        has_rest = any(sim.status == upload.WAITING for sim in chosen)
        is_stopped = has_rest and (outcome.exit_code == Exit.CANCELLED or job.stop_requested)
        outcome = upload.conclude(outcome, self._sims.values(), has_written, is_stopped)
        outcome.items = [sim.to_item(reason) for sim in chosen]
        outcome.data |= {"backup": self._backup} | ({"cause": cause} if cause else {})
        if self._is_batch:
            outcome.data |= {
                "sims": [sim.fields() for sim in self._sims.values()],
                "variant": self._variant,
                "diagReset": reset,
                "connectionLost": has_written and (reason == "device-lost" or self._has_lost()),
            }
        # 여기까지 가지 못한 실행은 같은 기록에 앞서 남긴 값을 바꾸지 않는다.
        if self._backup:
            job.add_values(backup=self._backup, cause=cause)
        if reset:
            job.add_values(diagReset=reset)
        return outcome

    def _has_lost(self) -> bool:
        return self._port.is_lost or (self._uploader is not None and self._uploader.is_lost)

    def _run(self) -> Outcome:
        job, options = self._job, self._context.options
        tool = device_work.recheck(job, self._device.serial, ADB, self._check)
        root = Root(job, tool)
        self._port = DiagPort(job, tool, root)
        if "--wait-root" in options:
            root.wait(options["--wait-root"])
        if self._backup is None:
            self._backup = backup.create(job, tool, root)
        self._context.control.check()
        if self._opens_diag and diag.find_ports().state == diag.CLOSED:
            root.require()
            self._context.control.check()
            self._start()
            try:
                seconds = options.get("--diag-timeout", diag.WAIT_LIMIT)
                self._port.open(plans.AUTO, seconds, reconnects=True)
            finally:
                self._variant = self._port.variant
                job.add_inputs(variant=self._variant)
        self._uploader = Uploader(job, tool, upload.find_efs_tools(self._context))
        for slot in self._carriers:
            # 업로드 단계를 시작하기 전이라 기다리는 동안 중지할 수 있다.
            with suppress(Cancelled):
                self._port.finder.find(self._context.control.limited(None))
            if job.stop_requested:
                if not job.has_written:
                    raise Cancelled
                break
            if not self._has_started:
                self._start()
            self._uploader.upload(self._sims[slot], self._folders[slot])
        return Outcome()

    def _start(self) -> None:
        """첫 기록 단계를 시작한다. 이제부터 이번에 고른 SIM은 이번 결과를 쓴다."""
        self._has_started = True
        removed = {}
        for slot, sim in self._sims.items():
            if slot not in self._carriers and sim.status == upload.WAITING and not sim.has_started:
                # 앞에서 골랐지만 한 번도 기록하지 않고 '패치 안 함'으로 바꿨다.
                self._sims[slot] = Sim(slot)
                removed[f"sim{slot}"] = None
        for slot, carrier in self._carriers.items():
            self._sims[slot] = Sim(slot, carrier, upload.WAITING)
        self._job.start_uploads(self._carriers, removed)

    def _check(self, tool: DeviceTool) -> None:
        """기록하기 전에 확인할 수 있는 것을 모두 확인하고 올릴 폴더까지 만든다."""
        context = self._context
        upload.verify_profiles(context, self._carriers)
        self._job.add_inputs(source=PatchCache(context.folder, context.control).describe(self._inputs["commit"]))
        upload.find_efs_tools(context)
        ports = diag.find_ports()
        if not self._opens_diag and ports.state == diag.CLOSED:
            raise EngineError("diag-not-found")
        if ports.state == diag.UNKNOWN:
            raise EngineError("diag-multiple")
        self._folders = upload.prepare(context, self._carriers, self._inputs["fixed"], self._work)
        if "--no-backup" in context.options:
            self._backup = backup.is_off()
        else:
            serial, record_id = tool.device.serial, self._job.record_id
            self._backup = backup.find_saved(context.folder, record_id, serial, context.control)
