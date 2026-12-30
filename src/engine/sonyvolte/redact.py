"""로그와 지원용 출력에서 기기 식별자와 PC 사용자 폴더를 가린다(V06-01 '기록 단위와 저장 항목')."""

from __future__ import annotations

import os
import re

DOTS = "\u2022" * 4

_IMEI = re.compile(r"(?<!\d)\d{15}(?!\d)")

# 장치 인스턴스 ID에서 시리얼 앞까지(USB\VID_0FCE&PID_0DDE\). 구분 기호는 JSON에서 겹쳐 쓰이고 장치 경로에서는 '#'이다.
USB_ID = r"VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&\w+)*(?:\\+|#)"
# pnputil은 엔진이 모르는 기기의 인스턴스 ID도 출력한다. 시리얼이 아닌 값(5&1a2b&0&3)도 가려도 되므로 나누지 않는다.
# 이미 가린 값은 다시 가려도 그대로다. 문장 끝의 마침표는 시리얼이 아니다.
_USB_INSTANCE = re.compile(rf"({USB_ID})((?:(?![\\#\"'<>()\[\]{{}},;])[!-~{DOTS[0]}])+(?<![.:]))", re.IGNORECASE)


def mask_serial(serial: str) -> str:
    """앞 4자와 뒤 2자만 보인다. 6자 이하는 이 규칙으로 원문이 드러나므로 모두 가린다."""
    return DOTS if len(serial) <= 6 else f"{serial[:4]}{DOTS}{serial[-2:]}"


class Redactor:
    def __init__(self, user_profile: str | None = None):
        self._serials: set[str] = set()
        self._code: tuple[re.Pattern, str] | None = None
        profile = os.environ.get("USERPROFILE", "") if user_profile is None else user_profile
        names = [part for part in re.split(r"[\\/]+", profile.rstrip("\\/")) if part]
        parts = [re.escape(part) for part in names]
        # PC 사용자 이름. 계정 이름과 사용자 폴더의 이름은 다를 수 있다.
        self.user_names = set(names[1:][-1:])
        if user_profile is None and (account := os.environ.get("USERNAME", "").strip()):
            self.user_names.add(account)
        # 뒤에 글자가 이어지면 다른 폴더다. 문장 끝의 마침표는 폴더 이름이 아니지만 확장자의 점은 이름이다.
        self._profile = (
            re.compile(r"[\\/]+".join(parts) + r"(?!\.*[^.\\/\s\"'<>|:*?;,)\]}])", re.IGNORECASE)
            if len(parts) > 1
            else None
        )

    def add_serial(self, serial: str | None) -> None:
        if serial:
            self._serials.add(serial)

    def add_code(self, code: str, mask: str) -> None:
        """언락 코드. 도구가 출력에 되풀이해도 mask로 바꾼다."""
        self._code = (re.compile(re.escape(code), re.IGNORECASE), mask)

    def __call__(self, text: str) -> str:
        if self._code:
            text = self._code[0].sub(self._code[1], text)
        # 긴 것부터 바꿔야 다른 시리얼의 일부인 시리얼이 먼저 바뀌지 않는다.
        for serial in sorted(self._serials, key=len, reverse=True):
            text = text.replace(serial, mask_serial(serial))
        if self._profile:
            text = self._profile.sub("%USERPROFILE%", text)
        text = _IMEI.sub(DOTS, text)
        return _USB_INSTANCE.sub(lambda found: found[1] + mask_serial(found[2]), text)
