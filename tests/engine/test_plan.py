import hashlib
import unittest

from support import CACHE_COMMIT, GETPROP, OTHER_SERIAL, SERIAL, CacheTest, EngineTest, adb_devices, exclusive

from sonyvolte import patches

# gui-planning 'v0.30 흐름 결정'에 적은 명령어와 같은 글자다.
STANDARD = (
    "adb shell \"su -c 'nohup sh -c \\\"sleep 10; grep -q 0x0fce /config/usb_gadget/g1/idVendor"
    ' && svc usb setFunctions mtp && sleep 5 && svc usb setFunctions\\" >/dev/null 2>&1 &'
    " setprop sys.usb.config diag,diag_mdm,diag_mdm2,qdss,qdss_mdm,serial_cdev,dpl,rmnet,adb'\""
)
MARK4 = "adb shell su -c setprop persist.usb.eng 1"
CLOSE = "adb shell su -c setprop persist.usb.eng 0"
BACKUP = [
    f'adb exec-out su -c "cat /dev/block/by-name/{name}"' for name in ("fsc", "fsg", "modemst1", "modemst2")
]

# plan이 보내도 되는, 기기를 바꾸지 않는 명령.
QUERIES = {
    "adb devices -l",
    "fastboot devices",
    f"adb -s {SERIAL} shell getprop",
    f"fastboot -s {SERIAL} getvar is-userspace",
    f"fastboot -s {SERIAL} getvar product",
}


class PlanTest(EngineTest):
    def tearDown(self):
        self.assertLessEqual(set(self.tools.calls), QUERIES)
        super().tearDown()

    def connect(self, mode, model="XQ-EC72"):
        self.install_adb()
        is_adb = mode == "adb"
        self.tools.answers |= {
            "adb devices -l": adb_devices(*[(SERIAL, "device")] if is_adb else []),
            "fastboot devices": "" if is_adb else f"{SERIAL}\tfastboot\n",
            f"fastboot -s {SERIAL} getvar is-userspace": f"is-userspace: {'yes' if mode == 'fastbootd' else 'no'}\n",
            f"adb -s {SERIAL} shell getprop": GETPROP.replace("XQ-EC72", model),
        }

    def plan(self, *argv):
        result = self.run_json("plan", *argv)
        self.assertIsNone(result["historyId"])
        self.assertFalse((self.app / "data" / "history").exists())
        self.assertFalse((self.app / "data" / "locks").exists())
        return result

    def commands(self, *argv):
        result = self.plan(*argv)
        self.assertEqual(result["exitCode"], 0, result)
        return result["data"]["commands"]

    def assert_invalid(self, name, *argv):
        result = self.plan(*argv)
        self.assertEqual((result["exitCode"], result["args"]), (5, {"name": name}), argv)


class FlashTest(PlanTest):
    def setUp(self):
        super().setUp()
        self.image = self.app / "magisk_patched.img"
        self.image.write_bytes(b"ANDROID!" + b"\0" * 100)
        self.sha256 = hashlib.sha256(self.image.read_bytes()).hexdigest()

    def flash(self, partitions, *options):
        file = ("--file", str(self.image), "--expect-sha256", self.sha256)
        return self.plan("run", "flash", "--partition", partitions, *file, *options)

    def test_partitions_and_slots_in_order(self):
        self.connect("fastbootd")
        result = self.flash("init_boot,vendor_boot", "--slots", "a,b")
        names = ["init_boot_a", "init_boot_b", "vendor_boot_a", "vendor_boot_b"]
        data = result["data"]
        self.assertEqual(result["command"], "plan run flash")
        self.assertEqual(data["commands"], [f'fastboot flash {name} "magisk_patched.img"' for name in names])
        device, *partitions = data["targets"]
        self.assertEqual((device["kind"], device["serial"], device["mode"]), ("device", SERIAL, "fastbootd"))
        self.assertEqual(partitions, [{"kind": "partition", "partition": name} for name in names])
        self.assertEqual((data["needsReboot"], data["wipesData"], result["warnings"]), (False, False, []))
        self.assertEqual(
            list(data),
            ["commands", "targets", "outputs", "deletes", "deleteFiles", "deleteDirs", "keeps", "planHash"]
            + ["needsReboot", "wipesData"],
        )

    def test_reboots(self):
        self.connect("adb")
        data = self.flash("boot", "--slots=a", "--reboot-first", "--reboot-after")["data"]
        self.assertEqual(
            data["commands"], ["adb reboot fastboot", 'fastboot flash boot_a "magisk_patched.img"', "fastboot reboot"]
        )
        self.assertEqual((data["targets"][0]["modelName"], data["needsReboot"]), ("Xperia 1 VI", True))

    def test_other_partitions_are_a_warning(self):
        self.connect("fastbootd")
        for name, warnings in (
            ("boot,init_boot_a,vendor_boot_b", []),
            ("boot,modemst1", ["partition-risk"]),
            ("vendor_boot_c", ["partition-risk"]),
        ):
            result = self.flash(name)
            self.assertEqual((result["exitCode"], result["warnings"]), (0, warnings), name)
        options = ("--file", str(self.image), "--expect-sha256", self.sha256)
        code, text = self.run_text("plan", "run", "flash", "--partition", "modem", *options)
        self.assertEqual(code, 0)
        self.assertIn('fastboot flash modem "magisk_patched.img"', text)
        self.assertIn("부팅 이미지가 아닌 파티션", self.stderr)

    def test_wrong_names(self):
        for name in ("Boot", "boot;reboot", "boot,", "boot,boot", "a" * 37, "boot a"):
            result = self.flash(name)
            self.assertEqual((result["exitCode"], result["args"]), (5, {"name": "--partition"}), name)
        for options in (("--slots", "c"), ("--slots", "a,a")):
            self.assertEqual(self.flash("boot", *options)["args"], {"name": "--slots"})
        self.assertEqual(self.flash("boot,init_boot_a", "--slots", "a")["args"], {"name": "--slots"})
        self.assertEqual(self.tools.calls, [])

    def test_required_options(self):
        self.assert_invalid("--partition", "run", "flash")
        self.assert_invalid("--file", "run", "flash", "--partition", "boot")
        self.assert_invalid("--expect-sha256", "run", "flash", "--partition", "boot", "--file", "x")

    def test_changed_file(self):
        self.connect("fastbootd")
        for change in (lambda: self.image.write_bytes(b"other"), self.image.unlink):
            change()
            result = self.flash("boot")
            self.assertEqual((result["exitCode"], result["reason"]), (1, "recheck"))
            self.assertEqual(result["data"], {"mismatch": "file"})

    def test_mode_has_to_match(self):
        self.connect("adb")
        self.assertEqual(self.flash("boot")["reason"], "device-other-mode")
        self.connect("bootloader")
        self.assertEqual(self.flash("boot", "--reboot-first")["reason"], "device-other-mode")
        self.assertEqual(self.flash("boot", "--serial", OTHER_SERIAL)["reason"], "device-other-serial")


class BootloaderTest(PlanTest):
    def test_commands(self):
        self.connect("bootloader")
        for argv, command in (
            (("unlock",), "fastboot oem unlock"),
            (("unlock", "--code-stdin"), "fastboot oem unlock 0x\u2022\u2022\u2022\u2022"),
            (("unlock", "--method", "flashing"), "fastboot flashing unlock"),
            (("lock",), "fastboot oem lock"),
            (("lock", "--method", "flashing"), "fastboot flashing lock"),
        ):
            data = self.plan("run", *argv, "--reboot-first")["data"]
            self.assertEqual((data["commands"], data["wipesData"], data["needsReboot"]), ([command], True, False))

    def test_adb_device_reboots_first(self):
        self.connect("adb")
        self.assertEqual(self.plan("run", "lock")["reason"], "device-other-mode")
        data = self.plan("run", "lock", "--reboot-first", "--reboot-after")["data"]
        self.assertEqual(data["commands"], ["adb reboot bootloader", "fastboot oem lock", "fastboot reboot"])
        self.assertTrue(data["needsReboot"])
        # 계획은 부팅 이미지를 확인하지 않는다. 확인하면 tearDown의 명령 검사에서 걸린다.
        options = ("--reboot-first", "--reboot-after", "--allow-unverified")
        self.assertEqual(self.plan("run", "lock", *options)["data"], data)
        for options in ((), ("--allow-unverified",)):
            self.assertEqual(self.plan("bootloader", "lock", *options)["reason"], "device-other-mode")
        self.assert_invalid("--allow-unverified", "run", "unlock", "--allow-unverified")

    def test_code_and_flashing_do_not_go_together(self):
        self.assert_invalid("--code-stdin", "run", "unlock", "--method", "flashing", "--code-stdin")
        self.assert_invalid("--code-stdin", "run", "lock", "--code-stdin")
        self.assert_invalid("--method", "run", "unlock", "--method", "edl")

    def test_text_warns_about_the_data(self):
        self.connect("bootloader")
        _, text = self.run_text("plan", "run", "unlock")
        self.assertIn("(Bootloader)", text)
        self.assertIn("모든 데이터가 삭제됩니다", self.stderr)


class DiagTest(PlanTest):
    def test_chosen_command_needs_no_device(self):
        self.assertEqual(self.commands("efs", "open-diag", "--variant", "standard"), [STANDARD])
        self.assertEqual(self.commands("efs", "open-diag", "--variant=mark4", "--wait", "--wait-root", "60"), [MARK4])
        self.assertEqual(self.tools.calls, [])

    def test_auto_follows_the_model(self):
        self.assertEqual(self.commands("efs", "open-diag"), [STANDARD])
        for model, expected in (
            ("XQ-EC72", [STANDARD]),
            ("XQ-CT54", [STANDARD, MARK4]),
            ("XQ-CQ7X", [STANDARD, MARK4]),
            ("SO-51C", [STANDARD, MARK4]),
            ("A204SO", [STANDARD, MARK4]),
            ("XQ-CC54", [STANDARD]),
        ):
            self.connect("adb", model)
            self.assertEqual(self.commands("efs", "open-diag"), expected, model)

    def test_shizuku(self):
        command = "adb shell sh /storage/emulated/0/Android/data/moe.shizuku.privileged.api/start.sh"
        self.assertEqual(self.commands("tools", "shizuku-start"), [command])


class EfsTest(CacheTest, PlanTest):
    def setUp(self):
        super().setUp()
        self.write_cache()

    def efs(self, *options):
        return self.plan("run", "efs", "--commit", CACHE_COMMIT, *options)

    def upload(self, path):
        return [f'EfsTools uploadDirectory -i "{path}" -o / -v --verify']

    def test_whole_upload_without_a_device(self):
        result = self.efs("--sim1", "SKT", "--sim2", "LGU", "--fixed", "1,2", "--bandset", "global")
        data = result["data"]
        uploads = self.upload("SKT/sim1") + self.upload("LGU/sim2")
        self.assertEqual(data["commands"], [*BACKUP, STANDARD, *uploads, CLOSE])
        self.assertEqual(
            data["targets"],
            [
                {"kind": "efs", "slot": 1, "carrier": "SKT", "path": "SKT/sim1/"},
                {"kind": "efs", "slot": 2, "carrier": "LGU", "path": "LGU/sim2/"},
            ],
        )
        self.assertFalse((self.app / "data" / "backup").exists())

    def test_options_change_the_commands(self):
        self.connect("adb", "XQ-CT54")
        data = self.efs("--sim2", "KT", "--no-backup")["data"]
        self.assertEqual(data["commands"], [STANDARD, MARK4, *self.upload("KT/sim2"), CLOSE])
        self.assertEqual((data["targets"][0]["kind"], data["targets"][0]["modelName"]), ("device", "Xperia 1 IV"))
        options = ("--no-backup", "--open-diag", "never", "--diag-timeout", "180", "--wait-root", "60", "--restart")
        self.assertEqual(self.efs("--sim2", "KT", *options)["data"]["commands"], [*self.upload("KT/sim2"), CLOSE])

    def test_single_sim_command(self):
        options = ("--commit", CACHE_COMMIT, "--sim", "1", "--carrier", "SKT", "--fixed")
        self.assertEqual(self.commands("efs", "upload", *options), [*BACKUP, *self.upload("SKT/sim1")])
        _, text = self.run_text("plan", "efs", "upload", *options)
        self.assertIn("SKT → SKT/sim1/", text)

    def test_wrong_options(self):
        for name, *options in (
            ("--sim1",),
            ("--sim1", "--sim1", "skt"),
            ("--fixed", "--sim1", "SKT", "--fixed", "2"),
            ("--fixed", "--sim1", "SKT", "--fixed"),
            ("--rounds", "--sim1", "SKT", "--rounds", "2"),
            ("--bandset", "--sim1", "SKT", "--bandset", "local"),
        ):
            result = self.efs(*options)
            self.assertEqual((result["exitCode"], result["args"]), (5, {"name": name}), options)
        self.assert_invalid("--commit", "run", "efs", "--sim1", "SKT")

    def test_changed_profile(self):
        def mismatch(*options):
            result = self.efs(*options)
            self.assertEqual((result["exitCode"], result["reason"]), (1, "recheck"))
            return result["data"]["mismatch"]

        result = self.plan("run", "efs", "--sim1", "SKT", "--commit", "b" * 40)
        self.assertEqual((result["reason"], result["data"]), ("recheck", {"mismatch": "commit"}))
        (self.cache / CACHE_COMMIT / "files" / "KT" / "sim2" / "extra").write_bytes(b"")
        self.assertEqual(self.efs("--sim1", "SKT")["exitCode"], 0)
        self.assertEqual(mismatch("--sim1", "SKT", "--sim2", "KT"), "file")
        self.run_text("plan", "run", "efs", "--sim2", "KT", "--commit", CACHE_COMMIT)
        self.assertIn("EFS 프로필 파일 검사에 실패했습니다.", self.stderr)

    def test_global_bandset_needs_the_file_it_replaces(self):
        self.files["SKT/sim1/other"] = self.files.pop(patches.bandset_path("SKT", 1))
        (self.cache / CACHE_COMMIT / "files" / patches.bandset_path("SKT", 1)).unlink()
        self.write_cache()
        self.assertEqual(self.efs("--sim1", "SKT")["exitCode"], 0)
        self.assertEqual(self.efs("--sim1", "SKT", "--bandset", "global")["data"], {"mismatch": "file"})


class ConvertTest(PlanTest):
    def test_output_name(self):
        source, folder = self.app / "init_boot_X.SIN", self.app / "out"
        source.write_bytes(b"x")
        argv = ("firmware", "convert-sin", "--input", str(source), "--output", str(folder))
        output = folder / "init_boot_X.img"
        self.assertEqual(self.plan(*argv)["data"]["outputs"], [{"path": str(output), "exists": False}])
        self.assertFalse(folder.exists())
        folder.mkdir()
        output.write_bytes(b"x")
        result = self.plan(*argv)
        self.assertEqual((result["exitCode"], result["data"]["outputs"][0]["exists"]), (0, True))
        self.assertIn("같은 이름의 파일이 있습니다", self.run_text("plan", *argv)[1])

    def test_wrong_input(self):
        argv = ("firmware", "convert-sin", "--output", str(self.app), "--input")
        self.assert_invalid("--input", *argv, str(self.app / "x.img"))
        result = self.plan(*argv, str(self.app / "x.sin"))
        self.assertEqual((result["exitCode"], result["reason"]), (5, "file-missing"))


class ImageTest(EngineTest):
    def inspect(self, path):
        return self.run_json("image", "inspect", "--file", str(path))

    def test_boot_image(self):
        for content, is_boot in ((b"ANDROID!" + b"\1" * 3_000_000, True), (b"ANDROID", False), (b"", False)):
            path = self.app / "a.img"
            path.write_bytes(content)
            result = self.inspect(path)
            self.assertEqual(
                result["data"],
                {
                    "isBootImage": is_boot,
                    "magisk": None,
                    "stockMatch": None,
                    "hasKernel": None,
                    "avbHashMatch": None,
                    "avbSigned": None,
                    "avbDigest": None,
                    "securityPatch": None,
                    "pathBuild": None,
                    "bytes": len(content),
                    "sha256": hashlib.sha256(content).hexdigest(),
                },
            )

    def test_missing_and_locked_file(self):
        for path in (self.app / "none.img", self.app / "lang", self.app / "a?b.img"):
            result = self.inspect(path)
            self.assertEqual((result["exitCode"], result["reason"]), (5, "file-missing"), path)
        path = self.app / "a.img"
        path.write_bytes(b"x")
        with exclusive(path):
            self.assertEqual(self.inspect(path)["reason"], "command-failed")

    def test_text(self):
        path = self.app / "a.img"
        path.write_bytes(b"x")
        code, text = self.run_text("image", "inspect", "--file", str(path))
        self.assertEqual(code, 0)
        self.assertIn(hashlib.sha256(b"x").hexdigest(), text)
        self.assertIn("부팅 이미지 형식이 아닙니다", self.stderr)


if __name__ == "__main__":
    unittest.main()
