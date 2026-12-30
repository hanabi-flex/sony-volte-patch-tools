"""
EFS 업로드(docs/gui-planning.md '업로드 직전의 기기 확인', '밴드셋과 고정 패치', '묶음 실행 명령'의 이어 하기).
"""

from __future__ import annotations

import re
import time
from collections.abc import Iterable, Mapping
from dataclasses import dataclass
from pathlib import Path

from . import diag, files, history, jobs, patches, plans, tools
from .context import Context
from .contract import EngineError, Exit, Outcome
from .device_work import DeviceTool
from .devices import DeviceScanner
from .patches import PatchCache, sim_path
from .process import ToolTimeout

STEP = "common.step.efs.upload"

# SIM별 결과. 단계의 상태에 더해 쓰는 값.
WAITING = "waiting"

_IDLE_LIMIT = 120.0

# EfsTools의 종료 코드. 모두 올렸지만 바로 다시 읽은 내용이 다른 파일이 있다. 모뎀이 바로 바꾸는 파일도 있어 실패로
# 보지 않는다.
_DIFFERENT = 2
# 진단 포트를 끝내 열지 못했다. 기기에 보낸 것은 없다.
_NOT_OPENED = 3

# 드라이버를 처음 설치하는 PC에서는 포트가 나타난 직후에 여는 것이 거부될 수 있다. EfsTools는 사용 중인 포트만 다시 연다.
_OPEN_LIMIT = 10.0
_OPEN_INTERVAL = 1.0

_FIXED = "nv/item_files/mcfg/mcfg_autoselect_by_uim"

# 파일 이름에 든 말을 오류로 보지 않도록 따옴표로 묶은 것과 경로를 뺀 나머지에서 찾는다.
_NAMES = re.compile(r"\"[^\"]*\"|'[^']*[\\/][^']*'|\S*[\\/]\S*")
_ERROR_WORDS = re.compile(r"\b(?:error|can't|cannot|exception|not open(?:ed)?)\b", re.IGNORECASE)
# EfsTools가 알리기만 하고 실패로 보지 않는 것. 뒤에 붙는 설명에 오류를 뜻하는 말이 있을 수 있어 먼저 본다.
_WARNING = re.compile(
    r"NV item \d+ (?:was not written|differs after upload|could not be read back)|File '.*' differs after upload"
)


@dataclass
class Sim:
    """SIM 하나의 결과. carrier가 None이면 업로드하지 않는 SIM이다."""

    slot: int
    carrier: str | None = None
    status: str = jobs.SKIPPED
    # 같은 기록에서 업로드를 시작한 적이 있는지. 뒤의 실행이 건너뛰어도 기기에는 앞에서 올린 것이 남아 있다.
    has_started: bool = False

    def fields(self) -> dict:
        return {"slot": self.slot, "carrier": self.carrier, "status": self.status}

    def to_item(self, reason: str | None) -> dict:
        """reason은 이번 실행이 실패한 이유다."""
        status = jobs.SKIPPED if self.status == WAITING else self.status
        is_problem = status in (jobs.FAILED, jobs.UNKNOWN)
        args = {"slot": self.slot, "carrier": self.carrier}
        return jobs.item(f"sim{self.slot}", STEP, status, reason if is_problem else None, **args)


def is_warning_line(line: str) -> bool:
    return _WARNING.match(line) is not None


def is_error_line(line: str) -> bool:
    return not is_warning_line(line) and _ERROR_WORDS.search(_NAMES.sub(" ", line)) is not None


def verify_profiles(context: Context, carriers: Mapping[int, str]) -> None:
    """고른 커밋의 파일이 받은 때와 같은지. 아니면 실행 직전의 재확인과 같은 이유로 끝난다."""
    options = context.options
    cache = PatchCache(context.folder, context.control)
    for slot, carrier in carriers.items():
        try:
            found = cache.verify(carrier, slot, options["--commit"])
        except OSError as error:
            raise EngineError("command-failed", {"command": "patches verify", "code": error.winerror}) from error
        mismatch = None
        if found.state == patches.MISSING:
            mismatch = "commit"
        elif found.state != patches.OK or ("--bandset" in options and not found.has_bandset):
            mismatch = "file"
        if mismatch:
            raise EngineError("recheck", {"carrier": carrier, "sim": slot}, data={"mismatch": mismatch})


def prepare(context: Context, carriers: Mapping[int, str], fixed: Iterable[int], work: Path) -> dict[int, Path]:
    """올릴 폴더를 SIM마다 work에 만든다. 캐시의 파일은 고치지 않는다. EfsTools에 넘길 경로를 돌려준다."""
    source = PatchCache(context.folder, context.control).files_of(context.options["--commit"])
    folders = {}
    try:
        for slot, carrier in carriers.items():
            origin, target = source / sim_path(carrier, slot), work / f"sim{slot}"
            for path in origin.rglob("*"):
                if path.is_file():
                    copied = target / path.relative_to(origin)
                    copied.parent.mkdir(parents=True, exist_ok=True)
                    files.copy(path, copied, context.control)
            if "--bandset" in context.options:
                bandset = target / Path(patches.bandset_path(carrier, slot)).relative_to(sim_path(carrier, slot))
                files.copy(source / patches.GLOBAL_BANDSET, bandset, context.control)
            if slot in fixed:
                name = target / (_FIXED if slot == 1 else f"{_FIXED}_Subscription01")
                name.parent.mkdir(parents=True, exist_ok=True)
                name.write_bytes(b"")
            # 260자가 넘는 경로의 표기(\\?\)는 EfsTools가 받는지 알 수 없다.
            folders[slot] = context.folder.work / work.name / target.name
    except OSError as error:
        raise EngineError("save-failed") from error
    return folders


def find_efs_tools(context: Context) -> Path:
    path = tools.locate("efstools", context.settings, context.folder).path
    if not tools.exists(path):
        raise EngineError("tool-missing", {"name": path.name})
    return path


class Uploader:
    """고른 SIM을 차례로 올린다. 하나라도 실패하면 남은 SIM은 하지 않는다."""

    def __init__(self, job: jobs.Job, tool: DeviceTool, efs_tools: Path):
        self._job = job
        self._tool = tool
        self._efs_tools = efs_tools
        self._has_uploaded = False
        self.is_lost = False

    def upload(self, sim: Sim, folder: Path) -> None:
        """결과는 sim에 남기고 실패하면 EngineError다. 시작하면 중지해도 끝까지 한다."""
        sim.status = jobs.FAILED
        with self._job.step(f"sim{sim.slot}", STEP, slot=sim.slot, carrier=sim.carrier):
            try:
                started = time.monotonic()
                while not self._run(sim, folder, self._check_target()):
                    # 아무것도 보내지 않았으므로 중지했으면 다시 하지 않는다.
                    if self._job.stop_requested or time.monotonic() - started >= _OPEN_LIMIT:
                        raise EngineError("diag-open-failed")
                    time.sleep(_OPEN_INTERVAL)
            except ToolTimeout:
                sim.status = jobs.UNKNOWN
                raise
            except EngineError as error:
                sim.status = jobs.UNKNOWN if error.reason in jobs.UNKNOWN_REASONS else jobs.FAILED
                raise
        sim.status = jobs.DONE

    def _check_target(self) -> str | None:
        """
        업로드할 진단 포트. 포트가 어느 시리얼의 것인지는 알 수 없으므로 대상 기기만 연결되어 있어야 한다. 이름을 읽지
        못했으면 None이다.
        """
        ports = diag.find_ports()
        if ports.state == diag.CLOSED:
            if not self._has_uploaded:
                raise EngineError("diag-not-found")
            self._lose()
        try:
            found = DeviceScanner(self._job.context.uncancelled()).scan(strict=False)
        except ToolTimeout:
            raise EngineError("command-failed", {"command": "adb devices"}) from None
        if ports.state != diag.OPEN or any(device.serial != self._tool.device.serial for device in found):
            raise EngineError("diag-multiple")
        if not found:
            self._lose()
        return ports.name

    def _run(self, sim: Sim, folder: Path, port: str | None) -> bool:
        """올렸으면 True, 진단 포트를 열지 못해 아무것도 보내지 않았으면 False다."""
        job = self._job
        shown = plans.upload_command(sim_path(sim.carrier, sim.slot))
        limit, has_error = job.idle_limit(_IDLE_LIMIT), False

        def is_error(line: str) -> bool:
            nonlocal has_error
            found = is_error_line(line)
            has_error = has_error or found
            return found

        job.progress(f"sim{sim.slot}", None)
        self._has_uploaded = True
        arguments = ("uploadDirectory", "-i", str(folder), "-o", "/", "-v", "--verify")
        if port:
            # 맡겨 두면 Windows에 먼저 등록된 Qualcomm 포트를 쓴다. 다른 칩의 포트일 수 있다. 쓰는 포트는 출력에 나온다.
            arguments += ("--serialPort", port)
        try:
            completed = job.run_tool(
                self._efs_tools,
                arguments,
                shown,
                limit,
                is_error=is_error,
                is_warning=is_warning_line,
                accepted=(0, _DIFFERENT),
            )
        except ToolTimeout:
            job.timeout_verdict(limit or 0)
            if self._is_disconnected():
                self._note_loss()
            raise
        has_uploaded = completed.exit_code in (0, _DIFFERENT)
        if has_uploaded:
            job.exit_code(completed.exit_code, jobs.NORMAL)
        if self._is_disconnected():
            self._lose()
        if not has_uploaded:
            job.verdict("common.log.verdict.exitcode", jobs.ERROR, code=completed.exit_code)
            if completed.exit_code == _NOT_OPENED:
                return False
            raise EngineError("command-failed", {"command": "EfsTools uploadDirectory", "code": completed.exit_code})
        if has_error:
            job.verdict("efs.upload.log.outputerror", jobs.ERROR)
            raise EngineError("output-error", {"command": "EfsTools uploadDirectory"})
        if completed.exit_code == _DIFFERENT:
            job.verdict("efs.upload.log.different", jobs.WARNING)
        return True

    def _is_disconnected(self) -> bool:
        return diag.find_ports().state == diag.CLOSED or not self._tool.is_connected()

    def _note_loss(self) -> None:
        self.is_lost = True
        self._job.lost_verdict()

    def _lose(self) -> None:
        self._note_loss()
        raise EngineError("device-lost")


def find_earlier(steps: list[dict], inputs: dict, uploads: list[dict]) -> dict[int, Sim]:
    """이어 쓰는 기록에서 앞서 올리기로 한 SIM의 결과. uploads는 첫 기록 단계를 시작한 실행이 고른 SIM이다."""
    sims: dict[int, Sim] = {}

    runs = list(uploads)
    for index, step in enumerate(steps):
        while runs and runs[0]["step"] <= index:
            run = runs.pop(0)
            slots = {chosen["slot"] for chosen in run["sims"]}
            # 기다리기만 하다가 고르지 않게 된 SIM은 뺀 것이다.
            sims = {slot: sim for slot, sim in sims.items() if slot in slots or sim.has_started}
            for chosen in run["sims"]:
                before = sims.get(chosen["slot"])
                has_started = before is not None and before.has_started
                sims[chosen["slot"]] = Sim(chosen["slot"], chosen["carrier"], WAITING, has_started)
        slot = (step.get("args") or {}).get("slot")
        if step["nameKey"] == STEP and slot in sims:
            sim = sims[slot]
            sim.status = jobs.UNKNOWN if step["status"] == "started" else step["status"]
            sim.has_started = sim.has_started or sim.status != jobs.SKIPPED
        elif step["nameKey"] == history.STEP_ROUND:
            # v0.29까지의 기록. 회차를 시작하고 중지한 SIM의 단계는 건너뜀으로 남아 있다.
            sim = sims.get(int(str(step["id"])[3]))
            if sim:
                sim.has_started = True
    for sim in sims.values():
        if sim.status == jobs.SKIPPED:
            sim.status = WAITING
    for slot in patches.SIMS:
        carrier = str(inputs.get(f"sim{slot}") or "").partition("/")[0]
        if slot not in sims and carrier in patches.CARRIERS:
            sims[slot] = Sim(slot, carrier, WAITING)
    return sims


def conclude(outcome: Outcome, sims: Iterable[Sim], has_written: bool, is_stopped: bool) -> Outcome:
    """첫 기록 단계를 시작했으면 앞서 마친 SIM까지 합쳐 종료 코드를 정한다. 이유는 이번 실행의 것이다."""
    if not has_written:
        return outcome
    statuses = [sim.status for sim in sims if sim.carrier]
    if all(status == jobs.DONE for status in statuses):
        outcome.exit_code = Exit.DONE
    elif is_stopped and outcome.reason is None:
        outcome.exit_code = Exit.CANCELLED
    else:
        outcome.exit_code = Exit.PARTIAL if jobs.DONE in statuses else Exit.FAILED
    if outcome.exit_code in (Exit.DONE, Exit.CANCELLED):
        outcome.reason, outcome.args = None, {}
    return outcome
