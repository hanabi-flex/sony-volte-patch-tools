"""GitHub의 공개 저장소 조회와 파일 내려받기. 로그인 정보와 기기·사용자 정보는 보내지 않는다."""

from __future__ import annotations

import hashlib
import json
import re
import socket
import ssl
import urllib.error
import urllib.request
from collections.abc import Callable, Iterator
from contextlib import contextmanager
from datetime import datetime, timezone
from http.client import HTTPException
from pathlib import Path
from urllib.parse import quote, urljoin
from zipfile import BadZipFile

from . import certificates
from .contract import EngineError
from .control import Control

CONNECT_TIMEOUT = 10.0
RETRY_DELAY = 2.0
MAX_BODY = 32 * 1024 * 1024

_API = "https://api.github.com"
_RAW = "https://raw.githubusercontent.com"
_ARCHIVE = "https://codeload.github.com"
_SECURE = "https://"
_USER_AGENT = "sonyvolte"
_PAGE_SIZE = 100
_MAX_PAGES = 10
_MAX_REDIRECTS = 5
_REDIRECTS = (301, 302, 303, 307, 308)
_CHUNK = 16 * 1024
_ZIP_ENTRY = b"PK\x03\x04"
_SHA = re.compile(r"[0-9a-f]{40}")


class NotFound(EngineError):
    def __init__(self) -> None:
        super().__init__("http", {"status": 404})


@contextmanager
def checked_format() -> Iterator[None]:
    """로그인 페이지를 돌려주는 공용 네트워크처럼 답이 GitHub의 형식이 아니면 http로 끝낸다."""
    try:
        yield
    except (BadZipFile, KeyError, TypeError, ValueError, AttributeError) as error:
        raise EngineError("http", {"cause": "format"}) from error


class _TooLarge(EngineError):
    def __init__(self) -> None:
        super().__init__("http", {"cause": "format"})


class _KeepRedirect(urllib.request.HTTPRedirectHandler):
    """옮겨진 주소로 바로 가지 않고 HTTPError로 알린다."""

    def redirect_request(self, *arguments) -> None:
        return None


class Downloader:
    def __init__(self, control: Control):
        self._control = control
        # Windows에 확인을 맡긴 뒤에만 있다.
        self._context: ssl.SSLContext | None = None

    def download(self, url: str, size: int, sha256: str, on_received: Callable[[int], None]) -> bytes:
        """크기와 SHA-256이 정해진 파일. 다르면 integrity다. 받은 크기를 on_received로 알린다."""
        if not url.startswith(_SECURE):
            raise EngineError("http", {"cause": "format"})
        try:
            content = self._get(url, lambda offset, chunk: on_received(offset + len(chunk)), size)
        except _TooLarge:
            raise EngineError("integrity") from None
        if len(content) != size or hashlib.sha256(content).hexdigest() != sha256:
            raise EngineError("integrity")
        return content

    def save(self, url: str, size: int, sha256: str, path: Path, on_received: Callable[[int], None]) -> None:
        """download와 같지만 메모리에 두지 않고 path에 쓴다. 쓰지 못하면 save-failed다."""
        if not url.startswith(_SECURE):
            raise EngineError("http", {"cause": "format"})
        digest, received = hashlib.sha256(), 0

        def write(offset: int, chunk: bytes) -> None:
            nonlocal digest, received
            try:
                if offset == 0:
                    stream.seek(0)
                    stream.truncate()
                    digest = hashlib.sha256()
                stream.write(chunk)
            except OSError as error:
                raise EngineError("save-failed") from error
            digest.update(chunk)
            received = offset + len(chunk)
            on_received(received)

        try:
            with open(path, "wb", buffering=0) as stream:
                self._get(url, write, size, keeps=False)
        except _TooLarge:
            raise EngineError("integrity") from None
        if received != size or digest.hexdigest() != sha256:
            raise EngineError("integrity")

    def _get(
        self,
        url: str,
        on_chunk: Callable[[int, bytes], None] | None = None,
        limit: int = MAX_BODY,
        keeps: bool = True,
    ) -> bytes:
        """
        시간 초과와 5xx는 잠시 뒤 한 번만 다시 시도한다. on_chunk는 받은 위치와 내용이며, 다시 시도하면 0부터
        다시 부른다. limit보다 크면 그만 받는다. keeps가 False이면 내용을 모으지 않고 빈 값을 돌려준다.
        """
        try:
            return self._fetch(url, on_chunk, limit, keeps)
        except EngineError as error:
            if error.details.get("cause") != "timeout" and error.details.get("status", 0) < 500:
                raise
        self._control.wait(RETRY_DELAY)
        return self._fetch(url, on_chunk, limit, keeps)

    def _fetch(self, url: str, on_chunk: Callable[[int, bytes], None] | None, limit: int, keeps: bool) -> bytes:
        body, size = bytearray(), 0
        try:
            # 취소하면 읽던 스레드가 연결을 쥐고 있어 닫기를 기다리게 되므로 다 받았을 때만 닫는다.
            response = self._control.run_blocking(lambda: self._open(url))
            while chunk := self._control.run_blocking(lambda: response.read(_CHUNK)):
                if on_chunk:
                    on_chunk(size, chunk)
                if keeps:
                    body += chunk
                size += len(chunk)
                if size > limit:
                    break
            # 연결이 끊겨도 나눠 읽으면 오류 없이 끝나므로 남은 크기를 본다.
            missing = getattr(response, "length", None)
            response.close()
        except urllib.error.HTTPError as error:
            error.close()
            raise _http_error(error) from error
        except (OSError, HTTPException) as error:
            raise EngineError("network", {"cause": _cause(error)}) from error
        if size > limit:
            raise _TooLarge
        if missing:
            raise EngineError("network", {"cause": "connect"})
        return bytes(body)

    def _open(self, url: str):
        """옮겨진 주소는 직접 따라간다. 서버마다 인증서를 확인하고, HTTPS가 아닌 주소로는 가지 않는다."""
        for _ in range(_MAX_REDIRECTS):
            try:
                return self._connect(url)
            except urllib.error.HTTPError as error:
                target = error.headers.get("location") if error.code in _REDIRECTS else None
                if not target:
                    raise
                error.close()
            url = urljoin(url, target)
            if not url.startswith(_SECURE):
                break
        raise EngineError("http", {"cause": "format"})

    def _connect(self, url: str):
        # 프록시를 쓰면 urllib이 Request를 고치므로 연결할 때마다 새로 만든다.
        try:
            return _send(_request(url), CONNECT_TIMEOUT, self._context)
        except OSError as error:
            if not certificates.is_unknown_issuer(error):
                raise
            extra = certificates.authorities(_request(url), CONNECT_TIMEOUT)
            if not extra:
                raise
        self._context = certificates.context_with(extra)
        return _send(_request(url), CONNECT_TIMEOUT, self._context)


class GitHub(Downloader):
    def __init__(self, control: Control, repository: str):
        super().__init__(control)
        self._repository = quote(repository)

    def releases(self) -> list[dict]:
        return list(self._pages("releases"))

    def tags(self) -> dict[str, str]:
        """태그가 가리키는 커밋. 주석 태그도 GitHub이 커밋까지 풀어 준다."""
        return {tag["name"]: _sha(tag["commit"]["sha"]) for tag in self._pages("tags")}

    def recent_commits(self) -> dict[str, str]:
        """기본 브랜치의 최근 커밋과 커밋 시각. 태그마다 조회하면 요청 한도(시간당 60회)를 빨리 쓴다."""
        return {_sha(item["sha"]): _commit_time(item["commit"]) for item in self._api(f"commits?per_page={_PAGE_SIZE}")}

    def commit_time(self, sha: str) -> str:
        return _commit_time(self._api(f"git/commits/{sha}"))

    def resolve_tag(self, tag: str) -> tuple[str, str]:
        """태그가 가리키는 커밋과 커밋 시각."""
        commit = self._api(f"commits/tags/{quote(tag, safe='')}?per_page=1")
        return _sha(commit["sha"]), _commit_time(commit["commit"])

    def raw_file(self, sha: str, path: str) -> str | None:
        """그 커밋의 텍스트 파일. 없으면 None이다."""
        content = self.raw_content(sha, path)
        return None if content is None else content.decode("utf-8", "replace")

    def raw_content(self, sha: str, path: str) -> bytes | None:
        """그 커밋의 파일. 없으면 None이다."""
        try:
            return self._get(f"{_RAW}/{self._repository}/{sha}/{quote(path)}")
        except NotFound:
            return None

    def tree(self, sha: str) -> list[dict]:
        """그 커밋의 모든 파일과 폴더(path, mode, type, sha, size)."""
        found = self._api(f"git/trees/{sha}?recursive=1")
        if found["truncated"]:
            raise ValueError
        return found["tree"]

    def archive(self, sha: str, on_entries: Callable[[int], None]) -> bytes:
        """
        그 커밋의 ZIP. API가 아니라서 요청 한도를 쓰지 않는다. 답에 전체 크기가 없으므로 받은 항목(파일과 폴더)의
        수를 on_entries로 알린다.
        """
        entries, tail = 0, b""

        def count(offset: int, chunk: bytes) -> None:
            nonlocal entries, tail
            if offset == 0:
                entries, tail = 0, b""
            entries += (tail + chunk).count(_ZIP_ENTRY)
            tail = chunk[-len(_ZIP_ENTRY) + 1 :]
            on_entries(entries)

        return self._get(f"{_ARCHIVE}/{self._repository}/zip/{sha}", count)

    def _pages(self, name: str) -> Iterator[dict]:
        for page in range(1, _MAX_PAGES + 1):
            items = self._api(f"{name}?per_page={_PAGE_SIZE}&page={page}")
            yield from items
            if len(items) < _PAGE_SIZE:
                return

    def _api(self, path: str):
        return json.loads(self._get(f"{_API}/repos/{self._repository}/{path}"))


def _send(request: urllib.request.Request, timeout: float, context: ssl.SSLContext | None):
    opener = urllib.request.build_opener(_KeepRedirect, urllib.request.HTTPSHandler(context=context))
    return opener.open(request, timeout=timeout)


def _request(url: str) -> urllib.request.Request:
    accept = "application/vnd.github+json" if url.startswith(_API) else "*/*"
    return urllib.request.Request(url, headers={"User-Agent": _USER_AGENT, "Accept": accept})


def _http_error(error: urllib.error.HTTPError) -> EngineError:
    headers = error.headers
    exhausted = headers.get("x-ratelimit-remaining") == "0"
    if error.code in (403, 429) and (exhausted or headers.get("retry-after")):
        reset = headers.get("x-ratelimit-reset", "") if exhausted else ""
        return EngineError("ratelimit", {"resetAt": _utc(int(reset))} if reset.isdigit() else {})
    return NotFound() if error.code == 404 else EngineError("http", {"status": error.code})


def _cause(error: Exception) -> str:
    reason = error.reason if isinstance(error, urllib.error.URLError) else error
    if isinstance(reason, TimeoutError):
        return "timeout"
    if isinstance(reason, ssl.SSLError):
        return "tls"
    return "dns" if isinstance(reason, socket.gaierror) else "connect"


def _commit_time(commit: dict) -> str:
    return _utc(datetime.fromisoformat(commit["committer"]["date"]).timestamp())


def _utc(timestamp: float) -> str:
    return datetime.fromtimestamp(timestamp, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _sha(value: str) -> str:
    if not _SHA.fullmatch(value):
        raise ValueError
    return value
