"""
앱이 설치하는 드라이버와 Windows에 등록된 드라이버(V02-01 '설치 기록').

pnputil의 출력은 Windows 표시 언어로 나오므로 읽지 않고, INF 폴더의 oem*.inf와 드라이버 저장소에서 확인한다.
"""

from __future__ import annotations

import hashlib
import re
from dataclasses import dataclass
from pathlib import Path, PureWindowsPath

from . import winapi

_PUBLISHED_NAME = re.compile(r"oem\d+\.inf", re.ASCII)


@dataclass(frozen=True)
class Driver:
    # 설치 파일 폴더의 Driver\ 아래 INF 위치.
    path: str
    sha256: str

    @property
    def name(self) -> str:
        return PureWindowsPath(self.path).name

    def source(self, installers: Path) -> Path:
        return installers / "Driver" / self.path


# 진단 포트를 연 Xperia에 쓰는 INF. 고른 근거는 V02-01 '필수 드라이버 목록'에 있다. Qualcomm의 INF는
# 받은 ZIP의 구조 그대로 한 폴더에 두고 같은 카탈로그와 하위 폴더의 드라이버를 함께 쓴다.
DRIVERS = (
    # 복합 장치
    Driver(
        "qud-win-v1.00.95.10\\qcfilter.inf",
        "614c225117a680c19073189a9c26ea5e78a011f59775d503f1bdaecb0916337c",
    ),
    # 진단 포트
    Driver(
        "qud-win-v1.00.95.10\\qcwdfser.inf",
        "ec0f07f2808e13a4db35461bdb772a013cbf428829bcc30ca8a0dde0f3386b82",
    ),
    # 모뎀
    Driver(
        "qud-win-v1.00.95.10\\qcwdfmdm.inf",
        "0b0673ade2a9018b087e8a8483e55591dfcaa0c602878193d16d839e2062698b",
    ),
    # 네트워크
    Driver(
        "qud-win-v1.00.95.10\\qcwwan.inf",
        "30bc7523ae4966e76c2d252c0e3467084e1fad8c026a564c9007140fe111755d",
    ),
    # QDSS와 DPL 데이터
    Driver(
        "qud-win-v1.00.95.10\\qdbusb.inf",
        "c4bcc4548644479d560a8aae1ce5854eab01f03c9db7276790aebd408a84c321",
    ),
)


def registered(driver: Driver) -> set[str]:
    """드라이버 저장소에 등록된 이름(oem*.inf). Windows는 INF를 그대로 복사해 두므로 내용으로 찾는다."""
    return {path.name for path in _inf_folder().glob("oem*.inf") if _is_copy(path, driver)}


def removable() -> list[dict]:
    """
    지금 지울 수 있는 앱의 드라이버. 앱 폴더를 새로 풀면 설치 기록이 없어지므로 기록과 관계없이 등록된 것에서 찾는다.
    내용이 같아도 원본 이름이 다르면 앱이 등록한 것이 아니다.
    """
    return [
        {"inf": name, "originalInf": driver.name}
        for driver in DRIVERS
        for name in sorted(registered(driver))
        if (original_name(name) or "").lower() == driver.name.lower()
    ]


def _is_copy(path: Path, driver: Driver) -> bool:
    try:
        return hashlib.sha256(path.read_bytes()).hexdigest() == driver.sha256
    except OSError:
        # 읽는 사이 다른 프로그램이 지운 드라이버다.
        return False


def original_name(published: str) -> str | None:
    """등록된 드라이버(oem*.inf)의 원본 INF 이름. 등록되지 않았으면 None이다."""
    if not _PUBLISHED_NAME.fullmatch(published):
        return None
    path = winapi.driver_store_path(str(_inf_folder() / published))
    return PureWindowsPath(path).name if path else None


def recorded(record: dict) -> list[dict]:
    """앱이 등록하고 기록한 드라이버."""
    entries = record.get("drivers")
    return [
        {"inf": entry["inf"], "originalInf": entry["originalInf"]}
        for entry in (entries if isinstance(entries, list) else [])
        if isinstance(entry, dict) and all(isinstance(entry.get(name), str) for name in ("inf", "originalInf"))
    ]


def is_unchanged(entry: dict) -> bool:
    """
    기록한 이름이 아직 앱의 드라이버를 가리키는지. 다른 PC에서 옮긴 기록이면 다른 드라이버일 수 있다. 원본 이름이
    같은 다른 회사의 드라이버도 있어 내용도 비교한다.
    """
    original = original_name(entry["inf"])
    if original is None or original.lower() != entry["originalInf"].lower():
        return False
    published = _inf_folder() / entry["inf"]
    return any(driver.name.lower() == original.lower() and _is_copy(published, driver) for driver in DRIVERS)


def _inf_folder() -> Path:
    return Path(winapi.system_folder()).parent / "INF"
