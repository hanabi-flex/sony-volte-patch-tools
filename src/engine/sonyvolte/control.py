"""취소와 제한 시간."""

from __future__ import annotations

import threading
import time
from collections.abc import Callable, Iterator, Sequence
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from typing import TypeVar

T = TypeVar("T")

# Windows에서는 잠금을 기다리는 동안 Ctrl+C가 처리되지 않으므로 짧게 나눠 기다린다.
_SLICE = 0.1


class Cancelled(Exception):
    """취소를 받아 남은 일을 하지 않았다."""


class TimedOut(Exception):
    """명령이 제한 시간을 넘겼다."""


class Control:
    def __init__(self, timeout: float | None = None):
        """timeout이 None이면 제한이 없다."""
        self.timeout = timeout
        self._deadline = None if timeout is None else time.monotonic() + timeout
        self._cancel = threading.Event()
        self._is_abandoned: Callable[[], bool] = lambda: False

    def limited(self, timeout: float | None, is_abandoned: Callable[[], bool] = lambda: False) -> Control:
        """제한 시간만 따로 두고 취소는 함께 받는 Control. is_abandoned가 참이 되어도 취소로 본다."""
        control = Control(timeout)
        control._cancel = self._cancel
        control._is_abandoned = is_abandoned
        return control

    @contextmanager
    def paused(self, at_least: float = 0.0) -> Iterator[None]:
        """사용자의 답을 기다리는 동안은 제한 시간을 세지 않는다. 다시 셀 때는 at_least초 이상 남긴다."""
        left, self._deadline = self.remaining(), None
        try:
            yield
        finally:
            self._deadline = None if left is None else time.monotonic() + max(left, at_least)

    def cancel(self) -> None:
        self._cancel.set()

    @property
    def cancel_requested(self) -> bool:
        return self._cancel.is_set()

    def remaining(self) -> float | None:
        return None if self._deadline is None else max(0.0, self._deadline - time.monotonic())

    def check(self) -> None:
        if self._cancel.is_set() or self._is_abandoned():
            raise Cancelled
        if self.remaining() == 0:
            raise TimedOut

    def wait(self, seconds: float) -> None:
        """seconds 동안 기다린다. 그사이 취소되거나 제한 시간이 지나면 예외를 낸다."""
        until = time.monotonic() + seconds
        while True:
            self.check()
            left = until - time.monotonic()
            if left <= 0:
                return
            limit = self.remaining()
            self._cancel.wait(min(left, _SLICE) if limit is None else min(left, limit, _SLICE))

    def run_all(self, works: Sequence[Callable[[], T]]) -> list[T]:
        """여러 일을 함께 하고 결과를 차례대로 돌려준다. 기다리는 동안에도 취소와 Ctrl+C를 받는다."""
        pool = ThreadPoolExecutor(len(works))
        try:
            futures = [pool.submit(work) for work in works]
            while not all(future.done() for future in futures):
                self.check()
                self._cancel.wait(0.02)
            return [future.result() for future in futures]
        finally:
            pool.shutdown(wait=False, cancel_futures=True)

    def run_blocking(self, work: Callable[[], T], timeout: float | None = None) -> T:
        """
        멈출 수 없는 호출(네트워크, 느린 드라이브)을 다른 스레드에서 실행한다. 취소되거나 시간이 지나면
        그 스레드를 두고 돌아온다. 엔진은 명령 하나만 하고 끝나므로 남은 스레드도 함께 끝난다.
        """
        self.check()
        box: list = []
        done = threading.Event()

        def body() -> None:
            try:
                box.append((True, work()))
            except BaseException as error:  # noqa: BLE001 - 부른 스레드에서 다시 낸다.
                box.append((False, error))
            done.set()

        threading.Thread(target=body, daemon=True).start()
        until = None if timeout is None else time.monotonic() + timeout
        while not done.wait(0.02):
            self.check()
            if until is not None and time.monotonic() >= until:
                raise TimeoutError
        succeeded, value = box[0]
        if succeeded:
            return value
        raise value
