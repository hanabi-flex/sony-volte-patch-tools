"""
명령줄 해석.

argparse는 틀린 인수에 종료 코드 2(일부 적용)를 쓰고 인수 이름을 줄여 써도 받으므로 쓰지 않는다.
"""

from __future__ import annotations

import math
import re
from collections.abc import Callable
from dataclasses import dataclass, field

from .contract import invalid_args

HUMAN = "human"
JSON = "json"
EVENTS = "events"

HELP = "--help"

Converter = Callable[[str], object]


@dataclass(frozen=True)
class Option:
    """
    convert가 None이면 값을 받지 않는 스위치다. convert는 틀린 값에 ValueError를 낸다. repeats이면 여러 번 쓸 수
    있고 값은 준 순서대로의 튜플이다.
    """

    name: str
    convert: Converter | None = None
    repeats: bool = False


@dataclass(frozen=True)
class Syntax:
    options: tuple[Option, ...] = ()
    takes_values: bool = False
    # 빠지면 받을 수 없는 인수의 이름.
    required: tuple[str, ...] = ()


@dataclass
class Parsed:
    command: str = ""
    options: dict = field(default_factory=dict)
    values: list[str] = field(default_factory=list)


def one_of(*allowed: str) -> Converter:
    def convert(text: str) -> str:
        if text not in allowed:
            raise ValueError
        return text

    return convert


def seconds(text: str) -> float:
    value = float(text)
    if not math.isfinite(value) or value < 0:
        raise ValueError
    return value


def list_of(*allowed: str) -> Converter:
    """쉼표로 이은 값. 겹치거나 모르는 값이 있으면 받지 않는다."""

    def convert(text: str) -> tuple[str, ...]:
        values = tuple(text.split(","))
        if len(set(values)) != len(values) or not set(values) <= set(allowed):
            raise ValueError
        return values

    return convert


def matching(pattern: str) -> Converter:
    def convert(text: str) -> str:
        if not re.fullmatch(pattern, text, re.ASCII):
            raise ValueError
        return text

    return convert


def not_empty(text: str) -> str:
    if not text.strip():
        raise ValueError
    return text


COMMON = (
    Option("--json"),
    Option("--events"),
    Option("--timeout", seconds),
    Option("--lang", not_empty),
    Option(HELP),
)


def output_mode(argv: list[str]) -> str:
    """해석에 실패해도 결과를 약속한 형식으로 낼 수 있게 출력 방식을 먼저 정한다."""
    before_values = argv[: argv.index("--")] if "--" in argv else argv
    if "--events" in before_values:
        return EVENTS
    return JSON if "--json" in before_values else HUMAN


def parse(argv: list[str], commands: dict[str, Syntax], parsed: Parsed) -> None:
    """
    parsed를 채운다. 실패해도 그때까지 알아낸 명령 이름이 남아 결과의 command에 쓰인다.
    인수는 명령 앞뒤 어디에나 둘 수 있고, '--' 뒤는 모두 값이다.
    """
    known = {option.name: option for syntax in commands.values() for option in syntax.options}
    # 명령에 따라 값을 받기도 하는 이름(--fixed)은 명령을 알기 전에는 스위치로 읽는다.
    known |= {
        option.name: option for syntax in commands.values() for option in syntax.options if option.convert is None
    }
    known |= {option.name: option for option in COMMON}
    words, given, unknown = _split(argv, known)
    parsed.command, syntax, parsed.values = _find_command(words, commands)
    if syntax is None:
        # '--wait 5 device reboot'처럼 값을 명령 앞에 두었을 수 있다.
        takes_value = {
            option.name: option for item in commands.values() for option in item.options if option.convert is not None
        }
        found = _find_command(_split(argv, known | takes_value)[0], commands)
        if found[1]:
            parsed.command, syntax, parsed.values = found
    if syntax:
        words, given, unknown = _split(argv, known | {option.name: option for option in syntax.options})
        parsed.command, syntax, parsed.values = _find_command(words, commands)

    wants_help = any(name == HELP for name, _ in given)
    # 'devices --help'처럼 명령의 앞부분만 적어도 도움말을 보인다.
    is_group = any(name.split()[: len(words)] == words for name in commands)
    if syntax is None and not (wants_help and is_group):
        raise invalid_args("command", command=" ".join(words[: 3 if words[:1] == ["plan"] else 2]))
    if unknown:
        raise invalid_args(unknown)

    allowed = {option.name: option for option in (*COMMON, *(syntax.options if syntax else ()))}
    for name, value in given:
        option = allowed.get(name)
        if option is None or (name in parsed.options and not option.repeats):
            raise invalid_args(name)
        if option.convert is None:
            if value is not None:
                raise invalid_args(name)
            parsed.options[name] = True
            continue
        try:
            if value is None:
                raise ValueError
            converted = option.convert(value)
        except ValueError:
            raise invalid_args(name) from None
        parsed.options[name] = (*parsed.options.get(name, ()), converted) if option.repeats else converted
    if "--json" in parsed.options and "--events" in parsed.options:
        raise invalid_args("--json")
    if wants_help:
        return
    if parsed.values and not syntax.takes_values:
        raise invalid_args(parsed.values[0])
    for name in syntax.required:
        if name not in parsed.options:
            raise invalid_args(name)


def _split(argv: list[str], known: dict[str, Option]) -> tuple[list[str], list[tuple[str, str | None]], str | None]:
    """값과 명령 이름, 인수, 처음 나온 모르는 인수로 나눈다."""
    words: list[str] = []
    given: list[tuple[str, str | None]] = []
    position = 0
    unknown = None
    while position < len(argv):
        word = argv[position]
        position += 1
        if word == "--":
            words += argv[position:]
            break
        if word == "-h":
            word = HELP
        if not word.startswith("--"):
            words.append(word)
            continue
        name, equals, value = word.partition("=")
        option = known.get(name)
        if option is None:
            unknown = unknown or name
        elif option.convert is None:
            given.append((name, value if equals else None))
        elif equals:
            given.append((name, value))
        elif position < len(argv) and not argv[position].startswith("--"):
            # 값이 빠진 '--serial --json'에서 다음 인수를 값으로 삼지 않는다. '--'로 시작하는 값은 '='로 준다.
            given.append((name, argv[position]))
            position += 1
        else:
            given.append((name, None))
    return words, given, unknown


def _find_command(words: list[str], commands: dict[str, Syntax]) -> tuple[str, Syntax | None, list[str]]:
    # 가장 긴 이름은 'plan patches cache clear'처럼 네 낱말이다.
    for length in (4, 3, 2, 1):
        name = " ".join(words[:length])
        if len(words) >= length and name in commands:
            return name, commands[name], words[length:]
    return "", None, words
