"""boot check, boot inspect, 순정 기준의 저장과 락하기 전의 확인. 실제 기기 대신 예시 출력만 쓴다."""

import base64
import hashlib
import json
import re
import unittest
from types import SimpleNamespace
from unittest import mock

from support import OTHER_SERIAL, SERIAL, EngineTest, adb_devices, failed
from test_avb import KEY, OTHER_KEY, chain, make_vbmeta, partition, signed
from test_bootloader import BOOTLOADER, NONE, OKAY, ON, FastbootTest
from test_flash import IMAGE, SHA256, FlashCase

from sonyvolte import avb, bootcheck, bootread, connection, files, history, stock, su
from sonyvolte.commands import boot
from sonyvolte.paths import AppFolder
from sonyvolte.process import Completed, ToolTimeout

CHECK = f"adb -s {SERIAL} shell {bootcheck.COMMAND}"
GRANT = f"adb -s {SERIAL} shell su -c id"
ROOT_ID = "uid=0(root) gid=0(root)\n"
BUILD = "73.0.A.2.62"
OTHER_BUILD = "73.0.A.2.70"
MODIFIED = {"build": BUILD, "partitions": ["init_boot"]}
UNROOTED = {"partition": "init_boot", "at": "2026-11-02T18:42:10+09:00", "build": BUILD}

# 실기기에서 읽은 값. init_boot만 Magisk로 패치한 상태다.
VBMETA_DIGEST = "d0a502a303fad2f57dc47fdd2376b739fa33874906645e5d5455231f716789de"
STOCK_INIT_BOOT = "658674815a43e1c582b4cfe23e318dc1a3f0f590dae881698470fea9c3109316"
ROOTED_DIGESTS = {
    "boot": "b82b47d2df8facd26106682f866c23873a0c16242f54d8e43e2ded290c9dcf0d",
    "dtbo": "5428a66ab2caf26ecff352b583279791dc03c7440b0f1b5605256fb9c5e19bd2",
    "init_boot": "8886b2bdabf345f619f012e74197f5b32020f5e0a3a3ef77de3c3a16a843bc64",
    "pvmfw": "73c2778dd7586569d56fbdeb6d2718059b0988effe66935bd9211d5602de17c7",
    "vendor_boot": "6578ee291cdc8e2857dca005278b77a4b5efcd5d434e0c3435383ed1f1a4e9e0",
}
STOCK_DIGESTS = ROOTED_DIGESTS | {"init_boot": STOCK_INIT_BOOT}
REFERENCE = {"build": BUILD, "vbmetaDigest": VBMETA_DIGEST, "partitions": STOCK_DIGESTS, "unread": []}

# 다른 파일의 시험을 여기에서 다시 실행하지 않는다.
__all__ = ["CheckTest", "FlashedTest", "InspectTest", "LockTest", "StockFileTest", "WaitTest"]


def properties(digests, build=BUILD, vbmeta=VBMETA_DIGEST, keys="release-keys", **boot_values):
    """getprop의 출력. boot_values는 ro.boot.의 값이다."""
    values = {f"ro.boot.vbmeta.{name}.digest": digest for name, digest in digests.items()}
    values |= {f"ro.boot.vbmeta.{name}.hash_alg": "sha256" for name in digests}
    values |= {
        "ro.boot.slot_suffix": "_a",
        "ro.boot.vbmeta.device_state": "locked",
        "ro.boot.vbmeta.public_key_digest": "8a59ecd3b65b2c2a08e0056887cb20c735c2507c02b3abd9796edb5f050dfd05",
        "ro.boot.vbmeta.size": "20608",
        "ro.build.version.security_patch": "2026-11-01",
    }
    if vbmeta:
        values["ro.boot.vbmeta.digest"] = vbmeta
    if build:
        # 실기기는 빌드 번호 뒤에 서명한 키의 이름을 붙인다.
        values["ro.build.display.id"] = f"{build} {keys}"
    values |= {f"ro.boot.{name}": value for name, value in boot_values.items()}
    return "".join(f"[{name}]: [{value}]\n" for name, value in values.items())


class StockCase(EngineTest):
    def save(self, serial=SERIAL, **sections):
        content = {"formatVersion": 1, "reference": None, "modified": None, "unrooted": None, **sections}
        path = self.stock_file(serial)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(content), encoding="utf-8")

    def stock_file(self, serial=SERIAL):
        return self.app / "data" / "stock" / f"{history.serial_hash(serial)}.json"

    def saved(self):
        return json.loads(self.stock_file().read_text(encoding="utf-8"))


class CheckCase(StockCase):
    def setUp(self):
        super().setUp()
        self.install_adb()
        self.tools.answers["adb devices -l"] = adb_devices(ON)
        self.answer_with(STOCK_DIGESTS)
        self.save(reference=REFERENCE)

    def answer_with(self, digests, *, has_su=False, **values):
        self.tools.answers[CHECK] = ("yes\n" if has_su else "no\n") + properties(digests, **values)

    def check(self, *options):
        result = self.run_json("boot", "check", *options)
        self.assertEqual((result["exitCode"], result["reason"], result["historyId"]), (0, None, None))
        self.assertEqual(list(result["data"]), ["state", "cause", "partitions", "left", "unrooted"])
        return result["data"]

    def assert_state(self, state, cause=None, partitions=(), left=(), options=()):
        data = self.check(*options)
        found = data["state"], data["cause"], data["partitions"], data["left"]
        self.assertEqual(found, (state, cause, list(partitions), list(left)))


class CheckTest(CheckCase):
    def test_real_device(self):
        self.save(reference=REFERENCE, modified=MODIFIED)
        self.answer_with(ROOTED_DIGESTS, has_su=True)
        self.assert_state("modified", "rooted", left=["init_boot"])
        # su를 숨겼다.
        self.answer_with(ROOTED_DIGESTS)
        self.assert_state("modified", "digest", ["init_boot"], ["init_boot"])
        # 두 슬롯을 순정으로 되돌린 뒤다.
        self.answer_with(STOCK_DIGESTS)
        self.assert_state("stock")
        self.assertNotIn("su -c", " ".join(self.tools.calls))

    def test_nothing_to_compare(self):
        self.answer_with({})
        self.assert_state("unknown", "no-digest")
        # 부트로더가 값을 비워 둔 것도 알리지 않은 것이다.
        self.answer_with({"boot": ""})
        self.assert_state("unknown", "no-digest")
        self.answer_with(STOCK_DIGESTS)
        self.save()
        self.assert_state("unknown", "no-reference")
        self.stock_file().unlink()
        self.assert_state("unknown", "no-reference")

    def test_other_firmware(self):
        for values in ({"build": OTHER_BUILD}, {"build": None}, {"vbmeta": None}):
            with self.subTest(values):
                # 기준과 다른 해시가 있어도 펌웨어를 업데이트한 것으로 본다.
                self.answer_with(ROOTED_DIGESTS, **values)
                self.assert_state("unknown", "firmware-changed")
        self.answer_with(ROOTED_DIGESTS, vbmeta="0" * 64)
        self.assert_state("unknown", "unconfirmed")

    def test_every_expected_digest_is_needed(self):
        for name in ("boot", "init_boot", "vendor_boot", "dtbo"):
            with self.subTest(name):
                self.answer_with({key: value for key, value in STOCK_DIGESTS.items() if key != name})
                self.assert_state("unknown", "unconfirmed")
        # recovery와 pvmfw는 알리지 않는 기종이 있다.
        self.save(reference=REFERENCE | {"partitions": STOCK_DIGESTS | {"recovery": "1" * 64}})
        self.answer_with({key: value for key, value in STOCK_DIGESTS.items() if key != "pvmfw"})
        self.assert_state("stock")
        self.answer_with(STOCK_DIGESTS | {"recovery": "2" * 64, "pvmfw": "2" * 64})
        self.assert_state("modified", "digest", ["pvmfw", "recovery"])
        # 기준에 없는 파티션.
        self.answer_with(STOCK_DIGESTS | {"other": "2" * 64})
        self.assert_state("unknown", "unconfirmed")

    def test_replaceable_partitions(self):
        self.save(reference=REFERENCE | {"partitions": STOCK_DIGESTS | {"modem": "1" * 64}})
        self.answer_with(STOCK_DIGESTS)
        self.assert_state("stock")
        self.answer_with(STOCK_DIGESTS | {"modem": "1" * 64})
        self.assert_state("stock")
        for name in ("modem", "dsp"):
            self.answer_with(STOCK_DIGESTS | {name: "2" * 64})
            self.assert_state("unknown", "unconfirmed")

    def test_values_that_a_module_changes(self):
        for values in ({"flash.locked": "1"}, {"verifiedbootstate": "green"}):
            with self.subTest(values):
                self.save(reference=REFERENCE, modified=MODIFIED)
                self.answer_with(STOCK_DIGESTS, **values)
                self.assert_state("unknown", "unconfirmed", left=["init_boot"])
                self.answer_with(ROOTED_DIGESTS, **values)
                self.assert_state("modified", "digest", ["init_boot"], ["init_boot"])
        self.answer_with(STOCK_DIGESTS, **{"flash.locked": "0", "verifiedbootstate": "orange"})
        self.assert_state("stock")

    def test_partitions_without_a_digest(self):
        self.save(reference=REFERENCE, modified={"build": BUILD, "partitions": ["init_boot", "recovery"]})
        self.assert_state("unknown", "unconfirmed", left=["recovery"])
        # 다른 펌웨어에서 남은 목록이다.
        self.save(reference=REFERENCE, modified={"build": OTHER_BUILD, "partitions": ["recovery"]})
        self.assert_state("stock")
        self.save(reference=REFERENCE | {"unread": ["recovery"]})
        self.assert_state("unknown", "unconfirmed")
        self.save(reference=REFERENCE | {"unread": ["init_boot"]})
        self.assert_state("stock")

    def test_unrooted_is_always_reported(self):
        shown = {name: UNROOTED[name] for name in ("partition", "at")}
        self.save(unrooted=UNROOTED, modified=MODIFIED)
        self.assertEqual(self.check()["unrooted"], shown)
        self.answer_with(STOCK_DIGESTS, build=OTHER_BUILD)
        data = self.check()
        self.assertEqual((data["unrooted"], data["left"]), (None, []))
        self.save(unrooted=UNROOTED | {"build": None})
        self.assertEqual(self.check()["unrooted"], shown)
        # 연결된 기기의 빌드를 모른다.
        self.save(unrooted=UNROOTED, modified=MODIFIED)
        for row in ((SERIAL, "unauthorized"), (SERIAL, "recovery")):
            self.tools.answers["adb devices -l"] = adb_devices(row)
            data = self.check()
            self.assertEqual((data["cause"], data["unrooted"], data["left"]), ("not-connected", shown, ["init_boot"]))
        self.tools.answers["adb devices -l"] = adb_devices()
        self.assertEqual(self.check(f"--serial={SERIAL}")["unrooted"], shown)
        # 어느 기기인지 모른다.
        self.assertIsNone(self.check()["unrooted"])

    def test_not_connected(self):
        self.tools.answers["fastboot devices"] = BOOTLOADER
        self.tools.answers[f"fastboot -s {SERIAL} getvar is-userspace"] = "is-userspace: no\n"
        for answer in (adb_devices(), adb_devices((SERIAL, "offline")), failed()):
            self.tools.answers["adb devices -l"] = answer
            self.assert_state("unknown", "not-connected")
        # 읽는 동안 끊겼다.
        self.tools.answers["adb devices -l"] = [adb_devices(ON), adb_devices()]
        self.tools.answers[CHECK] = failed("error: closed")
        self.assert_state("unknown", "not-connected")
        self.tools.answers["adb devices -l"] = adb_devices(ON)
        for answer in (failed(), "", "no\n"):
            self.tools.answers[CHECK] = answer
            self.assert_state("unknown", "unconfirmed")

    def test_time_limit(self):
        for call in (CHECK, "adb devices -l"):
            self.tools.answers[call] = ToolTimeout()
            events, result = self.run_events("boot", "check")
            self.assertEqual((result["exitCode"], result["data"]["cause"]), (0, "timeout"))
            phases = [(event["id"], event["phase"]) for event in events]
            self.assertEqual(phases, [("bootimage", "start"), ("bootimage", "end")])
            self.assertEqual((events[0]["nameKey"], events[1]["status"]), ("common.step.bootimage", "failed"))

    def test_other_exits(self):
        self.tools.answers["adb devices -l"] = adb_devices(ON, (OTHER_SERIAL, "device"))
        result = self.run_json("boot", "check")
        self.assertEqual((result["exitCode"], result["reason"]), (5, "device-multiple"))
        self.assert_state("stock", options=(f"--serial={SERIAL}",))

        self.tools.answers["adb devices -l"] = lambda: self.cancel() or adb_devices(ON)
        self.assertEqual(self.run_json("boot", "check")["exitCode"], 4)
        (self.app / "data" / "tools" / "platform-tools" / "adb.exe").unlink()
        result = self.run_json("boot", "check")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "tool-missing"))

    def test_text(self):
        for digests, has_su, expected in (
            (STOCK_DIGESTS, False, "순정 이미지로 부팅된 것을 확인했습니다."),
            (STOCK_DIGESTS, True, "루팅된 기기"),
            (ROOTED_DIGESTS | {"boot": "1" * 64}, False, "순정이 아닌 파티션: boot, init_boot"),
            ({}, False, "순정 이미지로 부팅되었는지 확인하지 못했습니다."),
        ):
            self.answer_with(digests, has_su=has_su)
            code, text = self.run_text("boot", "check")
            self.assertEqual((code, text.splitlines()), (0, [expected]))


class WaitTest(CheckCase):
    def setUp(self):
        super().setUp()
        patch = mock.patch.object(boot, "_INTERVAL", 0.01)
        patch.start()
        self.addCleanup(patch.stop)

    def test_waits_for_every_state(self):
        rows = ((), ((SERIAL, "unauthorized"),), ((SERIAL, "offline"),), ((SERIAL, "recovery"),))
        waits = [adb_devices(*row) for row in rows]
        self.tools.answers["adb devices -l"] = [failed(), ToolTimeout(), *waits, adb_devices(ON)]
        events, result = self.run_events("boot", "check", "--wait", "180", f"--serial={SERIAL}")
        self.assertEqual((result["exitCode"], result["data"]["state"]), (0, "stock"))
        starts = [(event["id"], event["nameKey"], event["args"]) for event in events if event["phase"] == "start"]
        self.assertEqual(
            starts, [("wait", "common.step.wait", {"mode": "ADB"}), ("bootimage", "common.step.bootimage", {})]
        )

    def test_not_connected_in_time(self):
        self.save(unrooted=UNROOTED)
        self.tools.answers["adb devices -l"] = adb_devices((SERIAL, "unauthorized"))
        data = self.check("--wait", "0.1")
        self.assertEqual((data["state"], data["cause"]), ("unknown", "not-connected"))
        self.assertEqual(data["unrooted"]["partition"], "init_boot")
        self.assertNotIn(CHECK, self.tools.calls)

    def test_the_time_limit_starts_after_the_connection(self):
        self.tools.answers["adb devices -l"] = [adb_devices()] * 20 + [adb_devices(ON)]
        self.assertEqual(self.check("--wait", "60", "--timeout", "0.15")["state"], "stock")

    def test_no_limit(self):
        with mock.patch.object(connection.winapi, "ParentProcess") as parent:
            parent.return_value.has_exited = False
            self.tools.answers["adb devices -l"] = [adb_devices()] * 5 + [adb_devices(ON)]
            self.assertEqual(self.check("--wait", "0")["state"], "stock")
            parent.return_value.has_exited = True
            self.assertEqual(self.run_json("boot", "check", "--wait", "0")["exitCode"], 4)

    def test_several_devices_do_not_wait(self):
        self.tools.answers["adb devices -l"] = adb_devices(ON, (OTHER_SERIAL, "device"))
        result = self.run_json("boot", "check", "--wait", "180")
        self.assertEqual((result["exitCode"], result["reason"]), (5, "device-multiple"))


class Phone(dict):
    """
    루트 셸이 있는 기기. 읽는 명령 네 가지만 알고 다른 명령을 받으면 시험이 실패한다. partitions는 이름마다의 내용이다.
    """

    _PATH = r"/dev/block/by-name/([a-z0-9_-]+_a)"
    _PREFIX = f'adb -s {SERIAL} shell su -c "'
    _FORMS = (
        ("front", rf"{{ head -c (\d+) {_PATH} \|\| echo ERR >&2; }} \| base64"),
        ("footer", rf"blockdev --getsize64 {_PATH} && {{ tail -c 64 {_PATH} \|\| echo ERR >&2; }} \| base64"),
        ("part", rf"{{ head -c (\d+) {_PATH} \|\| echo ERR >&2; }} \| tail -c (\d+) \| base64"),
        (
            "digest",
            rf"blockdev --getsize64 {_PATH} && {{ printf '((?:\\[0-3][0-7]{{2}})*)' && head -c (\d+) {_PATH}"
            r" \|\| echo ERR >&2; } \| sha256sum",
        ),
    )

    def __init__(self, answers, partitions):
        super().__init__(answers)
        self.partitions = partitions
        # 파티션을 읽을 때의 답. 예외이거나 부르는 함수다.
        self.trouble = {}

    def __missing__(self, call):
        assert call.startswith(self._PREFIX) and call.endswith('"'), call
        command = call[len(self._PREFIX) : -1]
        assert not re.search(r'["$`]', command), command
        for name, form in self._FORMS:
            if match := re.fullmatch(form, command):
                return lambda: self._answer(name, match.groups())
        raise AssertionError(command)

    def _answer(self, form, values):
        name = next(value for value in values if value.endswith("_a"))[:-2]
        for key in (name, (name, form)):
            if key in self.trouble:
                answer = self.trouble[key]
                answer = answer() if callable(answer) else answer
                if isinstance(answer, Exception):
                    raise answer
                return answer
        if name not in self.partitions:
            return Completed(0, "", f"head: /dev/block/by-name/{name}_a: No such file\nERR\n")
        content = self.partitions[name]
        if form == "front":
            return base64.encodebytes(content[: int(values[0])]).decode()
        if form == "part":
            return base64.encodebytes(content[: int(values[0])][-int(values[2]) :]).decode()
        if form == "footer":
            return f"{len(content)}\n" + base64.encodebytes(content[-64:]).decode()
        salt = bytes(int(code, 8) for code in values[1].split("\\")[1:])
        return f"{len(content)}\n{hashlib.sha256(salt + content[: int(values[2])]).hexdigest()}  -\n"


# 셸에서 뜻이 있는 글자와 0이 든 salt.
SALT = b"\0'\"$`\\%\n\xff89"
IMAGES = {name: name.encode() * 50 for name in ("boot", "init_boot", "recovery", "dtbo", "vendor_boot", "pvmfw")}
CHAINED = ("boot", "init_boot", "recovery")


def make_firmware(*extra, flags=0, **changed):
    """기기의 파티션 내용. changed로 파티션의 내용을 바꾼다."""
    partitions = {
        "vbmeta": make_vbmeta(
            *(chain(name, OTHER_KEY) for name in CHAINED),
            chain("vbmeta_system", KEY),
            *(partition(name, IMAGES[name], salt=SALT) for name in ("dtbo", "vendor_boot")),
            partition("modem", b"modem"),
            *extra,
            key=KEY,
            flags=flags,
        )
        + b"\0" * 70000,
        "vbmeta_system": make_vbmeta(partition("pvmfw", IMAGES["pvmfw"], salt=SALT), key=KEY) + b"\0" * 500,
        **{name: chained(name) for name in CHAINED},
        **{name: IMAGES[name] + b"\0" * 100 for name in ("dtbo", "vendor_boot", "pvmfw")},
    }
    return partitions | changed


def chained(name, image=None, **options):
    """체인된 파티션. image를 주면 서술자는 순정 그대로이고 내용만 다르다."""
    content = signed(IMAGES[name], partition(name, IMAGES[name], salt=SALT), **{"key": OTHER_KEY, **options})
    return (image or IMAGES[name]) + content[len(IMAGES[name]) :]


def digest_of(name, image=None):
    return hashlib.sha256(SALT + (image or IMAGES[name])).hexdigest()


def patch_image(name):
    return IMAGES[name][:-5] + b"Magis"


class InspectCase(StockCase):
    def setUp(self):
        super().setUp()
        self.install_adb()
        self.phone = self.tools.answers = Phone(self.tools.answers, make_firmware())
        self.phone |= {"adb devices -l": adb_devices(ON), GRANT: ROOT_ID}
        self.digests = {name: digest_of(name) for name in ("boot", "init_boot", "dtbo", "vendor_boot", "pvmfw")}
        self.vbmeta = self.vbmeta_digest()
        self.report()

    def vbmeta_digest(self):
        parts = self.phone.partitions
        top = avb.parse_vbmeta(parts["vbmeta"])
        found = {name: avb.parse_vbmeta(parts[name][len(IMAGES[name]) :]) for name in CHAINED}
        return avb.vbmeta_digest(top, found | {"vbmeta_system": avb.parse_vbmeta(parts["vbmeta_system"])})

    def report(self, **values):
        """부트로더가 알린 값."""
        output = properties(self.digests, **{"vbmeta": self.vbmeta, **values})
        self.phone[f"adb -s {SERIAL} shell getprop"] = output

    def root(self, name="init_boot"):
        """그 파티션을 패치하고 다시 부팅했다."""
        self.phone.partitions[name] = chained(name, patch_image(name))
        self.digests[name] = digest_of(name, patch_image(name))
        self.report()

    def inspect(self, *options):
        result = self.run_events("boot", "inspect", *options)[1]
        self.assertEqual((result["exitCode"], result["historyId"]), (0, None), result)
        return result["data"]

    def states(self):
        return {item["partition"]: item["state"] for item in self.inspect()["partitions"]}

    def not_stock(self):
        return {name: state for name, state in self.states().items() if state != "stock"}


class InspectTest(InspectCase):
    def test_stock(self):
        events, result = self.run_events("boot", "inspect")
        self.assertEqual(result["exitCode"], 0)
        steps = [(event["nameKey"], event.get("status")) for event in events if event["type"] == "step"]
        self.assertEqual(
            steps,
            [("common.step.root", None), ("common.step.root", "done")]
            + [("common.step.bootimage", None), ("common.step.bootimage", "done")],
        )
        expected = {name: digest_of(name) for name in IMAGES} | {"vbmeta": None, "vbmeta_system": None}
        names = ["vbmeta", "boot", "init_boot", "recovery", "vbmeta_system", "dtbo", "vendor_boot", "pvmfw"]
        self.assertEqual(
            result["data"],
            {
                "partitions": [{"partition": name, "state": "stock", "expected": expected[name]} for name in names],
                "build": BUILD,
                "securityPatch": "2026-11-01",
                "slot": "a",
                "referenceSaved": True,
                "denial": None,
            },
        )
        self.assertEqual(
            self.saved(),
            {
                "formatVersion": 1,
                "reference": {
                    "build": BUILD,
                    "vbmetaDigest": self.vbmeta,
                    "partitions": {name: digest_of(name) for name in IMAGES}
                    | {"modem": hashlib.sha256(b"modem").hexdigest()},
                    "unread": [],
                },
                "modified": None,
                "unrooted": None,
            },
        )
        self.assertNotIn("modem", " ".join(self.tools.calls))

    def test_the_reference_is_used_by_the_check(self):
        self.root()
        self.assertEqual(self.not_stock(), {"init_boot": "modified"})
        self.assertEqual(self.saved()["modified"], MODIFIED)
        self.phone[CHECK] = "no\n" + properties(self.digests, vbmeta=self.vbmeta)
        data = self.run_json("boot", "check")["data"]
        self.assertEqual((data["state"], data["partitions"]), ("modified", ["init_boot"]))
        self.digests["init_boot"] = digest_of("init_boot")
        self.phone[CHECK] = "no\n" + properties(self.digests, vbmeta=self.vbmeta)
        self.assertEqual(self.run_json("boot", "check")["data"]["state"], "stock")

    def test_json(self):
        result = self.run_json("boot", "inspect", f"--serial={SERIAL}")
        self.assertEqual((result["exitCode"], result["data"]["referenceSaved"]), (0, True))
        self.phone[GRANT] = ToolTimeout()
        result = self.run_json("boot", "inspect")
        self.assertEqual((result["exitCode"], result["reason"]), (3, "user-action"))
        self.assertEqual(result["data"]["build"], BUILD)

    def test_root_is_denied(self):
        self.save(reference=REFERENCE)
        for answer, denial in (
            (Completed(127, "", "su: inaccessible or not found\n"), "no-su"),
            (failed("Permission denied", 13), "denied"),
        ):
            self.phone[GRANT] = answer
            _, result = self.run_events("boot", "inspect")
            self.assertEqual((result["exitCode"], result["reason"]), (1, "root-denied"))
            data = result["data"]
            self.assertEqual((data["denial"], data["build"], data["securityPatch"]), (denial, BUILD, "2026-11-01"))
            self.assertEqual((data["partitions"], data["referenceSaved"]), ([], False))
        self.assertEqual(self.saved()["reference"], REFERENCE)

    def test_damaged_vbmeta(self):
        stock_vbmeta = self.phone.partitions["vbmeta"]
        broken = bytearray(stock_vbmeta)
        # 서명한 뒤에 서술자를 바꿨다.
        broken[stock_vbmeta.index(b"vendor_boot")] ^= 1
        for content in (bytes(broken), make_firmware(flags=2)["vbmeta"], make_vbmeta(partition("dtbo", b"x"))):
            with self.subTest(content[120:124]):
                self.save(reference=REFERENCE)
                self.phone.partitions["vbmeta"] = content
                self.assertEqual(self.states()["vbmeta"], "modified")
                self.assertIsNone(self.saved()["reference"])
                self.assertIn("vbmeta", self.saved()["modified"]["partitions"])

    def test_unsigned_vbmeta_has_no_expected_values(self):
        self.phone.partitions["vbmeta"] = make_vbmeta(partition("dtbo", IMAGES["dtbo"], salt=SALT))
        self.assertEqual(
            self.inspect()["partitions"],
            [
                {"partition": "vbmeta", "state": "modified", "expected": None},
                {"partition": "dtbo", "state": "unknown", "expected": None},
            ],
        )

    def test_chained_vbmeta(self):
        for name, content in (
            ("other key", chained("init_boot", key=KEY)),
            ("not signed", chained("init_boot", key=None)),
            ("flags", chained("init_boot", flags=1)),
            ("no vbmeta", IMAGES["init_boot"] + b"\0" * 500),
            ("damaged footer", chained("init_boot")[:-44] + b"\xff" * 44),
        ):
            with self.subTest(name):
                self.save(reference=REFERENCE)
                self.phone.partitions["init_boot"] = content
                self.assertEqual(self.not_stock(), {"init_boot": "modified"})
                self.assertEqual((self.saved()["reference"], self.saved()["modified"]), (None, MODIFIED))

    def test_other_key_gives_no_expected_values(self):
        changed = b"changed" * 50
        self.phone.partitions |= {
            "vbmeta_system": make_vbmeta(partition("pvmfw", changed), key=OTHER_KEY),
            "pvmfw": changed,
        }
        states = self.states()
        self.assertEqual(states["vbmeta_system"], "modified")
        self.assertNotIn("pvmfw", states)

    def test_unreadable_partitions(self):
        damaged = (
            failed("Permission denied"),
            Completed(0, "", "ERR\n"),
            "100\n" + "0" * 64 + "  -\n",
            "9999999\n",
            "9999999\nabc  -\n",
            "9999999\n" + "0" * 64 + "  -\n" + "0" * 64 + "  -\n",
        )
        for answer in damaged:
            with self.subTest(answer):
                self.phone.trouble = {"dtbo": answer}
                self.assertEqual(self.not_stock(), {"dtbo": "unknown"})
        self.phone.trouble = {("init_boot", "part"): "not base64!\n"}
        self.assertEqual(self.not_stock(), {"init_boot": "unknown"})
        self.phone.trouble = {"vbmeta": failed()}
        self.assertEqual(self.inspect()["partitions"], [{"partition": "vbmeta", "state": "unknown", "expected": None}])

    def test_unreadable_partition_is_saved_as_unread(self):
        """recovery는 부팅 해시가 없으므로 읽지 못했어도 부트로더가 알린 값은 모두 확인했다."""
        self.phone.trouble = {("recovery", "digest"): failed()}
        self.assertTrue(self.inspect()["referenceSaved"])
        self.assertEqual(self.saved()["reference"]["unread"], ["recovery"])

    def test_names_and_values_from_the_device(self):
        """검사하지 않은 이름은 명령에 넣지 않는다."""
        names = ("-a", "a;reboot", "a b", "A", "a/../b", "a'")
        self.phone.partitions = make_firmware(
            *(partition(name, b"x") for name in names), partition("sha512", b"x", algorithm=b"sha512")
        )
        self.assertEqual(self.not_stock(), dict.fromkeys((*names, "sha512"), "unknown"))
        calls = " ".join(self.tools.calls)
        for name in names[:2]:
            self.assertNotIn(f"by-name/{name}", calls)
        self.assertNotIn("reboot", calls)

    def test_slots(self):
        for suffix, slot in (("_c", None), ("; reboot", None)):
            self.report(slot_suffix=suffix)
            data = self.inspect()
            self.assertEqual((data["slot"], len(data["partitions"])), (slot, 1))
            self.assertNotIn("by-name", " ".join(self.tools.calls))

    def test_conditions_of_the_reference(self):
        self.save(reference=REFERENCE)
        for change in (
            lambda: self.report(build="Magisk-73"),
            # 자기 키로 서명한 빌드다.
            lambda: self.report(keys="test-keys"),
            lambda: self.digests.update(boot="1" * 64),
            lambda: self.digests.pop("boot"),
            lambda: self.digests.update(other="1" * 64),
        ):
            digests = dict(self.digests)
            change()
            if self.digests != digests:
                self.report()
            self.save(reference=REFERENCE)
            self.assertFalse(self.inspect()["referenceSaved"])
            self.assertIsNone(self.saved()["reference"])
            self.digests = digests
            self.report()
        self.assertIn('"unmet"', self.read_log())
        self.digests |= {"modem": "1" * 64}
        self.report()
        self.assertTrue(self.inspect()["referenceSaved"])

    def test_vbmeta_digest_is_calculated(self):
        self.report(vbmeta="0" * 64)
        self.assertTrue(self.inspect()["referenceSaved"])
        self.assertEqual(self.saved()["reference"]["vbmetaDigest"], self.vbmeta)
        self.assertIn('"vbmetaDigest": "mismatch"', self.read_log())

    def test_unfinished_reading_keeps_the_reference(self):
        self.save(reference=REFERENCE, modified={"build": BUILD, "partitions": ["dtbo", "boot"]}, unrooted=UNROOTED)
        self.phone.trouble = {"dtbo": ToolTimeout()}
        events, result = self.run_events("boot", "inspect")
        self.assertEqual((result["exitCode"], events[-1]["status"]), (0, "failed"))
        # 시간이 끝나기 전에 읽은 vbmeta의 결과만 쓴다.
        states = {item["partition"]: item["state"] for item in result["data"]["partitions"]}
        self.assertEqual((states["vbmeta"], states["dtbo"], states["boot"]), ("stock", "unknown", "unknown"))
        saved = self.saved()
        self.assertEqual((saved["reference"], saved["unrooted"]), (REFERENCE, UNROOTED))
        self.assertEqual(saved["modified"]["partitions"], ["dtbo", "boot"])
        self.phone.trouble = {"vendor_boot": failed()}
        self.assertFalse(self.inspect()["referenceSaved"])
        self.assertEqual((self.saved()["reference"], self.saved()["modified"]), (REFERENCE, None))

    def test_modified_of_another_build_is_dropped(self):
        self.save(modified={"build": OTHER_BUILD, "partitions": ["dtbo"]})
        self.phone.trouble = {"dtbo": failed()}
        self.inspect()
        self.assertIsNone(self.saved()["modified"])

    def test_disconnected_or_cancelled(self):
        def leave():
            self.phone["adb devices -l"] = adb_devices()
            return failed("error: closed")

        def leave_and_wait():
            leave()
            return ToolTimeout()

        def cancel():
            self.cancel()
            return failed()

        self.save(reference=REFERENCE)
        for trouble, code, reason in ((leave, 1, "device-lost"), (leave_and_wait, 1, "device-lost"), (cancel, 4, None)):
            self.phone["adb devices -l"] = adb_devices(ON)
            self.phone.trouble = {"dtbo": trouble}
            _, result = self.run_events("boot", "inspect")
            self.assertEqual((result["exitCode"], result["reason"]), (code, reason))
            self.assertEqual(self.saved()["reference"], REFERENCE)

    def test_unsaved_reference_does_not_change_the_result(self):
        with mock.patch.object(files, "write_json", side_effect=PermissionError):
            self.assertFalse(self.inspect()["referenceSaved"])
        self.assertIn('"stockFile": "PermissionError"', self.read_log())

    def test_text(self):
        self.root()
        self.phone.trouble = {"dtbo": failed()}
        code, text = self.run_text("boot", "inspect")
        rows = dict(line.split(maxsplit=1) for line in text.splitlines())
        self.assertEqual((code, rows["boot"], rows["init_boot"], rows["dtbo"]), (0, "순정", "순정 아님", "확인하지 못함"))


class StockFileTest(StockCase):
    def setUp(self):
        super().setUp()
        self.context = SimpleNamespace(folder=AppFolder(self.app), log_detail={})

    def load(self):
        return stock.load(self.context.folder, SERIAL)

    def test_damaged_file(self):
        self.assertEqual(self.load(), {"reference": None, "modified": None, "unrooted": None})
        self.save(reference=REFERENCE, modified=MODIFIED, unrooted=UNROOTED)
        self.assertEqual(self.load(), {"reference": REFERENCE, "modified": MODIFIED, "unrooted": UNROOTED})
        invalid = (
            {"reference": {"build": BUILD}},
            {"modified": MODIFIED | {"partitions": [1]}},
            {"unrooted": []},
        )
        for section in invalid:
            self.save(**{"reference": REFERENCE, **section})
            self.assertIsNone(self.load()["reference"], section)
        self.stock_file().write_text("{", encoding="utf-8")
        self.assertIsNone(self.load()["reference"])
        stock.save_unrooted(self.context, SERIAL, ["init_boot"], BUILD)
        self.assertEqual(self.load()["unrooted"]["partition"], "init_boot")

    def test_newer_file_is_not_replaced(self):
        self.save(formatVersion=2, reference=REFERENCE)
        before = self.stock_file().read_bytes()
        self.assertIsNone(self.load()["reference"])
        stock.save_unrooted(self.context, SERIAL, ["init_boot"], BUILD)
        self.assertEqual((self.stock_file().read_bytes(), self.context.log_detail), (before, {"stockFile": "newer"}))

    def test_devices_are_separate_and_the_serial_is_not_written(self):
        stock.save_unrooted(self.context, OTHER_SERIAL, ["init_boot"], BUILD)
        self.assertIsNone(self.load()["unrooted"])
        for path in (self.app / "data" / "stock").iterdir():
            self.assertNotIn(OTHER_SERIAL, path.name + path.read_text(encoding="utf-8"))


class FlashedTest(StockCase, FlashCase):
    """플래싱과 마지막 언루팅 기록."""

    def setUp(self):
        super().setUp()
        for name in ("vendor_boot_a", "vendor_kernel_boot_b"):
            self.set_size(name, "0x800000")
            self.tools.answers[self.call(name)] = OKAY
        self.save(reference=REFERENCE, modified=MODIFIED, unrooted=UNROOTED)

    def flash(self, *options, partition="init_boot"):
        return self.run_events(
            "run", "flash", f"--serial={SERIAL}", f"--partition={partition}", f"--file={self.file}",
            f"--expect-sha256={SHA256}", "--yes", *options,
        )[1]  # fmt: skip

    def test_flashing_forgets_the_unroot(self):
        for name in ("init_boot_a", "boot_b", "vendor_boot_a", "vendor_kernel_boot_b"):
            with self.subTest(name):
                self.save(reference=REFERENCE, modified=MODIFIED, unrooted=UNROOTED)
                self.assert_result(self.flash(partition=name), 0)
                self.assertEqual(self.saved()["unrooted"], None)
                self.assertEqual(self.saved()["modified"], MODIFIED)
        self.save(unrooted=UNROOTED)
        self.assert_result(self.flash(partition="vbmeta_a"), 0)
        self.assertEqual(self.saved()["unrooted"], UNROOTED)
        result = self.run_json("image", "flash", "--partition=boot_a", f"--file={self.file}", "--yes")
        self.assert_result(result, 0)
        self.assertIsNone(self.saved()["unrooted"])

    def test_written_partitions_need_a_new_confirmation(self):
        """부팅 해시로 알 수 없는 파티션은 다시 읽을 때까지 순정으로 보지 않는다."""
        stock_values = "no\n" + properties(STOCK_DIGESTS)
        for name, state in (("init_boot", "stock"), ("recovery", "unknown"), ("modem", "stock")):
            with self.subTest(name):
                self.set_size(f"{name}_a", "0x800000")
                self.tools.answers[self.call(f"{name}_a")] = OKAY
                expected = STOCK_DIGESTS | {"recovery": "1" * 64, "modem": "2" * 64}
                self.save(reference=REFERENCE | {"partitions": expected})
                for _ in range(2):
                    self.assert_result(self.flash(partition=f"{name}_a"), 0)
                self.assertEqual(self.saved()["reference"]["unread"], [] if name == "modem" else [name])
                devices, self.tools.answers["adb devices -l"] = self.tools.answers["adb devices -l"], adb_devices(ON)
                self.tools.answers[CHECK] = stock_values
                self.assertEqual(self.run_json("boot", "check")["data"]["state"], state)
                self.tools.answers["adb devices -l"] = devices

    def test_forgets_right_before_writing(self):
        def answer():
            self.assertIsNone(self.saved()["unrooted"])
            return failed("FAILED (remote: 'x')")

        self.tools.answers[self.call("init_boot_a")] = answer
        self.assert_result(self.flash("--slots=a,b", "--task=unroot"), 1, "command-failed")
        self.assertIsNone(self.saved()["unrooted"])
        # 기록하지 않았으면 그대로 둔다.
        self.save(unrooted=UNROOTED)
        self.set_size("init_boot_a", "0x1")
        self.assert_result(self.flash("--slots=a,b"), 1, "partition-check")
        self.assertEqual(self.saved()["unrooted"], UNROOTED)

    def test_unroot(self):
        self.connect(NONE, NONE, NONE, "", f"{SERIAL}\t fastbootd\n", adb=((ON,), (ON,), (), ()))
        self.save(reference=REFERENCE, modified={"build": BUILD, "partitions": ["init_boot", "recovery"]})
        result = self.flash("--slots=a,b", "--task=unroot", "--reboot-first", "--reboot-after")
        self.assert_result(result, 0)
        saved = self.saved()
        self.assertEqual(saved["modified"], {"build": BUILD, "partitions": ["recovery"]})
        self.assertEqual((saved["unrooted"]["partition"], saved["unrooted"]["build"]), ("init_boot", "69.1.A.2.78"))
        self.assertRegex(saved["unrooted"]["at"], r"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}[+-]\d\d:\d\d$")

    def test_only_a_complete_unroot_is_saved(self):
        for options in (("--slots=a,b",), ("--slots=a", "--task=unroot"), ("--slots=a,b", "--task=root")):
            self.assert_result(self.flash(*options), 0)
            self.assertIsNone(self.saved()["unrooted"], options)
        self.assert_result(self.flash("--slots=a,b", "--task=unroot"), 0)
        self.assertEqual((self.saved()["unrooted"]["build"], self.saved()["modified"]), (None, None))
        self.tools.answers[self.call("init_boot_b")] = ToolTimeout()
        self.assert_result(self.flash("--slots=a,b", "--task=unroot"), 2, "timeout")
        self.assertIsNone(self.saved()["unrooted"])

    def test_unsaved_file_does_not_change_the_result(self):
        self.stock_file().write_text('{"formatVersion": 2}', encoding="utf-8")
        self.assert_result(self.flash("--slots=a,b", "--task=unroot"), 0)
        self.assertEqual(self.stock_file().read_text(encoding="utf-8"), '{"formatVersion": 2}')
        self.assertEqual(self.file.read_bytes(), IMAGE)


class LockTest(StockCase, FastbootTest):
    """락하기 전의 확인. 막으면 기기에 아무것도 보내지 않고 기록도 만들지 않는다."""

    def setUp(self):
        super().setUp()
        self.tools.answers[f"fastboot -s {SERIAL} oem lock"] = OKAY
        self.answer_with(STOCK_DIGESTS)
        self.save(reference=REFERENCE)
        self.connect_android()

    def answer_with(self, digests, has_su=False):
        self.tools.answers[CHECK] = ("yes\n" if has_su else "no\n") + properties(digests)

    def connect_android(self):
        """재부팅 명령을 받으면 Bootloader 모드로 다시 연결된다."""

        def reboot():
            self.tools.answers["adb devices -l"] = adb_devices()
            self.tools.answers["fastboot devices"] = BOOTLOADER
            return ""

        self.connect(NONE, adb=((ON,),))
        self.tools.answers[f"adb -s {SERIAL} reboot bootloader"] = reboot

    def lock(self, *options, command="run"):
        return self.run_events(command, "lock", f"--serial={SERIAL}", "--yes", *options)[1]

    def assert_stopped(self, result, reason, args):
        self.assert_result(result, 1, reason)
        self.assertEqual((result["args"], result["items"], result["historyId"]), (args, [], None))
        self.assertEqual((self.sent(), self.record_ids()), ([], []))
        self.assertFalse((self.app / "data" / "locks").exists())

    def test_stock(self):
        self.assert_result(self.lock("--reboot-first"), 0)
        self.assertEqual(self.sent(), [f"adb -s {SERIAL} reboot bootloader", f"fastboot -s {SERIAL} oem lock"])

    def test_modified_is_never_locked(self):
        for options in (("--reboot-first",), ("--reboot-first", "--allow-unverified")):
            self.answer_with(ROOTED_DIGESTS)
            result = self.lock(*options)
            self.assert_stopped(result, "boot-modified", {"cause": "digest", "partitions": ["init_boot"]})
            self.answer_with(STOCK_DIGESTS, has_su=True)
            self.assert_stopped(self.lock(*options), "boot-modified", {"cause": "rooted", "partitions": []})
        # 승인을 묻기 전에 막는다.
        result = self.run_json("run", "lock", "--reboot-first", "--allow-unverified")
        self.assert_stopped(result, "boot-modified", {"cause": "rooted", "partitions": []})
        self.assertNotIn("plan", result["data"])

    def test_unknown_needs_the_option(self):
        self.save()
        self.assert_stopped(self.lock("--reboot-first"), "boot-unverified", {"cause": "no-reference"})
        self.tools.answers[CHECK] = ToolTimeout()
        self.assert_stopped(self.lock("--reboot-first"), "boot-unverified", {"cause": "timeout"})
        self.assert_result(self.lock("--reboot-first", "--allow-unverified"), 0)
        self.assertEqual(len(self.sent()), 2)

    def test_bootloader_mode_cannot_be_checked(self):
        for command, options in (("run", ("--reboot-first",)), ("run", ()), ("bootloader", ())):
            with self.subTest(command, options=options):
                self.connect(BOOTLOADER)
                self.assert_stopped(self.lock(*options, command=command), "boot-unverified", {})
        for command, options in (("run", ("--reboot-first",)), ("run", ()), ("bootloader", ())):
            with self.subTest(command, options=options):
                self.connect(BOOTLOADER)
                self.assert_result(self.lock(*options, "--allow-unverified", command=command), 0)
                self.assertEqual(self.sent(), [f"fastboot -s {SERIAL} oem lock"])

    def test_a_device_that_appears_later_is_checked_before_the_reboot(self):
        """처음 조회에서 ADB로 보이지 않던 기기도 순정이 아니면 --allow-unverified로 락하지 못한다."""
        for first in ((), ((SERIAL, "unauthorized"),), ((SERIAL, "offline"),)):
            for has_su, sent in ((True, 0), (False, 2)):
                with self.subTest(first, has_su=has_su):
                    self.connect_android()
                    self.tools.answers["adb devices -l"] = [adb_devices(*first), adb_devices(ON)]
                    self.answer_with(STOCK_DIGESTS, has_su=has_su)
                    self.tools.calls.clear()
                    result = self.lock("--reboot-first", "--allow-unverified")
                    self.assert_result(result, *((1, "boot-modified") if has_su else (0,)))
                    self.assertEqual((len(self.sent()), self.tools.calls.count(CHECK)), (sent, 1))

    def test_without_reboot_first_no_device_is_looked_for(self):
        self.connect(NONE, adb=((ON,),))
        for command in ("run", "bootloader"):
            self.assert_stopped(self.lock(command=command), "boot-unverified", {})
        self.assertEqual(self.tools.calls, [])

    def test_other_reasons_come_first(self):
        result = self.run_json("run", "lock", "--code-stdin", "--reboot-first", "--yes")
        self.assert_result(result, 5, "invalid-args")
        self.connect(NONE, adb=((ON, (OTHER_SERIAL, "device")),))
        self.assert_result(self.run_json("run", "lock", "--reboot-first", "--yes"), 5, "device-multiple")
        self.connect(NONE, adb=((ON,),))
        (self.app / "data" / "tools" / "platform-tools" / "fastboot.exe").unlink()
        self.assert_result(self.lock("--reboot-first"), 1, "tool-missing")
        self.assertEqual((self.sent(), self.record_ids()), ([], []))

    def test_the_checked_device_is_locked(self):
        """확인한 뒤 다른 기기로 바뀌면 락하지 않는다."""

        def answer():
            self.connect(NONE, adb=(((OTHER_SERIAL, "device"),),))
            return "no\n" + properties(STOCK_DIGESTS)

        self.tools.answers[CHECK] = answer
        _, result = self.run_events("run", "lock", "--reboot-first", "--yes")
        self.assertNotEqual(result["exitCode"], 0)
        self.assertEqual(self.sent(), [])

    def test_confirmation_after_the_check(self):
        result = self.run_json("run", "lock", "--reboot-first")
        self.assert_result(result, 3, "confirm-needed")
        self.assertTrue(result["data"]["plan"]["wipesData"])
        self.assertIn(CHECK, self.tools.calls)

    def test_cancel_while_checking(self):
        self.tools.answers["adb devices -l"] = lambda: self.cancel() or adb_devices(ON)
        result = self.lock("--reboot-first")
        self.assert_result(result, 4)
        self.assertEqual((self.sent(), self.record_ids()), ([], []))

    def test_text(self):
        self.answer_with(ROOTED_DIGESTS)
        self.assertEqual(self.run_text("run", "lock", "--reboot-first", "--yes")[0], 1)
        self.assertIn("기기가 순정 상태가 아니어서 부트로더를 락하지 않았습니다.", self.stderr)
        self.assertEqual(self.run_text("bootloader", "lock", "--yes")[0], 1)
        self.assertIn("--allow-unverified", self.stderr)


def load_tests(loader, tests, pattern):
    cases = (CheckTest, WaitTest, InspectTest, StockFileTest, FlashedTest, LockTest)
    return unittest.TestSuite(loader.loadTestsFromTestCase(case) for case in cases)


if __name__ == "__main__":
    unittest.main()
