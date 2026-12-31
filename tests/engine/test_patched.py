"""files pull-patched. 기기의 폴더는 가짜 adb가 정해 둔 모양으로 답한다."""

import hashlib
import json
import unittest
from dataclasses import dataclass
from pathlib import Path
from unittest import mock

from support import GETPROP, OTHER_SERIAL, SERIAL, EngineTest, adb_devices, exclusive, failed
from test_bootimage import STOCK, STOCK_SHA1, boot, cpio, patched_boot

from sonyvolte import connection, files, images, jobs, locks
from sonyvolte.commands import patched
from sonyvolte.commands.patched import parse_listing
from sonyvolte.paths import AppFolder
from sonyvolte.process import Completed, ToolTimeout

NOW = 1_798_700_000
OLD = NOW - 86_400
OTHER_SHA1 = "0" * 40
LIST = f"adb -s {SERIAL} shell {patched._LIST}"
FOLDER = "/sdcard/Download"

MATCH = patched_boot()
OTHER = patched_boot(OTHER_SHA1)
UNKNOWN = boot(cpio(*STOCK))


@dataclass
class File:
    content: bytes
    modified: int = OLD


class PatchedTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.install_adb()
        self.connect((SERIAL, "device"))
        self.tools.answers[f"adb -s {SERIAL} shell getprop"] = GETPROP + "[ro.boot.slot_suffix]: [_a]\n"
        self.tools.answers[LIST] = lambda: self.listing()
        self.output = self.app / "output"
        self.stock = self.app / "init_boot.img"
        self.stock.write_bytes(b"stock")
        self.work = self.app / "data" / "work"
        self.folder: dict[str, File] = {}
        self.state, self.now = "folder", str(NOW)
        # 파일을 받는 때마다 부르고, 돌려준 값이 있으면 받는 대신 그 답을 쓴다.
        self.on_pull = lambda name: None
        self.streams = []
        run, stream = self.tools.run, jobs.stream

        def pull(executable, arguments, timeout):
            if arguments[2:3] != ["pull"]:
                return run(executable, arguments, timeout)
            _, _, _, source, target = arguments
            self.tools.calls.append(f"pull {source}")
            self.assertEqual(Path(target).parent.parent, self.work)
            name = source.removeprefix(f"{FOLDER}/")
            answer = self.on_pull(name)
            if isinstance(answer, Exception):
                raise answer
            if answer is None and name in self.folder:
                Path(target).write_bytes(self.folder[name].content)
                return Completed(0, f"{source}: 1 file pulled, 0 skipped.", "")
            return answer or failed(f"adb: error: failed to stat remote object '{source}'")

        def watch(control, executable, arguments, on_output, idle_timeout, **settings):
            self.streams.append({"control": control, "idle_timeout": idle_timeout, **settings})
            return stream(control, executable, list(arguments), on_output, idle_timeout, **settings)

        self.tools.run = pull
        for patch in (mock.patch.object(jobs, "stream", watch), mock.patch.object(connection, "_INTERVAL", 0.01)):
            patch.start()
            self.addCleanup(patch.stop)

    def connect(self, *rows):
        self.tools.answers["adb devices -l"] = adb_devices(*rows)

    def listing(self):
        lines = [f"{len(file.content)} {file.modified} {FOLDER}/{name}/" for name, file in sorted(self.folder.items())]
        return "\n".join([self.now, self.state, *lines, f"end {len(lines)}", ""])

    def put(self, **files):
        """이름마다 (내용, 수정 시각)."""
        self.folder = {f"magisk_patched-{name}.img": File(*file) for name, file in files.items()}

    def pull(self, *options, stock=True):
        given = [f"--stock={self.stock}"] if stock else []
        return self.run_events("files", "pull-patched", "--to", str(self.output), *given, *options)

    def use_large_stock(self):
        """크기가 다른 파티션의 이미지처럼 OTHER와 UNKNOWN보다 큰 순정 이미지를 쓴다."""
        content = b"stock" * 8000
        self.stock.write_bytes(content)
        self.small_match = patched_boot(hashlib.sha1(content).hexdigest())
        self.large_match = self.small_match + b"\0" * len(content)
        self.assertLess(max(len(OTHER), len(UNKNOWN), len(self.small_match)), len(content))

    def pulled(self):
        """받은 파일의 이름 가운데 다른 부분."""
        prefix = f"pull {FOLDER}/magisk_patched-"
        return [call.removeprefix(prefix).removesuffix(".img") for call in self.tools.calls if call.startswith("pull ")]

    def saved(self):
        return {path.name: path.read_bytes() for path in self.output.iterdir()} if self.output.is_dir() else {}

    def assert_clean(self):
        self.assertEqual(list(self.work.iterdir()) if self.work.is_dir() else [], [])

    def assert_ends(self, result, code, reason, saved=None):
        self.assertEqual((result["exitCode"], result["reason"]), (code, reason))
        self.assertEqual(self.saved(), saved or {})
        self.assert_clean()
        if code:
            nothing = ("path", "name", "bytes", "sha256", "modifiedAt", "stockMatch")
            self.assertEqual([result["data"][name] for name in nothing], [None] * 6)

    def assert_saved(self, result, name, match, count):
        name = f"magisk_patched-{name}.img"
        content = self.folder[name].content
        self.assert_ends(result, 0, None, {name: content})
        data = result["data"]
        self.assertEqual((data["name"], data["path"]), (name, str(self.output / name)))
        self.assertEqual((data["bytes"], data["sha256"]), (len(content), hashlib.sha256(content).hexdigest()))
        self.assertEqual((data["stockMatch"], data["count"]), (match, count))
        self.assertEqual((data["candidates"], data["excluded"]), ([], 0))


class RulesTest(PatchedTest):
    """V03-03 '파일을 고르는 규칙'."""

    def test_events_and_result(self):
        self.put(a=(MATCH,))
        events, result = self.pull("--history=new", "--source=wizard", "--task=root")
        self.assert_saved(result, "a", True, 1)
        keys = ["device", "path", "name", "bytes", "sha256", "modifiedAt", "stockMatch"]
        self.assertEqual(list(result["data"]), [*keys, "count", "candidates", "excluded", "isTimeReliable"])
        self.assertEqual((result["data"]["device"]["serial"], result["data"]["device"]["slot"]), (SERIAL, "a"))
        self.assertEqual(result["data"]["modifiedAt"], "2026-12-30T06:53:20.000Z")
        steps = [event for event in events if event["type"] == "step"]
        self.assertEqual(
            [(step["id"], step["nameKey"], step["kind"], step["phase"], step.get("status")) for step in steps],
            [
                ("wait", "common.step.wait", "read", "start", None),
                ("wait", "common.step.wait", "read", "end", "done"),
                ("pull", "common.step.push", "read", "start", None),
                ("pull", "common.step.push", "read", "end", "done"),
            ],
        )
        self.assertEqual(steps[2]["historyId"], result["historyId"])
        [progress] = [event for event in events if event["type"] == "progress"]
        self.assertEqual([progress[name] for name in ("id", "value", "current", "total")], ["pull", None, 1, 1])
        self.assertEqual(self.tools.calls.count(f"adb -s {SERIAL} shell getprop"), 1)

    def test_only_patched_files_of_the_folder(self):
        """규칙 1. 이름의 대소문자는 가리지 않고, Windows에서 쓸 수 없는 이름은 뺀다."""
        names = ("MAGISK_a.IMG", "magisk.img", "magisk 'b' $(c) 한글.img")
        wrong = ("magisk:.img", "magisk?.img", "magisk\x1b[2J.img", "magisk\ufffd.img", "magiſk.img", "boot.img")
        self.folder = {name: File(UNKNOWN) for name in (*names, *wrong)}
        data = self.pull()[1]["data"]
        self.assertEqual((data["count"], {file["name"] for file in data["candidates"]}), (3, set(names)))

    def test_latest_first(self):
        self.put(old=(MATCH, OLD - 5), b=(MATCH, OLD), a=(MATCH, OLD), other=(OTHER, OLD + 9))
        events, result = self.pull()
        # 처음으로 같은 파일에서 멈춘다.
        self.assert_saved(result, "a", True, 4)
        self.assertEqual(self.pulled(), ["other", "a"])
        progress = [(event["current"], event["total"]) for event in events if event["type"] == "progress"]
        self.assertEqual(progress, [(1, 4), (2, 4)])

    def test_empty_files(self):
        """규칙 2. 방금 만든 0바이트 파일이 있으면 다른 파일이 있어도 받지 않는다."""
        for case, modified, is_recent in (
            ("방금", NOW, True),
            ("10분 전", NOW - 600, True),
            ("10분 뒤", NOW + 600, True),
            ("오래됨", NOW - 601, False),
            ("먼 미래", NOW + 601, False),
        ):
            for good in (OLD, NOW, NOW + 86_400):
                for stock in (True, False):
                    with self.subTest(case, good=good, stock=stock):
                        self.output = self.app / f"{case} {good} {stock}"
                        self.tools.calls.clear()
                        self.put(new=(b"", modified), good=(MATCH, good))
                        result = self.pull(stock=stock)[1]
                        if is_recent:
                            self.assert_ends(result, 1, "patch-unfinished")
                            self.assertEqual(result["args"], {"name": "magisk_patched-new.img"})
                            self.assertEqual((self.pulled(), result["data"]["count"]), ([], 1))
                        else:
                            self.assert_saved(result, "good", True if stock else None, 1)
        self.output = self.app / "nothing"
        self.put(a=(b"", OLD), b=(b"", OLD))
        self.assert_ends(self.pull()[1], 1, "patch-unfinished")

    def test_files_smaller_than_the_stock_image(self):
        """규칙 2. 받아서 원본이 다르다는 것이 확인되지 않으면 마치지 않은 파일이다."""
        self.use_large_stock()
        for case, content in (("깨짐", b"1234"), ("원본을 알 수 없음", UNKNOWN), ("원본이 같음", self.small_match)):
            for modified, is_recent in ((NOW - 600, True), (NOW + 600, True), (NOW - 601, False), (NOW + 601, False)):
                with self.subTest(case, modified=modified - NOW):
                    self.output = self.app / f"{case} {modified}"
                    self.tools.calls.clear()
                    self.put(new=(content, modified), good=(self.large_match, OLD))
                    result = self.pull()[1]
                    if is_recent:
                        self.assert_ends(result, 1, "patch-unfinished")
                        self.assertEqual(result["args"], {"name": "magisk_patched-new.img"})
                        self.assertEqual((self.pulled(), result["data"]["count"]), (["new"], 1))
                    else:
                        self.assert_saved(result, "good", True, 1)
                        self.assertEqual(self.pulled(), ["new", "good"])
        self.output = self.app / "nothing"
        # 남은 파일이 없다.
        self.put(a=(b"", OLD), b=(b"x", OLD), c=(self.small_match, OLD - 1))
        result = self.pull()[1]
        self.assert_ends(result, 1, "patch-unfinished")
        self.assertEqual(result["data"]["count"], 0)
        # 순정 이미지가 없으면 크기는 0바이트인지만 본다.
        self.put(a=(b"", OLD), b=(b"x", OLD))
        self.assert_saved(self.pull(stock=False)[1], "b", None, 1)

    def test_a_small_file_of_another_partition(self):
        """규칙 2. 순정보다 작아도 원본이 다르면 완성된 파일이다."""
        self.use_large_stock()
        for modified in (NOW, OLD):
            with self.subTest(modified=modified):
                self.put(a=(OTHER, modified), b=(b"1234", OLD - 1))
                result = self.pull()[1]
                self.assert_ends(result, 1, "stock-mismatch")
                self.assertEqual(result["data"]["count"], 1)
        large = UNKNOWN + b"\0" * len(self.large_match)
        self.put(a=(OTHER, NOW), b=(large, OLD), c=(b"1234", OLD - 1), d=(large, OLD - 2))
        result = self.pull()[1]
        self.assert_ends(result, 5, "file-multiple")
        data = result["data"]
        self.assertEqual([file["name"][-5] for file in data["candidates"]], ["b", "d"])
        self.assertEqual((data["count"], data["excluded"]), (3, 1))
        self.put(a=(OTHER, NOW), b=(self.large_match, OLD), c=(b"1234", OLD - 1))
        self.assert_saved(self.pull()[1], "b", True, 2)

    def test_unread_clock_of_the_device(self):
        """기기의 시각을 읽지 못하면 마치지 않은 파일을 아직 만드는 중으로 본다."""
        for now in ("", "date: bad", "-5", "9" * 40):
            for content in (b"", b"1234"):
                for good in (OLD - 1, OLD + 1):
                    # 원본이 같은 파일을 먼저 찾으면 그보다 오래된 작은 파일은 받지 않는다.
                    if content and good > OLD:
                        continue
                    with self.subTest(now, content=content, good=good):
                        self.now = now
                        self.put(new=(content, OLD), good=(MATCH, good))
                        self.assert_ends(self.pull()[1], 1, "patch-unfinished")
        # 마친 파일만 있으면 시각이 필요 없다.
        self.put(good=(MATCH, OLD))
        self.assert_saved(self.pull()[1], "good", True, 1)

    def test_reliable_times(self):
        for case, now, modified, expected in (
            ("정상", NOW, OLD, True),
            ("조금 앞섬", NOW, NOW + 600, True),
            ("미래", NOW, NOW + 601, False),
            ("읽지 못함", "", OLD, False),
        ):
            with self.subTest(case):
                self.now = str(now)
                self.put(a=(UNKNOWN, OLD - 1), b=(UNKNOWN, modified))
                for stock in (True, False):
                    result = self.pull(stock=stock)[1]
                    self.assert_ends(result, 5, "file-multiple")
                    self.assertIs(result["data"]["isTimeReliable"], expected)
        self.now = str(NOW)
        # 목록에 넣지 않는 파일의 시각도 본다.
        self.put(a=(b"", NOW + 601), b=(UNKNOWN, OLD), c=(UNKNOWN, OLD))
        self.assertIs(self.pull()[1]["data"]["isTimeReliable"], False)
        self.put(a=(MATCH, OLD))
        self.assertIs(self.pull()[1]["data"]["isTimeReliable"], True)
        self.tools.answers[LIST] = failed()
        self.assertIs(self.pull()[1]["data"]["isTimeReliable"], False)

    def test_strange_times_of_files(self):
        self.put(a=(UNKNOWN, 10**17), b=(UNKNOWN, -1), c=(UNKNOWN, 0))
        candidates = self.pull()[1]["data"]["candidates"]
        self.assertEqual(
            [file["modifiedAt"] for file in candidates], [None, "1970-01-01T00:00:00.000Z", "1969-12-31T23:59:59.000Z"]
        )

    def test_one_file_of_unknown_origin(self):
        """규칙 4. 하나이면 그 파일을 가져온다. 다시 받지 않는다."""
        self.put(a=(OTHER, OLD), b=(UNKNOWN, OLD - 1), c=(OTHER, OLD - 2))
        self.assert_saved(self.pull()[1], "b", None, 3)
        self.assertEqual(self.pulled(), ["a", "b", "c"])

    def test_several_files_of_unknown_origin(self):
        """규칙 4. 원본이 다른 파일은 목록에 넣지 않는다."""
        self.put(a=(OTHER, OLD), b=(UNKNOWN, OLD - 1), c=(UNKNOWN + b"\0", OLD - 2), d=(OTHER, OLD - 3))
        events, result = self.pull()
        self.assert_ends(result, 5, "file-multiple")
        data = result["data"]
        self.assertEqual((data["count"], data["excluded"]), (4, 2))
        self.assertEqual(
            data["candidates"],
            [
                {"name": "magisk_patched-b.img", "bytes": len(UNKNOWN), "modifiedAt": "2026-12-30T06:53:19.000Z"},
                {"name": "magisk_patched-c.img", "bytes": len(UNKNOWN) + 1, "modifiedAt": "2026-12-30T06:53:18.000Z"},
            ],
        )
        self.assertEqual(events[-1]["status"], "failed")
        # 뒤에 원본이 같은 파일이 있으면 그 파일을 쓴다.
        self.put(b=(UNKNOWN, OLD), c=(UNKNOWN, OLD - 1), d=(MATCH, OLD - 2))
        self.assert_saved(self.pull()[1], "d", True, 3)

    def test_unneeded_files_are_removed_at_once(self):
        self.put(a=(OTHER, OLD), b=(UNKNOWN, OLD - 1), c=(UNKNOWN, OLD - 2), d=(OTHER, OLD - 3))
        left = []
        self.on_pull = lambda name: left.append(len(list(self.work.glob("*/*"))))
        self.pull()
        self.assertEqual(left, [0, 0, 1, 0])

    def test_every_origin_differs(self):
        """규칙 5."""
        self.put(a=(OTHER, OLD), b=(OTHER, OLD - 1))
        result = self.pull()[1]
        self.assert_ends(result, 1, "stock-mismatch")
        self.assertEqual((result["data"]["count"], result["data"]["candidates"]), (2, []))

    def test_without_a_stock_image(self):
        """규칙 6. 여러 개이면 받기 전에 고르게 한다."""
        self.put(a=(MATCH,))
        self.assert_saved(self.pull(stock=False)[1], "a", None, 1)
        self.output = self.app / "several"
        self.tools.calls.clear()
        self.put(a=(MATCH, OLD - 1), b=(OTHER, OLD), c=(b"", OLD - 2))
        result = self.pull(stock=False)[1]
        self.assert_ends(result, 5, "file-multiple")
        self.assertEqual([file["name"][-5] for file in result["data"]["candidates"]], ["b", "a"])
        self.assertEqual((result["data"]["count"], result["data"]["excluded"], self.pulled()), (2, 0, []))


class NameTest(PatchedTest):
    def test_only_the_named_file(self):
        self.put(a=(MATCH, OLD), b=(OTHER, OLD - 1), c=(UNKNOWN, OLD - 2), d=(b"", NOW))
        for name, stock, match in (("a", True, True), ("b", True, False), ("c", True, None), ("b", False, None)):
            with self.subTest(name, stock=stock):
                self.output = self.app / f"{name}{stock}"
                self.tools.calls.clear()
                self.assert_saved(self.pull(f"--name=magisk_patched-{name}.img", stock=stock)[1], name, match, 3)
                self.assertEqual(self.pulled(), [name])

    def test_unfinished_or_missing(self):
        self.use_large_stock()
        contents = {"empty": b"", "small": b"1234", "match": self.small_match}
        for modified in (NOW, OLD):
            self.put(a=(self.large_match, OLD), **{name: (content, modified) for name, content in contents.items()})
            for name, reason in (*((name, "patch-unfinished") for name in contents), ("A", "file-missing")):
                with self.subTest(name, modified=modified):
                    self.tools.calls.clear()
                    result = self.pull(f"--name=magisk_patched-{name}.img")[1]
                    self.assert_ends(result, 1, reason)
                    self.assertEqual(result["args"], {"name": f"magisk_patched-{name}.img"})
                    self.assertEqual(self.pulled(), [name] if name in ("small", "match") else [])
                    self.assertEqual(result["data"]["count"], 1)

    def test_a_small_file_of_another_partition(self):
        self.use_large_stock()
        self.put(a=(OTHER, NOW), b=(self.large_match, OLD), c=(OTHER, OLD), d=(b"", NOW))
        # 받아 보지 않은 작은 파일은 원본이 다르다는 것이 확인되지 않았으므로 세지 않는다.
        self.assert_saved(self.pull("--name=magisk_patched-a.img")[1], "a", False, 2)
        self.assertEqual(self.pulled(), ["a"])

    def test_wrong_names(self):
        names = ("", ".img", "boot.img", "magisk.zip", "xmagisk.img", "magisk/../a.img", "magisk\\a.img", "magisk:a.img")
        for name in (*names, "magisk*.img", "magisk\n.img", "magisk.img ", '"magisk.img"', "magiſk.img"):
            for command in (("files", "pull-patched"), ("plan", "files", "pull-patched")):
                with self.subTest(name, command=command):
                    result = self.run_json(*command, "--to", str(self.output), f"--name={name}")
                    self.assertEqual((result["exitCode"], result["reason"]), (5, "invalid-args"))
                    self.assertEqual(result["args"], {"name": "--name"})
        self.assertEqual(self.run_json("files", "pull-patched")["args"], {"name": "--to"})
        self.assertEqual((self.tools.calls, self.record_ids()), ([], []))

    def test_names_never_reach_the_device_shell(self):
        name = "magisk'; $(reboot) `x` 한글 & a.img"
        self.folder = {name: File(MATCH)}
        result = self.pull(f"--name={name}")[1]
        self.assert_ends(result, 0, None, {name: MATCH})
        self.assertIn(f"pull {FOLDER}/{name}", self.tools.calls)
        self.assertEqual({call for call in self.tools.calls if " shell " in call and "getprop" not in call}, {LIST})

    def test_long_name(self):
        """임시 이름에 붙이는 글자 때문에 255자를 넘기지 않는다."""
        saved = []
        name = f"magisk{'a' * 245}.img"
        replace = files.os.replace

        def rename(source, target):
            if Path(target).name == name:
                saved.append((len(Path(source).name), Path(target).name))
                return None
            return replace(source, target)

        self.folder = {name: File(MATCH)}
        copy = files.copy
        # 임시 폴더의 경로까지 260자를 넘을 수 있어 실제로 쓰지는 않는다.
        with (
            mock.patch.object(files.os, "replace", rename),
            mock.patch.object(files, "copy", lambda source, _, control: copy(source, self.app / "copied", control)),
        ):
            self.assertEqual(self.pull()[1]["exitCode"], 0)
        self.assertEqual(saved[0][1], name)
        self.assertLess(saved[0][0], 255)


class ListingTest(unittest.TestCase):
    def names(self, output):
        listing = parse_listing(output)
        return None if listing is None else [file.name for file in listing.files]

    def test_output(self):
        listing = parse_listing(f"{NOW}\r\nfolder\r\n5 {OLD} {FOLDER}/magisk a.img/\r\nend 1\r\n")
        self.assertEqual((listing.state, listing.now), ("folder", NOW))
        [file] = listing.files
        self.assertEqual((file.name, file.size, file.modified), ("magisk a.img", 5, OLD))
        # 초의 아래 자리를 붙이는 stat도 있다.
        self.assertEqual(self.names(f"1\nfolder\n5 6.120000000 {FOLDER}/magisk.img/\nend 1\n"), ["magisk.img"])

    def test_a_line_break_in_a_name_does_not_make_another_file(self):
        for name in ("magisk_a.img\nb.img", "magisk\nend 0\n.img", "magisk\r\nfolder\r\n5 6 x.img", "magisk\r.img"):
            with self.subTest(name):
                output = f"1\nfolder\n5 6 {FOLDER}/{name}/\n7 8 {FOLDER}/magisk.img/\nend 2\n"
                self.assertEqual(self.names(output), ["magisk.img"])

    def test_unexpected_output(self):
        for output in (
            "",
            "\n\n",
            "1\nfolder\n",
            "1\nend 0\n",
            # 조회가 도중에 끊겼거나 stat이 없거나 다르게 답한다.
            f"1\nfolder\n5 6 {FOLDER}/magisk.img/\n",
            "1\nfolder\nend 1\n",
            "1\nfolder\nstat: Unknown option c\nend 1\n",
            f"1\nfolder\n%s %Y {FOLDER}/magisk.img/\nend 1\n",
            f"1\nfolder\n5 {'9' * 30} {FOLDER}/magisk.img/\nend 1\n",
        ):
            with self.subTest(output):
                self.assertIsNone(parse_listing(output))

    def test_folder_state(self):
        self.assertEqual(parse_listing("1\nnone\nend 0\n").state, "none")
        self.assertEqual(parse_listing("1\nlocked\nend 0\n").state, "locked")
        # 파일이 보였으면 폴더를 읽은 것이다.
        self.assertEqual(parse_listing(f"1\nlocked\n5 6 {FOLDER}/magisk.img/\nend 1\n").state, "folder")


class FailureTest(PatchedTest):
    def test_no_file(self):
        for state in ("folder", "none"):
            self.state = state
            result = self.pull()[1]
            self.assert_ends(result, 1, "file-missing")
            self.assertEqual((result["args"], result["data"]["count"]), ({"name": "magisk*.img"}, 0))
        self.state = "locked"
        self.assert_ends(self.pull()[1], 1, "storage-locked")

    def test_unreadable_stock(self):
        """기기를 찾기 전에 끝낸다."""
        held = self.app / "held.img"
        held.write_bytes(b"stock")
        with exclusive(held):
            for stock in (self.app / "none.img", self.app, held):
                for command in (("files", "pull-patched"), ("plan", "files", "pull-patched")):
                    with self.subTest(stock.name, command=command):
                        result = self.run_json(*command, "--to", str(self.output), "--stock", str(stock))
                        self.assertEqual((result["exitCode"], result["reason"]), (5, "file-missing"))
                        self.assertEqual(result["args"], {"name": stock.name})
        self.assertEqual((self.tools.calls, self.record_ids()), ([], []))

    def test_listing_fails(self):
        self.put(a=(MATCH,))
        for answer in (failed(), "", "1\nfolder\nend 1\n", ToolTimeout()):
            with self.subTest(answer=answer):
                self.connect((SERIAL, "device"))
                self.tools.answers[LIST] = answer
                result = self.pull()[1]
                self.assert_ends(result, 1, "command-failed")
                self.assertEqual(result["args"]["command"], "adb shell")
                self.tools.answers["adb devices -l"] = [adb_devices((SERIAL, "device")), adb_devices()]
                self.assert_ends(self.pull()[1], 1, "device-lost")

    def test_the_file_changes_while_pulling(self):
        """받기 전과 받은 뒤의 크기, 수정 시각과 받은 크기를 본다."""

        def grow(name):
            self.folder[name].content += b"x"

        def touch(name):
            self.folder[name].modified += 1

        def remove_after(name):
            content = self.folder.pop(name).content
            next(self.work.glob("job-*")).joinpath("1").write_bytes(content)
            return Completed(0, "", "")

        def cut(name):
            next(self.work.glob("job-*")).joinpath("1").write_bytes(self.folder[name].content[:-1])
            return Completed(0, "", "")

        for change in (grow, touch, remove_after, cut):
            for stock in (True, False):
                with self.subTest(change.__name__, stock=stock):
                    self.put(a=(MATCH,))
                    self.on_pull = change
                    self.assert_ends(self.pull(stock=stock)[1], 1, "patch-unfinished")

    def test_the_file_is_gone(self):
        self.put(a=(MATCH,))
        self.on_pull = lambda name: self.folder.pop(name) and None
        result = self.pull()[1]
        self.assert_ends(result, 1, "file-missing")
        self.assertEqual(result["args"], {"name": "magisk_patched-a.img"})

    def test_pull_fails(self):
        self.output.mkdir()
        old = {"magisk_patched-a.img": b"old"}
        for answer, is_lost, reason in (
            (failed(), False, "command-failed"),
            (failed(), True, "device-lost"),
            (ToolTimeout(), False, "timeout"),
        ):
            with self.subTest(reason):
                self.put(a=(MATCH,))
                self.connect((SERIAL, "device"))
                (self.output / "magisk_patched-a.img").write_bytes(b"old")

                def stop(name, answer=answer, is_lost=is_lost):
                    if is_lost:
                        self.connect()
                    next(self.work.glob("job-*")).joinpath("1").write_bytes(b"half")
                    return answer

                self.on_pull = stop
                events, result = self.pull()
                self.assert_ends(result, 1, reason, old)
                self.assertEqual((events[-1]["id"], events[-1]["status"]), ("pull", "failed"))
                self.assertEqual((result["data"]["device"]["serial"], result["data"]["count"]), (SERIAL, 1))

    def test_same_name_is_replaced(self):
        self.output.mkdir()
        (self.output / "magisk_patched-a.img").write_bytes(b"old")
        self.put(a=(MATCH,))
        self.assert_saved(self.pull()[1], "a", True, 1)

    def test_saving_fails(self):
        self.put(a=(MATCH,))
        self.output.mkdir()
        target = self.output / "magisk_patched-a.img"
        target.write_bytes(b"old")
        with exclusive(target):
            result = self.pull()[1]
        self.assert_ends(result, 1, "save-failed", {target.name: b"old"})
        self.output = target
        self.assertEqual(self.pull()[1]["reason"], "save-failed")
        self.assertEqual(target.read_bytes(), b"old")

    def test_cancel(self):
        cases = {
            "listing": lambda: self.tools.answers.update({LIST: lambda: self.cancel() or self.listing()}),
            "pulling": lambda: setattr(self, "on_pull", lambda name: self.cancel()),
            "saving": lambda: None,
        }
        copy = files.copy
        for name, prepare in cases.items():
            with self.subTest(name):
                self.put(a=(MATCH,))
                self.tools.answers[LIST] = lambda: self.listing()
                self.on_pull = lambda name: None
                prepare()
                copying = (lambda *given: self.cancel() or copy(*given)) if name == "saving" else copy
                with mock.patch.object(files, "copy", copying):
                    events, result = self.pull()
                self.assert_ends(result, 4, None)
                self.assertEqual(events[-1]["status"], "skipped")

    def test_cancel_while_unpacking_leaves_no_file(self):
        self.put(a=(MATCH,))
        read = images.bootimage.find_stock_sha1
        with mock.patch.object(images.bootimage, "find_stock_sha1", lambda data: self.cancel() or read(data)):
            result = self.pull()[1]
        # 푸는 일이 먼저 끝났으면 저장하면서 취소를 본다.
        self.assert_ends(result, 4, None)

    def test_cancel_after_saving_is_done(self):
        self.put(a=(MATCH,))
        save_as = files.save_as

        def save(*given):
            saved = save_as(*given)
            self.cancel()
            return saved

        with mock.patch.object(files, "save_as", save):
            result = self.pull()[1]
        self.assert_saved(result, "a", True, 1)
        self.assertTrue(result["cancelRequested"])

    def test_limits(self):
        """--timeout은 연결을 기다리는 시간이고 받는 동안은 변화가 없는 120초다."""
        self.put(a=(MATCH,))
        for option in ((), ("--timeout=5",), ("--timeout=0",)):
            self.pull(*option)
            used = self.streams[-1]
            self.assertEqual((used["idle_timeout"], used["counts_io"], used["can_cancel"]), (120.0, True, True))
            self.assertIsNone(used["control"].remaining())
        limits = []
        run = self.tools.run

        def watch(executable, arguments, timeout):
            if patched._LIST in arguments:
                limits.append(timeout)
            return run(executable, arguments, timeout)

        with mock.patch.object(self.tools, "run", watch):
            self.pull()
        self.assertEqual(set(limits), {10.0})

    def test_the_device_is_not_locked(self):
        self.put(a=(MATCH,))
        with locks.hold(AppFolder(self.app), locks.DEVICE, "other", SERIAL):
            self.assert_saved(self.pull()[1], "a", True, 1)


class ConnectionTest(PatchedTest):
    def test_waits_for_the_device(self):
        self.put(a=(MATCH,))
        self.tools.answers["adb devices -l"] = [
            adb_devices(),
            adb_devices((SERIAL, "unauthorized")),
            adb_devices((SERIAL, "device")),
        ]
        events, result = self.pull()
        self.assert_saved(result, "a", True, 1)
        self.assertEqual([event["action"] for event in events if event["type"] == "action"], ["usb-debugging-consent"])

    def test_reasons(self):
        for rows, options, code, reason in (
            ((), (), 1, "device-not-found"),
            (((SERIAL, "offline"),), (), 1, "device-not-found"),
            (((SERIAL, "unauthorized"),), (), 1, "unauthorized"),
            (((OTHER_SERIAL, "device"),), (f"--serial={SERIAL}",), 1, "device-other-serial"),
        ):
            with self.subTest(reason, rows=rows):
                self.connect(*rows)
                events, result = self.pull("--timeout=0.1", *options)
                self.assert_ends(result, code, reason)
                self.assertEqual((events[-1]["id"], events[-1]["status"]), ("wait", "failed"))
        self.assertEqual(self.record_ids(), [])

    def test_other_mode_ends_at_once(self):
        self.connect((SERIAL, "recovery"))
        result = self.pull("--timeout=60")[1]
        self.assert_ends(result, 1, "device-other-mode")
        self.assertEqual(result["data"]["device"]["mode"], "recovery")

    def test_several_devices(self):
        self.put(a=(MATCH,))
        self.connect((SERIAL, "device"), (OTHER_SERIAL, "unauthorized"))
        result = self.pull()[1]
        self.assert_ends(result, 5, "device-multiple")
        self.assertIsNone(result["data"]["device"])
        self.assertEqual([device["serial"] for device in result["data"]["devices"]], [SERIAL, OTHER_SERIAL])
        self.assert_saved(self.pull(f"--serial={SERIAL}")[1], "a", True, 1)

    def test_json_does_not_wait_for_consent(self):
        self.connect((SERIAL, "unauthorized"))
        result = self.run_json("files", "pull-patched", "--to", str(self.output))
        self.assert_ends(result, 3, "user-action")
        self.assertEqual(result["args"], {"action": "usb-debugging-consent"})

    def test_adb_fails(self):
        self.tools.answers["adb devices -l"] = ToolTimeout()
        self.assert_ends(self.pull()[1], 1, "command-failed")
        (self.app / "data" / "tools" / "platform-tools" / "adb.exe").unlink()
        self.assert_ends(self.pull()[1], 1, "tool-missing")


class RecordTest(PatchedTest):
    def test_inputs(self):
        self.put(a=(MATCH,))
        result = self.pull()[1]
        record = self.read_record(result["historyId"])
        self.assertEqual(
            record["inputs"],
            {
                "file": "magisk_patched-a.img",
                "sha256": hashlib.sha256(MATCH).hexdigest(),
                "stockMatch": True,
            },
        )
        self.assertEqual([(step["id"], step["status"]) for step in record["steps"]], [("pull", "done")])
        self.assertEqual(record["outcome"], "done")
        commands = [line["text"] for line in record["log"] if line["line"] == "command"]
        self.assertEqual(commands[1], f'adb pull "{FOLDER}/magisk_patched-a.img" "magisk_patched-a.img"')
        for text in (json.dumps(record), self.read_log()):
            self.assertNotIn(SERIAL, text)

    def test_failure(self):
        """가져오지 못했으면 이유만 남긴다."""
        self.put(a=(UNKNOWN, OLD), b=(UNKNOWN, OLD))
        result = self.pull("--history=new", "--source=wizard")[1]
        record = self.read_record(result["historyId"])
        self.assertEqual((record["inputs"], record["outcome"]), ({}, None))
        self.assertEqual(record["error"]["messageKey"], "cli.error.pullmultiple")
        # 고른 뒤에 같은 기록에 이어 쓴다.
        option = f"--history={result['historyId']}"
        self.assertEqual(self.pull("--name=magisk_patched-b.img", option)[1]["historyId"], result["historyId"])
        self.assertIsNone(self.read_record(result["historyId"])["inputs"]["stockMatch"])

    def test_another_file_in_the_same_record(self):
        """가져온 뒤 다른 파일을 쓰면 앞 파일의 stockMatch가 남지 않는다."""
        self.put(a=(MATCH,))
        result = self.pull("--history=new", "--source=wizard", "--task=root")[1]
        option = f"--history={result['historyId']}"
        fetched = self.output / "magisk_patched-a.img"
        renamed, changed = self.output / "browsed.img", self.app / fetched.name
        renamed.write_bytes(UNKNOWN)
        changed.write_bytes(UNKNOWN)
        self.tools.answers |= {
            "fastboot devices": f"{SERIAL}\t fastboot\n",
            f"fastboot -s {SERIAL} getvar is-userspace": Completed(0, "", "is-userspace: yes\n"),
            f"fastboot -s {SERIAL} getvar partition-size:init_boot_a": Completed(
                0, "", "partition-size:init_boot_a: 0x800000\nFinished.\n"
            ),
        }
        for command, path, match in (
            ("run", fetched, True),
            ("run", renamed, None),
            ("run", changed, None),
            ("image", fetched, True),
            ("image", renamed, None),
            ("image", changed, None),
        ):
            with self.subTest(command, path=path.parent.name + "/" + path.name):
                self.tools.answers["fastboot devices"] = ""
                self.connect((SERIAL, "device"))
                self.assertEqual(self.pull(option, "--source=wizard")[1]["exitCode"], 0)
                self.connect()
                self.tools.answers["fastboot devices"] = f"{SERIAL}\t fastboot\n"
                self.tools.answers[f"fastboot -s {SERIAL} flash init_boot_a {path}"] = Completed(0, "", "OKAY\n")
                digest = hashlib.sha256(path.read_bytes()).hexdigest()
                more = [f"--expect-sha256={digest}"] if command == "run" else []
                flashed = self.run_json(
                    command, "flash", f"--serial={SERIAL}", "--partition=init_boot_a", f"--file={path}", "--yes",
                    "--source=wizard", option, *more,
                )  # fmt: skip
                self.assertEqual((flashed["exitCode"], flashed["reason"]), (0, None))
                inputs = self.read_record(result["historyId"])["inputs"]
                self.assertEqual((inputs["file"], inputs["sha256"]), (path.name, digest))
                self.assertEqual(inputs.get("stockMatch"), match)
                output = self.app / "log.txt"
                output.unlink(missing_ok=True)
                self.run_json("history", "export", result["historyId"], "--output", str(output))
                self.assertEqual("stockMatch" in output.read_text(encoding="utf-8"), bool(match))
                self.assertIn(path.name, self.run_text("history", "show", result["historyId"])[1])

    def test_no_record(self):
        self.put(a=(MATCH,))
        result = self.pull("--history=none")[1]
        self.assert_saved(result, "a", True, 1)
        self.assertEqual((result["historyId"], self.record_ids()), (None, []))

    def test_support_log(self):
        """기록의 새 값이 지원용 로그에 나오고 시리얼은 나오지 않는다."""
        self.folder = {f"magisk {SERIAL} 123456789012345.img": File(OTHER)}
        name = next(iter(self.folder))
        self.assertEqual(self.pull(f"--name={name}")[1]["exitCode"], 0)
        [record_id] = self.record_ids()
        output = self.app / "log.txt"
        self.assertEqual(self.run_json("history", "export", record_id, "--output", str(output))["exitCode"], 0)
        text = output.read_text(encoding="utf-8")
        self.assertIn("stockMatch: false", text)
        self.assertIn("end 1", text)
        self.assertNotIn(SERIAL, text)
        self.assertNotIn("123456789012345", text)


class PlanTest(PatchedTest):
    LIST = f"adb shell \"{patched._LIST}\"".replace('"$f"', '\\"$f\\"')

    def plan(self, *options):
        result = self.run_json("plan", "files", "pull-patched", "--to", str(self.output), *options)
        self.assertEqual(result["exitCode"], 0)
        return result["data"]

    def test_plan(self):
        data = self.plan()
        self.assertEqual(data["commands"], [self.LIST, f'adb pull "{FOLDER}/<파일 이름>" "<파일 이름>"'])
        self.assertEqual(([target["serial"] for target in data["targets"]], data["outputs"]), ([SERIAL], []))
        name = "magisk_patched-a.img"
        data = self.plan(f"--name={name}", f"--stock={self.stock}")
        self.assertEqual(data["commands"][1], f'adb pull "{FOLDER}/{name}" "{name}"')
        self.assertEqual(data["outputs"], [{"path": str(self.output / name), "exists": False}])
        self.output.mkdir()
        (self.output / name).write_bytes(b"old")
        self.assertTrue(self.plan(f"--name={name}")["outputs"][0]["exists"])
        # 폴더를 읽거나 기기를 기다리지 않는다.
        self.assertNotIn(LIST, self.tools.calls)
        self.connect()
        self.assertEqual(self.plan()["targets"], [])
        self.assertEqual(self.record_ids(), [])


class TerminalTest(PatchedTest):
    def text(self, *options):
        return self.run_text("files", "pull-patched", "--to", str(self.output), *options)

    def test_saved(self):
        self.put(a=(MATCH,))
        code, text = self.text(f"--stock={self.stock}")
        self.assertEqual((code, text.splitlines()), (0, ["완료", str(self.output / "magisk_patched-a.img")]))
        self.assertNotIn("확인하지 못했습니다", self.stderr)
        self.text()
        self.assertIn("현재 펌웨어 버전에 맞게 패치한 파일인지 확인하지 못했습니다.", self.stderr)
        self.put(a=(OTHER,))
        self.text(f"--stock={self.stock}", "--name=magisk_patched-a.img")
        self.assertIn("다른 이미지를 패치한 파일입니다.", self.stderr)

    def test_problems(self):
        stock = f"--stock={self.stock}"
        self.put(a=(OTHER,))
        self.assertEqual(self.text(stock), (1, ""))
        self.assertIn("--stock으로 지정한 이미지가 아닌 다른 이미지", self.stderr)
        self.put(a=(b"",))
        self.assertEqual(self.text(stock), (1, ""))
        self.assertIn("아직 완성되지 않았습니다.", self.stderr)
        self.put()
        self.assertEqual(self.text(stock), (1, ""))
        self.assertIn("파일을 찾을 수 없습니다.", self.stderr)
        self.state = "locked"
        self.assertEqual(self.text(stock), (1, ""))
        self.assertIn("Download 폴더를 읽지 못했습니다.", self.stderr)

    def test_choices(self):
        self.put(a=(UNKNOWN, OLD), b=(UNKNOWN, OLD - 1))
        code, text = self.text()
        self.assertEqual(code, 5)
        self.assertEqual([line.split()[0] for line in text.splitlines()[1:]], list(self.folder))
        self.assertIn("--name으로 파일을 지정해 주세요.", self.stderr)
        self.connect((SERIAL, "device"), (OTHER_SERIAL, "device"))
        self.tools.answers[f"adb -s {OTHER_SERIAL} shell getprop"] = GETPROP
        code, text = self.text()
        self.assertEqual(code, 5)
        self.assertIn(OTHER_SERIAL, text)
        self.assertIn("--serial로 대상을 지정해 주세요.", self.stderr)


if __name__ == "__main__":
    unittest.main()
