"""vbmeta 해석과 서명 확인. 시험용 이미지는 시험 안에서 만든 키로 서명한다. 다른 시험도 여기의 만드는 함수를 쓴다."""

import hashlib
import struct
import unittest

from sonyvolte import avb


def make_key(first, second):
    """시험에만 쓰는 RSA 2048 키의 모듈러스와 비밀 지수."""
    first, second = int(first, 16), int(second, 16)
    return first * second, pow(65537, -1, (first - 1) * (second - 1))


KEY = make_key(
    "d9d7941ffcb0a9a83157eff87bdd7c3406c3e61f47fd0b71ca996b4ce3abbaf2"
    "aeec7855510dee786e88f96e517886c6a14774df012693a72563851e72f526cd"
    "5ccf29dd9dad4daf9dd6418f909068881723675831cd3916d109d75a814a54cb"
    "dcc29256856d9fe4db3bc4953adf49df518682ebd783bd94d8397952ebc389e5",
    "d71f7809ab43e25c4a37acec05930bae98ac6bfa10764646b9d4f35da2e52dfc"
    "33da8594d45ebad7bb2de01d039acbf049c196f96bf010663072fec8ea7fdd66"
    "38f089e7d7f60a3d3f42bd50d91b52a5b519b8607f140a0c627b54ee110be44e"
    "b23e8fe1775240dba7348713a65556454ead7c14acbd592359721790f2e66639",
)
OTHER_KEY = make_key(
    "f9cf036cef80853ed2bf3c0f109a6ba459e1f03640193984e5375e8d1794b6e1"
    "6a5197a85c6f64832e4b79da85dea276a221e219fb630fd227567190d63b834d"
    "35cde3f306b7eabbe640336a49d135a793ddce3007e3bde0edc2e637870e03bb"
    "6b1d12bb7195b9c67218f458468ddd1fe7eeee9e530e136addbe46f4fee84efd",
    "de980daaf9833d39ac516ea92bc7ef2936e500c269eef093969a79cccafd51fc"
    "39d9f6d19632a14761e784824e4ffc2b078fd03313a098b8b0e7b64f5f9ed666"
    "21409c788d8d16567e7ab0366313106476c275f7c90dd1e6656512c45007865c"
    "dc6b1972fb75077d144424f6dab6d59f8dec221ecb7a52222ffaaf9fd4335327",
)
# 공개된 형식의 DigestInfo. 엔진의 값을 가져다 쓰지 않는다.
DIGEST_INFO = {
    "sha256": bytes.fromhex("3031300d060960864801650304020105000420"),
    "sha512": bytes.fromhex("3051300d060960864801650304020305000440"),
}


def public_key(key):
    modulus = key[0]
    inverse = -pow(modulus, -1, 1 << 32) % (1 << 32)
    fields = struct.pack(">II", 2048, inverse)
    return fields + modulus.to_bytes(256, "big") + pow(1 << 2048, 2, modulus).to_bytes(256, "big")


def descriptor(tag, body):
    body += b"\0" * (-len(body) % 8)
    return struct.pack(">QQ", tag, len(body)) + body


def prop(key, value):
    key, value = key.encode(), value.encode()
    return descriptor(0, struct.pack(">QQ", len(key), len(value)) + key + b"\0" + value + b"\0")


def partition(name, image=b"", *, size=None, algorithm=b"sha256", salt=b"", digest=b""):
    """해시 서술자. image를 주면 salt와 그 내용으로 계산한 값을 적는다."""
    size = len(image) if size is None else size
    digest = digest or (hashlib.sha256(salt + image).digest() if image else b"")
    fields = struct.pack(">Q32s4I60s", size, algorithm, len(name), len(salt), len(digest), 0, b"")
    return descriptor(2, fields + name.encode() + salt + digest)


def chain(name, key):
    """체인 서술자. key는 make_key의 값이다."""
    key = public_key(key)
    return descriptor(4, struct.pack(">4I60s", 1, len(name), len(key), 0, b"") + name.encode() + key)


def make_vbmeta(*descriptors, key=None, name="sha256", flags=0):
    """vbmeta. key가 없으면 서명하지 않은 것(알고리즘 0)이다."""
    body = b"".join(descriptors)
    public = public_key(key) if key else b""
    auxiliary = body + public
    auxiliary += b"\0" * (128 if not key else -len(auxiliary) % 64)
    digest_size = hashlib.new(name).digest_size if key else 0
    authentication = 64 if not key else 320
    header = bytearray(256)
    header[:4] = b"AVB0"
    struct.pack_into(">II", header, 4, 1, 0)
    struct.pack_into(">2QI", header, 12, authentication, len(auxiliary), {"sha256": 1, "sha512": 4}[name] if key else 0)
    struct.pack_into(">4Q", header, 32, 0, digest_size, digest_size, 256 if key else 0)
    struct.pack_into(">2Q", header, 64, len(body), len(public))
    struct.pack_into(">2Q", header, 96, 0, len(body))
    struct.pack_into(">I", header, 120, flags)
    if not key:
        return bytes(header) + b"\0" * authentication + auxiliary
    digest = hashlib.new(name, bytes(header) + auxiliary).digest()
    info = DIGEST_INFO[name] + digest
    message = b"\0\1" + b"\xff" * (256 - 3 - len(info)) + b"\0" + info
    signature = pow(int.from_bytes(message, "big"), key[1], key[0]).to_bytes(256, "big")
    return bytes(header) + (digest + signature).ljust(authentication, b"\0") + auxiliary


def signed(image, *descriptors, **options):
    """끝에 vbmeta와 footer를 붙인 이미지."""
    vbmeta = make_vbmeta(*descriptors, **options)
    footer = b"AVBf" + struct.pack(">IIQQQ", 1, 0, len(image), len(image), len(vbmeta))
    return image + vbmeta + b"\0" * 100 + footer.ljust(64, b"\0")


class FooterTest(unittest.TestCase):
    def test_values(self):
        content = signed(b"image", partition("boot"))
        footer = avb.parse_footer(content)
        self.assertEqual((footer.offset, footer.length), (5, len(make_vbmeta(partition("boot")))))
        self.assertEqual(avb.parse_footer(content[-64:]), footer)
        self.assertTrue(content[footer.offset :].startswith(b"AVB0"))

    def test_no_footer(self):
        for content in (b"\0" * 64, make_vbmeta(), signed(b"image")[:-1]):
            self.assertIsNone(avb.parse_footer(content))

    def test_damaged(self):
        footer = signed(b"image")[-64:]
        for content in (b"", footer[1:], *(footer[:28] + struct.pack(">Q", size) + footer[36:] for size in (0, 65537))):
            with self.subTest(content), self.assertRaises(avb.AvbError):
                avb.parse_footer(content)


class ParseTest(unittest.TestCase):
    def test_values(self):
        content = make_vbmeta(
            prop("a", "b"),
            # 해시트리처럼 쓰지 않는 종류는 건너뛴다.
            descriptor(1, b"x" * 200),
            partition("boot", b"image", salt=b"salt"),
            chain("vbmeta_system", OTHER_KEY),
            partition("dtbo", b"dtbo", algorithm=b"sha512"),
            chain("recovery", KEY),
            key=KEY,
            flags=2,
        )
        for rest in (b"", b"\0" * 5000, b"x" * 100_000):
            found = avb.parse_vbmeta(content + rest)
            self.assertEqual(found.data, content)
        self.assertEqual((found.algorithm, found.flags, found.public_key), (1, 2, public_key(KEY)))
        self.assertEqual(
            found.hashes,
            (
                avb.HashDescriptor("boot", 5, "sha256", b"salt", hashlib.sha256(b"saltimage").digest()),
                avb.HashDescriptor("dtbo", 4, "sha512", b"", hashlib.sha256(b"dtbo").digest()),
            ),
        )
        self.assertEqual(
            found.chains,
            (
                avb.ChainDescriptor("vbmeta_system", public_key(OTHER_KEY)),
                avb.ChainDescriptor("recovery", public_key(KEY)),
            ),
        )
        self.assertEqual(found.properties, ((b"a", b"b"),))

    def test_unsigned(self):
        found = avb.parse_vbmeta(make_vbmeta())
        self.assertEqual((found.algorithm, found.flags, found.public_key), (0, 0, b""))
        self.assertEqual((found.hashes, found.chains, found.properties), ((), (), ()))

    def test_unusable(self):
        good = make_vbmeta(partition("boot", b"image"), key=KEY)
        huge = bytearray(make_vbmeta() + b"\0" * 70_000)
        struct.pack_into(">Q", huge, 20, 66_000)
        for content in (
            b"",
            b"AVB0",
            b"AVB1" + good[4:],
            good[:-1],
            bytes(huge),
            make_vbmeta(descriptor(2, b"")),
            make_vbmeta(descriptor(4, b"\0" * 8)),
            make_vbmeta(descriptor(0, b"\xff" * 16)),
            make_vbmeta(partition("\uac00", b"image")),
            make_vbmeta(partition("boot", b"image", algorithm=b"\xff")),
        ):
            with self.subTest(content[:40]), self.assertRaises(avb.AvbError):
                avb.parse_vbmeta(content)

    def test_damaged(self):
        """어떤 바이트가 달라져도 AvbError만 내고, 서명이 맞다고 하지 않는다."""
        content = make_vbmeta(partition("boot", b"image", salt=b"s"), chain("a", KEY), prop("a", "b"), key=KEY)
        padding = set(range(256 + 32 + 256, 256 + 320))
        for position in range(len(content)):
            for value in {content[position] ^ 1, content[position] ^ 0x80, 0xFF, 0} - {content[position]}:
                changed = content[:position] + bytes([value]) + content[position + 1 :]
                try:
                    result = avb.verify_signature(avb.parse_vbmeta(changed))
                except avb.AvbError:
                    continue
                # 인증 블록의 남는 곳은 서명에 들지 않는다.
                self.assertIs(bool(result), position in padding, (position, value))
        for size in range(len(content)):
            with self.assertRaises(avb.AvbError):
                avb.parse_vbmeta(content[:size])


class SignatureTest(unittest.TestCase):
    def check(self, expected, content):
        self.assertIs(avb.verify_signature(avb.parse_vbmeta(content)), expected)

    def test_signed(self):
        for name in ("sha256", "sha512"):
            for key in (KEY, OTHER_KEY):
                self.check(True, make_vbmeta(partition("boot", b"image"), key=key, name=name))

    def test_unknown(self):
        self.check(None, make_vbmeta(partition("boot", b"image")))
        content = bytearray(make_vbmeta(key=KEY))
        for algorithm in (7, 0xFFFFFFFF):
            struct.pack_into(">I", content, 28, algorithm)
            self.check(None, bytes(content))

    def test_wrong(self):
        content = make_vbmeta(partition("boot", b"image"), key=KEY)
        self.check(False, content.replace(public_key(KEY), public_key(OTHER_KEY)))
        # 해시만 새로 계산하고 서명은 그대로 둔 것.
        changed = bytearray(content)
        changed[123] ^= 1
        changed[256:288] = hashlib.sha256(changed[:256] + changed[576:]).digest()
        self.check(False, bytes(changed))
        # 키의 길이나 비트 수가 알고리즘과 다른 것과 모듈러스가 0인 것.
        for position, value in ((28, struct.pack(">I", 2)), (72, struct.pack(">Q", 100)), (56, struct.pack(">Q", 0))):
            self.check(False, self.rehash(content, position, value))
        start = content.index(public_key(KEY))
        self.check(False, self.rehash(content, start, struct.pack(">I", 4096)))
        self.check(False, self.rehash(content, start + 8, b"\0" * 256))

    def rehash(self, content, position, value):
        """내용을 바꾸고 해시를 맞춘다."""
        changed = bytearray(content)
        changed[position : position + len(value)] = value
        changed[256:288] = hashlib.sha256(changed[:256] + changed[576:]).digest()
        return bytes(changed)


class DigestTest(unittest.TestCase):
    def test_descriptor_order(self):
        top = make_vbmeta(chain("recovery", KEY), partition("dtbo", b"dtbo"), chain("boot", KEY), key=KEY)
        recovery, boot = make_vbmeta(prop("a", "b"), key=KEY), make_vbmeta(partition("boot", b"image"), key=KEY)
        # 뒤의 빈 부분은 넣지 않고, 체인에 없는 것은 쓰지 않는다.
        chained = {
            "boot": avb.parse_vbmeta(boot + b"\0" * 64),
            "recovery": avb.parse_vbmeta(recovery),
            "other": avb.parse_vbmeta(boot),
        }
        found = avb.parse_vbmeta(top + b"\0" * 4096)
        self.assertEqual(avb.vbmeta_digest(found, chained), hashlib.sha256(top + recovery + boot).hexdigest())
        del chained["boot"]
        self.assertIsNone(avb.vbmeta_digest(found, chained))
        self.assertEqual(avb.vbmeta_digest(chained["other"], {}), hashlib.sha256(boot).hexdigest())


if __name__ == "__main__":
    unittest.main()
