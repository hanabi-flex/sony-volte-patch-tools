"""
지금 부팅한 이미지가 순정인지의 판정(docs/gui-planning.md '부팅 이미지 확인').

부트로더가 알린 부팅 해시를 같은 기기에서 루트로 읽어 둔 기준과 비교한다. 기기를 바꾸지 않고 루트 권한도 요청하지 않는다.
"""

from __future__ import annotations

import re
from dataclasses import asdict, dataclass

from . import bootimage, stock
from .context import Context
from .contract import EngineError
from .control import TimedOut
from .devices import Choice, Device, DeviceScanner
from .process import ToolTimeout
from .steps import read_step

STOCK = "stock"
MODIFIED = "modified"
UNKNOWN = "unknown"

ROOTED = "rooted"
NO_DIGEST = "no-digest"
NO_REFERENCE = "no-reference"
FIRMWARE_CHANGED = "firmware-changed"
UNCONFIRMED = "unconfirmed"
DIGEST = "digest"
TIMEOUT = "timeout"
NOT_CONNECTED = "not-connected"

# 확인 전체의 제한 시간. 제안값이다.
LIMIT = 10.0

STEP = ("bootimage", "common.step.bootimage")

# 기준에 있으면 부트로더도 해시를 알려야 하는 파티션.
REQUIRED = ("boot", "init_boot", "vendor_boot", "vendor_kernel_boot", "dtbo")
REPLACEABLE = stock.REPLACEABLE

BUILD = "ro.build.display.id"
VBMETA_DIGEST = "ro.boot.vbmeta.digest"

# 셸의 종료 코드는 su를 못 찾은 것과 연결이 끊긴 것을 가리지 못하므로 답을 글자로 받는다.
COMMAND = "command -v su >/dev/null 2>&1 && echo yes || echo no; getprop"

# 제한 시간은 Control이 재므로 도구에는 사실상 제한을 두지 않는다.
_NO_LIMIT = 24 * 60 * 60.0

_PROPERTY = re.compile(r"^\[([^\]]+)\]: \[(.*)\]$", re.MULTILINE)
# 맨 위의 ro.boot.vbmeta.digest와 public_key_digest는 파티션의 해시가 아니다.
_BOOT_DIGEST = re.compile(r"ro\.boot\.vbmeta\.([^.]+)\.digest")


@dataclass(frozen=True)
class Result:
    state: str
    cause: str | None = None
    # 기준과 다른 파티션.
    partitions: tuple[str, ...] = ()
    # 앞서 순정이 아니었고 아직 순정으로 확인하지 못한 파티션.
    left: tuple[str, ...] = ()
    unrooted: dict | None = None

    def fields(self) -> dict:
        return asdict(self)


def run(context: Context, device: Device | None = None) -> Result:
    """device가 없으면 --serial의 기기를 찾는다. context의 제한 시간을 넘기면 cause가 timeout이다."""
    serial = device.serial if device else context.options.get("--serial")
    with read_step(context, *STEP) as step:
        try:
            scanner = DeviceScanner(context)
            if device is None:
                choice = scanner.find_adb(serial)
                serial, device = serial or serial_of(choice), choice.target
            if device:
                return _check(context, scanner, device)
            cause = NOT_CONNECTED
        except (TimedOut, ToolTimeout):
            cause = TIMEOUT
        except EngineError as error:
            if error.reason in ("tool-missing", "device-multiple"):
                raise
            cause = NOT_CONNECTED
        step.status = "failed"
        return unknown(context, serial, cause)


def serial_of(choice: Choice) -> str | None:
    """대상 기기의 시리얼. 쓸 수 없는 기기라도 하나뿐이면 안다. 여러 대이면 device-multiple로 끝낸다."""
    if choice.reason == "device-multiple":
        choice.require()
    if choice.target:
        return choice.target.serial
    return choice.related[0].serial if len(choice.related) == 1 else None


def unknown(context: Context, serial: str | None, cause: str) -> Result:
    """기기의 답을 받지 못했다. 지금 빌드를 모르므로 저장된 것을 그대로 알린다."""
    saved = stock.load(context.folder, serial) if serial else {"modified": None, "unrooted": None}
    return _result(context, saved, None, frozenset(), UNKNOWN, cause)


def parse_properties(output: str) -> dict[str, str]:
    """getprop의 출력에서 값이 있는 것. BUILD에는 빌드 번호만 남긴다."""
    properties = {name: value.strip() for name, value in _PROPERTY.findall(output) if value.strip()}
    if BUILD in properties:
        properties[BUILD] = bootimage.read_build(properties[BUILD])
    return properties


def boot_digests(properties: dict[str, str]) -> dict[str, str]:
    """부트로더가 알린 파티션별 해시."""
    found = ((_BOOT_DIGEST.fullmatch(name), value) for name, value in properties.items())
    return {match[1]: value.lower() for match, value in found if match}


def _check(context: Context, scanner: DeviceScanner, device: Device) -> Result:
    completed = scanner.shell(device, (COMMAND,), _NO_LIMIT)
    answer, _, output = completed.stdout.partition("\n")
    has_su, properties = answer.strip(), parse_properties(output)
    if has_su != "yes" and (has_su != "no" or completed.exit_code != 0 or not properties):
        is_connected = scanner.find_adb(device.serial).target is not None
        return unknown(context, device.serial, UNCONFIRMED if is_connected else NOT_CONNECTED)
    saved = stock.load(context.folder, device.serial)
    confirmed = _confirmed(properties, saved["reference"])
    verdict = _judge(has_su == "yes", properties, saved, confirmed)
    return _result(context, saved, properties.get(BUILD), confirmed, *verdict)


def _judge(
    is_rooted: bool, properties: dict[str, str], saved: dict, confirmed: frozenset[str]
) -> tuple[str, str | None, tuple[str, ...]]:
    """state, cause와 기준과 다른 파티션. 규칙의 표를 위에서부터 따른다."""
    reported, reference = boot_digests(properties), saved["reference"]
    if is_rooted:
        return MODIFIED, ROOTED, ()
    if not reported:
        return UNKNOWN, NO_DIGEST, ()
    if reference is None:
        return UNKNOWN, NO_REFERENCE, ()
    build = properties.get(BUILD)
    if build != reference["build"] or VBMETA_DIGEST not in properties:
        return UNKNOWN, FIRMWARE_CHANGED, ()
    if not _is_same_vbmeta(properties, reference):
        return UNKNOWN, UNCONFIRMED, ()
    expected = reference["partitions"]
    changed = [
        name
        for name, digest in sorted(reported.items())
        if name in expected and name not in REPLACEABLE and digest != expected[name]
    ]
    if changed:
        return MODIFIED, DIGEST, tuple(changed)
    # 알린 해시가 모두 기준과 같고, 있어야 할 해시와 앞서 순정이 아니거나 읽지 못한 파티션이 모두 그 안에 있어야 한다.
    required = {name for name in REQUIRED if name in expected}
    needed = {*required, *reported, *reference["unread"], *stock.modified_in(saved, build)}
    return (STOCK, None, ()) if required and needed <= confirmed else (UNKNOWN, UNCONFIRMED, ())


def _confirmed(properties: dict[str, str], reference: dict | None) -> frozenset[str]:
    """부팅 해시가 기준과 같은 파티션. 루트를 숨기는 모듈이 값을 바꿨을 수 있으면 아무것도 믿지 않는다."""
    is_hidden = (
        properties.get("ro.boot.flash.locked") == "1" or properties.get("ro.boot.verifiedbootstate") == "green"
    )
    if reference is None or is_hidden or not _is_same_vbmeta(properties, reference):
        return frozenset()
    expected = reference["partitions"]
    return frozenset(name for name, digest in boot_digests(properties).items() if expected.get(name) == digest)


def _is_same_vbmeta(properties: dict[str, str], reference: dict) -> bool:
    """기준이 지금 펌웨어의 것인지."""
    is_same_build = properties.get(BUILD) == reference["build"]
    return is_same_build and properties.get(VBMETA_DIGEST, "").lower() == reference["vbmetaDigest"]


def _result(
    context: Context,
    saved: dict,
    build: str | None,
    confirmed: frozenset[str],
    state: str,
    cause: str | None,
    partitions: tuple[str, ...] = (),
) -> Result:
    context.log_detail |= {"state": state, "cause": cause}
    unrooted = saved["unrooted"]
    if unrooted and stock.is_same_build(unrooted["build"], build):
        unrooted = {name: unrooted[name] for name in ("partition", "at")}
    else:
        unrooted = None
    left = tuple(name for name in stock.modified_in(saved, build) if name not in confirmed)
    return Result(state, cause, partitions, left, unrooted)
