"""
Windows에 맡기는 서버 인증서 확인.

Python은 Windows에 이미 있는 루트 인증서만 쓴다. Windows는 루트 인증서를 처음 필요할 때 내려받으므로, 새로 설치한
Windows에서는 브라우저가 여는 주소도 Python으로 열리지 않는다. 그때 Windows에 같은 인증서를 확인하게 하면 필요한 루트를
받아 온다. Windows가 믿지 않는 인증서는 그대로 실패한다.
"""

from __future__ import annotations

import ctypes
import ssl
import urllib.error
import urllib.request
from ctypes import wintypes

# OpenSSL의 X509_V_ERR_*. 발급한 인증서를 찾지 못한 경우만 Windows에 묻는다. 만료나 이름 불일치는 묻지 않는다.
_UNKNOWN_ISSUER = {2, 19, 20}

_X509 = 1
_MEMORY_STORE = 2
_REPLACE_EXISTING = 3
_SSL_POLICY = 4
_SERVER = 2
_SERVER_AUTHENTICATION = b"1.3.6.1.5.5.7.3.1"


class _Certificate(ctypes.Structure):
    _fields_ = [
        ("encoding", wintypes.DWORD),
        ("data", ctypes.c_void_p),
        ("size", wintypes.DWORD),
        ("info", ctypes.c_void_p),
        ("store", ctypes.c_void_p),
    ]


# 아래 두 구조체는 뒤에 쓰지 않는 필드가 더 있다. Windows가 준 포인터로만 읽는다.
class _Element(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("certificate", ctypes.POINTER(_Certificate))]


class _SimpleChain(ctypes.Structure):
    _fields_ = [
        ("size", wintypes.DWORD),
        ("error", wintypes.DWORD),
        ("information", wintypes.DWORD),
        ("count", wintypes.DWORD),
        ("elements", ctypes.POINTER(ctypes.POINTER(_Element))),
    ]


class _Chain(ctypes.Structure):
    _fields_ = [
        ("size", wintypes.DWORD),
        ("error", wintypes.DWORD),
        ("information", wintypes.DWORD),
        ("count", wintypes.DWORD),
        ("chains", ctypes.POINTER(ctypes.POINTER(_SimpleChain))),
    ]


class _Usages(ctypes.Structure):
    _fields_ = [("count", wintypes.DWORD), ("names", ctypes.POINTER(ctypes.c_char_p))]


class _UsageMatch(ctypes.Structure):
    _fields_ = [("type", wintypes.DWORD), ("usages", _Usages)]


class _ChainParameters(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("usage", _UsageMatch)]


class _ServerName(ctypes.Structure):
    _fields_ = [
        ("size", wintypes.DWORD),
        ("side", wintypes.DWORD),
        ("ignored", wintypes.DWORD),
        ("name", wintypes.LPCWSTR),
    ]


class _PolicyParameters(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("flags", wintypes.DWORD), ("extra", ctypes.POINTER(_ServerName))]


class _PolicyStatus(ctypes.Structure):
    _fields_ = [
        ("size", wintypes.DWORD),
        ("error", wintypes.DWORD),
        ("chain", wintypes.LONG),
        ("element", wintypes.LONG),
        ("extra", ctypes.c_void_p),
    ]


_crypt32 = ctypes.WinDLL("crypt32", use_last_error=True)
_crypt32.CertOpenStore.argtypes = (
    ctypes.c_void_p,
    wintypes.DWORD,
    ctypes.c_void_p,
    wintypes.DWORD,
    ctypes.c_void_p,
)
_crypt32.CertOpenStore.restype = ctypes.c_void_p
_crypt32.CertCloseStore.argtypes = (ctypes.c_void_p, wintypes.DWORD)
_crypt32.CertAddEncodedCertificateToStore.argtypes = (
    ctypes.c_void_p,
    wintypes.DWORD,
    ctypes.c_char_p,
    wintypes.DWORD,
    wintypes.DWORD,
    ctypes.c_void_p,
)
_crypt32.CertCreateCertificateContext.argtypes = (wintypes.DWORD, ctypes.c_char_p, wintypes.DWORD)
_crypt32.CertCreateCertificateContext.restype = ctypes.c_void_p
_crypt32.CertFreeCertificateContext.argtypes = (ctypes.c_void_p,)
_crypt32.CertGetCertificateChain.argtypes = (
    ctypes.c_void_p,
    ctypes.c_void_p,
    ctypes.POINTER(wintypes.FILETIME),
    ctypes.c_void_p,
    ctypes.POINTER(_ChainParameters),
    wintypes.DWORD,
    ctypes.c_void_p,
    ctypes.POINTER(ctypes.POINTER(_Chain)),
)
_crypt32.CertFreeCertificateChain.argtypes = (ctypes.POINTER(_Chain),)
_crypt32.CertFreeCertificateChain.restype = None
_crypt32.CertVerifyCertificateChainPolicy.argtypes = (
    ctypes.c_void_p,
    ctypes.POINTER(_Chain),
    ctypes.POINTER(_PolicyParameters),
    ctypes.POINTER(_PolicyStatus),
)


class _Presented(OSError):
    """서버가 보낸 인증서를 읽고 연결을 그만둔다."""

    def __init__(self, host: str, chain: list[bytes]) -> None:
        super().__init__()
        self.host = host
        self.chain = chain


class _Reader(ssl.SSLContext):
    """인증서를 확인하지 않고 읽기만 한다. TLS 연결 뒤에 바로 끊으므로 요청은 보내지 않는다."""

    def __new__(cls):
        context = super().__new__(cls, ssl.PROTOCOL_TLS_CLIENT)
        context.check_hostname = False
        context.verify_mode = ssl.CERT_NONE
        return context

    def wrap_socket(self, sock, *arguments, server_hostname=None, **options):
        with super().wrap_socket(sock, *arguments, server_hostname=server_hostname, **options) as connection:
            # 3.13부터 공개된 기능이다. 3.12에는 안쪽 객체에만 있다.
            chain = connection._sslobj.get_unverified_chain() or []
            raise _Presented(server_hostname, [item.public_bytes(ssl._ssl.ENCODING_DER) for item in chain])


def is_unknown_issuer(error: BaseException) -> bool:
    reason = error.reason if isinstance(error, urllib.error.URLError) else error
    return isinstance(reason, ssl.SSLCertVerificationError) and reason.verify_code in _UNKNOWN_ISSUER


def authorities(request: urllib.request.Request, timeout: float) -> bytes:
    """이 주소의 서버 인증서를 발급한 인증서(DER을 이은 것). Windows가 믿지 않으면 비어 있고, 연결하지 못하면 OSError다."""
    try:
        urllib.request.urlopen(request, timeout=timeout, context=_Reader()).close()
    except urllib.error.URLError as error:
        if not isinstance(error.reason, _Presented):
            raise
        host, chain = error.reason.host, error.reason.chain
        return b"".join(_verify(host, chain)) if chain else b""
    return b""


def context_with(extra: bytes) -> ssl.SSLContext:
    """기본 확인에 이 인증서를 더한다. 유효 기간과 서버 이름은 그대로 확인한다."""
    context = ssl.create_default_context()
    context.load_verify_locations(cadata=extra)
    return context


def _verify(host: str, chain: list[bytes]) -> list[bytes]:
    """Windows가 확인한 경로에서 서버의 인증서를 뺀 나머지. 필요하면 Windows가 루트 인증서를 내려받는다."""
    store = _crypt32.CertOpenStore(_MEMORY_STORE, 0, None, 0, None)
    leaf = _crypt32.CertCreateCertificateContext(_X509, chain[0], len(chain[0]))
    found = ctypes.POINTER(_Chain)()
    try:
        if not store or not leaf:
            return []
        for item in chain[1:]:
            _crypt32.CertAddEncodedCertificateToStore(store, _X509, item, len(item), _REPLACE_EXISTING, None)
        usage = _UsageMatch(0, _Usages(1, (ctypes.c_char_p * 1)(_SERVER_AUTHENTICATION)))
        parameters = _ChainParameters(ctypes.sizeof(_ChainParameters), usage)
        if not _crypt32.CertGetCertificateChain(
            None, leaf, None, store, ctypes.byref(parameters), 0, None, ctypes.byref(found)
        ):
            return []
        name = _ServerName(ctypes.sizeof(_ServerName), _SERVER, 0, host)
        policy = _PolicyParameters(ctypes.sizeof(_PolicyParameters), 0, ctypes.pointer(name))
        status = _PolicyStatus(ctypes.sizeof(_PolicyStatus))
        if (
            not _crypt32.CertVerifyCertificateChainPolicy(
                _SSL_POLICY, found, ctypes.byref(policy), ctypes.byref(status)
            )
            or status.error
        ):
            return []
        path = found.contents.chains[0].contents
        certificates = [path.elements[index].contents.certificate.contents for index in range(1, path.count)]
        return [ctypes.string_at(item.data, item.size) for item in certificates]
    finally:
        if found:
            _crypt32.CertFreeCertificateChain(found)
        if leaf:
            _crypt32.CertFreeCertificateContext(leaf)
        if store:
            _crypt32.CertCloseStore(store, 0)
