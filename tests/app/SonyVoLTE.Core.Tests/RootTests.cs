using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>2단계 루팅. 파일은 만들지 않고 경로만 쓴다.</summary>
[TestClass]
public class RootTests
{
    private const string Sin = @"D:\Firmware\init_boot_X-FLASH-ALL-C93B.sin";
    private const string Image = @"D:\SonyVoLTE\data\work\init_boot_X-FLASH-ALL-C93B.img";
    private const string Patched = @"D:\Firmware\magisk_patched-30700_ab12C.img";
    private const string PatchedName = "magisk_patched-30700_ab12C.img";
    private const string StockSha = "aaaa";
    private const string PatchedSha = "bbbb";
    private const string FlashKey = FlashSlots.StepKey;
    private const string RebootKey = "common.step.reboot.system";
    private const string WaitArguments = "devices wait --events --mode=adb --fail-on-other-mode --timeout=60";

    private WizardFixture _wizard = null!;
    private RootStepPageViewModel _step = null!;

    [TestInitialize]
    public void Prepare()
    {
        _wizard = new WizardFixture();
        Found("init_boot");
        Dependencies("30.7", @"D:\SonyVoLTE\util\Magisk.apk");
        _wizard.Answer("firmware convert-sin", session => session.Result(
            0, data: new { path = Image, sha256 = StockSha, pathBuild = "69.1.A.2.78" }, historyId: "h1"));
        _wizard.Answer("files push", session => session.Result(0, historyId: "h1"));
        _wizard.Answer("apk install", session => session.Result(0, historyId: "h1"));
        _wizard.Answer("device reboot", session => session.Result(
            0, historyId: session.Arguments.Contains("--history=none") ? null : "h1"));
        Inspect(isBootImage: true, PatchedSha);
        Flash(0, null, "done", "done", "done");
        _step = new RootStepPageViewModel(_wizard.Context) { Host = _wizard };
    }

    [TestCleanup]
    public void Clean() => _wizard.Dispose();

    [ScreenTestMethod]
    public async Task Skipping_the_introduction_skips_the_step()
    {
        Assert.AreEqual("V03-03-004", _step.ScreenId);
        Assert.AreEqual(Text("common.button.skip"), _step.Secondary?.Text);
        await _step.SkipCommand.ExecuteAsync(null);

        Assert.AreEqual(WizardStepState.Skipped, Result.State);
        CollectionAssert.AreEqual(new[] { 3 }, _wizard.OpenedSteps);
    }

    [ScreenTestMethod]
    public async Task Partition_has_no_default_and_changing_it_clears_the_files()
    {
        await NextAsync(RootScreen.S005);
        Assert.IsNull(_step.SelectedPartition);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));

        _step.SelectedPartition = BootPartition.InitBoot;
        await NextAsync(RootScreen.S006);
        Assert.AreEqual("init_boot", _wizard.Session.LastPartition);
        _step.SetSinFileCommand.Execute(Sin);
        await NextAsync(RootScreen.S008);
        await BackAsync(RootScreen.S005);
        Assert.AreEqual(Sin, _step.SinPath);

        // 같은 파티션으로 다시 가면 파일은 그대로 두고 변환만 다시 한다.
        await NextAsync(RootScreen.S006);
        Assert.AreEqual(Sin, _step.SinPath);
        Assert.IsNull(_step.ConvertedImage);
        Assert.IsNotNull(_wizard.Session.ConvertedImage);

        await BackAsync(RootScreen.S005);
        _step.SelectedPartition = BootPartition.Boot;
        Assert.IsNull(_step.SinPath);
        Assert.AreEqual("init_boot", _wizard.Session.LastPartition);
        await NextAsync(RootScreen.S006);
        Assert.AreEqual("boot", _wizard.Session.LastPartition);
    }

    [ScreenTestMethod]
    [DataRow(BootPartition.InitBoot, Sin, null)]
    [DataRow(BootPartition.InitBoot, @"D:\INIT_BOOT_A.SIN", null)]
    [DataRow(BootPartition.InitBoot, @"D:\init_boot.img", "root.convert.check.type")]
    [DataRow(BootPartition.InitBoot, @"D:\boot_A.sin", "root.convert.check.partition")]
    [DataRow(BootPartition.Boot, @"D:\boot_A.sin", null)]
    [DataRow(BootPartition.Boot, Sin, "root.convert.check.partition")]
    [DataRow(BootPartition.InitBoot, @"D:\init_boot_missing.sin", "root.convert.check.missing")]
    public async Task Sin_file_must_match_the_partition(BootPartition partition, string path, string? error)
    {
        await OpenConvertAsync(partition);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        _step.SetSinFileCommand.Execute(path);

        Assert.AreEqual(path, _step.SinPath);
        Assert.AreEqual(error is null ? FileCheckState.None : FileCheckState.Error, _step.SinCheck);
        Assert.AreEqual(error is null ? null : Format(error, ("partition", _step.Partition)), _step.SinCheckText);
        Assert.AreEqual(error is null, _step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Converted_image_is_kept_for_unrooting()
    {
        await ConvertAsync();

        Assert.AreEqual(RootScreen.S008, _step.CurrentScreen);
        Assert.AreEqual(StatusCardKind.Done, _step.Card?.Kind);
        Assert.AreEqual(Format("root.convert.done.body", ("path", Image)), _step.Card?.Body);
        var call = _wizard.CallsOf("firmware convert-sin").Single();
        StringAssert.Contains(call, "--task=root --source=wizard --history=new", StringComparison.Ordinal);
        Assert.EndsWith($@"--input={Sin} --output=data\work --overwrite", call);
        Assert.AreEqual(new ConvertedImage(Image, StockSha, "init_boot", string.Empty, "69.1.A.2.78"), _wizard.Session.ConvertedImage);

        await ConnectAsync();
        Assert.AreEqual(WizardFixture.Serial, _wizard.Session.ConvertedImage?.Serial);
        Assert.AreEqual((WizardFixture.Serial, "69.1.A.2.78"), _wizard.Session.RootedBuild);
    }

    [ScreenTestMethod]
    [DataRow("save-failed", "root.convert.failed.copy")]
    [DataRow("command-failed", "root.convert.failed.unsin")]
    [DataRow("locked", "common.run.locked.body")]
    [DataRow("history-unwritable", "common.run.history.body")]
    [DataRow("engine-exit", "common.run.engine.body")]
    public async Task Failed_conversion_can_be_retried(string reason, string bodyKey)
    {
        _wizard.Answer("firmware convert-sin", session => session.Result(1, reason));
        await ConvertAsync();

        Assert.AreEqual(RootScreen.S024, _step.CurrentScreen);
        Assert.AreEqual(StatusCardKind.Failed, _step.Card?.Kind);
        Assert.AreEqual(Format(bodyKey, ("partition", "init_boot")), _step.Card?.Body);
        Assert.IsNull(_wizard.Session.ConvertedImage);

        _wizard.Answer("firmware convert-sin", session => session.Result(0, data: new { path = Image, sha256 = StockSha }));
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S008, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Leaving_a_failed_conversion_records_the_card_title()
    {
        _wizard.Answer("firmware convert-sin", session => session.Result(1, "command-failed", historyId: "h1"));
        await ConvertAsync();
        Assert.AreEqual(RootScreen.S024, _step.CurrentScreen);

        await _step.LeaveAsync();
        Assert.EndsWith(
            "h1 --outcome=failed --message-key=root.convert.failed.title", _wizard.CallsOf("history finish").Single());
    }

    [ScreenTestMethod]
    public async Task Going_back_during_conversion_discards_the_result()
    {
        // 취소를 받은 뒤에도 변환이 끝까지 간 경우다.
        _wizard.Script("firmware convert-sin", async session =>
        {
            await session.ReceiveAsync();
            session.Result(0, data: new { path = Image, sha256 = StockSha });
        });
        await OpenConvertAsync();
        _step.SetSinFileCommand.Execute(Sin);
        var work = _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S007, _step.CurrentScreen);
        Assert.IsFalse(_step.IsFileEditable);
        Assert.IsFalse(_step.SkipCommand.CanExecute(null));
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.AreEqual(StatusCardKind.Running, _step.Card?.Kind);

        // 묻는 동안 '이전'을 다시 눌러도 한 번 더 묻지 않는다.
        var answer = new TaskCompletionSource<bool>();
        _wizard.Confirm = () => answer.Task;
        var back = BackAsync(RootScreen.S007);
        Assert.IsFalse(_step.PreviousCommand.CanExecute(null));
        answer.SetResult(false);
        await back;
        Assert.IsTrue(_step.PreviousCommand.CanExecute(null));
        _wizard.Confirm = () => Task.FromResult(true);
        await BackAsync(RootScreen.S005);
        await work;

        Assert.AreEqual(RootScreen.S005, _step.CurrentScreen);
        Assert.IsNull(_wizard.Session.ConvertedImage);
        CollectionAssert.AreEqual(new object[] { LeaveTarget.Previous, LeaveTarget.Previous }, _wizard.Asked);
    }

    [ScreenTestMethod]
    [DataRow(false, RootScreen.S006)]
    [DataRow(true, RootScreen.S016)]
    public async Task Missing_programs_are_told_before_the_first_work(bool isSkipped, RootScreen expected)
    {
        MissingFastboot();
        _wizard.Session.StartDependencyCheck(2);
        await OpenConvertAsync();
        if (isSkipped)
        {
            await SkipToPatchedAsync();
        }
        else
        {
            _step.SetSinFileCommand.Execute(Sin);
        }

        _wizard.GoesToDependencies = true;
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(expected, _step.CurrentScreen);
        Assert.HasCount(1, _wizard.MissingItems!);
        Assert.AreEqual(isSkipped ? Patched : Sin, isSkipped ? _step.PatchedPath : _step.SinPath);
        Assert.AreEqual((AppPage.Dependencies, (object)new WizardReturnTarget(2, _step.ScreenId)), _wizard.Opened.Single());
        Assert.IsEmpty(_wizard.CallsOf("firmware convert-sin"));
        Assert.IsEmpty(_wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Missing_files_return_to_the_selection()
    {
        await ConvertAsync();
        _wizard.IsReadable = path => path != Image;
        await NextAsync(RootScreen.S006);
        Assert.AreEqual(Text("root.convert.check.missing"), _step.SinCheckText);

        // 다시 고르면 처음부터 변환한다.
        _step.SetSinFileCommand.Execute(Sin);
        _wizard.Answer("firmware convert-sin", session => session.Result(1, "command-failed"));
        await NextAsync(RootScreen.S024);
        _wizard.IsReadable = _ => false;
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S006, _step.CurrentScreen);
        Assert.AreEqual(Text("root.convert.check.missing"), _step.SinCheckText);
        Assert.HasCount(2, _wizard.CallsOf("firmware convert-sin"));
    }

    [ScreenTestMethod]
    [DataRow("init_boot", false)]
    [DataRow("boot", true)]
    [DataRow(null, false)]
    public async Task Unusual_partition_is_a_caution_only(string? expectedPartition, bool hasCaution)
    {
        Found(expectedPartition);
        await ConvertAsync();
        await ConnectAsync();

        Assert.AreEqual(RootScreen.S011, _step.CurrentScreen);
        Assert.AreEqual(Text("root.connect.ok.body"), _step.Connection.StatusBody);
        Assert.AreEqual(
            hasCaution ? Format("common.partition.mismatch.body", ("partition", "boot")) : null, _step.Connection.StatusCaution);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));

        // 4단계에서 알렸으면 6단계에서 다시 알리지 않는다.
        await NextAsync(RootScreen.S015);
        await NextAsync(RootScreen.S016);
        await _step.SetPatchedFileCommand.ExecuteAsync(Patched);
        await NextAsync(RootScreen.S018);
        Assert.IsNull(_step.Card?.Caution);
    }

    /// <summary>취소가 닿기 전에 재부팅이 시작됐으면 끝날 때까지 이 화면에 머문다.</summary>
    [ScreenTestMethod]
    public async Task Going_back_too_late_stays_until_the_reboot_ends()
    {
        await ConvertAsync();
        await NextAsync(RootScreen.S009);
        OtherMode();
        await NextAsync(RootScreen.S012);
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
        await _step.PreviousCommand.ExecuteAsync(null);
        Assert.AreEqual(EngineTaskKind.Write, _step.RunningKind);
        Assert.AreEqual(screen, _step.CurrentScreen);

        release.SetResult();
        await work;
        Assert.AreEqual(RootScreen.S009, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Connection_can_be_cancelled_and_retried()
    {
        await ConvertAsync();
        await NextAsync(RootScreen.S009);
        WaitForever("devices wait");
        var work = _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S010, _step.CurrentScreen);
        await _step.CancelConnectCommand.ExecuteAsync(null);
        await work;
        Assert.AreEqual(RootScreen.S009, _step.CurrentScreen);
        Assert.IsEmpty(_wizard.Asked);

        _wizard.Answer("devices wait", session => session.Result(1, "device-not-found"));
        await NextAsync(RootScreen.S012);
        Assert.AreEqual(Text("common.device.failed.body"), _step.Connection.StatusBody);
        Assert.AreEqual(Text("common.button.retry"), _step.Primary?.Text);

        OtherMode();
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S012, _step.CurrentScreen);
        Assert.AreEqual(Text("common.device.reboot"), _step.Primary?.Text);
        Assert.IsFalse(_step.RetryCommand.CanExecute(null));

        Found("init_boot");
        await _step.RebootToAndroidCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S011, _step.CurrentScreen);
        await BackAsync(RootScreen.S008);
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Cancelled_device_selection_returns_to_the_start(bool isPatched)
    {
        _wizard.Answer("devices wait", session => session.Result(5, "device-multiple", new
        {
            devices = new[] { WizardFixture.Device(), WizardFixture.Device(serial: "GH78TEST00F6") },
        }));
        if (isPatched)
        {
            await OpenConvertAsync();
            await SkipToPatchedAsync();
            await NextAsync(RootScreen.S016);
            Assert.AreEqual(Patched, _step.PatchedPath);
            return;
        }

        await ConvertAsync();
        await NextAsync(RootScreen.S009);
        await NextAsync(RootScreen.S009);
        Assert.IsNull(_wizard.Session.TargetSerial);
    }

    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Image_is_copied_and_magisk_is_optional(bool installs)
    {
        _wizard.InstallsMagisk = () =>
        {
            Assert.AreEqual(StatusLineKind.Waiting, _step.RunStatusKind);
            Assert.AreEqual(TransferText("root.transfer.pushed.body"), _step.RunText);
            Assert.IsFalse(_step.StopCommand.CanExecute(null));
            return Task.FromResult(installs);
        };
        _wizard.Answer("files push", session =>
        {
            session.Log("command", "adb push");
            session.Result(0, historyId: "h1");
        });
        await TransferAsync();

        Assert.AreEqual("Magisk 30.7", _wizard.OfferedMagisk);
        var push = _wizard.CallsOf("files push").Single();
        StringAssert.Contains(push, "--history=h1", StringComparison.Ordinal);
        Assert.EndsWith($"--serial={WizardFixture.Serial} --file={Image} --to=/sdcard --yes", push);
        Assert.HasCount(installs ? 1 : 0, _wizard.CallsOf("apk install"));
        if (installs)
        {
            Assert.EndsWith(@"--file=D:\SonyVoLTE\util\Magisk.apk --yes", _wizard.CallsOf("apk install").Single());
        }

        Assert.AreEqual(RootScreen.S015, _step.CurrentScreen);
        var done = TransferText(installs ? "root.transfer.done.body" : "root.transfer.done.body.skipped");
        Assert.AreEqual(done, _step.RunText);
        Assert.IsNull(_step.Secondary);

        // 7단계를 연 뒤 돌아와도 5단계의 문구와 로그를 보인다.
        await NextAsync(RootScreen.S016);
        await _step.SetPatchedFileCommand.ExecuteAsync(Patched);
        await NextAsync(RootScreen.S018);
        await NextAsync(RootScreen.S020);
        Assert.IsEmpty(_step.LogLines);
        await BackAsync(RootScreen.S016);
        await BackAsync(RootScreen.S015);
        Assert.AreEqual(done, _step.RunText);
        Assert.HasCount(1, _step.LogLines);
    }

    [ScreenTestMethod]
    public async Task Magisk_without_a_version_or_file_is_told_apart()
    {
        Dependencies(null, null);
        await TransferAsync();

        Assert.AreEqual("Magisk", _wizard.OfferedMagisk);
        ExpectRun(RootScreen.S025, "root.transfer.failed.missing", StatusLineKind.Failed);
        Assert.IsEmpty(_wizard.CallsOf("apk install"));
    }

    [ScreenTestMethod]
    [DataRow("command-failed", "root.transfer.failed.connect")]
    [DataRow("file-missing", "common.file.missing")]
    [DataRow("timeout", "common.run.timeout.body")]
    [DataRow("device-lost", "common.run.devicelost.body")]
    [DataRow("locked", "common.run.locked.body")]
    [DataRow("tool-missing", "common.run.toolmissing.body")]
    [DataRow("engine-exit", "common.run.engine.body")]
    public async Task Failed_copy_starts_again_from_the_connection(string reason, string bodyKey)
    {
        _wizard.Answer("files push", session => session.Result(1, reason));
        await TransferAsync();

        ExpectRun(RootScreen.S025, bodyKey, StatusLineKind.Failed);
        Assert.IsNull(_wizard.OfferedMagisk);
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S011, _step.CurrentScreen);
        Assert.AreEqual($"{WaitArguments} --serial={WizardFixture.Serial}", _wizard.CallsOf("devices wait")[^1]);

        await NextAsync(RootScreen.S025);
        await BackAsync(RootScreen.S009);
        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Todo, Result.State);
    }

    [ScreenTestMethod]
    [DataRow("command-failed", null, "root.transfer.failed.install")]
    [DataRow("command-failed", "INSTALL_FAILED_VERSION_DOWNGRADE", "root.transfer.failed.downgrade")]
    [DataRow("tool-missing", null, "root.transfer.failed.missing")]
    [DataRow("timeout", null, "common.run.timeout.body")]
    [DataRow("device-lost", null, "common.run.devicelost.body")]
    public async Task Failed_install_explains_the_reason(string reason, string? code, string bodyKey)
    {
        _wizard.Answer("apk install", session => session.Result(1, reason, items: new[]
        {
            new { id = "install", nameKey = "common.step.install", args = new { name = "Magisk", code }, status = "failed" },
        }));
        await TransferAsync();

        ExpectRun(RootScreen.S025, bodyKey, StatusLineKind.Failed);
    }

    [ScreenTestMethod]
    public async Task Stopping_the_copy_keeps_the_real_result()
    {
        _wizard.Script("files push", async session =>
        {
            session.StepStart("push", "write", "common.step.push");
            await session.ReceiveAsync();
            session.Result(0, cancelRequested: true, warnings: ["history-unsaved"]);
        });
        await ConvertAsync();
        await ConnectAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S013, _step.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.Write, _step.RunningKind);
        Assert.IsFalse(_step.PreviousCommand.CanExecute(null));
        Assert.AreEqual(StopKind.Task, _step.StopKind);

        await _step.StopCommand.ExecuteAsync(null);
        await work;

        CollectionAssert.AreEqual(new object[] { StopKind.Task }, _wizard.Asked);
        Assert.IsNotNull(_wizard.OfferedMagisk);
        Assert.AreEqual(RootScreen.S015, _step.CurrentScreen);
        Assert.AreEqual(Text("common.run.historyunsaved.body"), _step.RunAppendedText);
    }

    [ScreenTestMethod]
    [DataRow(true, PatchedSha, Patched, FileCheckState.Ok, null)]
    [DataRow(true, PatchedSha, @"D:\init_boot.img", FileCheckState.Warning, "root.patched.check.name")]
    [DataRow(false, PatchedSha, Patched, FileCheckState.Error, "root.patched.check.header")]
    [DataRow(true, "AAAA", Patched, FileCheckState.Error, "root.patched.check.stock")]
    [DataRow(true, PatchedSha, Sin, FileCheckState.Error, "root.patched.check.type")]
    [DataRow(true, null, Patched, FileCheckState.Error, "root.convert.check.missing")]
    public async Task Patched_file_is_inspected(bool isBootImage, string? sha256, string path, FileCheckState expected, string? textKey)
    {
        if (sha256 is null)
        {
            _wizard.Answer("image inspect", session => session.Result(1, "command-failed"));
        }
        else
        {
            Inspect(isBootImage, sha256);
        }

        await TransferAsync();
        await NextAsync(RootScreen.S016);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        await _step.SetPatchedFileCommand.ExecuteAsync(path);

        var isUsable = expected != FileCheckState.Error;
        Assert.AreEqual(expected, _step.PatchedCheck);
        Assert.AreEqual(textKey is null ? null : Text(textKey), _step.PatchedCheckText);
        Assert.AreEqual(isUsable, _step.NextCommand.CanExecute(null));
        Assert.AreEqual(isUsable ? sha256 : null, _step.PatchedSha256);
        Assert.HasCount(path == Sin ? 0 : 1, _wizard.CallsOf("image inspect"));
    }

    [ScreenTestMethod]
    [DataRow(BootPartition.Boot, false, false)]
    [DataRow(BootPartition.InitBoot, true, false)]
    [DataRow(BootPartition.Boot, true, true)]
    [DataRow(BootPartition.InitBoot, false, true)]
    [DataRow(BootPartition.Boot, null, true)]
    [DataRow(BootPartition.InitBoot, null, true)]
    public async Task Patched_file_must_match_the_partition(BootPartition partition, bool? hasKernel, bool isUsable)
    {
        Inspect(isBootImage: true, PatchedSha, hasKernel);
        await OpenConvertAsync(partition);
        await SkipToPatchedAsync();

        Assert.AreEqual(isUsable ? FileCheckState.Ok : FileCheckState.Error, _step.PatchedCheck);
        Assert.AreEqual(
            isUsable ? null : Format("common.partition.mismatch.file", ("partition", _step.Partition)), _step.PatchedCheckText);
        Assert.AreEqual(isUsable, _step.NextCommand.CanExecute(null));
        Assert.AreEqual(isUsable ? PatchedSha : null, _step.PatchedSha256);
    }

    // 파일을 변환하지 않으면 순정 이미지의 SHA-256을 모르므로 이미지에 적힌 해시로 본다.
    [ScreenTestMethod]
    [DataRow(BootPartition.InitBoot, false, true, false, FileCheckState.Error, "root.patched.check.stock")]
    [DataRow(BootPartition.InitBoot, false, true, null, FileCheckState.Error, "root.patched.check.stock")]
    [DataRow(BootPartition.InitBoot, null, true, false, FileCheckState.Warning, "root.patched.check.maybestock")]
    [DataRow(BootPartition.Boot, true, true, false, FileCheckState.Warning, "root.patched.check.maybestock")]
    [DataRow(BootPartition.InitBoot, false, true, true, FileCheckState.Ok, null)]
    [DataRow(BootPartition.Boot, true, true, true, FileCheckState.Ok, null)]
    [DataRow(BootPartition.InitBoot, false, false, false, FileCheckState.Ok, null)]
    [DataRow(BootPartition.InitBoot, false, null, false, FileCheckState.Ok, null)]
    [DataRow(BootPartition.Boot, false, true, false, FileCheckState.Error, "common.partition.mismatch.file")]
    public async Task Stock_image_is_told_without_the_conversion(
        BootPartition partition, bool? hasKernel, bool? avbHashMatch, bool? magisk, FileCheckState expected, string? textKey)
    {
        Inspect(isBootImage: true, PatchedSha, hasKernel, avbHashMatch, magisk);
        await OpenConvertAsync(partition);
        await SkipToPatchedAsync();

        var isUsable = expected != FileCheckState.Error;
        Assert.AreEqual(expected, _step.PatchedCheck);
        Assert.AreEqual(textKey is null ? null : Format(textKey, ("partition", _step.Partition)), _step.PatchedCheckText);
        Assert.AreEqual(isUsable, _step.NextCommand.CanExecute(null));
        Assert.AreEqual(isUsable ? PatchedSha : null, _step.PatchedSha256);
    }

    [ScreenTestMethod]
    public async Task Inspection_is_a_task_that_can_be_left()
    {
        WaitForever("image inspect");
        await OpenConvertAsync();
        await _step.SkipCommand.ExecuteAsync(null);
        var work = _step.SetPatchedFileCommand.ExecuteAsync(Patched);
        Assert.AreEqual(FileCheckState.Checking, _step.PatchedCheck);
        Assert.AreEqual(Text("common.status.checking"), _step.PatchedCheckText);
        Assert.IsFalse(_step.IsFileEditable);

        await BackAsync(RootScreen.S006);
        await work;
        CollectionAssert.AreEqual(new object[] { LeaveTarget.Previous }, _wizard.Asked);
        Assert.IsNull(_step.PatchedPath);
        Assert.AreEqual(FileCheckState.None, _step.PatchedCheck);
    }

    [ScreenTestMethod]
    public async Task Skipped_conversion_uses_general_names_and_warns_about_the_partition()
    {
        Found("boot");
        await OpenConvertAsync();
        await SkipToPatchedAsync();
        StringAssert.Contains(_step.PatchedSteps[2], Text("root.patched.model.unknown"), StringComparison.Ordinal);
        StringAssert.Contains(_step.PatchedSteps[2], "init_boot*.img", StringComparison.Ordinal);

        await NextAsync(RootScreen.S018);
        Assert.AreEqual(StatusCardKind.Done, _step.Card?.Kind);
        Assert.AreEqual(Format("common.partition.mismatch.body", ("partition", "boot")), _step.Card?.Caution);
        Assert.AreEqual(
            Text("root.patched.connect.ok.body") + "\n" + Format(
                "root.patched.connect.ok.target",
                ("device", "Xperia 1 VI (QV71••••A2)"),
                ("partition", "init_boot"),
                ("file", PatchedName)),
            _step.Card?.Body);
        await BackAsync(RootScreen.S006);
    }

    [ScreenTestMethod]
    public async Task Another_file_after_the_connection_returns_to_the_selection()
    {
        await OpenReadyAsync();
        await _step.SetPatchedFileCommand.ExecuteAsync(@"D:\magisk_other.img");
        Assert.AreEqual(RootScreen.S016, _step.CurrentScreen);
        Assert.IsNull(_step.Card);

        await BackAsync(RootScreen.S015);
        await NextAsync(RootScreen.S016);
        await NextAsync(RootScreen.S018);
        Assert.AreEqual(@"D:\magisk_other.img", _step.PatchedPath);
    }

    [ScreenTestMethod]
    public async Task Another_sin_file_clears_the_patched_file()
    {
        await OpenConvertAsync();
        await SkipToPatchedAsync();
        await BackAsync(RootScreen.S006);
        Assert.AreEqual(Patched, _step.PatchedPath);
        _step.SetSinFileCommand.Execute(Sin);

        Assert.IsNull(_step.PatchedPath);
        Assert.AreEqual(FileCheckState.None, _step.PatchedCheck);

        // 변환했으면 6단계의 '이전'은 5단계로 간다.
        await NextAsync(RootScreen.S008);
        Assert.IsFalse(_step.SkippedConvert);
    }

    [ScreenTestMethod]
    public async Task Failed_connection_needs_an_inspected_file_to_retry()
    {
        await OpenConvertAsync();
        await SkipToPatchedAsync();
        OtherMode();
        await NextAsync(RootScreen.S019);
        Assert.AreEqual(StatusCardKind.Warning, _step.Card?.Kind);
        Assert.IsTrue(_step.RebootToAndroidCommand.CanExecute(null));

        _wizard.Answer("devices wait", session => session.Result(1, "device-not-found"));
        await _step.RebootToAndroidCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S019, _step.CurrentScreen);
        Assert.AreEqual(StatusCardKind.Failed, _step.Card?.Kind);
        Assert.AreEqual(Text("common.device.notfound.body"), _step.Connection.StatusBody);
        Assert.IsTrue(_step.RetryCommand.CanExecute(null));
        Found("init_boot");
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S018, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Fastboot_reboot_waits_for_the_user()
    {
        var release = new TaskCompletionSource();
        _wizard.Script("device reboot", async session =>
        {
            await release.Task;
            session.Result(0, historyId: "h1");
        });
        await OpenReadyAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S020, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Running, _step.RunStatusKind);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.IsFalse(_step.PreviousCommand.CanExecute(null));

        release.SetResult();
        await work;
        Assert.AreEqual(StatusLineKind.Waiting, _step.RunStatusKind);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
        Assert.EndsWith($"--serial={WizardFixture.Serial} --to=fastboot --yes", _wizard.CallsOf("device reboot").Single());
        Assert.IsEmpty(_wizard.CallsOf("run flash"));
    }

    [ScreenTestMethod]
    [DataRow("command-failed", "root.failed.body.reboot")]
    [DataRow("timeout", "common.run.timeout.body")]
    [DataRow("device-lost", "common.run.devicelost.body")]
    [DataRow("engine-exit", "common.run.engine.body")]
    public async Task Failed_reboot_is_retried_as_a_reboot(string reason, string bodyKey)
    {
        _wizard.Answer("device reboot", session => session.Result(1, reason));
        await RebootAsync();

        ExpectRun(RootScreen.S023, bodyKey, StatusLineKind.Failed);
        Assert.IsNull(_step.RunAppendedText);
        _wizard.Answer("device reboot", session => session.Result(0));
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S020, _step.CurrentScreen);
        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Todo, Result.State);
    }

    [ScreenTestMethod]
    [DataRow(true, false, RootScreen.S022)]
    [DataRow(true, true, RootScreen.S023)]
    [DataRow(false, false, RootScreen.S022)]
    public async Task Unsaved_history_of_the_reboot_is_told_after_flashing(bool isUnsaved, bool fails, RootScreen expected)
    {
        _wizard.Answer("device reboot", session => session.Result(0, warnings: isUnsaved ? ["history-unsaved"] : []));
        if (fails)
        {
            Flash(1, "command-failed", "failed", "skipped", "skipped");
        }

        await RebootAsync();
        Assert.AreEqual(Text("common.reboot.driver.note"), _step.RunAppendedText);
        await NextAsync(expected);
        Assert.AreEqual(isUnsaved ? Text("common.run.historyunsaved.body") : null, _step.RunAppendedText);
    }

    [ScreenTestMethod]
    [DataRow("device reboot", "device-other-serial", null)]
    [DataRow("run flash", "device-other-serial", null)]
    [DataRow("run flash", "recheck", "serial")]
    public async Task Another_device_returns_to_the_connection(string command, string reason, string? mismatch)
    {
        _wizard.Answer(command, session => session.Result(1, reason, new { mismatch }));
        await RebootAsync();
        if (command == "run flash")
        {
            await _step.NextCommand.ExecuteAsync(null);
        }

        Assert.AreEqual(RootScreen.S019, _step.CurrentScreen);
        Assert.AreEqual(Text("common.device.changed.body"), _step.Card?.Body);
        Assert.IsTrue(_step.RetryCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Flashing_both_slots_finishes_the_step()
    {
        List<string> texts = [];
        _wizard.Script("run flash", async session =>
        {
            session.StepStart("wait", "read", "common.step.wait");
            await Task.Yield();
            session.StepStart("init_boot_a", "write", FlashKey, new { partition = "init_boot_a" });
            session.StepStart("reboot", "write", RebootKey);
            session.Result(0, items: Slots("done", "done", "done"), historyId: "h1");
        });
        await RebootAsync();
        _step.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_step.RunText))
            {
                texts.Add(_step.RunText);
            }
        };
        await NextAsync(RootScreen.S022);

        CollectionAssert.IsSubsetOf(
            new[]
            {
                Text("common.flash.status.wait"),
                Format("root.flash.status.flashing", ("file", PatchedName), ("partition", "init_boot")),
                Text("common.flash.status.rebooting"),
            },
            texts);
        Assert.EndsWith(
            $"--serial={WizardFixture.Serial} --partition=init_boot --slots=a,b --file={Patched} --expect-sha256={PatchedSha} --reboot-after --yes",
            _wizard.CallsOf("run flash").Single());
        ExpectRun(RootScreen.S022, "root.done.body", StatusLineKind.Done);
        Assert.IsEmpty(_step.RebootNoteText);
        Assert.AreEqual(WizardStepState.Done, Result.State);
        Assert.AreEqual("init_boot", Result.Partition);

        await _step.NextCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { 3 }, _wizard.OpenedSteps);
        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Done, Result.State);
        Assert.EndsWith("--outcome=done --message-key=root.done.body", _wizard.CallsOf("history finish").Single());
    }

    [ScreenTestMethod]
    [DataRow(2, "command-failed", "failed", "root.done.rebootfailed")]
    [DataRow(1, "engine-exit", "unknown", "root.done.rebootfailed")]
    [DataRow(4, null, "skipped", "root.done.rebootstopped")]
    [DataRow(4, null, "done", "root.done.rebootstopped")]
    public async Task Flashed_device_that_did_not_reboot_is_still_done(int exit, string? reason, string reboot, string noteKey)
    {
        _wizard.Session.UnfinishedFlashSerials.Add(WizardFixture.Serial);
        Flash(exit, reason, "done", "done", reboot);
        await FlashAsync();

        Assert.AreEqual(RootScreen.S022, _step.CurrentScreen);
        Assert.AreEqual(Text(noteKey), _step.RebootNoteText);
        Assert.AreEqual(WizardStepState.Done, Result.State);
        Assert.IsEmpty(_wizard.Session.UnfinishedFlashSerials);
    }

    [ScreenTestMethod]
    [DataRow(1, "device-not-found", "skipped", "skipped", "root.failed.body.wait", false)]
    [DataRow(1, "uac", "skipped", "skipped", "common.run.uac.body", false)]
    [DataRow(1, "driver-failed", "skipped", "skipped", "common.run.driver.body", false)]
    [DataRow(1, "driver-missing", "skipped", "skipped", "common.run.driver.body", false)]
    [DataRow(1, "partition-check", "skipped", "skipped", "common.flash.error.partition", false)]
    [DataRow(1, "tool-missing", "skipped", "skipped", "common.run.toolmissing.body", false)]
    [DataRow(1, "engine-exit", "skipped", "skipped", "common.run.engine.body", false)]
    [DataRow(1, "command-failed", "skipped", "skipped", "root.failed.body", false)]
    [DataRow(1, "command-failed", "failed", "skipped", "common.flash.failed.body", false)]
    [DataRow(2, "command-failed", "done", "failed", "common.flash.partial.body", false, StatusLineKind.Warning)]
    [DataRow(1, "timeout", "unknown", "skipped", "common.run.timeout.body", true)]
    [DataRow(2, "device-lost", "done", "unknown", "common.run.devicelost.body", true)]
    [DataRow(1, "engine-exit", "unknown", "skipped", "common.run.engine.body", true)]
    [DataRow(1, "engine-exit", "done", "skipped", "common.run.engine.body", true, StatusLineKind.Warning)]
    public async Task Failed_flash_explains_the_reason(
        int exit, string reason, string first, string second, string bodyKey, bool isIncomplete, StatusLineKind kind = StatusLineKind.Failed)
    {
        Flash(exit, reason, first, second, "skipped");
        await FlashAsync();

        ExpectRun(RootScreen.S023, bodyKey, kind);
        Assert.AreEqual(isIncomplete ? Text("common.flash.incomplete.body") : null, _step.RunAppendedText);
        Assert.HasCount(first is "done" or "unknown" ? 1 : 0, _wizard.Session.UnfinishedFlashSerials);

        // 재부팅 없이 연결 대기부터 다시 한다.
        Flash(0, null, "done", "done", "done");
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S022, _step.CurrentScreen);
        Assert.HasCount(1, _wizard.CallsOf("device reboot"));
        Assert.IsNull(_step.RunAppendedText);
    }

    [ScreenTestMethod]
    [DataRow("done", "failed", WizardStepState.Failed)]
    [DataRow("unknown", "skipped", WizardStepState.Failed)]
    [DataRow("failed", "skipped", WizardStepState.Skipped)]
    public async Task Skipping_after_changing_a_slot_stays_failed(string first, string second, WizardStepState expected)
    {
        _wizard.Answer("run flash", session =>
        {
            session.StepStart("init_boot_a", "write", FlashKey, new { partition = "init_boot_a" });
            session.Result(2, "command-failed", items: Slots(first, second, "skipped"), historyId: "h1");
        });
        await FlashAsync();
        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Failed, Result.State);

        _step = new RootStepPageViewModel(_wizard.Context) { Host = _wizard };
        await _step.SkipCommand.ExecuteAsync(null);

        Assert.AreEqual(expected, Result.State);
        CollectionAssert.AreEqual(new[] { 3 }, _wizard.OpenedSteps);
    }

    [ScreenTestMethod]
    public async Task Changed_mode_checks_the_connection_again()
    {
        _wizard.Answer("run flash", session => session.Result(1, "recheck", new { mismatch = "mode" }));
        await FlashAsync();

        Assert.AreEqual(RootScreen.S018, _step.CurrentScreen);
        Assert.HasCount(3, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Changed_file_must_be_chosen_again()
    {
        _wizard.Answer("run flash", session => session.Result(1, "recheck", new { mismatch = "file" }));
        await FlashAsync();

        Assert.AreEqual(RootScreen.S016, _step.CurrentScreen);
        Assert.IsNull(_step.PatchedPath);
        Assert.AreEqual(Text("root.patched.changed.file"), _step.PatchedCheckText);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Stopping_before_flashing_returns_without_another_reboot()
    {
        await RebootAsync();
        WaitForever("run flash");
        var work = _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(EngineTaskKind.Read, _step.RunningKind);
        await _step.StopCommand.ExecuteAsync(null);
        await work;

        ExpectRun(RootScreen.S020, "root.reboot.body", StatusLineKind.Waiting);
        Assert.IsEmpty(_wizard.Asked);
        Assert.HasCount(1, _wizard.CallsOf("device reboot"));
        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Todo, Result.State);
    }

    [ScreenTestMethod]
    public async Task Driver_consent_replaces_the_status_until_the_next_event()
    {
        var driver = new DriverScript(session => session.Result(0, items: Slots("done", "done", "done"), historyId: "h1"));
        _wizard.Script("run flash", driver.RunAsync);
        await RebootAsync();
        CollectionAssert.IsSubsetOf(DriverScript.StatusTexts, _step.RunTexts.ToArray());
        CollectionAssert.DoesNotContain(_step.RunTexts.ToArray(), DriverScript.ConsentText);

        var work = _step.NextCommand.ExecuteAsync(null);
        await driver.ApproveAsync(() => _step.RunText, Text("common.flash.status.wait"));

        Assert.AreEqual(RootScreen.S021, _step.CurrentScreen);
        Assert.IsNull(_step.RunAppendedText);
        Assert.IsTrue(_step.StopCommand.CanExecute(null));
        driver.Bind();
        await work;
        Assert.AreEqual(RootScreen.S022, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Stopping_after_one_slot_is_partial()
    {
        _wizard.Script("run flash", async session =>
        {
            session.StepStart("init_boot_a", "write", FlashKey, new { partition = "init_boot_a" });
            await session.ReceiveAsync();
            session.Result(4, items: Slots("done", "skipped", "skipped"), cancelRequested: true);
        });
        await RebootAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.RunningKind == EngineTaskKind.Write);
        await _step.StopCommand.ExecuteAsync(null);
        await work;

        CollectionAssert.AreEqual(new object[] { StopKind.Task }, _wizard.Asked);
        Assert.AreEqual(RootScreen.S023, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Warning, _step.RunStatusKind);
        Assert.AreEqual(Format("root.failed.body.stopped.partial", ("partition", "init_boot_a")), _step.RunText);

        await BackAsync(RootScreen.S016);
        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Failed, Result.State);
        Assert.IsNull(_wizard.Session.TargetSerial);
        StringAssert.Contains(
            _wizard.CallsOf("history finish").Single(),
            "--outcome=partial --message-key=root.failed.body.stopped.partial",
            StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    public async Task Changing_the_language_updates_the_text()
    {
        await OpenReadyAsync();
        var before = _step.Card;
        _wizard.Strings.SetLanguage("en-US");

        Assert.AreNotEqual(before, _step.Card);
        Assert.AreEqual(Text("root.patched.subtitle"), _step.Subtitle);
        Assert.AreEqual(Text("root.patched.step1"), _step.PatchedSteps[0]);
        Assert.AreEqual(Text("common.button.next"), _step.Primary?.Text);
    }

    private StepResult Result => _wizard.Session.Results[1];

    private static object[] Slots(string first, string second, string reboot) =>
    [
        new { id = "init_boot_a", nameKey = FlashKey, args = new { partition = "init_boot_a" }, status = first },
        new { id = "init_boot_b", nameKey = FlashKey, args = new { partition = "init_boot_b" }, status = second },
        WizardFixture.Item(RebootKey, reboot),
    ];

    private string Text(string key) => _wizard.Strings.Get(key);

    private string Format(string key, params (string Name, object Value)[] args) =>
        _wizard.Strings.Format(key, args.ToDictionary(arg => arg.Name, arg => arg.Value));

    private string TransferText(string key) =>
        Format(key, ("file", "init_boot_X-FLASH-ALL-C93B.img"), ("name", "Magisk 30.7"));

    private void Found(string? expectedPartition) => _wizard.Answer("devices wait", session => session.Result(0, data: new
    {
        device = new
        {
            serial = WizardFixture.Serial,
            maskedSerial = "QV71••••A2",
            mode = "adb",
            state = "device",
            modelName = "Xperia 1 VI",
            build = "69.1.A.2.78",
            expectedPartition,
        },
    }));

    private void OtherMode() => _wizard.Answer("devices wait", session => session.Result(
        1, "device-other-mode", new { device = WizardFixture.Device("fastbootd"), otherMode = "fastbootd" }));

    private void Dependencies(string? version, string? path) => _wizard.Answer("dependencies check", session => session.Result(0, items: new[]
    {
        new { id = "magisk", nameKey = "deps.item.magisk.name", kind = "bundled", state = "installed", required = true, version, path },
    }));

    private void MissingFastboot() => _wizard.Answer("dependencies check", session => session.Result(0, items: new[]
    {
        new { id = "fastboot", nameKey = "deps.item.fastboot.name", state = "missing", required = true },
    }));

    private void Inspect(
        bool isBootImage, string sha256, bool? hasKernel = null, bool? avbHashMatch = null, bool? magisk = null) =>
        _wizard.Answer("image inspect", session => session.Result(
            0, data: new { isBootImage, hasKernel, avbHashMatch, magisk, sha256 }));

    private void Flash(int exit, string? reason, string first, string second, string reboot) =>
        _wizard.Answer("run flash", session => session.Result(exit, reason, items: Slots(first, second, reboot), historyId: "h1"));

    private void WaitForever(string command) => _wizard.Script(command, async session =>
    {
        await session.ReceiveAsync();
        session.Result(4, cancelRequested: true);
    });

    private void ExpectRun(RootScreen screen, string textKey, StatusLineKind kind)
    {
        Assert.AreEqual(screen, _step.CurrentScreen);
        Assert.AreEqual(Format(textKey, ("partition", "init_boot")), _step.RunText);
        Assert.AreEqual(kind, _step.RunStatusKind);
    }

    private async Task NextAsync(RootScreen expected)
    {
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(expected, _step.CurrentScreen);
    }

    private async Task BackAsync(RootScreen expected)
    {
        await _step.PreviousCommand.ExecuteAsync(null);
        Assert.AreEqual(expected, _step.CurrentScreen);
    }

    private async Task OpenConvertAsync(BootPartition partition = BootPartition.InitBoot)
    {
        await NextAsync(RootScreen.S005);
        _step.SelectedPartition = partition;
        await NextAsync(RootScreen.S006);
    }

    private async Task ConvertAsync()
    {
        await OpenConvertAsync();
        _step.SetSinFileCommand.Execute(Sin);
        await _step.NextCommand.ExecuteAsync(null);
    }

    private async Task ConnectAsync()
    {
        await NextAsync(RootScreen.S009);
        await NextAsync(RootScreen.S011);
    }

    private async Task TransferAsync()
    {
        await ConvertAsync();
        await ConnectAsync();
        await _step.NextCommand.ExecuteAsync(null);
    }

    private async Task SkipToPatchedAsync()
    {
        await _step.SkipCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S016, _step.CurrentScreen);
        await _step.SetPatchedFileCommand.ExecuteAsync(Patched);
    }

    private async Task OpenReadyAsync()
    {
        await TransferAsync();
        await NextAsync(RootScreen.S016);
        await _step.SetPatchedFileCommand.ExecuteAsync(Patched);
        await NextAsync(RootScreen.S018);
    }

    private async Task RebootAsync()
    {
        await OpenReadyAsync();
        await _step.NextCommand.ExecuteAsync(null);
    }

    private async Task FlashAsync()
    {
        await RebootAsync();
        await _step.NextCommand.ExecuteAsync(null);
    }
}
