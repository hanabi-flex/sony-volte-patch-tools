"""
루트로 부팅 파티션과 vbmeta를 읽어 순정인지 본다(docs/gui-planning.md '부팅 이미지 확인'의 'boot inspect가 읽는 것').

기기에서는 읽는 명령(head, tail, blockdev, base64, sha256sum)만 실행한다. su -c 뒤를 큰따옴표로 감싸므로 명령에는 $, 백틱과
큰따옴표를 쓰지 않고, 기기에서 읽은 값 가운데 검사한 이름, 숫자와 8진수로 바꾼 salt만 넣는다.
"""

from __future__ import annotations

import base64
import re
from dataclasses import dataclass, field

from . import avb
from .avb import AvbError, HashDescriptor, Vbmeta
from .bootcheck import MODIFIED, REPLACEABLE, STEP, STOCK, UNKNOWN
from .context import Context
from .contract import EngineError
from .control import TimedOut
from .devices import Device, DeviceScanner
from .process import Completed, ToolTimeout
from .steps import read_step

VBMETA = "vbmeta"

# 승인받은 뒤에 읽고 계산하는 전체 시간. 제안값이다.
_LIMIT = 60.0
_CONNECTION_LIMIT = 10.0

_NAME = re.compile(r"[a-z0-9_][a-z0-9_-]*")
_SIZED = re.compile(r"([0-9]+)\n(.*)", re.DOTALL)
_SHA256SUM = re.compile(r"([0-9a-f]{64})(?: +-)?")


class _Unread(Exception):
    """파티션을 읽지 못했다. 순정이 아닌 것으로 보지 않는다."""


@dataclass
class Found:
    # 파티션마다의 판정.
    states: dict[str, str] = field(default_factory=lambda: {VBMETA: UNKNOWN})
    # 순정 내용의 해시. 읽지 않는 modem과 dsp의 것도 있다.
    expected: dict[str, str] = field(default_factory=dict)
    # 루트로 읽어 계산한 지금 내용의 해시.
    actual: dict[str, str] = field(default_factory=dict)
    # vbmeta와 체인된 vbmeta마다의 판정.
    vbmetas: dict[str, str] = field(default_factory=lambda: {VBMETA: UNKNOWN})
    # 읽은 vbmeta로 계산한 ro.boot.vbmeta.digest.
    vbmeta_digest: str | None = None


def read(context: Context, device: Device, suffix: str) -> Found:
    """
    루트를 승인받은 뒤에 부른다. suffix는 지금 부팅한 슬롯(_a, _b)이다. 제한 시간을 넘기면 끝난 파티션의 결과만 쓰고,
    기기 연결이 끊겼으면 device-lost로 끝낸다.
    """
    found = Found()
    limited = context.with_control(context.control.limited(_LIMIT))
    with read_step(context, *STEP) as step:
        try:
            _Reader(limited, device, suffix, found).run()
        except (TimedOut, ToolTimeout):
            _require_connection(context, device)
            context.log_detail["bootRead"] = "timeout"
            step.status = "failed"
    return found


class _Reader:
    def __init__(self, context: Context, device: Device, suffix: str, found: Found):
        self._context = context
        self._scanner = DeviceScanner(context)
        self._device = device
        self._suffix = suffix
        self._found = found
        self._descriptors: dict[str, HashDescriptor] = {}

    def run(self) -> None:
        found = self._found
        try:
            top = avb.parse_vbmeta(self._read_front(VBMETA))
        except (_Unread, AvbError):
            return
        found.states[VBMETA] = found.vbmetas[VBMETA] = _judge(top)
        chains = [chain for chain in top.chains if chain.partition not in REPLACEABLE]
        # 도중에 시간이 끝나도 결과에 있게 먼저 넣는다.
        found.vbmetas |= {chain.partition: UNKNOWN for chain in chains}
        found.states |= {chain.partition: UNKNOWN for chain in chains}
        self._add_descriptors(top)
        chained: dict[str, Vbmeta] = {}
        for chain in chains:
            name = chain.partition
            try:
                vbmeta, has_content = self._read_chained(name)
            except _Unread:
                continue
            except AvbError:
                # 모두 읽었지만 서명된 vbmeta가 없다.
                found.states[name] = found.vbmetas[name] = MODIFIED
                continue
            chained[name] = vbmeta
            state = found.vbmetas[name] = _judge(vbmeta, chain.public_key)
            if state == MODIFIED or not has_content:
                found.states[name] = state
            # 체인에 적힌 키가 아니면 다른 파티션의 기대값으로 쓰지 않는다.
            self._add_descriptors(vbmeta, None if vbmeta.public_key == chain.public_key else name)
        found.vbmeta_digest = avb.vbmeta_digest(top, chained)
        for name, digest in found.expected.items():
            # vbmeta가 틀린 파티션은 내용을 보지 않아도 순정이 아니다.
            if name in REPLACEABLE or found.states[name] == MODIFIED:
                continue
            try:
                found.actual[name] = self._read_digest(name)
            except _Unread:
                continue
            found.states[name] = STOCK if found.actual[name] == digest else MODIFIED

    def _add_descriptors(self, vbmeta: Vbmeta, only: str | None = None) -> None:
        """서명을 확인한 vbmeta의 기대값을 더한다. sha256이 아니면 읽어서 비교할 수 없다."""
        is_signed = avb.verify_signature(vbmeta)
        for descriptor in vbmeta.hashes:
            name = descriptor.partition
            if only not in (None, name) or name in self._descriptors:
                continue
            if name not in REPLACEABLE:
                self._found.states.setdefault(name, UNKNOWN)
            if is_signed and descriptor.algorithm == "sha256" and len(descriptor.digest) == 32:
                self._descriptors[name] = descriptor
                self._found.expected[name] = descriptor.digest.hex()

    def _read_chained(self, name: str) -> tuple[Vbmeta, bool]:
        """체인된 vbmeta와, 그 파티션에 vbmeta 말고 다른 내용이 있는지."""
        path = self._path(name)
        size, text = self._read_sized(path, f"{{ tail -c {avb.FOOTER_SIZE} {path} || echo ERR >&2; }} | base64")
        footer = avb.parse_footer(_decode(text, avb.FOOTER_SIZE))
        if footer is None:
            return avb.parse_vbmeta(self._read_front(name)), False
        end = footer.offset + footer.length
        if end > size - avb.FOOTER_SIZE:
            raise AvbError
        # head가 멈춘 뒤에 tail이 계속 쓰면 오류가 나므로 앞에서부터 끝까지 읽어 뒤를 남긴다.
        completed = self._run(f"{{ head -c {end} {path} || echo ERR >&2; }} | tail -c {footer.length} | base64")
        return avb.parse_vbmeta(_decode(completed.stdout, footer.length)), True

    def _read_front(self, name: str) -> bytes:
        completed = self._run(f"{{ head -c {avb.MAX_VBMETA} {self._path(name)} || echo ERR >&2; }} | base64")
        return _decode(completed.stdout)

    def _read_digest(self, name: str) -> str:
        """순정 이미지의 크기만큼 읽은 지금 내용의 해시. 부트로더와 같이 salt를 앞에 붙인다."""
        path, descriptor = self._path(name), self._descriptors[name]
        salt = "".join(f"\\{byte:03o}" for byte in descriptor.salt)
        content = f"printf '{salt}' && head -c {descriptor.image_size} {path}"
        size, text = self._read_sized(path, f"{{ {content} || echo ERR >&2; }} | sha256sum")
        digest = _SHA256SUM.fullmatch(text)
        if size < descriptor.image_size or not digest:
            raise _Unread
        return digest[1]

    def _path(self, name: str) -> str:
        if not _NAME.fullmatch(name):
            raise _Unread
        return f"/dev/block/by-name/{name}{self._suffix}"

    def _read_sized(self, path: str, command: str) -> tuple[int, str]:
        """파티션의 크기와, 이어서 실행한 command의 출력."""
        sized = _SIZED.fullmatch(self._run(f"blockdev --getsize64 {path} && {command}").stdout)
        if not sized:
            raise _Unread
        return int(sized[1]), sized[2].strip()

    def _run(self, command: str) -> Completed:
        # 기기의 셸이 su에 넘길 인수를 하나로 보게 문자열 하나로 넘긴다.
        completed = self._scanner.shell(self._device, (f'su -c "{command}"',), _LIMIT)
        if completed.exit_code != 0 or completed.stderr.strip():
            _require_connection(self._context, self._device)
            raise _Unread
        return completed


def _judge(vbmeta: Vbmeta, key: bytes | None = None) -> str:
    """key는 체인에 적힌 공개 키다."""
    is_signed = avb.verify_signature(vbmeta)
    if is_signed is False or vbmeta.algorithm == 0 or vbmeta.flags or key not in (None, vbmeta.public_key):
        return MODIFIED
    return STOCK if is_signed else UNKNOWN


def _decode(text: str, size: int | None = None) -> bytes:
    """base64 글자의 내용. size와 길이가 다르면 끝까지 읽지 못한 것이다."""
    try:
        content = base64.b64decode("".join(text.split()), validate=True)
    except ValueError:
        raise _Unread from None
    if not content or size not in (None, len(content)):
        raise _Unread
    return content


def _require_connection(context: Context, device: Device) -> None:
    limited = context.with_control(context.control.limited(_CONNECTION_LIMIT))
    try:
        found = DeviceScanner(limited).scan(strict=False)
    except (EngineError, TimedOut, ToolTimeout):
        found = []
    if not any(item.is_same_connection(device) for item in found):
        raise EngineError("device-lost")
