"""터미널에 맞춘 표."""

from __future__ import annotations

import unicodedata
from collections.abc import Iterable

from .output import Output


def write_table(output: Output, rows: Iterable[Iterable[object]]) -> None:
    lines = [[str(cell) for cell in row] for row in rows]
    widths: list[int] = []
    for line in lines:
        # 마지막 칸은 경로처럼 길 수 있어 폭을 맞추지 않는다.
        for index, cell in enumerate(line[:-1]):
            if index == len(widths):
                widths.append(0)
            widths[index] = max(widths[index], _width(cell))
    for line in lines:
        cells = [cell + " " * (widths[index] - _width(cell)) for index, cell in enumerate(line[:-1])]
        output.line("  ".join([*cells, *line[-1:]]).rstrip())


def _width(text: str) -> int:
    """한글과 한자는 두 칸을 차지한다."""
    return sum(2 if unicodedata.east_asian_width(character) in "WF" else 1 for character in text)
