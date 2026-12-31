import gzip
import hashlib
import io
import struct
import unittest
from pathlib import Path
from unittest import mock

from support import EngineTest, exclusive
from test_avb import KEY, OTHER_KEY, descriptor, partition, prop, public_key, signed

from sonyvolte import bootimage

DATE = "2026-08-01"
STOCK = ("init", "system", "first_stage_ramdisk/fstab.example")
PATCHED = (*STOCK, ".backup", ".backup/.magisk", "overlay.d/sbin/magisk.xz")
STOCK_SHA1 = hashlib.sha1(b"stock").hexdigest()


# 시험할 이미지는 공개된 형식대로 작게 만든다. 실제 펌웨어의 내용은 넣지 않는다.


def cpio(*names, end=True, contents=None):
    """contents는 이름마다 넣을 내용이다."""
    out = b""
    for name in (*names, *(["TRAILER!!!"] if end else [])):
        content = b"" if name == "TRAILER!!!" else (contents or {}).get(name, name.encode() * 20)
        fields = [1, 0, 0, 0, 1, 0, len(content), 0, 0, 0, 0, len(name.encode()) + 1, 0]
        out += b"070701" + b"".join(b"%08X" % field for field in fields) + name.encode() + b"\0"
        out += b"\0" * (-len(out) % 4) + content
        out += b"\0" * (-len(out) % 4)
    return out


def lz4_block(data):
    """바로 앞의 내용이 되풀이되는 곳만 짧게 쓰는 간단한 압축."""

    def length(value):
        return b"" if value < 15 else b"\xff" * ((value - 15) // 255) + bytes([(value - 15) % 255])

    out, start, position = b"", 0, 1
    while position < len(data) - 12:
        nearby = range(1, min(position, 64) + 1)
        found = next((d for d in nearby if data.startswith(data[position : position + 4], position - d)), None)
        if found is None:
            position += 1
            continue
        end = position + 4
        while end < len(data) - 5 and data[end] == data[end - found]:
            end += 1
        literal, match = position - start, end - position - 4
        out += bytes([min(literal, 15) << 4 | min(match, 15)]) + length(literal) + data[start:position]
        out += struct.pack("<H", found) + length(match)
        start = position = end
    rest = data[start:]
    return out + bytes([min(len(rest), 15) << 4]) + length(len(rest)) + rest


def lz4(data, block=1000):
    """LZ4 legacy. 블록의 크기는 실제 파일보다 작다."""
    parts = [lz4_block(data[start : start + block]) for start in range(0, len(data), block)]
    return b"\x02\x21\x4c\x18" + b"".join(struct.pack("<I", len(part)) + part for part in parts)


def boot(ramdisk, version=4, kernel=b"", page=4096, patch_level=0):
    """부팅 이미지. patch_level은 헤더에 있는 OS 버전과 연월이다."""
    if version < 3:
        sizes = struct.pack("<8I", len(kernel), 0, len(ramdisk), 0, 0, 0, 0, page)
        header = b"ANDROID!" + sizes + struct.pack("<II", version, patch_level)
    else:
        header = b"ANDROID!" + struct.pack("<4I", len(kernel), len(ramdisk), patch_level, 1584)
        header += b"\0" * 16 + struct.pack("<I", version)
    out = header
    for part in (kernel, ramdisk):
        out += b"\0" * (-len(out) % page) + part
    return out + b"\0" * (-len(out) % page)


def magisk_config(sha1=STOCK_SHA1):
    """Magisk가 남기는 .backup/.magisk."""
    return f"KEEPVERITY=true\nRECOVERYMODE=false\nPREINITDEVICE=sda1\nSHA1={sha1}\n".encode()


def patched_boot(sha1=STOCK_SHA1, **options):
    """sha1인 이미지를 Magisk로 패치한 부팅 이미지."""
    return boot(lz4(cpio(*PATCHED, contents={".backup/.magisk": magisk_config(sha1)})), **options)


def patch_property(name="init_boot", date=DATE):
    return prop(f"com.android.build.{name}.security_patch", date)


def read(content):
    return bootimage.read_details(io.BytesIO(content), len(content))


class MagiskTest(unittest.TestCase):
    def check(self, expected, content):
        self.assertIs(read(content).has_magisk, expected)

    def test_every_format(self):
        for pack in (gzip.compress, lz4, bytes):
            for options in (
                {},
                {"version": 3, "kernel": b"k" * 5000},
                {"version": 0, "kernel": b"k" * 2049, "page": 2048},
                {"version": 2, "kernel": b"k" * 4096},
            ):
                with self.subTest(pack=pack, options=options):
                    self.check(False, boot(pack(cpio(*STOCK)), **options))
                    self.check(True, boot(pack(cpio(*PATCHED)), **options))

    def test_names(self):
        for name in (".backup/.magisk", "./.backup/.magisk", "init.magisk.rc", "overlay/init.magisk.rc"):
            self.check(True, boot(cpio(*STOCK, name)))
        self.check(True, boot(cpio("overlay.d/sbin/magisk64.xz")))
        # Magisk가 아닌 것이 만든 비슷한 이름.
        self.check(False, boot(cpio(".backup", "overlay.d", "overlay.d/sbin", "magisk", "vendor/.backup/.magisk")))

    def test_joined_archives(self):
        """cpio를 여럿 이어 붙이거나 끝을 0으로 채운 램디스크."""
        for pack in (gzip.compress, lz4, bytes):
            with self.subTest(pack):
                first, second = pack(cpio(*STOCK) + b"\0" * 300), pack(cpio("init", ".backup/.magisk"))
                self.check(True, boot(first + second))
                self.check(False, boot(first + pack(cpio("init"))))
        self.check(True, boot(gzip.compress(cpio(*STOCK)) + b"\0" * 8 + lz4(cpio(*PATCHED))))

    def test_uncertain(self):
        """끝까지 읽지 못하면 없다고 하지 않는다."""
        archive = cpio(*STOCK)
        damaged = bytearray(lz4(archive))
        damaged[4:8] = b"\xff\xff\xff\x7f"
        far = struct.pack("<I", 8) + b"\x10a\xff\xff\x10b\x00\x00"
        for ramdisk in (
            b"",
            b"\xfd7zXZ\0" + b"x" * 100,
            b"unknown",
            b"\0" * 100,
            cpio(*STOCK, end=False),
            archive[:200],
            archive + b"garbage",
            archive.replace(b"070701", b"07070Z"),
            archive[:54] + b"FFFFFFFF" + archive[62:],
            archive[:94] + b"00000000" + archive[102:],
            archive[:94] + b"+0000005" + archive[102:],
            gzip.compress(archive)[:-20],
            gzip.compress(archive)[:20] + b"\xff" * 40,
            lz4(archive)[:-9],
            bytes(damaged),
            b"\x02\x21\x4c\x18" + far,
            b"\x02\x21\x4c\x18\x01",
        ):
            with self.subTest(ramdisk[:120]):
                self.check(None, boot(ramdisk))
        # 앞에서 이미 찾았으면 나머지와 관계없다.
        self.check(True, boot(cpio(*PATCHED, end=False)))

    def test_header(self):
        good = boot(cpio(*STOCK))
        huge = good[:12] + b"\xff\xff\xff\xff" + good[16:]
        for content in (
            b"",
            b"ANDROID!",
            good[:4096],
            good[:4100],
            huge,
            b"VNDRBOOT" + good[8:],
            boot(cpio(*STOCK), version=5),
            boot(cpio(*STOCK), version=2, page=4096).replace(struct.pack("<I", 4096), struct.pack("<I", 0), 1),
        ):
            with self.subTest(content[:48]):
                self.check(None, content)

    def test_limits(self):
        for name, value in (("_TIMEOUT", -1.0), ("_MAX_RAMDISK", 400)):
            with mock.patch.object(bootimage, name, value):
                self.check(None, boot(lz4(cpio(*STOCK, *(f"file{number}" for number in range(20))))))
        # 묶음이 비어 있거나 압축하지 않았어도 제한 시간을 본다.
        for ramdisk in (gzip.compress(b"") * 3, lz4(b"") * 3, cpio(*STOCK)):
            with mock.patch.object(bootimage, "_TIMEOUT", -1.0):
                self.check(None, boot(ramdisk))
        with mock.patch.object(bootimage, "_MAX_RAMDISK", 1000):
            self.check(None, boot(gzip.compress(b"\0" * 100_000)))

    def test_long_padding(self):
        """끝 표시 뒤를 길게 채웠어도 제한 시간 안에 읽는다."""
        self.check(False, boot(gzip.compress(cpio(*STOCK) + b"\0" * 100_000_000, 1)))

    def test_lz4_block(self):
        for data in (b"", b"abc", b"a" * 5000, b"abcd" * 3 + b"xyz" * 700, bytes(range(256)) * 9):
            self.assertEqual(bootimage._unpack_lz4_block(lz4_block(data)), data)
        # 형식 문서대로 손으로 쓴 블록: abc, 거리 3에서 6바이트, 끝의 12345.
        self.assertEqual(bootimage._unpack_lz4_block(b"\x32abc\x03\x00\x5012345"), b"abcabcabc12345")


class StockSha1Test(unittest.TestCase):
    def check(self, expected, content):
        self.assertEqual(read(content).stock_sha1, expected)
        # files pull-patched가 읽는 방법도 같은 값이다.
        ramdisk = bootimage.read_ramdisk(io.BytesIO(content), len(content))
        self.assertEqual(bootimage.find_stock_sha1(ramdisk) if ramdisk else None, expected)

    def with_config(self, config, *more, **options):
        return cpio(*PATCHED, *more, contents={".backup/.magisk": config}, **options)

    def test_value(self):
        for pack in (gzip.compress, lz4, bytes):
            for options in ({}, {"version": 2, "kernel": b"k" * 5000}):
                with self.subTest(pack=pack, options=options):
                    self.check(STOCK_SHA1, boot(pack(self.with_config(magisk_config())), **options))
        for config in (
            f"SHA1={STOCK_SHA1}",
            f"A=1\r\nSHA1={STOCK_SHA1.upper()}\r\nB=2",
            f"SHA1={STOCK_SHA1}\nSHA1={STOCK_SHA1}\n",
        ):
            with self.subTest(config):
                self.check(STOCK_SHA1, boot(self.with_config(config.encode())))

    def test_uncertain(self):
        """값이 없거나 형식이 다르거나 램디스크를 끝까지 풀지 못하면 모르는 것이다."""
        for config in (
            *(b"", b"SHA1=\n", b"KEEPVERITY=true\n", b"XSHA1=" + STOCK_SHA1.encode(), b"\xff\xfe\0"),
            *(f"SHA1={value}".encode() for value in (STOCK_SHA1[1:], f"{STOCK_SHA1}0", "g" * 40, "0" * 64)),
            f"SHA1={STOCK_SHA1}\nSHA1={'0' * 40}\n".encode(),
        ):
            with self.subTest(config):
                self.check(None, boot(self.with_config(config)))
        good = self.with_config(magisk_config())
        for content in (
            boot(cpio(*STOCK)),
            boot(cpio(*STOCK, "other", contents={"other": magisk_config()})),
            boot(self.with_config(magisk_config(), end=False)),
            boot(lz4(good)[:-9]),
            boot(b""),
            b"x" + boot(good),
            b"",
        ):
            with self.subTest(content[:48]):
                self.check(None, content)
        for name, value in (("_TIMEOUT", -1.0), ("_MAX_RAMDISK", 100)):
            with mock.patch.object(bootimage, name, value):
                self.check(None, boot(lz4(good)))


class SecurityPatchTest(unittest.TestCase):
    def check(self, expected, *descriptors):
        content = signed(boot(cpio(*STOCK)), *descriptors)
        self.assert_details(expected, content)
        return content

    def assert_details(self, expected, content):
        details = read(content)
        self.assertEqual((details.has_magisk, details.security_patch), (False, expected))

    def test_property(self):
        fingerprint = prop("com.android.build.init_boot.fingerprint", "Sony/example")
        self.check(DATE, partition("init_boot"), prop("com.android.build.init_boot.os_version", "17"), patch_property())
        self.check(DATE, fingerprint, patch_property())
        self.check(DATE, partition("boot"), patch_property("boot"), patch_property("system", "2026-01-01"))
        self.check(DATE, partition("boot"), patch_property("system"))
        self.check(DATE, partition("boot"), patch_property("system"), patch_property("vendor"))

    def test_no_certain_date(self):
        self.check(None)
        self.check(None, partition("init_boot"))
        self.check(None, partition("boot"), patch_property("system"), patch_property("vendor", "2026-01-01"))
        self.check(None, prop("example.build.init_boot.security_patch", DATE))
        for date in ("", "2026-08", "2026-13-01", "2026-08-00", "2026-08-01 ", "x2026-08-01", "２０２６-08-01"):
            with self.subTest(date):
                self.check(None, patch_property(date=date))

    def test_header_is_not_used(self):
        """헤더에는 연월만 있고 기기의 날짜와 같은지 모른다."""
        level = (17 << 14) << 11 | (2026 - 2000) << 4 | 8
        self.assertIsNone(read(boot(cpio(*STOCK), patch_level=level)).security_patch)
        self.assertIsNone(read(signed(boot(cpio(*STOCK), patch_level=level))).security_patch)

    def test_damaged(self):
        """어떤 크기를 적어 두어도 예외를 내지 않고, 램디스크는 따로 읽는다."""
        content = self.check(DATE, partition("init_boot"), patch_property())
        start, footer = content.index(b"AVB0"), len(content) - 64
        for position in (footer + 20, footer + 28, start + 12, start + 96, start + 104, start + 256 + 64 + 8):
            for value in (b"\xff" * 8, b"\x7f" + b"\xff" * 7, struct.pack(">Q", len(content))):
                with self.subTest((position, value)):
                    changed = content[:position] + value + content[position + 8 :]
                    self.assert_details(None, changed)
        for changed in (content[:-1], content[: footer - 50], content.replace(b"AVB0", b"AVB1")):
            self.assert_details(None, changed)
        for size in range(0, 700, 7):
            read(content[:size])
            read(content[-size:])


class KernelTest(unittest.TestCase):
    def test_every_header(self):
        for version in (0, 2, 3, 4):
            with self.subTest(version):
                self.assertIs(read(boot(cpio(*STOCK), version, b"k")).has_kernel, True)
                self.assertIs(read(boot(cpio(*STOCK), version)).has_kernel, False)
        # 램디스크를 읽지 못해도 헤더로 안다.
        self.assertIs(read(boot(b"")).has_kernel, False)

    def test_uncertain(self):
        good = boot(cpio(*STOCK), kernel=b"k" * 100)
        for content in (b"", b"ANDROID!", good[:47], b"VNDRBOOT" + good[8:], boot(cpio(*STOCK), version=5)):
            with self.subTest(content[:48]):
                self.assertIsNone(read(content).has_kernel)


class AvbHashTest(unittest.TestCase):
    IMAGE = boot(cpio(*STOCK))

    def check(self, expected, content):
        self.assertIs(read(content).matches_avb_hash, expected)

    def test_hash(self):
        for salt in (b"", b"salt" * 8):
            for chunk in (1000, 1024 * 1024):
                with self.subTest(salt=salt, chunk=chunk), mock.patch.object(bootimage, "_HASH_CHUNK", chunk):
                    content = signed(self.IMAGE, partition("init_boot", self.IMAGE, salt=salt), patch_property())
                    self.check(True, content)
                    for position in (12, len(self.IMAGE) - 1):
                        changed = bytearray(content)
                        changed[position] ^= 1
                        self.check(False, bytes(changed))
                    # 이미지 뒤의 채운 곳은 해시에 들지 않는다.
                    self.check(True, content.replace(b"\0" * 100 + b"AVBf", b"x" * 100 + b"AVBf"))

    def test_uncertain(self):
        good = partition("init_boot", self.IMAGE)
        for descriptors in (
            (),
            (patch_property(),),
            (good, partition("boot", self.IMAGE)),
            (partition("init_boot", self.IMAGE, algorithm=b"sha512"),),
            (partition("init_boot", self.IMAGE, algorithm=b""),),
            (partition("init_boot", self.IMAGE, digest=b"d" * 20),),
            (partition("init_boot"),),
            (partition("init_boot", self.IMAGE, size=0),),
            (partition("init_boot", self.IMAGE, size=len(self.IMAGE) + 10_000),),
            (partition("init_boot", self.IMAGE, size=2**64 - 1),),
            # 본문이 이름의 자리에도 이르지 못한다.
            (descriptor(2, b""),),
            (descriptor(2, b"\0" * 48),),
        ):
            with self.subTest(descriptors):
                self.check(None, signed(self.IMAGE, *descriptors))
        self.check(None, self.IMAGE)
        content = signed(self.IMAGE, good)
        for changed in (content[:-1], content[:-64], content.replace(b"AVB0", b"AVB1")):
            self.check(None, changed)

    def test_damaged(self):
        """어떤 길이를 적어 두어도 예외를 내지 않는다."""
        content = signed(self.IMAGE, partition("init_boot", self.IMAGE, salt=b"salt"))
        start = content.index(b"AVB0")
        lengths = start + 256 + 64 + 16 + 40
        for position in (lengths, lengths + 4, lengths + 8):
            with self.subTest(position - lengths):
                self.check(None, content[:position] + b"\xff" * 4 + content[position + 4 :])
        for size in range(0, len(content), 97):
            self.check(None, content[:size])
            read(content[-size:])

    def test_limit(self):
        content = signed(self.IMAGE, partition("init_boot", self.IMAGE), patch_property())
        with mock.patch.object(bootimage, "_TIMEOUT", -1.0):
            details = read(content)
        self.assertEqual((details.matches_avb_hash, details.has_kernel, details.security_patch), (None, False, DATE))


class AvbSignatureTest(unittest.TestCase):
    IMAGE = boot(cpio(*STOCK))

    def check(self, signature, digest, content):
        details = read(content)
        self.assertEqual((details.is_avb_signed, details.avb_digest), (signature, digest))

    def test_values(self):
        good, digest = partition("init_boot", self.IMAGE), hashlib.sha256(self.IMAGE).hexdigest()
        content = signed(self.IMAGE, good, key=KEY)
        self.check(True, digest, content)
        # 내용을 바꿔도 서명과 기대값은 그대로다.
        patched = b"ANDROID!" + b"x" * 8 + content[16:]
        self.check(True, digest, patched)
        self.assertIs(read(patched).matches_avb_hash, False)
        self.check(False, digest, content.replace(public_key(KEY), public_key(OTHER_KEY)))
        self.check(None, digest, signed(self.IMAGE, good))

    def test_uncertain(self):
        good = partition("init_boot", self.IMAGE)
        for descriptors in ((), (good, good), (partition("init_boot", self.IMAGE, algorithm=b"sha512"),)):
            self.check(True, None, signed(self.IMAGE, *descriptors, key=KEY))
        self.check(True, None, signed(self.IMAGE, partition("init_boot", digest=b"d" * 20), key=KEY))
        for content in (self.IMAGE, signed(self.IMAGE, good, key=KEY)[:-1]):
            self.check(None, None, content)


class PathBuildTest(unittest.TestCase):
    def test_folder_names(self):
        for path, expected in (
            ("C:/fw/XQ-EC72_Customized KR_69.1.A.2.78/init_boot.img", "69.1.A.2.78"),
            ("C:/69.1.A.2.78/boot/out/init_boot.img", "69.1.A.2.78"),
            ("C:/69.1.A.2.78/73.0.A.2.62/init_boot.img", "73.0.A.2.62"),
            ("C:/XQ-EC72_69.1.A.2.78_R10A/a.img", "69.1.A.2.78"),
            ("C:/69.1.A.2.78 (69.1.A.2.78)/a.img", "69.1.A.2.78"),
            # 어느 쪽인지 모른다.
            ("C:/67.2.A.2.118/69.1.A.2.78 to 69.1.A.2.100/a.img", None),
            # 폴더 이름만 본다.
            ("C:/fw/69.1.A.2.78.img", None),
            ("C:/1.2.3/a.img", None),
            ("C:/169.1.A.2.78/a.img", None),
            ("C:/69.1.A.2.78.5/a.img", None),
            ("C:/69.1.a.2.78/a.img", None),
            ("C:/a.img", None),
        ):
            with self.subTest(path):
                self.assertEqual(bootimage.find_build(Path(path)), expected)

    def test_display_id(self):
        # 앞의 둘은 실기기에서 읽은 값이다.
        for text, expected in (
            ("73.0.A.2.62 release-keys", "73.0.A.2.62"),
            ("71.2.A.2.70 release-keys", "71.2.A.2.70"),
            ("69.1.A.2.78", "69.1.A.2.78"),
            ("69.1.A.2.78 test-keys", "69.1.A.2.78 test-keys"),
            ("lineage_pdx234 release-keys", "lineage_pdx234 release-keys"),
        ):
            with self.subTest(text):
                self.assertEqual(bootimage.read_build(text), expected)


class InspectTest(EngineTest):
    def inspect(self, content, folder="fw", *options):
        path = self.app / folder / "a.img"
        path.parent.mkdir(exist_ok=True)
        path.write_bytes(content)
        return self.run_json("image", "inspect", "--file", str(path), *options)["data"]

    def test_stock(self):
        stock = self.app / "stock.img"
        # 부팅 이미지 부분이 아니라 파일 전체의 SHA-1이다.
        stock.write_bytes(b"stock")
        option = f"--stock={stock}"
        for expected, content in (
            (True, patched_boot()),
            (True, patched_boot(STOCK_SHA1.upper())),
            (False, patched_boot("0" * 40)),
            (None, patched_boot("none")),
            (None, boot(cpio(*STOCK))),
            (None, b"not an image"),
        ):
            with self.subTest(content[:48]):
                self.assertIs(self.inspect(content, "fw", option)["stockMatch"], expected)
                self.assertIsNone(self.inspect(content)["stockMatch"])
        _, _ = self.run_text("image", "inspect", "--file", str(self.app / "fw" / "a.img"), option)
        self.assertNotIn("다른 이미지", self.stderr)
        self.inspect(patched_boot("0" * 40))
        _, _ = self.run_text("image", "inspect", "--file", str(self.app / "fw" / "a.img"), option)
        self.assertIn("다른 이미지를 패치한 파일입니다.", self.stderr)

    def test_unreadable_stock(self):
        self.inspect(patched_boot())
        path, held = self.app / "fw" / "a.img", self.app / "held.img"
        held.write_bytes(b"stock")
        with exclusive(held):
            for stock in (self.app / "none.img", self.app, held):
                with self.subTest(stock.name):
                    result = self.run_json("image", "inspect", "--file", str(path), "--stock", str(stock))
                    self.assertEqual((result["exitCode"], result["reason"]), (5, "file-missing"))
                    self.assertEqual(result["args"], {"name": stock.name})

    def test_values(self):
        image = boot(lz4(cpio(*PATCHED)))
        content = signed(image, partition("init_boot", image), patch_property(), key=KEY)
        self.assertEqual(
            self.inspect(content, "XQ-EC72_69.1.A.2.78"),
            {
                "isBootImage": True,
                "magisk": True,
                "stockMatch": None,
                "hasKernel": False,
                "avbHashMatch": True,
                "avbSigned": True,
                "avbDigest": hashlib.sha256(image).hexdigest(),
                "securityPatch": DATE,
                "pathBuild": "69.1.A.2.78",
                "bytes": len(content),
                "sha256": hashlib.sha256(content).hexdigest(),
            },
        )
        data = self.inspect(signed(boot(gzip.compress(cpio(*STOCK)))))
        self.assertEqual((data["magisk"], data["securityPatch"], data["pathBuild"]), (False, None, None))
        self.assertEqual((data["hasKernel"], data["avbHashMatch"]), (False, None))
        self.assertTrue(self.inspect(boot(cpio(*STOCK), kernel=b"k"))["hasKernel"])
        # 부팅 이미지가 아니면 안을 보지 않는다.
        data = self.inspect(b"x" + content)
        self.assertEqual((data["isBootImage"], data["magisk"], data["securityPatch"]), (False, None, None))
        self.assertEqual((data["hasKernel"], data["avbHashMatch"]), (None, None))
        self.assertEqual((data["avbSigned"], data["avbDigest"]), (None, None))

    def test_text(self):
        folder = self.app / "69.1.A.2.78"
        folder.mkdir()
        (folder / "a.img").write_bytes(signed(boot(cpio(*STOCK)), patch_property()))
        code, text = self.run_text("image", "inspect", "--file", str(folder / "a.img"))
        self.assertEqual((code, self.stderr), (0, ""))
        self.assertRegex(text, rf"보안 패치 +{DATE}")
        self.assertRegex(text, r"빌드 번호 +69\.1\.A\.2\.78")
        (self.app / "a.img").write_bytes(boot(cpio(*STOCK)))
        _, text = self.run_text("image", "inspect", "--file", str(self.app / "a.img"))
        self.assertNotIn("보안 패치", text)
        self.assertNotIn("빌드 번호", text)


if __name__ == "__main__":
    unittest.main()
