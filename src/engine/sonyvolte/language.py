"""앱과 같은 언어 파일로 사람이 읽는 문구를 만든다(STYLE_GUIDE '다중 언어', SonyVoLTE.Core의 Strings와 같은 규칙)."""

from __future__ import annotations

import re
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path

from . import files, winapi

DEFAULT_LOCALE = "en-US"
_BUILT_IN = ("ko-kr", "en-us", "ja-jp")
SYSTEM_LANGUAGE = "system"

_LOCALE = re.compile(r"[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*")
_PLACEHOLDER = re.compile(r"\{([^{}]*)\}")


class LanguageCatalog:
    def __init__(self, folder: Path):
        found: dict[str, _Language] = {}
        try:
            paths = sorted(folder.glob("*.json"))
        except OSError:
            paths = []
        for path in paths:
            loaded = _load(path)
            if loaded:
                found[loaded.locale.lower()] = loaded
        # 앱의 목록과 같은 순서. 같은 언어의 파일이 여럿이면 앞의 것을 고른다.
        self._languages = dict(sorted(found.items(), key=_order))

    def find(self, locale: str) -> str | None:
        """목록에 있으면 파일에 적힌 표기의 언어 코드."""
        loaded = self._languages.get(locale.lower())
        return loaded.locale if loaded else None

    def strings(self, locale: str) -> dict[str, str]:
        loaded = self._languages.get(locale.lower())
        return loaded.strings if loaded else {}

    def resolve_system(self, preferred: list[str]) -> str:
        """Windows 표시 언어에 맞는 언어. 같은 지역이 없으면 같은 언어를, 그것도 없으면 en-US를 쓴다."""
        name = preferred[0] if preferred else ""
        while name:
            match = self.find(name)
            if match:
                return match
            for language in self._languages.values():
                if name.lower() in _with_parents(language.locale):
                    return language.locale
            name = winapi.parent_language(name)
        return DEFAULT_LOCALE


@dataclass(frozen=True)
class _Language:
    locale: str
    name: str
    strings: dict[str, str]


def _order(entry: tuple[str, _Language]) -> tuple[int, str]:
    key, language = entry
    return (_BUILT_IN.index(key) if key in _BUILT_IN else len(_BUILT_IN), language.name.casefold())


def _with_parents(locale: str) -> set[str]:
    names = set()
    while locale and locale.lower() not in names:
        names.add(locale.lower())
        locale = winapi.parent_language(locale)
    return names


class Strings:
    def __init__(self, catalog: LanguageCatalog, language: str, preferred: list[str]):
        # 지정한 언어 파일이 없어졌으면 시스템 언어로 표시한다.
        chosen = None if language == SYSTEM_LANGUAGE else catalog.find(language)
        self.locale = chosen or catalog.resolve_system(preferred)
        self._current = catalog.strings(self.locale)
        self._fallback = catalog.strings(DEFAULT_LOCALE)

    def __call__(self, key: str, /, **args: object) -> str:
        """빠진 키와 자리 표시자가 en-US와 다른 문구는 en-US 값으로, 그것도 없으면 키를 그대로 쓴다."""
        text, fallback = self._current.get(key), self._fallback.get(key)
        if text is None or (fallback is not None and _names(text) != _names(fallback)):
            text = key if fallback is None else fallback
        return _PLACEHOLDER.sub(lambda match: str(args.get(match[1], match[0])), text)

    def resolve(self, args: dict | None) -> dict:
        """문구에 넣을 인자. 값이 {key, args}이면 그 문구로 바꾼다. 앱의 Message와 같은 규칙이다."""
        return {
            name: self(value["key"], **self.resolve(value.get("args")))
            if isinstance(value, dict) and isinstance(value.get("key"), str)
            else value
            for name, value in (args or {}).items()
        }

    def line(self, key: str, /, **args: object) -> str:
        """한 줄로 이어 보이는 자리에 쓰는 문구."""
        return self(key, **args).replace("\n", " ")

    def date(self, value: datetime) -> str:
        """고른 언어의 짧은 날짜(STYLE_GUIDE '다중 언어')."""
        if self.locale.lower() == "ko-kr":
            return f"{value:%Y.%m.%d}"
        return winapi.short_date(self.locale, value) or f"{value:%Y-%m-%d}"

    def date_time(self, value: str) -> str:
        """UTC로 적은 시각을 이 PC의 날짜와 24시간제 시각으로 바꾼다."""
        try:
            local = datetime.fromisoformat(value).astimezone()
        except (ValueError, OSError, OverflowError):
            return value
        return f"{self.date(local)} {local:%H:%M}"


def _load(path: Path) -> _Language | None:
    try:
        content = files.read_json(path)
    except (OSError, files.Unreadable):
        return None
    if content is None:
        return None
    locale, name, strings = content.get("locale"), content.get("displayName"), content.get("strings")
    if (
        not isinstance(locale, str)
        or not _LOCALE.fullmatch(locale)
        or locale.lower() != path.stem.lower()
        or not isinstance(name, str)
        or not name.strip()
        or not isinstance(strings, dict)
    ):
        return None
    # 문자열이 아니거나 빈 값은 빠진 키로 보고 en-US로 표시한다.
    return _Language(
        locale, name, {key: value for key, value in strings.items() if isinstance(value, str) and value.strip()}
    )


def _names(text: str) -> set[str]:
    return set(_PLACEHOLDER.findall(text))
