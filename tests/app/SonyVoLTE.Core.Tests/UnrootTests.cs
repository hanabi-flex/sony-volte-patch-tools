using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>4단계 언루팅.</summary>
[TestClass]
public class UnrootTests
{
    private const string FlashKey = "common.step.flash";
    private const string RebootFastboot = "common.step.reboot.fastboot";
    private const string RebootSystem = "common.step.reboot.system";
    private const string Image = @"C:\Firmware\XQ-EC72_69.1.A.2.100\init_boot_X-FLASH-ALL-C93B.img";
    private const string Sin = @"C:\Firmware\init_boot_X-FLASH-ALL-C93B.sin";
    private const string Converted = @"data\work\init_boot_X-FLASH-ALL-C93B.img";

    private const string PartitionsUnknown = "unroot.precheck.log.unknown";
    private const string OthersAccepted = "unroot.others.log.accepted";

    private static readonly string Hash = new('a', 64);
    private static readonly string Digest = new('d', 64);

    private WizardFixture _wizard = null!;
    private UnrootStepPageViewModel _step = null!;

    [TestInitialize]
    public void Prepare()
    {
        _wizard = new WizardFixture();
        Found("adb");
        _wizard.Answer("devices info", session => session.Result(
            0, data: new { serial = WizardFixture.Serial, build = "69.1.A.2.100", securityPatch = "2026-09-01" }));
        Inspected();
        _wizard.Answer("firmware convert-sin", session => session.Result(0, data: new { path = Converted, sha256 = Hash, pathBuild = "69.1.A.2.100" }, historyId: "h1"));
        _wizard.Answer("history efs-status", session => session.Result(0, data: new { record = (object?)null }));
        _wizard.Answer("efs diag-setting", session => session.Result(0, data: new { setting = "off" }));
        Partitions();
        Flashed(0, null, "done", "done", "done");
        Booted("stock");
        _step = Create();
    }

    [TestCleanup]
    public void Clean() => _wizard.Dispose();

    [ScreenTestMethod]
    public async Task Skipping_also_skips_the_lock()
    {
        Assert.AreEqual("V03-05-001", _step.ScreenId);
        await _step.SkipCommand.ExecuteAsync(null);

        Assert.AreEqual("done.result.skipped.keeproot", _wizard.Session.Results[3].DetailKey);
        Assert.AreEqual("done.result.skipped.keepunlock", _wizard.Session.Results[4].DetailKey);
        CollectionAssert.AreEqual(new[] { 0 }, _wizard.OpenedSteps);
    }

    [ScreenTestMethod]
    public async Task Partition_must_be_chosen()
    {
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual("V03-05-007", _step.ScreenId);
        Assert.IsFalse(_step.IsPartitionPreselected);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        _step.SelectedPartition = "boot";
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public void Partition_of_the_root_step_is_preselected_until_changed()
    {
        _wizard.Session.LastPartition = "init_boot";
        var step = Create();

        Assert.AreEqual("init_boot", step.SelectedPartition);
        Assert.IsTrue(step.IsPartitionPreselected);
        step.SelectedPartition = "boot";
        Assert.IsFalse(step.IsPartitionPreselected);
    }

    [ScreenTestMethod]
    public async Task Changing_the_partition_drops_an_image_of_the_other()
    {
        await SelectAsync(Image);
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(UnrootScreen.S007, _step.CurrentScreen);

        _step.SelectedPartition = "boot";

        Assert.IsNull(_step.ImagePath);
        Assert.AreEqual(ImageCheckState.None, _step.ImageCheck);
        StringAssert.Contains(_step.PartitionSlotsText, "boot_a", StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    public async Task Changing_the_partition_judges_the_kept_image_again()
    {
        await SelectAsync(@"C:\Firmware\boot_X-FLASH-ALL.img");
        Assert.AreEqual(ImageCheckState.NameWarning, _step.ImageCheck);
        await _step.PrevCommand.ExecuteAsync(null);

        _step.SelectedPartition = "boot";

        Assert.IsNotNull(_step.ImagePath);
        Assert.AreEqual(ImageCheckState.Ok, _step.ImageCheck);
    }

    [ScreenTestMethod]
    public async Task Changing_the_partition_does_not_clear_an_error_of_the_kept_image()
    {
        const string both = @"C:\Firmware\boot_X-FLASH-ALL.img";
        _wizard.Answer("run flash", session => session.Result(1, "recheck", new { mismatch = "file" }));
        await SelectAsync(both);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(ImageCheckState.Changed, _step.ImageCheck);
        await _step.PrevCommand.ExecuteAsync(null);

        _step.SelectedPartition = "boot";

        Assert.AreEqual(both, _step.ImagePath);
        Assert.AreEqual(ImageCheckState.Changed, _step.ImageCheck);
    }

    [ScreenTestMethod]
    public async Task Image_of_the_other_partition_is_blocked_until_the_partition_is_corrected()
    {
        Inspected(hasKernel: false);
        await OpenImageAsync(partition: "boot");
        await _step.SelectFileCommand.ExecuteAsync(Image);

        Assert.AreEqual(ImageCheckState.WrongPartition, _step.ImageCheck);
        Assert.AreEqual(FileCheckState.Error, _step.ImageCheckLevel);
        Assert.AreEqual(
            _wizard.Strings.Format("common.partition.mismatch.file", "partition", "boot"), _step.ImageCheckText);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        await _step.PrevCommand.ExecuteAsync(null);

        _step.SelectedPartition = "init_boot";
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(Image, _step.ImagePath);
        Assert.AreEqual(ImageCheckState.Ok, _step.ImageCheck);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow("init_boot", true, ImageCheckState.WrongPartition)]
    [DataRow("init_boot", false, ImageCheckState.Ok)]
    [DataRow("boot", true, ImageCheckState.Ok)]
    [DataRow("boot", null, ImageCheckState.Ok)]
    public async Task Kernel_tells_the_partition_of_the_image(string partition, bool? hasKernel, ImageCheckState expected)
    {
        Inspected(hasKernel: hasKernel);
        await OpenImageAsync(partition: partition);
        await _step.SelectFileCommand.ExecuteAsync($@"C:\Firmware\{partition}_X-FLASH-ALL.img");

        Assert.AreEqual(expected, _step.ImageCheck);
    }

    [ScreenTestMethod]
    public async Task Firmware_comes_from_the_device_the_root_step_or_nowhere()
    {
        await OpenImageAsync();
        await WizardFixture.WaitForAsync(() => _step.IsFirmwareKnown);
        StringAssert.Contains(_step.FirmwareText, "69.1.A.2.100", StringComparison.Ordinal);

        _wizard.Answer("devices info", session => session.Result(1, "device-not-found"));
        _step = Create();
        await OpenImageAsync(waitForDevice: false);
        Assert.IsFalse(_step.IsFirmwareKnown);
        Assert.AreEqual(Text("unroot.image.value.firmware.unknown"), _step.FirmwareText);

        _wizard.Session.RootedBuild = (WizardFixture.Serial, "68.0.A.1.1");
        _step = Create();
        await OpenImageAsync();
        Assert.IsTrue(_step.IsFirmwareKnown);
        StringAssert.Contains(_step.FirmwareText, "68.0.A.1.1", StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    [DataRow(true, false, "2026-09-01", null, ImageCheckState.Ok, true)]
    [DataRow(true, false, "2026-09", null, ImageCheckState.Ok, true)]
    [DataRow(true, false, null, "69.1.A.2.100", ImageCheckState.Ok, true)]
    [DataRow(true, false, null, null, ImageCheckState.Unverified, true)]
    [DataRow(true, null, "2026-09", null, ImageCheckState.Ok, true)]
    [DataRow(true, false, "2026-06", null, ImageCheckState.FirmwareWarning, false)]
    [DataRow(true, false, "2026-09", "68.0.A.1.1", ImageCheckState.FirmwareWarning, false)]
    [DataRow(true, true, "2026-09", null, ImageCheckState.Magisk, false)]
    [DataRow(false, false, null, null, ImageCheckState.NotImage, false)]
    public async Task Selected_image_is_judged(
        bool isBootImage, bool? magisk, string? securityPatch, string? pathBuild, ImageCheckState expected, bool canGoNext)
    {
        Inspected(isBootImage, magisk, securityPatch, pathBuild);
        await SelectAsync(Image);

        Assert.AreEqual(expected, _step.ImageCheck);
        Assert.AreEqual(canGoNext, _step.NextCommand.CanExecute(null));
        Assert.IsNotNull(_step.ImageCheckText);
    }

    /// <summary>해시나 서명이 틀린 이미지는 펌웨어를 비교하지 않고 막는다. 읽지 못한 값은 막지 않는다.</summary>
    [ScreenTestMethod]
    [DataRow(true, true, "2026-09", ImageCheckState.Ok)]
    [DataRow(false, true, "2026-09", ImageCheckState.Modified)]
    [DataRow(true, false, "2026-06", ImageCheckState.Modified)]
    [DataRow(false, null, "2026-09", ImageCheckState.Modified)]
    [DataRow(null, true, "2026-09", ImageCheckState.Unverified)]
    [DataRow(true, null, "2026-09", ImageCheckState.Unverified)]
    [DataRow(null, null, "2026-06", ImageCheckState.FirmwareWarning)]
    public async Task Changed_image_is_blocked(bool? hashMatch, bool? signed, string securityPatch, ImageCheckState expected)
    {
        Inspected(securityPatch: securityPatch, hashMatch: hashMatch, signed: signed);
        await SelectAsync(Image);

        Assert.AreEqual(expected, _step.ImageCheck);
        if (expected == ImageCheckState.Modified)
        {
            Assert.AreEqual(FileCheckState.Error, _step.ImageCheckLevel);
            Assert.AreEqual(Text("unroot.image.check.modified"), _step.ImageCheckText);
            Assert.IsNull(_step.ConsentText);
            Assert.IsFalse(_step.NextCommand.CanExecute(null));
        }
    }

    [ScreenTestMethod]
    public async Task Magisk_image_is_named_before_its_broken_hash()
    {
        Inspected(magisk: true, hashMatch: false, signed: false);
        await SelectAsync(Image);

        Assert.AreEqual(ImageCheckState.Magisk, _step.ImageCheck);
    }

    [ScreenTestMethod]
    public async Task Other_firmware_needs_an_agreement_that_belongs_to_the_file()
    {
        Inspected(securityPatch: "2026-06");
        await SelectAsync(Image);

        Assert.AreEqual(Text("unroot.image.otherfirmware.agree"), _step.ConsentText);
        Assert.IsFalse(_step.MovesConsentToBody);
        Assert.IsFalse(_step.IsConsentChecked);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        _step.IsConsentChecked = true;
        Assert.IsTrue(_step.NextCommand.CanExecute(null));

        // 다른 화면에서 돌아와도 남는다.
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(UnrootScreen.S003, _step.CurrentScreen);
        Assert.IsNull(_step.ConsentText);
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.IsNotNull(_step.ConsentText);
        Assert.IsTrue(_step.IsConsentChecked);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));

        // 끄면 다시 막는다.
        _step.IsConsentChecked = false;
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        _step.IsConsentChecked = true;

        await _step.SelectFileCommand.ExecuteAsync(Image);
        Assert.IsFalse(_step.IsConsentChecked);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Changing_the_partition_forgets_the_agreement()
    {
        const string boot = @"C:\Firmware\boot_X-FLASH-ALL.img";
        Inspected(securityPatch: "2026-06");
        await SelectAsync(boot);
        _step.IsConsentChecked = true;
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.IsNull(_step.ConsentText);
        await _step.NextCommand.ExecuteAsync(null);
        Assert.IsTrue(_step.IsConsentChecked);
        await _step.PrevCommand.ExecuteAsync(null);

        _step.SelectedPartition = "boot";
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(boot, _step.ImagePath);
        Assert.AreEqual(ImageCheckState.FirmwareWarning, _step.ImageCheck);
        Assert.IsFalse(_step.IsConsentChecked);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Agreed_image_of_another_firmware_is_flashed()
    {
        Inspected(securityPatch: "2026-06");
        Partitions(expected: new string('e', 64));
        await SelectAsync(Image);
        _step.IsConsentChecked = true;
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        Assert.HasCount(1, _wizard.CallsOf("run flash"));
    }

    [ScreenTestMethod]
    [DataRow(@"C:\Firmware\boot_X-FLASH-ALL.img", ImageCheckState.NameWarning)]
    [DataRow(@"C:\Firmware\init_boot_magisk_patched.img", ImageCheckState.Magisk)]
    public async Task File_name_is_part_of_the_check(string path, ImageCheckState expected)
    {
        await SelectAsync(path);

        Assert.AreEqual(expected, _step.ImageCheck);
    }

    [ScreenTestMethod]
    public async Task Other_firmware_is_told_before_the_file_name()
    {
        Inspected(securityPatch: "2026-06");
        await SelectAsync(@"C:\Firmware\boot_X-FLASH-ALL.img");

        Assert.AreEqual(ImageCheckState.FirmwareWarning, _step.ImageCheck);
    }

    [ScreenTestMethod]
    public async Task Late_device_values_are_compared_again()
    {
        var release = new TaskCompletionSource();
        _wizard.Script("devices info", async session =>
        {
            await release.Task;
            session.Result(0, data: new { build = "69.1.A.2.100", securityPatch = "2026-12-01" });
        });
        await OpenImageAsync(waitForDevice: false);
        await _step.SelectFileCommand.ExecuteAsync(Image);
        Assert.AreEqual(ImageCheckState.Unverified, _step.ImageCheck);

        release.SetResult();
        await WizardFixture.WaitForAsync(() => _step.ImageCheck == ImageCheckState.FirmwareWarning);
    }

    [ScreenTestMethod]
    public async Task Other_file_types_are_ignored()
    {
        await SelectAsync(@"C:\Firmware\boot.zip");

        Assert.IsNull(_step.ImagePath);
        Assert.IsEmpty(_wizard.CallsOf("image inspect"));
    }

    [ScreenTestMethod]
    public async Task Sin_file_is_converted_and_the_work_folder_is_not_compared()
    {
        Inspected(pathBuild: "68.0.A.1.1");
        await SelectAsync(Sin);

        Assert.AreEqual(ImageCheckState.Converted, _step.ImageCheck);
        Assert.AreEqual(Converted, _step.ImagePath);
        StringAssert.Contains(_step.ImageCheckText!, "init_boot_X-FLASH-ALL-C93B.sin", StringComparison.Ordinal);
        var convert = _wizard.CallsOf("firmware convert-sin").Single();
        StringAssert.Contains(convert, "--task=unroot", StringComparison.Ordinal);
        Assert.EndsWith($@"--input={Sin} --output=data\work --overwrite", convert);
    }

    [ScreenTestMethod]
    [DataRow("68.0.A.1.1", ImageCheckState.FirmwareWarning)]
    [DataRow(null, ImageCheckState.Converted)]
    public async Task Build_of_the_sin_file_is_compared(string? pathBuild, ImageCheckState expected)
    {
        _wizard.Answer("firmware convert-sin", session => session.Result(0, data: new { path = Converted, sha256 = Hash, pathBuild }));
        await SelectAsync(Sin);

        Assert.AreEqual(expected, _step.ImageCheck);
    }

    [ScreenTestMethod]
    [DataRow("command-failed", "unroot.image.check.convertfailed")]
    [DataRow("save-failed", "root.convert.failed.copy")]
    [DataRow("engine-exit", "common.run.engine.body")]
    public async Task Failed_conversion_explains_the_reason(string reason, string textKey)
    {
        _wizard.Answer("firmware convert-sin", session => session.Result(1, reason, historyId: "h1"));
        await SelectAsync(Sin);

        Assert.AreEqual(ImageCheckState.ConvertFailed, _step.ImageCheck);
        Assert.AreEqual(Text(textKey), _step.ImageCheckText);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.IsTrue(_step.BrowseCommand.CanExecute(null));

        await _step.LeaveAsync();
        StringAssert.Contains(
            _wizard.CallsOf("history finish").Single(), "--outcome=failed --message-key=" + textKey, StringComparison.Ordinal);
        Assert.AreEqual(WizardStepState.Todo, _wizard.Session.Results[3].State);
    }

    [ScreenTestMethod]
    public async Task Missing_programs_block_the_connection()
    {
        Missing("adb");
        _wizard.Session.StartDependencyCheck(4);
        await SelectAsync(Image);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.HasCount(1, _wizard.MissingItems!);
        Assert.AreEqual(UnrootScreen.S002, _step.CurrentScreen);
        Assert.IsEmpty(_wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    [DataRow("init_boot", WizardFixture.Serial, 'a', true)]
    [DataRow("boot", WizardFixture.Serial, 'a', false)]
    [DataRow("init_boot", WizardFixture.Serial, 'b', false)]
    [DataRow("init_boot", "", 'a', false)]
    public async Task Image_of_the_root_step_is_chosen_automatically(string partition, string serial, char hash, bool isChosen)
    {
        _wizard.Session.ConvertedImage = new ConvertedImage(Converted, new string(hash, 64), partition, serial);
        await OpenImageAsync();
        await WizardFixture.WaitForAsync(() => _step.ImageCheck != ImageCheckState.Checking);

        Assert.AreEqual(isChosen, _step.IsImageAutoSelected);
        Assert.AreEqual(isChosen ? ImageCheckState.Ok : ImageCheckState.None, _step.ImageCheck);
        Assert.AreEqual(isChosen ? Converted : null, _step.ImagePath);
    }

    [ScreenTestMethod]
    [DataRow("69.1.A.2.100", null, ImageCheckState.Ok)]
    [DataRow("68.0.A.1.1", null, ImageCheckState.FirmwareWarning)]
    [DataRow(null, "68.0.A.1.1", ImageCheckState.Ok)]
    public async Task Automatic_image_is_compared_by_the_build_of_its_source(
        string? sourceBuild, string? pathBuild, ImageCheckState expected)
    {
        Inspected(pathBuild: pathBuild);
        _wizard.Session.ConvertedImage = new ConvertedImage(Converted, Hash, "init_boot", WizardFixture.Serial, sourceBuild);
        await OpenImageAsync();
        await WizardFixture.WaitForAsync(() => _step.ImageCheck != ImageCheckState.Checking);

        Assert.IsTrue(_step.IsImageAutoSelected);
        Assert.AreEqual(expected, _step.ImageCheck);
    }

    [ScreenTestMethod]
    public async Task Automatic_image_of_another_device_is_dropped()
    {
        _wizard.Session.ConvertedImage = new ConvertedImage(Converted, Hash, "init_boot", "GH78TEST00F6");
        await OpenImageAsync();
        await WizardFixture.WaitForAsync(() => _step.ImageCheck == ImageCheckState.Ok);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(UnrootScreen.S002, _step.CurrentScreen);
        Assert.AreEqual(ImageCheckState.OtherDevice, _step.ImageCheck);
        Assert.IsNull(_step.ImagePath);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.IsEmpty(_wizard.CallsOf("run flash"));
    }

    [ScreenTestMethod]
    [DataRow("adb", "init_boot", "unroot.connect.ok.body", false)]
    [DataRow("fastbootd", null, "unroot.connect.ok.body.fastboot", false)]
    [DataRow("adb", "boot", "unroot.connect.ok.body", true)]
    public async Task Connected_device_may_be_in_fastboot_and_warns_about_the_partition(
        string mode, string? expected, string bodyKey, bool hasCaution)
    {
        Found(mode, expected);
        await ConnectAsync();

        Assert.AreEqual(UnrootScreen.S003, _step.CurrentScreen);
        Assert.AreEqual(Text(bodyKey), _step.Connection.StatusBody);
        Assert.AreEqual(hasCaution, _step.Connection.StatusCaution is not null);
        StringAssert.Contains(_wizard.CallsOf("devices wait").Single(), "--mode=adb,fastbootd", StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    public async Task Fastboot_device_without_a_driver_is_connected()
    {
        Found("fastbootd", state: "no-driver");
        await ConnectAsync();

        Assert.AreEqual(DeviceConnectState.Ok, _step.Connection.State);
        Assert.AreEqual(Text("unroot.connect.ok.body.fastboot"), _step.Connection.StatusBody);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
    }

    /// <summary>연결하는 동안 단계가 바뀌지 않아도 원래 문구로 돌아온다.</summary>
    [ScreenTestMethod]
    public async Task Driver_consent_replaces_the_status_until_the_next_event()
    {
        var driver = new DriverScript(session => session.Result(0, items: FlashItems("done", "done", "done"), historyId: "h1"));
        _wizard.Script("run flash", driver.RunAsync);
        await ConnectAsync();
        CollectionAssert.IsSubsetOf(DriverScript.StatusTexts, _step.RunTexts.ToArray());
        CollectionAssert.DoesNotContain(_step.RunTexts.ToArray(), DriverScript.ConsentText);

        var work = _step.NextCommand.ExecuteAsync(null);
        await driver.ApproveAsync(() => _step.RunText, Text("common.flash.status.wait"));

        Assert.AreEqual(UnrootScreen.S004, _step.CurrentScreen);
        Assert.IsTrue(_step.StopCommand.CanExecute(null));
        driver.Bind();
        await work;
        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow("disconnected", EfsWarningReason.Disconnected)]
    [DataRow("interrupted", EfsWarningReason.Interrupted)]
    public async Task Unfinished_efs_upload_is_warned_about(string reason, EfsWarningReason expected)
    {
        _wizard.Answer("history efs-status", session => session.Result(0, data: new
        {
            record = new { id = "e1", model = "Xperia 1 VI", maskedSerial = "QV71••••A2", startedAt = "2026-11-12T14:32:00+09:00", reason },
        }));
        await ConnectAsync();
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(expected, _wizard.ShownEfsWarning!.Reason);
        Assert.IsNotNull(_wizard.ShownEfsWarning.StartedAt);
        Assert.AreEqual(UnrootScreen.S003, _step.CurrentScreen);
        Assert.IsEmpty(_wizard.CallsOf("efs diag-setting"));

        _wizard.EfsChoice = EfsWarningChoice.GoToEfs;
        await _step.NextCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { 3 }, _wizard.OpenedSteps);

        _wizard.EfsChoice = EfsWarningChoice.Continue;
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Open_diagnostic_port_is_warned_about()
    {
        _wizard.Answer("efs diag-setting", session => session.Result(0, data: new { setting = "on" }));
        await ConnectAsync();
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsWarningReason.DiagSetting, _wizard.ShownEfsWarning!.Reason);
        Assert.AreEqual("QV71••••A2", _wizard.ShownEfsWarning.MaskedSerial);
    }

    [ScreenTestMethod]
    public async Task Unknown_efs_state_is_only_noted()
    {
        _wizard.Answer("history efs-status", session => session.Result(1, "history-unwritable"));
        _wizard.Answer("efs diag-setting", session => session.Result(0, data: new { setting = "unknown" }));
        await FlashAsync();

        Assert.IsNull(_wizard.ShownEfsWarning);
        var flash = _wizard.CallsOf("run flash").Single();
        StringAssert.Contains(flash, "unroot.efscheck.log.unavailable", StringComparison.Ordinal);
        StringAssert.Contains(flash, "unroot.efscheck.log.diagunknown", StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    public async Task Efs_record_that_does_not_answer_is_given_up_without_waiting_for_the_engine()
    {
        ScriptedSession? stuck = null;
        var hadEnded = true;
        _wizard.Script("history efs-status", async session =>
        {
            stuck = session;
            await session.Delay(60);
        });
        _wizard.Answer("efs diag-setting", session =>
        {
            hadEnded = stuck!.WasKilled;
            session.Result(0, data: new { setting = "off" });
        });
        await FlashAsync();

        Assert.IsFalse(hadEnded);
        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        StringAssert.Contains(_wizard.CallsOf("run flash").Single(), "unroot.efscheck.log.unavailable", StringComparison.Ordinal);
        await WizardFixture.WaitForAsync(() => stuck!.WasKilled);
    }

    /// <summary>취소가 닿기 전에 재부팅이 시작됐으면 끝날 때까지 이 화면에 머문다.</summary>
    [ScreenTestMethod]
    public async Task Going_back_too_late_stays_until_the_reboot_ends()
    {
        _wizard.Answer("devices wait", session => session.Result(
            1, "device-other-mode", new { device = WizardFixture.Device("recovery"), otherMode = "recovery" }));
        await ConnectAsync();
        var release = new TaskCompletionSource();
        _wizard.Script("device reboot", async session =>
        {
            session.StepStart("driver", "read", "common.step.wait", new { mode = "Fastboot" });
            await session.ReceiveAsync();
            session.StepStart("reboot", "write", "common.step.reboot.system");
            await release.Task;
            session.Result(4, cancelRequested: true);
        });

        var work = _step.RebootToAndroidCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.RunningKind == EngineTaskKind.Read);
        var screen = _step.CurrentScreen;
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(EngineTaskKind.Write, _step.RunningKind);
        Assert.AreEqual(screen, _step.CurrentScreen);

        release.SetResult();
        await work;
        Assert.AreEqual(UnrootScreen.S003, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Efs_check_is_cancelled_without_asking()
    {
        WaitForever("history efs-status");
        await ConnectAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _wizard.CallsOf("history efs-status").Count == 1);

        await _step.PrevCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(UnrootScreen.S002, _step.CurrentScreen);
        Assert.IsEmpty(_wizard.Asked);
        Assert.IsEmpty(_wizard.CallsOf("run flash"));
    }

    [ScreenTestMethod]
    public async Task Partitions_are_checked_before_flashing()
    {
        var release = new TaskCompletionSource();
        _wizard.Script("boot inspect", async session =>
        {
            session.Action("root-consent");
            await release.Task;
            session.Result(0, data: InspectFields([]));
        });
        await ConnectAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.IsPrechecking);

        Assert.AreEqual(UnrootScreen.S003, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.Ok, _step.Connection.State);
        Assert.AreEqual(EngineTaskKind.Read, _step.RunningKind);
        Assert.AreEqual(Text("efs.root.cancel"), _step.Primary?.Text);
        Assert.IsFalse(_step.Primary!.IsAccent);
        Assert.IsFalse(_step.CancelCheckCommand.CanExecute(null));
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.IsEmpty(_wizard.CallsOf("run flash"));

        release.SetResult();
        await work;
        Assert.IsFalse(_step.IsPrechecking);
        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        Assert.EndsWith($"--serial={WizardFixture.Serial}", _wizard.CallsOf("boot inspect").Single());
        Assert.DoesNotContain("--note", _wizard.CallsOf("run flash").Single());
    }

    [ScreenTestMethod]
    public async Task Cancelled_partition_check_does_not_flash_and_is_asked_again()
    {
        WaitForever("boot inspect");
        var declined = 0;
        _step.NextDeclined += () => declined++;
        await ConnectAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.IsPrechecking);
        await _step.CancelPrecheckCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(UnrootScreen.S003, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.Ok, _step.Connection.State);
        Assert.AreEqual(Text("common.button.next"), _step.Primary?.Text);
        Assert.AreEqual(1, declined);
        Assert.IsEmpty(_wizard.Asked);
        Assert.IsEmpty(_wizard.CallsOf("run flash"));

        Partitions();
        await _step.NextCommand.ExecuteAsync(null);
        Assert.HasCount(2, _wizard.CallsOf("boot inspect"));
        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
    }

    /// <summary>이동할지 묻는 동안 확인이 끝나도 답을 듣기 전에는 플래싱하지 않는다.</summary>
    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Partition_check_that_ends_while_asking_waits_for_the_answer(bool leaves)
    {
        var release = new TaskCompletionSource();
        var answer = new TaskCompletionSource<bool>();
        _wizard.Script("boot inspect", async session =>
        {
            await release.Task;
            session.Result(0, data: InspectFields([]));
        });
        _wizard.Confirm = () => answer.Task;
        await ConnectAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.IsPrechecking);
        var move = _step.PrevCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new object[] { LeaveTarget.Previous }, _wizard.Asked);

        release.SetResult();
        await Task.Delay(200);
        Assert.IsTrue(_step.IsPrechecking);
        Assert.IsEmpty(_wizard.CallsOf("run flash"));

        answer.SetResult(leaves);
        await move;
        await work;
        Assert.AreEqual(leaves ? UnrootScreen.S002 : UnrootScreen.S005, _step.CurrentScreen);
        Assert.HasCount(leaves ? 0 : 1, _wizard.CallsOf("run flash"));
    }

    [ScreenTestMethod]
    [DataRow("root-denied")]
    [DataRow("timeout")]
    [DataRow("engine-exit")]
    public async Task Failed_partition_check_is_noted_and_does_not_block(string reason)
    {
        _wizard.Answer("boot inspect", session => session.Result(1, reason));
        await FlashAsync();

        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        Assert.Contains("--note=" + PartitionsUnknown, _wizard.CallsOf("run flash").Single());
        Assert.IsEmpty(_wizard.ShownOthers);
    }

    /// <summary>루트를 거부해도 빌드 번호와 보안 패치 날짜는 받는다.</summary>
    [ScreenTestMethod]
    public async Task Firmware_is_compared_even_when_root_is_denied()
    {
        _wizard.Answer("devices info", session => session.Result(1, "device-not-found"));
        _wizard.Answer("boot inspect", session => session.Result(1, "root-denied", new
        {
            partitions = Array.Empty<object>(), build = "69.1.A.2.100", securityPatch = "2026-12-01", denial = "denied",
        }));
        await OpenImageAsync(waitForDevice: false);
        await _step.SelectFileCommand.ExecuteAsync(Image);
        Assert.AreEqual(ImageCheckState.Unverified, _step.ImageCheck);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(UnrootScreen.S002, _step.CurrentScreen);
        await WizardFixture.WaitForAsync(() => _wizard.CallsOf("devices info").Count == 2);
        Assert.AreEqual(ImageCheckState.FirmwareWarning, _step.ImageCheck);
        Assert.IsTrue(_step.IsFirmwareKnown);
        _step.IsConsentChecked = true;
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);

        // 끝나지 않은 확인이라 다시 부른다.
        Assert.HasCount(2, _wizard.CallsOf("boot inspect"));
        Assert.Contains(PartitionsUnknown, _wizard.CallsOf("run flash").Single());
    }

    /// <summary>보안 패치 날짜가 같아도 순정 해시가 다르면 다른 펌웨어다.</summary>
    [ScreenTestMethod]
    public async Task Different_digest_goes_back_for_an_agreement_without_repeating_the_efs_warning()
    {
        Partitions(expected: new string('e', 64));
        _wizard.Answer("efs diag-setting", session => session.Result(0, data: new { setting = "on" }));
        _wizard.EfsChoice = EfsWarningChoice.Continue;
        await ConnectAsync();
        Assert.IsNull(_step.ConsentText);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(UnrootScreen.S002, _step.CurrentScreen);
        Assert.AreEqual(ImageCheckState.FirmwareWarning, _step.ImageCheck);
        Assert.AreEqual(Text("unroot.image.check.otherfirmware"), _step.ImageCheckText);
        Assert.IsNotNull(_step.ConsentText);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.IsEmpty(_wizard.CallsOf("run flash"));

        _step.IsConsentChecked = true;
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        Assert.AreEqual(1, _wizard.EfsWarnings);
        Assert.HasCount(1, _wizard.CallsOf("boot inspect"));
    }

    [ScreenTestMethod]
    public async Task Same_digest_is_the_same_firmware_whatever_the_folder_says()
    {
        Inspected(pathBuild: "68.0.A.1.1", digest: Digest.ToUpperInvariant());
        await SelectAsync(Image);
        Assert.AreEqual(ImageCheckState.FirmwareWarning, _step.ImageCheck);
        _step.IsConsentChecked = true;
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        Assert.AreEqual(ImageCheckState.Ok, _step.ImageCheck);
    }

    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Other_partitions_that_are_not_stock_are_confirmed(bool hasUnknown)
    {
        Partitions(["boot", "vendor_boot", "init_boot"], unknown: hasUnknown ? ["dtbo"] : []);
        var declined = 0;
        _step.NextDeclined += () => declined++;
        await FlashAsync();

        Assert.AreEqual("init_boot: boot,vendor_boot", _wizard.ShownOthers.Single());
        Assert.AreEqual(UnrootScreen.S003, _step.CurrentScreen);
        Assert.AreEqual(1, declined);
        Assert.AreEqual(WizardStepState.Todo, _wizard.Session.Results[3].State);
        Assert.IsEmpty(_wizard.CallsOf("run flash"));

        // 결과는 이어 쓰고 대화상자만 다시 띄운다.
        _wizard.AcceptsOthers = true;
        Flashed(1, "device-not-found", "skipped", "skipped", "skipped");
        await _step.NextCommand.ExecuteAsync(null);
        Assert.HasCount(1, _wizard.CallsOf("boot inspect"));
        Assert.HasCount(2, _wizard.ShownOthers);
        Assert.AreEqual(UnrootScreen.S006, _step.CurrentScreen);
        Assert.Contains("--note=" + OthersAccepted, _wizard.CallsOf("run flash")[0]);
        Assert.AreEqual(hasUnknown, _wizard.CallsOf("run flash")[0].Contains(PartitionsUnknown, StringComparison.Ordinal));

        // 이어지는 시도에도 확인한 것을 남긴다.
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.Contains("--note=" + OthersAccepted, _wizard.CallsOf("run flash")[1]);
        await _step.PrevCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);
        Assert.HasCount(2, _wizard.ShownOthers);
        Assert.Contains("--note=" + OthersAccepted, _wizard.CallsOf("run flash")[2]);
    }

    [ScreenTestMethod]
    public async Task Other_partitions_are_confirmed_again_for_another_partition()
    {
        Partitions(["boot", "init_boot"]);
        _wizard.AcceptsOthers = true;
        Flashed(1, "device-not-found", "skipped", "skipped", "skipped");
        await FlashAsync();
        await _step.PrevCommand.ExecuteAsync(null);
        await _step.PrevCommand.ExecuteAsync(null);
        _step.SelectedPartition = "boot";
        await _step.NextCommand.ExecuteAsync(null);
        await _step.SelectFileCommand.ExecuteAsync(@"C:\Firmware\boot_X-FLASH-ALL.img");
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { "init_boot: boot", "boot: init_boot" }, _wizard.ShownOthers);
        Assert.HasCount(1, _wizard.CallsOf("boot inspect"));
    }

    [ScreenTestMethod]
    public async Task Only_unknown_partitions_are_noted_without_asking()
    {
        Partitions(["init_boot"], unknown: ["vendor_boot"]);
        await FlashAsync();

        Assert.IsEmpty(_wizard.ShownOthers);
        Assert.Contains("--note=" + PartitionsUnknown, _wizard.CallsOf("run flash").Single());
    }

    [ScreenTestMethod]
    public async Task Fastboot_device_is_not_inspected()
    {
        Found("fastbootd");
        await FlashAsync();

        Assert.IsEmpty(_wizard.CallsOf("boot inspect"));
        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        Assert.Contains(PartitionsUnknown, _wizard.CallsOf("run flash").Single());
    }

    [ScreenTestMethod]
    public async Task Fastboot_device_reuses_the_finished_check()
    {
        Partitions(["vendor_boot"]);
        await FlashAsync();
        Assert.HasCount(1, _wizard.ShownOthers);
        await _step.PrevCommand.ExecuteAsync(null);
        Found("fastbootd");
        await _step.NextCommand.ExecuteAsync(null);
        _wizard.AcceptsOthers = true;
        await _step.NextCommand.ExecuteAsync(null);

        Assert.HasCount(2, _wizard.ShownOthers);
        Assert.HasCount(1, _wizard.CallsOf("boot inspect"));
        Assert.DoesNotContain(PartitionsUnknown, _wizard.CallsOf("run flash").Single());
    }

    [ScreenTestMethod]
    [DataRow("stock", "unroot.verify.stock", StatusLineKind.Done)]
    [DataRow("unknown", "unroot.verify.unknown", StatusLineKind.Waiting)]
    [DataRow(null, "unroot.verify.unknown", StatusLineKind.Waiting)]
    public async Task Restarted_device_is_checked_without_holding_the_screen(string? state, string key, StatusLineKind kind)
    {
        var release = new TaskCompletionSource();
        _wizard.Script("boot check", async session =>
        {
            await release.Task;
            session.Result(state is null ? 1 : 0, state is null ? "command-failed" : null, new { state });
        });
        await FlashAsync();

        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        Assert.IsTrue(_step.ShowsRunNotice);
        Assert.AreEqual(Text("unroot.verify.wait"), _step.RunNoticeText);
        Assert.AreEqual(StatusLineKind.Running, _step.RunNoticeKind);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
        Assert.AreEqual(EngineTaskKind.None, _step.RunningKind);
        Assert.EndsWith($"--serial={WizardFixture.Serial} --wait=180", _wizard.CallsOf("boot check").Single());

        release.SetResult();
        await WizardFixture.WaitForAsync(() => _step.RunNoticeKind != StatusLineKind.Running);
        Assert.AreEqual(Text(key), _step.RunNoticeText);
        Assert.AreEqual(kind, _step.RunNoticeKind);
        Assert.AreEqual(Text("unroot.done.body"), _step.RunText);
        Assert.AreEqual(WizardStepState.Done, _wizard.Session.Results[3].State);
    }

    [ScreenTestMethod]
    public async Task Device_that_is_still_not_stock_fails_the_step()
    {
        Booted("modified");
        await FlashAsync();
        await WizardFixture.WaitForAsync(() => _step.RunStatusKind == StatusLineKind.Warning);

        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        Assert.AreEqual(Text("unroot.verify.modified"), _step.RunText);
        Assert.IsNull(_step.RunNoticeText);
        Assert.IsTrue(_step.ShowsRunNotice);
        Assert.AreEqual(WizardStepState.Failed, _wizard.Session.Results[3].State);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));

        // 다시 들어와 건너뛰어도 실패로 남는다.
        await _step.LeaveAsync();
        _step = Create();
        await _step.SkipCommand.ExecuteAsync(null);
        Assert.AreEqual(WizardStepState.Failed, _wizard.Session.Results[3].State);
    }

    [ScreenTestMethod]
    public async Task Leaving_during_the_boot_check_cancels_it_without_asking()
    {
        WaitForever("boot check");
        await FlashAsync();
        await _step.NextCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { 5 }, _wizard.OpenedSteps);
        Assert.IsEmpty(_wizard.Asked);
        Assert.AreEqual(WizardStepState.Done, _wizard.Session.Results[3].State);
        Assert.AreEqual(StatusLineKind.Running, _step.RunNoticeKind);
    }

    [ScreenTestMethod]
    public async Task Flashing_both_slots_finishes_the_step()
    {
        await FlashAsync();

        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Done, _step.RunStatusKind);
        Assert.AreEqual(Text("unroot.done.body"), _step.RunText);
        Assert.AreEqual(WizardStepState.Done, _wizard.Session.Results[3].State);
        Assert.EndsWith(
            $"--serial={WizardFixture.Serial} --partition=init_boot --slots=a,b --file={Image} --expect-sha256={Hash}"
                + " --reboot-first --reboot-after --yes",
            _wizard.CallsOf("run flash").Single());

        await _step.NextCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { 5 }, _wizard.OpenedSteps);
    }

    [ScreenTestMethod]
    [DataRow(4, null, "skipped", "unroot.done.stopped")]
    [DataRow(2, "command-failed", "failed", "unroot.done.rebootfailed")]
    public async Task Finished_device_that_did_not_restart_is_noted(int exit, string? reason, string reboot, string key)
    {
        Flashed(exit, reason, "done", "done", reboot);
        await FlashAsync();

        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
        Assert.AreEqual(Text(key), _step.RunNoticeText);
        Assert.AreEqual(StatusLineKind.Warning, _step.RunNoticeKind);
        Assert.AreEqual(WizardStepState.Done, _wizard.Session.Results[3].State);
        Assert.IsEmpty(_wizard.CallsOf("boot check"));
    }

    [ScreenTestMethod]
    [DataRow("command-failed", "failed", "skipped", "common.flash.failed.body", false)]
    [DataRow("command-failed", "done", "failed", "common.flash.partial.body", false, StatusLineKind.Warning)]
    [DataRow("timeout", "done", "unknown", "common.run.timeout.body", true)]
    [DataRow("device-lost", "unknown", "skipped", "common.run.devicelost.body", true)]
    [DataRow("engine-exit", "done", "skipped", "common.run.engine.body", true, StatusLineKind.Warning)]
    [DataRow("device-not-found", "skipped", "skipped", "unroot.flash.nofastboot.body", false)]
    [DataRow("uac", "skipped", "skipped", "common.run.uac.body", false)]
    [DataRow("driver-failed", "skipped", "skipped", "common.run.driver.body", false)]
    [DataRow("driver-missing", "skipped", "skipped", "common.run.driver.body", false)]
    [DataRow("partition-check", "skipped", "skipped", "common.flash.error.partition", false)]
    [DataRow("history-unwritable", "skipped", "skipped", "common.run.history.body", false)]
    [DataRow("tool-missing", "skipped", "skipped", "common.run.toolmissing.body", false)]
    public async Task Failed_flash_explains_the_reason(
        string reason, string a, string b, string bodyKey, bool isUnsure, StatusLineKind kind = StatusLineKind.Failed)
    {
        Flashed(1, reason, a, b, "skipped");
        await FlashAsync();

        Assert.AreEqual(UnrootScreen.S006, _step.CurrentScreen);
        Assert.AreEqual(kind, _step.RunStatusKind);
        Assert.AreEqual(Text(bodyKey), _step.RunText);
        Assert.AreEqual(isUnsure ? Text("common.flash.incomplete.body") : null, _step.RunAddedText);
        Assert.AreEqual(
            a is "done" or "unknown", _wizard.Session.UnfinishedFlashSerials.Contains(WizardFixture.Serial));
    }

    [ScreenTestMethod]
    public async Task Failed_fastboot_reboot_has_its_own_text()
    {
        _wizard.Answer("run flash", session => session.Result(
            1, "command-failed", items: new[] { WizardFixture.Item(RebootFastboot, "failed") }));
        await FlashAsync();

        Assert.AreEqual(Text("unroot.flash.rebootfailed.body"), _step.RunText);
    }

    [ScreenTestMethod]
    public async Task Stopping_after_one_slot_warns_and_retry_skips_the_efs_check()
    {
        Flashed(4, null, "done", "skipped", "skipped");
        await FlashAsync();

        Assert.AreEqual(UnrootScreen.S006, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Warning, _step.RunStatusKind);

        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(UnrootScreen.S002, _step.CurrentScreen);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.HasCount(1, _wizard.CallsOf("history efs-status"));
        Assert.HasCount(2, _wizard.CallsOf("run flash"));
    }

    [ScreenTestMethod]
    [DataRow("done", true)]
    [DataRow("skipped", false)]
    public async Task Stopping_before_writing_checks_the_connection_again(string reboot, bool isReconnecting)
    {
        _wizard.Answer("run flash", session => session.Result(4, items: new[] { WizardFixture.Item(RebootFastboot, reboot) }));
        await FlashAsync();

        Assert.AreEqual(UnrootScreen.S003, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.Ok, _step.Connection.State);
        Assert.HasCount(2, _wizard.CallsOf("devices wait"));
        Assert.AreEqual(isReconnecting, _wizard.CallsOf("devices wait")[1].Contains("--reconnect", StringComparison.Ordinal));
    }

    [ScreenTestMethod]
    [DataRow("serial", UnrootScreen.S003, DeviceConnectState.Failed, 1)]
    [DataRow("mode", UnrootScreen.S003, DeviceConnectState.Ok, 2)]
    [DataRow("file", UnrootScreen.S002, DeviceConnectState.Ok, 1)]
    public async Task Mismatch_before_writing_goes_back(string mismatch, UnrootScreen screen, DeviceConnectState state, int checks)
    {
        _wizard.Answer("run flash", session => session.Result(1, "recheck", new { mismatch }));
        await FlashAsync();

        Assert.AreEqual(screen, _step.CurrentScreen);
        Assert.AreEqual(state, _step.Connection.State);
        Assert.HasCount(checks, _wizard.CallsOf("devices wait"));
        Assert.AreEqual(mismatch == "file" ? ImageCheckState.Changed : ImageCheckState.Ok, _step.ImageCheck);
        Assert.AreEqual(mismatch != "file" && state == DeviceConnectState.Ok, _step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Status_follows_the_steps_and_restarting_cannot_be_stopped()
    {
        var release = new SemaphoreSlim(0);
        _wizard.Script("run flash", async session =>
        {
            session.StepStart("r", "write", RebootFastboot);
            await release.WaitAsync();
            session.StepEnd("r", "write", nameKey: RebootFastboot);
            session.StepStart("w", "read", "common.step.wait");
            await release.WaitAsync();
            session.StepStart("a", "write", FlashKey, new { partition = "init_boot_a" });
            await release.WaitAsync();
            session.StepEnd("a", "write", nameKey: FlashKey);
            session.StepStart("s", "write", RebootSystem);
            await release.WaitAsync();
            session.Result(0, items: FlashItems("done", "done", "done"));
        });
        await ConnectAsync();
        var work = _step.NextCommand.ExecuteAsync(null);

        await WizardFixture.WaitForAsync(() => _step.CurrentScreen == UnrootScreen.S004);
        Assert.AreEqual(Text("unroot.flash.status.reboot"), _step.RunText);
        Assert.IsTrue(_step.StopCommand.CanExecute(null));
        release.Release();
        await WizardFixture.WaitForAsync(() => _step.RunText == Text("common.flash.status.wait"));
        release.Release();
        await WizardFixture.WaitForAsync(() => _step.RunText.Contains("init_boot", StringComparison.Ordinal));
        release.Release();
        await WizardFixture.WaitForAsync(() => _step.RunText == Text("common.flash.status.rebooting"));
        Assert.IsNull(_step.StopKind);
        Assert.IsFalse(_step.StopCommand.CanExecute(null));
        release.Release();
        await work;
        Assert.AreEqual(UnrootScreen.S005, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow("done", "failed", "partial")]
    [DataRow("failed", "skipped", "failed")]
    public async Task Leaving_after_writing_fails_the_step(string a, string b, string outcome)
    {
        _wizard.Script("run flash", session =>
        {
            session.StepStart("a", "write", FlashKey, historyId: "h1");
            session.StepEnd("a", "write", a, FlashKey);
            session.Result(1, "command-failed", items: FlashItems(a, b, "skipped"), historyId: "h1");
            return Task.CompletedTask;
        });
        await FlashAsync();
        await _step.LeaveAsync();

        Assert.AreEqual(WizardStepState.Failed, _wizard.Session.Results[3].State);
        StringAssert.Contains(_wizard.CallsOf("history finish").Single(), "--outcome=" + outcome, StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    [DataRow("done", "failed", WizardStepState.Failed)]
    [DataRow("unknown", "skipped", WizardStepState.Failed)]
    [DataRow("failed", "skipped", WizardStepState.Skipped)]
    public async Task Skipping_after_changing_a_slot_stays_failed(string a, string b, WizardStepState expected)
    {
        _wizard.Script("run flash", session =>
        {
            session.StepStart("a", "write", FlashKey, historyId: "h1");
            session.Result(1, "command-failed", items: FlashItems(a, b, "skipped"), historyId: "h1");
            return Task.CompletedTask;
        });
        await FlashAsync();
        await _step.LeaveAsync();
        _step = Create();
        await _step.SkipCommand.ExecuteAsync(null);

        // 5단계는 아무것도 기록하지 않았으므로 건너뜀이다.
        Assert.AreEqual(expected, _wizard.Session.Results[3].State);
        Assert.AreEqual(WizardStepState.Skipped, _wizard.Session.Results[4].State);
        Assert.AreEqual("done.result.skipped.keepunlock", _wizard.Session.Results[4].DetailKey);
    }

    [ScreenTestMethod]
    public async Task Skipping_keeps_a_lock_that_failed()
    {
        var lockStep = new LockStepPageViewModel(_wizard.Context) { Host = _wizard, IsConsentChecked = true };
        _wizard.Answer("boot check", session => session.Result(0, data: new { state = "stock" }));
        _wizard.Answer("device reboot", session => session.Result(0));
        _wizard.Answer("run lock", session =>
        {
            session.StepStart("lock", "write", "common.step.lock");
            session.Result(1, "command-failed");
        });
        Found("adb");
        await lockStep.NextCommand.ExecuteAsync(null);
        await lockStep.NextCommand.ExecuteAsync(null);
        await lockStep.NextCommand.ExecuteAsync(null);
        await lockStep.LeaveAsync();
        Assert.AreEqual(WizardStepState.Failed, _wizard.Session.Results[4].State);

        await _step.SkipCommand.ExecuteAsync(null);

        Assert.AreEqual(WizardStepState.Skipped, _wizard.Session.Results[3].State);
        Assert.AreEqual(WizardStepState.Failed, _wizard.Session.Results[4].State);
    }

    private static object[] FlashItems(string a, string b, string reboot) =>
    [
        WizardFixture.Item(RebootFastboot, "done"),
        new { id = "a", nameKey = FlashKey, args = new { partition = "init_boot_a" }, status = a },
        new { id = "b", nameKey = FlashKey, args = new { partition = "init_boot_b" }, status = b },
        WizardFixture.Item(RebootSystem, reboot),
    ];

    /// <summary><c>boot inspect</c>의 값. 적지 않은 파티션은 순정이다.</summary>
    private static object InspectFields(string[] modified, string[]? unknown = null, string? expected = null) => new
    {
        partitions = new[] { "boot", "vendor_boot", "init_boot", "dtbo" }.Select(name => new
        {
            partition = name,
            state = modified.Contains(name) ? "modified" : unknown?.Contains(name) == true ? "unknown" : "stock",
            expected = expected ?? Digest,
        }).ToArray(),
        build = "69.1.A.2.100",
        securityPatch = "2026-09-01",
        slot = "a",
        referenceSaved = true,
        denial = (string?)null,
    };

    private UnrootStepPageViewModel Create() => new(_wizard.Context) { Host = _wizard };

    private string Text(string key) =>
        _wizard.Strings.Format(new Message(key, new Dictionary<string, object> { ["partition"] = "init_boot" }));

    private void Found(string mode, string? expected = null, string state = "device") => _wizard.Answer("devices wait", session => session.Result(0, data: new
    {
        device = new { serial = WizardFixture.Serial, maskedSerial = "QV71••••A2", mode, state, expectedPartition = expected },
    }));

    private void Inspected(
        bool isBootImage = true, bool? magisk = false, string? securityPatch = "2026-09", string? pathBuild = null,
        bool? hasKernel = null, bool? hashMatch = true, bool? signed = true, string? digest = null) =>
        _wizard.Answer("image inspect", session => session.Result(0, data: new
        {
            isBootImage,
            hasKernel,
            magisk,
            avbHashMatch = hashMatch,
            avbSigned = signed,
            avbDigest = digest ?? Digest,
            securityPatch,
            pathBuild,
            bytes = 8388608,
            sha256 = Hash,
        }));

    private void Partitions(string[]? modified = null, string[]? unknown = null, string? expected = null) =>
        _wizard.Answer("boot inspect", session => session.Result(0, data: InspectFields(modified ?? [], unknown, expected)));

    private void Booted(string state) => _wizard.Answer("boot check", session => session.Result(0, data: new { state }));

    private void Flashed(int exit, string? reason, string a, string b, string reboot) =>
        _wizard.Answer("run flash", session => session.Result(exit, reason, items: FlashItems(a, b, reboot), historyId: "h1"));

    private void Missing(string id) => _wizard.Answer("dependencies check", session => session.Result(
        0, items: new[] { new { id, nameKey = $"deps.item.{id}.name", state = "missing", required = true } }));

    private void WaitForever(string command) => _wizard.Script(command, async session =>
    {
        while (!(await session.ReceiveAsync()).Contains("cancel", StringComparison.Ordinal))
        {
        }

        session.Result(4, cancelRequested: true);
    });

    private async Task OpenImageAsync(bool waitForDevice = true, string partition = "init_boot")
    {
        await _step.NextCommand.ExecuteAsync(null);
        _step.SelectedPartition = partition;
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(UnrootScreen.S002, _step.CurrentScreen);
        if (waitForDevice)
        {
            await WizardFixture.WaitForAsync(() => _step.IsFirmwareKnown);
        }
    }

    private async Task SelectAsync(string path)
    {
        await OpenImageAsync();
        await _step.SelectFileCommand.ExecuteAsync(path);
    }

    private async Task ConnectAsync()
    {
        await SelectAsync(Image);
        await _step.NextCommand.ExecuteAsync(null);
    }

    private async Task FlashAsync()
    {
        await ConnectAsync();
        await _step.NextCommand.ExecuteAsync(null);
    }
}
