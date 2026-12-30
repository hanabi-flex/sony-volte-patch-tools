"""firmware convert-sin. 시험 안에서 만든 작은 .sin 파일만 쓴다."""

import errno
import gzip
import hashlib
import random
import shutil
import struct
import tarfile
import unittest
from pathlib import Path
from unittest import mock

from support import EngineTest, exclusive, pack_tar, write_sin
from test_avb import KEY, partition, signed

from sonyvolte import files, sin

BLOCK = 4096
RAW, FILL, SKIP, LZ4 = 0xCAC1, 0xCAC2, 0xCAC3, 0xCAC5


def chunk(kind, blocks, body=b"", size=None):
    return struct.pack("<2H2I", kind, 0, blocks, 12 + len(body) if size is None else size) + body


def sparse(blocks, *chunks, count=None, major=1, header=28, block_size=BLOCK):
    fields = (major, 0, header, 12, block_size, blocks, len(chunks) if count is None else count, 0)
    return struct.pack("<I4H4I", 0xED26FF3A, *fields) + b"".join(chunks)


def lz4(*sequences, last=b""):
    """(새 내용, 거리, 길이)를 차례로 넣은 LZ4 블록."""
    packed = bytearray()

    def extra(length):
        return b"\xff" * ((length - 15) // 255) + bytes([(length - 15) % 255]) if length >= 15 else b""

    for literal, distance, length in sequences:
        packed.append(min(len(literal), 15) << 4 | min(length - 4, 15))
        packed += extra(len(literal)) + literal + struct.pack("<H", distance) + extra(length - 4)
    packed.append(min(len(last), 15) << 4)
    return bytes(packed + extra(len(last)) + last)


class ConvertTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.source = self.app / "fw" / "init_boot_X.sin"
        self.source.parent.mkdir()
        write_sin(self.source, b"image")
        self.output = self.app / "data" / "output"
        self.work = self.app / "data" / "work"

    def convert(self, *options, source=None):
        argv = ("--input", str(source or self.source), "--output", str(self.output))
        return self.run_events("firmware", "convert-sin", *argv, *options)

    def saved(self):
        return {path.name: path.read_bytes() for path in self.output.iterdir()} if self.output.exists() else {}

    def assert_clean(self):
        """작업마다 만든 폴더가 남지 않았다."""
        self.assertEqual(list(self.work.iterdir()) if self.work.exists() else [], [])

    def assert_image(self, expected):
        _, result = self.convert("--overwrite")
        self.assertEqual(result["exitCode"], 0, result)
        # 다를 때 큰 내용을 그대로 보이지 않는다.
        self.assertEqual(result["data"]["sha256"], hashlib.sha256(expected).hexdigest())
        self.assertTrue(self.saved()["init_boot_X.img"] == expected)

    def assert_failed(self, reason, cause_key, *options):
        """실패한 이유를 알리고 결과 파일을 남기지 않는다."""
        before = self.saved()
        events, result = self.convert(*options)
        self.assertEqual((result["exitCode"], result["reason"], result["data"]), (1, reason, {}))
        failure = [event for event in events if event["type"] == "log"][-1]
        self.assertEqual((failure["key"], failure["level"]), ("common.convert.log.failed", "error"))
        self.assertEqual(failure["args"]["cause"]["key"], cause_key)
        self.assertEqual(self.saved(), before)
        self.assert_clean()
        return result

    def assert_unusable(self, cause="format"):
        result = self.assert_failed("command-failed", f"common.convert.cause.{cause}")
        self.assertEqual(result["args"]["cause"], cause)


class CommandTest(ConvertTest):
    def test_convert(self):
        events, result = self.convert("--task=adv.unsin", "--source=adv", "--history=new")
        path = self.output / "init_boot_X.img"
        self.assertEqual(result["exitCode"], 0)
        self.assertEqual(
            result["data"],
            {
                "path": str(path),
                "sha256": hashlib.sha256(b"image").hexdigest(),
                "bytes": 5,
                "avbSigned": None,
                "avbDigest": None,
                "pathBuild": None,
            },
        )
        self.assertEqual([event["type"] for event in events], ["step", "progress", "log", "log", "step"])
        self.assertEqual(
            [events[0][name] for name in ("id", "kind", "nameKey")], ["convert", "read", "common.step.convert"]
        )
        self.assertIsNone(events[1]["value"])
        self.assertEqual(
            [(event["key"], event["args"]) for event in events[2:4]],
            [
                ("common.convert.log.source", {"file": "init_boot_X.sin", "count": 1}),
                ("common.convert.log.ok", {"file": "init_boot_X.img"}),
            ],
        )
        self.assertEqual(self.saved(), {"init_boot_X.img": b"image"})
        self.assertTrue(self.source.exists())
        self.assertEqual(self.tools.calls, [])
        self.assert_clean()
        record = self.read_record(result["historyId"])
        self.assertEqual(record["inputs"], {"file": "init_boot_X.sin", "output": "init_boot_X.img"})
        self.assertEqual([step["status"] for step in record["steps"]], ["done"])

    def test_values_of_the_image(self):
        """빌드 번호는 결과가 아니라 원본의 경로에서 읽는다."""
        source = self.app / "XQ-EC72_69.1.A.2.78" / "init_boot_X.sin"
        source.parent.mkdir()
        self.output = self.app / "67.2.A.2.118"
        image = b"ANDROID!" + b"image" * 100
        for content, expected in (
            (signed(image, partition("init_boot", image), key=KEY), (True, hashlib.sha256(image).hexdigest())),
            (signed(image, partition("init_boot", image)), (None, hashlib.sha256(image).hexdigest())),
            # image inspect와 같이 부팅 이미지만 본다.
            (signed(b"x" + image, partition("dtbo", image), key=KEY), (None, None)),
            (image, (None, None)),
        ):
            write_sin(source, content)
            data = self.convert("--overwrite", source=source)[1]["data"]
            self.assertEqual((data["avbSigned"], data["avbDigest"], data["pathBuild"]), (*expected, "69.1.A.2.78"))

    def test_plan(self):
        argv = ("--input", str(self.source), "--output", str(self.output))
        data = self.run_json("plan", "firmware", "convert-sin", *argv)["data"]
        path = str(self.output / "init_boot_X.img")
        self.assertEqual((data["commands"], data["outputs"]), ([], [{"path": path, "exists": False}]))

    def test_the_same_folder_and_the_human_output(self):
        self.output = self.source.parent
        argv = ("firmware", "convert-sin", "--input", str(self.source), "--output", str(self.output))
        code, text = self.run_text(*argv)
        self.assertEqual(code, 0)
        self.assertIn(str(self.output / "init_boot_X.img"), text)
        self.assertEqual(sorted(self.saved()), ["init_boot_X.img", "init_boot_X.sin"])
        # 까닭은 로그에 한 번만 나온다.
        self.source.write_bytes(b"sin")
        self.assertEqual(self.run_text(*argv, "--overwrite")[0], 1)
        self.assertEqual(self.stderr.count("알 수 없는 형식이거나 손상된 sin 파일"), 1)
        self.assertEqual(
            self.stderr.splitlines()[-2:], ["변환에 실패했습니다.", "올바른 .sin 파일인지 확인해 주세요."]
        )

    def test_other_names(self):
        for name in ("한글 이름.SIN", "-d.sin"):
            with self.subTest(name):
                source = self.source.with_name(name)
                source.write_bytes(self.source.read_bytes())
                _, result = self.convert(source=source)
                self.assertEqual(result["exitCode"], 0)
                self.assertEqual(Path(result["data"]["path"]).name, f"{source.stem}.img")

    def test_wrong_input_leaves_no_record(self):
        other = self.source.with_suffix(".img")
        other.write_bytes(b"x")
        for source, reason in ((other, "invalid-args"), (self.source.with_name("none.sin"), "file-missing")):
            _, result = self.convert(source=source)
            self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (5, reason, None))
        self.assertEqual(self.record_ids(), [])

    def test_existing_output(self):
        self.output.mkdir(parents=True)
        path = self.output / "init_boot_X.img"
        path.write_bytes(b"old")
        _, result = self.convert()
        self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (5, "output-exists", None))
        self.assertEqual(self.saved(), {"init_boot_X.img": b"old"})
        self.assertEqual(self.convert("--overwrite")[1]["exitCode"], 0)
        self.assertEqual(self.saved(), {"init_boot_X.img": b"image"})
        # 실패하면 앞의 이미지를 그대로 둔다.
        self.source.write_bytes(b"sin")
        self.assert_failed("command-failed", "common.convert.cause.format", "--overwrite")

    def test_a_file_created_while_converting_is_not_replaced(self):
        def write(*args):
            write_image(*args)
            self.output.mkdir(parents=True)
            (self.output / "init_boot_X.img").write_bytes(b"mine")

        write_image = sin._write_image
        with mock.patch.object(sin, "_write_image", write):
            _, result = self.convert()
        self.assertEqual((result["exitCode"], result["reason"]), (5, "output-exists"))
        self.assertIsNotNone(result["historyId"])
        self.assertEqual(self.saved(), {"init_boot_X.img": b"mine"})

    def test_copying_or_saving_fails(self):
        with exclusive(self.source):
            self.assert_failed("save-failed", "common.efs.backup.cause.read")
        self.output.mkdir(parents=True)
        path = self.output / "init_boot_X.img"
        path.write_bytes(b"old")
        with exclusive(path):
            _, result = self.convert("--overwrite")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "save-failed"))
        self.assertEqual(self.saved(), {"init_boot_X.img": b"old"})
        self.output = path / "below a file"
        self.assert_failed("save-failed", "common.efs.backup.cause.disk")

    def test_disk_full(self):
        usage = shutil.disk_usage(self.app)._replace(free=4)
        with mock.patch.object(shutil, "disk_usage", return_value=usage):
            self.assert_failed("save-failed", "common.efs.backup.cause.disk")
        with mock.patch.object(files, "copy", side_effect=OSError(errno.ENOSPC, "full")):
            self.assert_failed("save-failed", "common.efs.backup.cause.disk")

    def test_cancel(self):
        self.output.mkdir(parents=True)

        def canceling(function, matches=lambda *args: True):
            def run(*args):
                if matches(*args):
                    self.cancel()
                return function(*args)

            return run

        copy = files.copy
        for name, patch in {
            "복사": mock.patch.object(files, "copy", canceling(copy, lambda _, target, __: self.work in target.parents)),
            "목록": mock.patch.object(sin, "_find_parts", canceling(sin._find_parts)),
            "변환": mock.patch.object(sin, "_pass", canceling(sin._pass)),
            "저장": mock.patch.object(
                files, "copy", canceling(copy, lambda _, target, __: self.output in target.parents)
            ),
        }.items():
            with self.subTest(name):
                with patch:
                    events, result = self.convert()
                self.assertEqual((result["exitCode"], result["reason"]), (4, None))
                self.assertEqual(events[-1]["status"], "skipped")
                self.assertNotIn("verdict", [event.get("kind") for event in events])
                self.assertEqual(self.saved(), {})
                self.assert_clean()


class ArchiveTest(ConvertTest):
    def write(self, *entries, compress=False):
        content = pack_tar(entries)
        self.source.write_bytes(gzip.compress(content) if compress else content)

    def test_parts_are_joined_in_number_order(self):
        parts = [(f"image.{number:03}", b"%d," % number) for number in range(1001)]
        expected = b"".join(content for _, content in parts)
        random.Random(1).shuffle(parts)
        for compress in (False, True):
            with self.subTest(compress):
                self.write(("image.cms", b"signature"), *parts, compress=compress)
                self.assert_image(expected)

    def test_paths_in_the_archive_are_not_used(self):
        self.write(("../../outside.cms", b""), ("../../outside.000", b"image"))
        self.assert_image(b"image")
        self.assertEqual(list(self.app.rglob("outside*")), [])

    def test_missing_part(self):
        for numbers in ((1, 2), (0, 2)):
            with self.subTest(numbers):
                self.write(*((f"image.{number:03}", b"x") for number in numbers))
                self.assert_unusable("parts")

    def test_unusable_archives(self):
        for name, entries in {
            "조각이 없음": [("image.cms", b"x")],
            "번호가 겹침": [("image.000", b"x"), ("image.0000", b"x")],
            "번호가 아님": [("image.000", b"x"), ("image.txt", b"x")],
            "전각 숫자": [("image.０００", b"x")],
            "두 이미지": [("boot.000", b"x"), ("dsp.001", b"x")],
            "빈 이미지": [("image.000", b"")],
        }.items():
            with self.subTest(name):
                self.write(*entries)
                self.assert_unusable()

    def test_damaged_files(self):
        plain = self.source.read_bytes()
        packed = gzip.compress(plain)
        link = tarfile.TarInfo("image.000")
        link.type, link.linkname = tarfile.SYMTYPE, "C:/Windows/win.ini"
        for name, content in {
            "빈 파일": b"",
            "tar가 아님": b"sin" * 1000,
            "잘린 tar": plain[:1300],
            "링크": link.tobuf(tarfile.USTAR_FORMAT) + bytes(1024),
            "잘린 gzip": packed[:-20],
            "손상된 gzip": packed[:40] + b"\xff\xff\xff" + packed[43:],
            "CRC가 다른 gzip": packed[:-8] + b"\0\0\0\0" + packed[-4:],
        }.items():
            with self.subTest(name):
                self.source.write_bytes(content)
                self.assert_unusable()

    def test_size_limit(self):
        with mock.patch.object(sin, "_MAX_IMAGE", 10):
            write_sin(self.source, b"123456", b"12345")
            self.assert_unusable()
        with mock.patch.object(sin, "_MAX_IMAGE", 20 * BLOCK):
            write_sin(self.source, sparse(21, chunk(SKIP, 21)))
            self.assert_unusable()
        with mock.patch.object(sin, "_MAX_MEMBERS", 2):
            write_sin(self.source, b"1", b"2")
            self.assert_unusable()


class SparseTest(ConvertTest):
    def test_parts_overlay_one_image(self):
        first, second = b"1" * BLOCK, b"2" * 2 * BLOCK
        write_sin(
            self.source,
            sparse(8, chunk(RAW, 1, first), chunk(SKIP, 7)),
            sparse(8, chunk(SKIP, 3), chunk(RAW, 2, second), chunk(FILL, 1, b"abcd"), chunk(SKIP, 2)),
        )
        self.assert_image(first + bytes(2 * BLOCK) + second + b"abcd" * (BLOCK // 4) + bytes(2 * BLOCK))

    def test_large_chunks(self):
        blocks = 600
        raw = random.Random(2).randbytes(blocks * BLOCK)
        write_sin(self.source, sparse(2 * blocks, chunk(FILL, blocks, b"wxyz"), chunk(RAW, blocks, raw)))
        self.assert_image(b"wxyz" * (blocks * BLOCK // 4) + raw)

    def test_unusable_sparse(self):
        data = b"x" * BLOCK
        for name, parts in {
            "모르는 종류": [sparse(1, chunk(0xCAC9, 1, data))],
            "CRC 청크": [sparse(1, chunk(RAW, 1, data), chunk(0xCAC4, 0, b"\0" * 4))],
            "모르는 버전": [sparse(1, chunk(RAW, 1, data), major=2)],
            "작은 머리글": [sparse(1, chunk(RAW, 1, data), header=20)],
            "잘린 머리글": [sparse(1)[:20]],
            "블록 크기 0": [sparse(1, chunk(SKIP, 1), block_size=0)],
            "raw의 크기가 다름": [sparse(1, chunk(RAW, 1, data[:-4]))],
            "fill의 크기가 다름": [sparse(1, chunk(FILL, 1, b"12"))],
            "내용이 있는 빈 자리": [sparse(1, chunk(SKIP, 1, b"1234"))],
            "파일보다 큰 청크": [sparse(1, chunk(RAW, 1, data, size=99999))],
            "머리글보다 작은 청크": [sparse(1, chunk(SKIP, 1, size=4))],
            "이미지보다 큰 청크": [sparse(1, chunk(SKIP, 2))],
            "모자란 블록": [sparse(2, chunk(SKIP, 1))],
            "모자란 청크": [sparse(1, chunk(SKIP, 1), count=2)],
            "남은 내용": [sparse(1, chunk(SKIP, 1)) + b"1234"],
            "조각마다 다른 크기": [sparse(1, chunk(SKIP, 1)), sparse(2, chunk(SKIP, 2))],
            "sparse가 아닌 조각이 섞임": [sparse(1, chunk(SKIP, 1)), data],
        }.items():
            with self.subTest(name):
                write_sin(self.source, *parts)
                self.assert_unusable()


class Lz4Test(ConvertTest):
    """Sony가 더한 LZ4 청크."""

    def write(self, packed, blocks=1):
        write_sin(self.source, sparse(blocks, chunk(LZ4, blocks, packed)))

    def test_repeats(self):
        self.write(lz4((b"abcd", 4, BLOCK - 9), last=b"tail!"))
        self.assert_image(b"abcd" * ((BLOCK - 5) // 4) + (b"abcd" * 2)[: (BLOCK - 5) % 4] + b"tail!")
        zeros = 1000 * BLOCK
        self.write(lz4((b"\0", 1, zeros - 6), last=b"12345"), 1000)
        self.assert_image(bytes(zeros - 5) + b"12345")

    def test_random_contents(self):
        """여러 번에 나누어 읽고 쓰는 크기의 내용."""
        generator = random.Random(3)
        for sizes in ((0, 40, 60), (0, 300, 5000), (100_000, 1_500_000, 2_500_000)):
            with self.subTest(sizes):
                sequences, expected = [], bytearray()
                while len(expected) < 5_000_000:
                    literal = generator.randbytes(generator.randint(1 if not expected else sizes[0], sizes[1]))
                    expected += literal
                    distance = generator.choice((1, 3, 40, 65535, generator.randint(1, 65535)))
                    distance, length = min(distance, len(expected)), generator.randint(4, sizes[2])
                    sequences.append((literal, distance, length))
                    pattern = bytes(expected[-distance:])
                    expected += (pattern * (length // distance + 1))[:length]
                last = generator.randbytes(-len(expected) % BLOCK + BLOCK)
                expected += last
                self.write(lz4(*sequences, last=last), len(expected) // BLOCK)
                self.assert_image(bytes(expected))

    def test_damaged_contents(self):
        good = lz4((b"abcd", 4, BLOCK - 9), last=b"tail!")
        for name, packed in {
            "비어 있음": b"",
            "잘림": good[:-1],
            "거리만 잘림": good[:6],
            "거리가 0": lz4((b"abcd", 0, BLOCK - 9), last=b"tail!"),
            "내용보다 앞": lz4((b"abcd", 5, BLOCK - 9), last=b"tail!"),
            "모자란 크기": lz4((b"abcd", 4, BLOCK - 10), last=b"tail!"),
            "넘는 크기": lz4((b"abcd", 4, 5_000_000), last=b"tail!"),
        }.items():
            with self.subTest(name):
                self.write(packed)
                self.assert_unusable()


if __name__ == "__main__":
    unittest.main()
