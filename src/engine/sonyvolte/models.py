"""
모델 코드의 판매명, 루팅할 때 패치하는 파티션과 기종에 따라 바뀌는 동작.

코드는 2026-12-24에 공개 목록(Sony 도움말과 일본 제품 목록, Wikipedia)에서 확인한 것만 넣었고, 기기가 돌려주는 값은
실기기로 확인하지 않았다. 파티션 분류는 V03-03 설계서의 파티션 카드를 따른다. 근거가 없는 기종은 None으로 둔다.
"""

from __future__ import annotations

from dataclasses import dataclass

BOOT = "boot"
INIT_BOOT = "init_boot"


@dataclass(frozen=True)
class Model:
    name: str
    partition: str | None
    # 끝의 두 자리(판매 지역)를 뺀 코드. XQ-CT54의 XQ-CT처럼 한 기종만 쓰는 것만 넣는다.
    series: str | None = None
    codes: tuple[str, ...] = ()


_MODELS = (
    Model("Xperia 1", BOOT, codes=("J8110", "J8170", "J9110", "J9150", "J9180", "SO-03L", "SOV40", "802SO")),
    Model("Xperia 5", BOOT, codes=("J8210", "J8270", "J9210", "J9260", "SO-01M", "SOV41", "901SO")),
    Model("Xperia 10", BOOT, codes=("I3113", "I3123", "I4113", "I4193")),
    Model("Xperia 10 Plus", BOOT, codes=("I3213", "I3223", "I4213", "I4293")),
    Model("Xperia Ace", BOOT, codes=("SO-02L", "J3173")),
    Model("Xperia 1 II", BOOT, "XQ-AT", ("SO-51A", "SOG01")),
    Model("Xperia 5 II", BOOT, "XQ-AS", ("SO-52A", "SOG02", "A002SO")),
    Model("Xperia 10 II", BOOT, "XQ-AU", ("SO-41A", "SOV43", "A001SO")),
    Model("Xperia PRO", BOOT, "XQ-AQ"),
    Model("Xperia 1 III", BOOT, "XQ-BC", ("SO-51B", "SOG03", "A101SO")),
    Model("Xperia 5 III", BOOT, "XQ-BQ", ("SO-53B", "SOG05", "A103SO")),
    # XQ-BT는 두 기종이 함께 쓴다.
    Model("Xperia 10 III", BOOT, codes=("XQ-BT52", "SO-52B", "SOG04", "A102SO")),
    Model("Xperia 10 III Lite", BOOT, codes=("XQ-BT44",)),
    Model("Xperia PRO-I", BOOT, "XQ-BE"),
    Model("Xperia Ace II", BOOT, codes=("SO-41B",)),
    Model("Xperia 1 IV", BOOT, "XQ-CT", ("SO-51C", "SOG06", "A201SO")),
    Model("Xperia 5 IV", BOOT, "XQ-CQ", ("SO-54C", "SOG09", "A204SO")),
    Model("Xperia 10 IV", BOOT, "XQ-CC", ("SO-52C", "SOG07", "A202SO")),
    Model("Xperia Ace III", BOOT, codes=("SO-53C", "SOG08", "A203SO")),
    Model("Xperia 1 V", INIT_BOOT, "XQ-DQ", ("SO-51D", "SOG10", "A301SO")),
    Model("Xperia 5 V", INIT_BOOT, "XQ-DE", ("SO-53D", "SOG12")),
    Model("Xperia 10 V", BOOT, "XQ-DC", ("SO-52D", "SOG11", "A302SO")),
    Model("Xperia 1 VI", INIT_BOOT, "XQ-EC", ("SO-51E", "SOG13", "A401SO")),
    Model("Xperia 10 VI", BOOT, "XQ-ES", ("SO-52E", "SOG14", "A402SO")),
    Model("Xperia 1 VII", INIT_BOOT, "XQ-FS", ("SO-51F", "SOG15", "A501SO")),
    # 10 VII부터는 실기기나 펌웨어로 확인하기 전까지 파티션을 알리지 않는다(gui-planning '파티션 확인').
    Model("Xperia 10 VII", None, "XQ-FE", ("SO-52F", "SOG16", "A502SO")),
    Model("Xperia 1 VIII", INIT_BOOT, "XQ-GE", ("SO-51G", "SOG17", "A601SO")),
    Model("Xperia 10 VIII", None, "XQ-GH", ("SO-52G", "SOG18", "A602SO")),
)

# 첫 부팅이 아니면 표준 명령어로 진단 포트가 열리지 않는 기종(gui-planning 'v0.12 흐름 결정').
_MARK4_NAMES = ("Xperia 1 IV", "Xperia 5 IV")

# 기종에 따라 바뀌는 동작(gui-planning 'modelTraits의 값').
_TRAITS = {
    # VoLTE를 Pixel IMS 앱에서 켠다.
    "pixel-ims": (
        *("Xperia 1", "Xperia 5", "Xperia 10", "Xperia 10 Plus", "Xperia Ace"),
        *("Xperia 1 II", "Xperia 5 II", "Xperia 10 II", "Xperia PRO"),
        *("Xperia 1 III", "Xperia 5 III", "Xperia 10 III", "Xperia 10 III Lite", "Xperia PRO-I", "Xperia Ace II"),
    ),
    # 소프트뱅크 펌웨어의 모뎀과 고정 패치가 필요하다.
    "softbank-modem": ("Xperia 1 IV", "Xperia 5 IV"),
    # U+는 로밍을 켰다가 꺼야 할 수 있다.
    "roaming-toggle": ("Xperia 1 VIII",),
}
# Pixel IMS를 쓰는지 알 수 없다.
_UNKNOWN_TRAITS = ("Xperia Ace III",)

_BY_CODE = {code: model for model in _MODELS for code in model.codes}
_BY_SERIES = {model.series: model for model in _MODELS if model.series}


def is_mark4(code: str | None) -> bool:
    """진단 포트를 전용 명령어로도 열어 보는 Xperia 1 IV와 5 IV인지."""
    model = find(code)
    if model:
        return model.name in _MARK4_NAMES
    # 판매명을 확인하지 못한 코드도 계열로 시작하면 두 기종으로 본다.
    series = tuple(model.series for model in _MODELS if model.name in _MARK4_NAMES and model.series)
    return code is not None and code.upper().startswith(series)


def traits(code: str | None) -> list[str] | None:
    """그 기종의 modelTraits. 모르는 기종이면 None이다."""
    model = find(code)
    if model is None or model.name in _UNKNOWN_TRAITS:
        return None
    return [trait for trait, names in _TRAITS.items() if model.name in names]


def find(code: str | None) -> Model | None:
    if not code:
        return None
    code = code.upper()
    exact = _BY_CODE.get(code)
    if exact:
        return exact
    # XQ-CT54처럼 계열 뒤에 숫자 두 자리만 붙은 코드.
    return _BY_SERIES.get(code[:-2]) if code[-2:].isdigit() else None
