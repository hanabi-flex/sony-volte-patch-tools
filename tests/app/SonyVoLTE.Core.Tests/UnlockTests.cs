using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>1단계 부트로더 언락. 언락 코드는 명백한 예시 값이다.</summary>
[TestClass]
public class UnlockTests
{
    private const string Code = "0123456789ABCDEF";
    private const string UnlockKey = "common.step.unlock";
    private const string RebootKey = "common.step.reboot.system";

    private WizardFixture _wizard = null!;
    private UnlockStepPageViewModel _step = null!;

    [TestInitialize]
    public void Prepare()
    {
        _wizard = new WizardFixture();
        Found();
        Info(isLocked: true, isOemAllowed: true);
        _wizard.Answer("device reboot", session => session.Result(
            0, historyId: session.Arguments.Contains("--history=none") ? null : "h1"));
        _step = new UnlockStepPageViewModel(_wizard.Context) { Host = _wizard };
    }

    [TestCleanup]
    public void Clean() => _wizard.Dispose();

    [ScreenTestMethod]
    public async Task Intro_asks_for_consent_every_time()
    {
        Assert.AreEqual("V03-02-004", _step.ScreenId);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));

        await NextAsync(UnlockScreen.S005);
        Assert.IsNull(_step.ConsentText);
        await _step.PrevCommand.ExecuteAsync(null);

        Assert.AreEqual(UnlockScreen.S004, _step.CurrentScreen);
        Assert.IsFalse(_step.IsConsentChecked);
        Assert.IsTrue(_step.MovesConsentToBody);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow(Code, true)]
    [DataRow("  0x0123456789abcdef ", true)]
    [DataRow("0123456789ABCDE", false)]
    [DataRow("0123456789ABCDEG", false)]
    [DataRow("0x0123456789ABCDEF0", false)]
    public async Task Code_must_be_sixteen_hex_digits(string input, bool isValid)
    {
        await OpenCodeAsync();
        _step.CodeInput = input;
        _step.CheckCode();

        Assert.AreEqual(isValid, _step.NextCommand.CanExecute(null));
        Assert.AreEqual(!isValid, _step.ShowCodeError);

        _step.CodeInput = Code;
        Assert.IsFalse(_step.ShowCodeError);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(Code, _step.CodeInput);
    }

    [ScreenTestMethod]
    public async Task Empty_code_is_not_an_error()
    {
        await OpenCodeAsync();
        _step.CheckCode();

        Assert.IsFalse(_step.ShowCodeError);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Found_device_is_fixed_and_asks_for_consent_again()
    {
        await ConnectAsync();

        Assert.AreEqual(UnlockScreen.S009, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.Ok, _step.Connection.State);
        Assert.AreEqual(Text("unlock.connect.ok.body"), _step.Connection.StatusBody);
        Assert.AreEqual(WizardFixture.Serial, _wizard.Session.TargetSerial);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.AreEqual("devices wait --events --mode=adb --fail-on-other-mode --timeout=60", _wizard.CallsOf("devices wait").Single());

        // 앞 화면으로 갔다 와도 같은 기기만 받는다.
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(UnlockScreen.S006, _step.CurrentScreen);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.CheckConnectionCommand.ExecuteAsync(null);
        Assert.EndsWith("--serial=" + WizardFixture.Serial, _wizard.CallsOf("devices wait")[^1]);
    }

    [ScreenTestMethod]
    public async Task Unlocked_device_finishes_the_step_without_consent()
    {
        Info(isLocked: false, isOemAllowed: false);
        await ConnectAsync();

        Assert.IsNull(_step.ConsentText);
        Assert.AreEqual(Text("common.button.nextstep"), _step.Primary?.Text);
        Assert.AreEqual(Text("unlock.connect.unlocked.body"), _step.Connection.StatusBody);
        Assert.AreEqual(WizardStepState.Todo, _wizard.Session.Results[0].State);

        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(WizardStepState.Skipped, _wizard.Session.Results[0].State);
        Assert.AreEqual("done.result.skipped.unlocked", _wizard.Session.Results[0].DetailKey);
        CollectionAssert.AreEqual(new[] { 2 }, _wizard.OpenedSteps);
        Assert.IsEmpty(_wizard.CallsOf("device reboot"));
    }

    [ScreenTestMethod]
    [DataRow("device-not-found", "common.device.failed.body")]
    [DataRow("unauthorized", "common.device.failed.body")]
    [DataRow("timeout", "common.device.failed.body")]
    [DataRow("device-other-serial", "common.device.changed.body")]
    [DataRow("tool-missing", "common.run.toolmissing.body")]
    [DataRow("engine-exit", "common.run.engine.body")]
    public async Task Failed_check_explains_the_reason(string reason, string bodyKey)
    {
        _wizard.Answer("devices wait", session => session.Result(1, reason));
        await ConnectAsync();

        ExpectConnectFailure(bodyKey);
        Assert.AreEqual(Text("common.button.retry"), _step.Primary?.Text);

        Found();
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(UnlockScreen.S009, _step.CurrentScreen);
    }

    /// <summary>재부팅한 기기를 PC가 찾지 못하는 때에만 케이블을 다시 연결하라고 한다.</summary>
    [ScreenTestMethod]
    [DataRow("device-not-found", "common.device.notfound.body")]
    [DataRow("unauthorized", "common.device.failed.body")]
    [DataRow("timeout", "common.device.failed.body")]
    [DataRow("tool-missing", "common.run.toolmissing.body")]
    public async Task Known_device_that_disappeared_asks_for_the_cable(string reason, string bodyKey)
    {
        _wizard.Session.UseDevice(WizardFixture.Serial);
        _wizard.Answer("devices wait", session => session.Result(1, reason));
        await ConnectAsync();

        ExpectConnectFailure(bodyKey);
    }

    [ScreenTestMethod]
    public async Task Device_not_found_after_the_android_reboot_asks_for_the_cable()
    {
        OtherMode();
        await ConnectAsync();
        _wizard.Answer("devices wait", session => session.Result(1, "device-not-found"));

        await _step.RebootToAndroidCommand.ExecuteAsync(null);

        ExpectConnectFailure("common.device.notfound.body");
    }

    [ScreenTestMethod]
    public async Task Device_that_left_while_being_chosen_is_a_first_connection()
    {
        _wizard.PickedSerial = WizardFixture.Serial;
        _wizard.Answer("devices wait", session =>
        {
            if (session.Arguments.Contains("--serial=" + WizardFixture.Serial))
            {
                session.Result(1, "device-not-found");
                return;
            }

            session.Result(5, "device-multiple", new
            {
                devices = new[] { WizardFixture.Device(), WizardFixture.Device(serial: "GH78TEST00F6") },
            });
        });
        await ConnectAsync();

        ExpectConnectFailure("common.device.failed.body");
    }

    [ScreenTestMethod]
    public async Task Oem_unlocking_must_be_allowed()
    {
        Info(isLocked: true, isOemAllowed: false);
        await ConnectAsync();

        ExpectConnectFailure("unlock.connect.oem.body");
    }

    [ScreenTestMethod]
    public async Task Unreadable_device_values_do_not_block()
    {
        _wizard.Answer("devices info", session => session.Result(1, "command-failed"));
        await ConnectAsync();

        Assert.AreEqual(UnlockScreen.S009, _step.CurrentScreen);
        Assert.IsFalse(_step.IsAlreadyUnlocked);
    }

    [ScreenTestMethod]
    public async Task Device_in_another_mode_is_rebooted_and_checked_again()
    {
        _wizard.Session.UnfinishedFlashSerials.Add(WizardFixture.Serial);
        OtherMode();
        await ConnectAsync();

        Assert.AreEqual(UnlockScreen.S010, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.OtherMode, _step.Connection.State);
        StringAssert.Contains(_step.Connection.StatusBody, "Fastboot 모드", StringComparison.Ordinal);
        Assert.AreEqual(Text("common.device.flashincomplete.body"), _step.Connection.StatusCaution);
        Assert.AreEqual(Text("common.device.reboot"), _step.Primary?.Text);
        Assert.IsFalse(_step.RetryCommand.CanExecute(null));

        Found();
        await _step.RebootToAndroidCommand.ExecuteAsync(null);

        Assert.AreEqual(UnlockScreen.S009, _step.CurrentScreen);
        Assert.IsNull(_step.Connection.StatusCaution);
        var reboot = _wizard.CallsOf("device reboot").Single();
        StringAssert.Contains(reboot, "--task=unlock --source=wizard --history=none", StringComparison.Ordinal);
        Assert.EndsWith($"--serial={WizardFixture.Serial} --to=system --wait=180 --yes", reboot);
        Assert.EndsWith("--serial=" + WizardFixture.Serial, _wizard.CallsOf("devices wait")[^1]);
        Assert.IsNull(_wizard.Session.OpenHistoryId);
    }

    [ScreenTestMethod]
    [DataRow(1, "command-failed", "failed", "common.device.reboot.failed.body")]
    [DataRow(1, "locked", null, "common.run.locked.body")]
    [DataRow(1, "uac", "skipped", "common.device.reboot.uac.body")]
    [DataRow(1, "driver-failed", "skipped", "common.run.driver.body")]
    [DataRow(1, "driver-missing", "skipped", "common.run.driver.body")]
    [DataRow(2, "device-not-found", "done", "common.device.notfound.body")]
    [DataRow(2, "unauthorized", "done", "common.device.failed.body")]
    public async Task Failed_android_reboot_is_told_apart_from_reconnecting(int exit, string reason, string? reboot, string bodyKey)
    {
        OtherMode();
        await ConnectAsync();
        _wizard.Answer("device reboot", session => session.Result(
            exit, reason, items: reboot is null ? null : new[] { WizardFixture.Item(RebootKey, reboot) }));

        await _step.RebootToAndroidCommand.ExecuteAsync(null);

        ExpectConnectFailure(bodyKey);
        Assert.HasCount(1, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Rebooting_to_android_cannot_be_cancelled_until_the_command_ends()
    {
        OtherMode();
        await ConnectAsync();
        var release = new TaskCompletionSource();
        _wizard.Script("device reboot", async session =>
        {
            session.StepStart("reboot", "write", RebootKey);
            await release.Task;
            session.StepEnd("reboot", "write", nameKey: RebootKey);
            session.StepStart("wait", "read");
            await session.ReceiveAsync();
            session.Result(4, cancelRequested: true);
        });

        var work = _step.RebootToAndroidCommand.ExecuteAsync(null);
        Assert.AreEqual(UnlockScreen.S008, _step.CurrentScreen);
        Assert.IsFalse(_step.CancelCheckCommand.CanExecute(null));
        Assert.IsFalse(_step.PrevCommand.CanExecute(null));

        release.SetResult();
        await WizardFixture.WaitForAsync(() => _step.CancelCheckCommand.CanExecute(null));
        await _step.CancelCheckCommand.ExecuteAsync(null);
        await work;
        Assert.AreEqual(UnlockScreen.S007, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.None, _step.Connection.State);
    }

    /// <summary>재부팅 명령을 보내기 전에 카드의 설명으로 관리자 권한을 묻는다.</summary>
    [ScreenTestMethod]
    public async Task Rebooting_to_android_asks_for_consent_in_the_card()
    {
        OtherMode();
        await ConnectAsync();
        var driver = new DriverScript(session => session.Result(0));
        _wizard.Script("device reboot", driver.RunAsync);
        Found();

        var work = _step.RebootToAndroidCommand.ExecuteAsync(null);
        await driver.ApproveAsync(() => _step.Connection.StatusBody, Text("common.device.checking.body"));

        Assert.AreEqual(UnlockScreen.S008, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.Checking, _step.Connection.State);
        Assert.IsTrue(_step.CancelCheckCommand.CanExecute(null));
        Assert.IsNull(_step.StatusText);
        driver.Bind();
        await work;
        Assert.AreEqual(UnlockScreen.S009, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Cancelling_the_check_waits_for_the_driver()
    {
        OtherMode();
        await ConnectAsync();
        var driver = new DriverScript(session => session.Result(4, cancelRequested: true));
        _wizard.Script("device reboot", driver.RunAsync);

        var work = _step.RebootToAndroidCommand.ExecuteAsync(null);
        await driver.ApproveAsync(() => _step.Connection.StatusBody, Text("common.device.checking.body"));
        var cancel = _step.CancelCheckCommand.ExecuteAsync(null);

        Assert.AreEqual(UnlockScreen.S008, _step.CurrentScreen);
        Assert.IsFalse(_step.CancelCheckCommand.CanExecute(null));
        Assert.AreEqual(Text("common.status.stopping"), _step.StatusText);

        driver.Bind();
        await cancel;
        await work;
        Assert.AreEqual(UnlockScreen.S007, _step.CurrentScreen);
        Assert.IsNull(_step.StatusText);
        Assert.IsTrue(driver.IsCancelled);
    }

    /// <summary>취소를 보낸 사이에 연결이 시작되면 그때부터 멈추는 중이다.</summary>
    [ScreenTestMethod]
    public async Task Driver_connection_that_started_before_the_cancel_arrived_is_waited_for()
    {
        OtherMode();
        await ConnectAsync();
        var driver = new DriverScript(session => session.Result(4, cancelRequested: true));
        _wizard.Script("device reboot", driver.RunAsync);

        var work = _step.RebootToAndroidCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.Connection.StatusBody == Text(DriverScript.ConsentKey));
        var cancel = _step.CancelCheckCommand.ExecuteAsync(null);
        Assert.IsFalse(_step.IsStopping);

        await driver.ApproveAsync(() => _step.Connection.StatusBody, Text("common.device.checking.body"));
        await WizardFixture.WaitForAsync(() => _step.IsStopping);
        Assert.IsFalse(_step.CancelCheckCommand.CanExecute(null));

        driver.Bind();
        await cancel;
        await work;
        Assert.AreEqual(UnlockScreen.S007, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow(WizardFixture.Serial, UnlockScreen.S009)]
    [DataRow(null, UnlockScreen.S010)]
    public async Task Several_devices_are_chosen_in_a_dialog(string? picked, UnlockScreen expected)
    {
        _wizard.PickedSerial = picked;
        _wizard.Answer("devices wait", session =>
        {
            if (session.Arguments.Contains("--serial=" + WizardFixture.Serial))
            {
                session.Result(0, data: new { device = WizardFixture.Device() });
                return;
            }

            session.Result(5, "device-multiple", new
            {
                devices = new[] { WizardFixture.Device(), WizardFixture.Device(serial: "GH78TEST00F6") },
            });
        });
        await ConnectAsync();

        Assert.HasCount(2, _wizard.OfferedDevices!);
        Assert.AreEqual(expected, _step.CurrentScreen);
        Assert.AreEqual(picked, _wizard.Session.TargetSerial);
        if (picked is null)
        {
            ExpectConnectFailure("common.device.select.cancelled.body");
        }
    }

    [ScreenTestMethod]
    public async Task Cancelling_the_check_returns_to_the_start()
    {
        WaitForever("devices wait");
        await OpenConnectAsync();
        var work = _step.CheckConnectionCommand.ExecuteAsync(null);

        Assert.AreEqual(UnlockScreen.S008, _step.CurrentScreen);
        Assert.IsFalse(_step.Primary!.IsAccent);
        await _step.CancelCheckCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(UnlockScreen.S007, _step.CurrentScreen);
        Assert.IsEmpty(_wizard.Asked);
    }

    [ScreenTestMethod]
    public async Task Going_back_during_the_check_is_confirmed()
    {
        WaitForever("devices wait");
        await OpenConnectAsync();
        var work = _step.CheckConnectionCommand.ExecuteAsync(null);

        _wizard.Confirm = () => Task.FromResult(false);
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(UnlockScreen.S008, _step.CurrentScreen);

        _wizard.Confirm = () => Task.FromResult(true);
        await _step.PrevCommand.ExecuteAsync(null);
        await work;
        Assert.AreEqual(UnlockScreen.S006, _step.CurrentScreen);
        CollectionAssert.AreEqual(new object[] { LeaveTarget.Previous, LeaveTarget.Previous }, _wizard.Asked);
    }

    [ScreenTestMethod]
    public async Task Missing_programs_stop_the_check_before_the_engine_runs()
    {
        var shownOn = UnlockScreen.S004;
        _wizard.OnMissing = () => shownOn = _step.CurrentScreen;
        MissingAdb();
        _wizard.Session.StartDependencyCheck(1);
        await ConnectAsync();

        Assert.AreEqual(UnlockScreen.S007, shownOn);
        Assert.HasCount(1, _wizard.MissingItems!);
        Assert.AreEqual(UnlockScreen.S007, _step.CurrentScreen);
        Assert.IsEmpty(_wizard.CallsOf("devices wait"));
        Assert.IsNull(_wizard.Session.PausedStep);

        _wizard.GoesToDependencies = true;
        await _step.CheckConnectionCommand.ExecuteAsync(null);

        Assert.AreSame(_step, _wizard.Session.PausedStep);
        Assert.AreEqual((AppPage.Dependencies, (object)new WizardReturnTarget(1, "V03-02-007")), _wizard.Opened.Single());
        Assert.AreEqual(Code, _step.CodeInput);
    }

    [ScreenTestMethod]
    public async Task Unfinished_program_check_is_waited_for_and_can_be_cancelled()
    {
        WaitForever("dependencies check");
        _wizard.Session.StartDependencyCheck(1);
        await OpenConnectAsync();
        var work = _step.CheckConnectionCommand.ExecuteAsync(null);

        Assert.AreEqual(UnlockScreen.S008, _step.CurrentScreen);
        await _step.CancelCheckCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(UnlockScreen.S007, _step.CurrentScreen);
        Assert.IsNull(_wizard.MissingItems);
        Assert.IsEmpty(_wizard.CallsOf("devices wait"));
        _wizard.Session.CancelDependencyCheck();
    }

    [ScreenTestMethod]
    public async Task Failed_program_check_does_not_block()
    {
        _wizard.Answer("dependencies check", session => session.Result(1, "command-failed"));
        _wizard.Session.StartDependencyCheck(1);
        await ConnectAsync();

        Assert.AreEqual(UnlockScreen.S009, _step.CurrentScreen);
    }

    /// <summary>연결을 확인한 뒤 기기가 드라이버 없는 Bootloader로 바뀌면 재부팅 명령이 드라이버부터 연결한다.</summary>
    [ScreenTestMethod]
    public async Task Bootloader_reboot_that_connects_the_driver_cannot_be_left()
    {
        await ConnectAsync();
        _step.IsConsentChecked = true;
        var driver = new DriverScript(session => session.Result(0));
        _wizard.Script("device reboot", driver.RunAsync);
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.RunningKind == EngineTaskKind.Read);

        Assert.AreEqual(UnlockScreen.S011, _step.CurrentScreen);
        Assert.IsFalse(_step.PrevCommand.CanExecute(null));
        Assert.IsFalse(_step.NextCommand.CanExecute(null));

        await driver.ApproveAsync(() => _step.RunText, _step.RunText);
        driver.Bind();
        await work;
        Assert.AreEqual(UnlockScreen.S011, _step.CurrentScreen);
        Assert.IsTrue(_step.PrevCommand.CanExecute(null));
    }

    /// <summary>취소가 닿기 전에 재부팅이 시작됐으면 끝날 때까지 이 화면에 머문다.</summary>
    [ScreenTestMethod]
    public async Task Going_back_too_late_stays_until_the_reboot_ends()
    {
        OtherMode();
        await ConnectAsync();
        var release = new TaskCompletionSource();
        _wizard.Script("device reboot", async session =>
        {
            session.StepStart("driver", "read", "common.step.wait", new { mode = "Bootloader" });
            await session.ReceiveAsync();
            session.StepStart("reboot", "write", "common.step.reboot.system");
            await release.Task;
            session.Result(4, cancelRequested: true);
        });

        var work = _step.RebootToAndroidCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.RunningKind == EngineTaskKind.Read);
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(EngineTaskKind.Write, _step.RunningKind);
        Assert.AreEqual(UnlockScreen.S008, _step.CurrentScreen);

        release.SetResult();
        await work;
        Assert.AreEqual(UnlockScreen.S007, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Bootloader_reboot_waits_for_the_user()
    {
        await RebootAsync();

        Assert.AreEqual(UnlockScreen.S011, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Waiting, _step.RunStatusKind);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
        Assert.AreEqual(Text("common.reboot.driver.note"), _step.RunAppendedText);
        Assert.IsEmpty(_wizard.CallsOf("run unlock"));
        var reboot = _wizard.CallsOf("device reboot").Single();
        StringAssert.Contains(reboot, "--task=unlock --source=wizard --history=new", StringComparison.Ordinal);
        Assert.EndsWith("--to=bootloader --yes", reboot);
    }

    [ScreenTestMethod]
    [DataRow("command-failed", "common.device.failed.body")]
    [DataRow("device-not-found", "common.device.notfound.body")]
    [DataRow("timeout", "common.run.timeout.body")]
    [DataRow("device-lost", "common.run.devicelost.body")]
    [DataRow("locked", "common.run.locked.body")]
    [DataRow("history-unwritable", "common.run.history.body")]
    [DataRow("tool-missing", "common.run.toolmissing.body")]
    [DataRow("engine-exit", "common.run.engine.body")]
    public async Task Failed_bootloader_reboot_returns_to_the_connection(string reason, string bodyKey)
    {
        _wizard.Answer("device reboot", session => session.Result(1, reason));
        await RebootAsync();

        ExpectConnectFailure(bodyKey);
    }

    [ScreenTestMethod]
    public async Task Unlocking_sends_the_code_only_through_standard_input()
    {
        var received = string.Empty;
        _wizard.Script("run unlock", async session =>
        {
            received = await session.ReceiveAsync();
            session.StepStart("unlock", "write", UnlockKey);
            session.StepEnd("unlock", "write", nameKey: UnlockKey);
            session.Result(0, items: new[] { WizardFixture.Item(UnlockKey, "done"), WizardFixture.Item(RebootKey, "done") });
        });
        await UnlockAsync();

        StringAssert.Contains(received, $"\"code\":\"{Code}\"", StringComparison.Ordinal);
        Assert.IsFalse(_wizard.Engine.Calls.Any(call => call.Any(argument => argument.Contains(Code, StringComparison.OrdinalIgnoreCase))));
        var unlock = _wizard.CallsOf("run unlock").Single();
        StringAssert.Contains(unlock, "--history=h1", StringComparison.Ordinal);
        Assert.EndsWith($"--serial={WizardFixture.Serial} --code-stdin --reboot-after --yes", unlock);

        Assert.AreEqual(UnlockScreen.S013, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Done, _step.RunStatusKind);
        Assert.IsNull(_step.Secondary);
        Assert.IsEmpty(_step.CodeInput);
        Assert.IsEmpty(_step.LogLines);
        Assert.AreEqual(WizardStepState.Done, _wizard.Session.Results[0].State);
        Assert.EndsWith("h1 --outcome=done --message-key=unlock.done.body", _wizard.CallsOf("history finish").Single());

        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Done, _wizard.Session.Results[0].State);
        Assert.HasCount(1, _wizard.CallsOf("history finish"));
    }

    [ScreenTestMethod]
    [DataRow(1, "device-not-found", "unlock.failed.nodevice")]
    [DataRow(1, "uac", "common.run.uac.body")]
    [DataRow(1, "driver-failed", "common.run.driver.body")]
    [DataRow(1, "driver-missing", "common.run.driver.body")]
    [DataRow(1, "command-failed", "unlock.failed.body")]
    [DataRow(1, "timeout", "common.run.timeout.body")]
    [DataRow(1, "device-lost", "common.run.devicelost.body")]
    [DataRow(1, "locked", "common.run.locked.body")]
    [DataRow(1, "history-unwritable", "common.run.history.body")]
    [DataRow(1, "tool-missing", "common.run.toolmissing.body")]
    [DataRow(1, "engine-exit", "common.run.engine.body")]
    [DataRow(3, "user-action", "unlock.failed.body")]
    public async Task Failed_unlock_explains_the_reason(int exit, string reason, string textKey)
    {
        _wizard.Answer("run unlock", session => session.Result(exit, reason));
        await UnlockAsync();

        Assert.AreEqual(UnlockScreen.S014, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Failed, _step.RunStatusKind);
        Assert.AreEqual(Text(textKey), _step.RunText);
        Assert.AreEqual(Code, _step.CodeInput);

        await _step.RetryCommand.ExecuteAsync(null);
        Assert.HasCount(2, _wizard.CallsOf("run unlock"));
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(UnlockScreen.S007, _step.CurrentScreen);
    }

    /// <summary>언락됐는지 확인하지 못해 명령을 보내지 않았다. 항목은 이미 언락된 기기처럼 건너뜀이다.</summary>
    [ScreenTestMethod]
    public async Task Unlock_that_was_not_sent_is_not_taken_as_unlocked()
    {
        _wizard.Answer("run unlock", session => session.Result(
            1,
            "device-not-found",
            items: new[] { WizardFixture.Item(UnlockKey, "skipped"), WizardFixture.Item(RebootKey, "skipped") }));
        await UnlockAsync();

        Assert.AreEqual(UnlockScreen.S014, _step.CurrentScreen);
        Assert.AreEqual(Text("unlock.failed.nodevice"), _step.RunText);
        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Todo, _wizard.Session.Results[0].State);
    }

    [ScreenTestMethod]
    [DataRow("device-other-serial", null)]
    [DataRow("recheck", "serial")]
    public async Task Another_device_at_unlock_returns_to_the_connection(string reason, string? mismatch)
    {
        _wizard.Answer("run unlock", session => session.Result(1, reason, new { mismatch }));
        await UnlockAsync();

        ExpectConnectFailure("common.device.changed.body");
    }

    [ScreenTestMethod]
    public async Task Changed_mode_at_unlock_checks_the_connection_again()
    {
        _wizard.Answer("run unlock", session => session.Result(1, "recheck", new { mismatch = "mode" }));
        await UnlockAsync();

        Assert.AreEqual(UnlockScreen.S009, _step.CurrentScreen);
        Assert.HasCount(2, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Rejected_code_shows_the_error_until_it_is_edited()
    {
        _wizard.Answer("run unlock", session => session.Result(5, "invalid"));
        await UnlockAsync();
        _step.CheckCode();

        Assert.AreEqual(UnlockScreen.S006, _step.CurrentScreen);
        Assert.IsTrue(_step.ShowCodeError);
        _step.CodeInput = "FEDCBA9876543210";
        Assert.IsFalse(_step.ShowCodeError);
    }

    [ScreenTestMethod]
    public async Task Stopping_while_waiting_returns_without_asking_or_rebooting()
    {
        WaitForever("run unlock");
        await RebootAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(StopKind.Task, _step.StopKind);

        await _step.StopCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(UnlockScreen.S011, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Waiting, _step.RunStatusKind);
        Assert.IsEmpty(_wizard.Asked);
        Assert.HasCount(1, _wizard.CallsOf("device reboot"));
        Assert.AreEqual(WizardStepState.Todo, _wizard.Session.Results[0].State);
    }

    [ScreenTestMethod]
    public async Task Driver_consent_replaces_the_status_until_the_next_event()
    {
        var driver = new DriverScript(session => session.Result(
            0, items: new[] { WizardFixture.Item(UnlockKey, "done"), WizardFixture.Item(RebootKey, "done") }));
        _wizard.Script("run unlock", driver.RunAsync);
        await RebootAsync();
        var normal = Text("unlock.run.body");
        CollectionAssert.IsSubsetOf(DriverScript.StatusTexts, _step.RunTexts.ToArray());
        CollectionAssert.DoesNotContain(_step.RunTexts.ToArray(), DriverScript.ConsentText);

        var work = _step.NextCommand.ExecuteAsync(null);
        await driver.ApproveAsync(() => _step.RunText, normal);

        Assert.AreEqual(UnlockScreen.S012, _step.CurrentScreen);
        Assert.IsNull(_step.RunAppendedText);
        Assert.AreEqual(EngineTaskKind.Read, _step.RunningKind);
        Assert.IsTrue(_step.StopCommand.CanExecute(null));
        Assert.IsNull(_step.StatusText);
        driver.Bind();
        await work;
        Assert.AreEqual(UnlockScreen.S013, _step.CurrentScreen);
        CollectionAssert.AreEqual(
            new[] { "common.driver.log.found", "common.driver.log.ok" }, _step.LogLines.Select(line => line.Key).ToArray());
    }

    [ScreenTestMethod]
    public async Task Stopping_while_the_driver_connects_waits_without_asking()
    {
        var driver = new DriverScript(session => session.Result(
            4, items: new[] { WizardFixture.Item(UnlockKey, "skipped") }, cancelRequested: true));
        _wizard.Script("run unlock", driver.RunAsync);
        await RebootAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        await driver.ApproveAsync(() => _step.RunText, Text("unlock.run.body"));

        await _step.StopCommand.ExecuteAsync(null);
        Assert.IsEmpty(_wizard.Asked);
        Assert.IsFalse(_step.StopCommand.CanExecute(null));
        Assert.AreEqual(Text("common.status.stopping"), _step.StatusText);

        driver.Bind();
        await work;
        Assert.AreEqual(UnlockScreen.S011, _step.CurrentScreen);
        Assert.AreEqual(Text("common.reboot.driver.note"), _step.RunAppendedText);
        Assert.IsNull(_step.StatusText);
    }

    [ScreenTestMethod]
    public async Task Stopping_while_unlocking_asks_and_skips_the_reboot()
    {
        _wizard.Script("run unlock", async session =>
        {
            await session.ReceiveAsync();
            session.StepStart("unlock", "write", UnlockKey);
            await session.ReceiveAsync();
            session.Result(
                4,
                items: new[] { WizardFixture.Item(UnlockKey, "done"), WizardFixture.Item(RebootKey, "skipped") },
                cancelRequested: true);
        });
        await RebootAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.RunningKind == EngineTaskKind.Write);

        _wizard.Confirm = () => Task.FromResult(false);
        await _step.StopCommand.ExecuteAsync(null);
        Assert.IsFalse(_step.IsStopping);
        Assert.IsTrue(_step.StopCommand.CanExecute(null));

        List<string?> statuses = [];
        _step.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_step.StatusText))
            {
                statuses.Add(_step.StatusText);
            }
        };
        _wizard.Confirm = () => Task.FromResult(true);
        await _step.StopCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(Text("common.status.stopping"), statuses[0]);
        Assert.IsNull(_step.StatusText);
        Assert.AreEqual(UnlockScreen.S013, _step.CurrentScreen);
        Assert.AreEqual("unlock.done.stopped", _step.LogLines.Single().Key);
        Assert.AreEqual(StatusLineKind.Warning, _step.RunStatusKind);
        Assert.AreEqual(Text("unlock.done.body"), _step.RunText);
        Assert.AreEqual(Text("unlock.done.stopped"), _step.RunAppendedText);
    }

    [ScreenTestMethod]
    public async Task Unsaved_history_of_the_reboot_is_told_with_the_result()
    {
        _wizard.Answer("device reboot", session => session.Result(0, warnings: ["history-unsaved"]));
        await UnlockAsync();

        Assert.AreEqual(UnlockScreen.S013, _step.CurrentScreen);
        Assert.AreEqual(Text("common.run.historyunsaved.body"), _step.RunAppendedText);
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Unlocked_device_that_did_not_reboot_is_still_done(bool hasCrashed)
    {
        _wizard.Answer("run unlock", session =>
        {
            session.StepStart("unlock", "write", UnlockKey);
            session.StepEnd("unlock", "write", nameKey: hasCrashed ? null : UnlockKey);
            session.StepStart("reboot", "write", RebootKey);
            if (!hasCrashed)
            {
                session.Result(
                    2,
                    "command-failed",
                    items: new[] { WizardFixture.Item(UnlockKey, "done"), WizardFixture.Item(RebootKey, "failed") },
                    warnings: ["history-unsaved"]);
            }
        });
        await UnlockAsync();

        Assert.AreEqual(UnlockScreen.S013, _step.CurrentScreen);
        Assert.AreEqual("unlock.done.rebootfailed", _step.LogLines.Single().Key);
        Assert.AreEqual(WizardStepState.Done, _wizard.Session.Results[0].State);
        Assert.AreEqual(StatusLineKind.Warning, _step.RunStatusKind);
        Assert.AreEqual(Text("unlock.done.body"), _step.RunText);
        var note = Text("unlock.done.rebootfailed");
        Assert.AreEqual(hasCrashed ? note : $"{note}\n{Text("common.run.historyunsaved.body")}", _step.RunAppendedText);
    }

    /// <summary>언락 명령을 보내지 않았으므로 완료가 아니라 건너뜀이다. 재부팅하지 못했어도 같다.</summary>
    [ScreenTestMethod]
    [DataRow(0, "done", null)]
    [DataRow(2, "failed", "unlock.done.rebootfailed")]
    [DataRow(4, "skipped", "unlock.done.stopped")]
    public async Task Device_already_unlocked_in_the_bootloader_skips_the_step(int exit, string reboot, string? noteKey)
    {
        AlreadyUnlocked(exit, reboot);
        await UnlockAsync();

        Assert.AreEqual(UnlockScreen.S013, _step.CurrentScreen);
        Assert.AreEqual(Text("unlock.connect.unlocked.body"), _step.RunText);
        Assert.AreEqual(noteKey is null ? StatusLineKind.Done : StatusLineKind.Warning, _step.RunStatusKind);
        Assert.AreEqual(noteKey is null ? null : Text(noteKey), _step.RunAppendedText);
        Assert.AreEqual(noteKey, _step.LogLines.SingleOrDefault()?.Key);
        Assert.AreEqual(WizardStepState.Skipped, _wizard.Session.Results[0].State);
        Assert.AreEqual("done.result.skipped.unlocked", _wizard.Session.Results[0].DetailKey);
        Assert.IsEmpty(_step.CodeInput);
        Assert.EndsWith("--outcome=done --message-key=unlock.connect.unlocked.body", _wizard.CallsOf("history finish").Single());

        await _step.NextCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { 2 }, _wizard.OpenedSteps);
    }

    [ScreenTestMethod]
    [DataRow(WizardStepState.Done, WizardStepState.Done)]
    [DataRow(WizardStepState.Failed, WizardStepState.Skipped)]
    public async Task Device_already_unlocked_keeps_only_a_finished_result(WizardStepState before, WizardStepState expected)
    {
        _wizard.Session.UseDevice(WizardFixture.Serial);
        _wizard.Session.SetResult(1, before, hasChangedDevice: before == WizardStepState.Failed);
        AlreadyUnlocked(0, "done");
        await UnlockAsync();

        Assert.AreEqual(UnlockScreen.S013, _step.CurrentScreen);
        Assert.AreEqual(expected, _wizard.Session.Results[0].State);
    }

    [ScreenTestMethod]
    [DataRow(true, WizardStepState.Failed)]
    [DataRow(false, WizardStepState.Todo)]
    public async Task Leaving_a_failure_keeps_the_result_unless_unlocking_started(bool hasStarted, WizardStepState expected)
    {
        _wizard.Answer("run unlock", session =>
        {
            if (hasStarted)
            {
                session.StepStart("unlock", "write", UnlockKey);
            }

            session.Result(1, hasStarted ? "command-failed" : "device-not-found");
        });
        await UnlockAsync();
        await _step.LeaveAsync();

        Assert.AreEqual(expected, _wizard.Session.Results[0].State);
        Assert.IsNull(_wizard.Session.TargetSerial);
        Assert.IsEmpty(_step.CodeInput);
        Assert.EndsWith(
            "--outcome=failed --message-key=" + (hasStarted ? "unlock.failed.body" : "unlock.failed.nodevice"),
            _wizard.CallsOf("history finish").Single());
    }

    [ScreenTestMethod]
    public async Task Leaving_while_waiting_for_the_user_is_cancelled()
    {
        await RebootAsync();
        await _step.LeaveAsync();

        Assert.EndsWith("--outcome=cancelled", _wizard.CallsOf("history finish").Single());
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Skipping_after_a_failed_unlock_stays_failed(bool hasLeft)
    {
        _wizard.Answer("run unlock", session =>
        {
            session.StepStart("unlock", "write", UnlockKey);
            session.Result(1, "command-failed");
        });
        await UnlockAsync();
        if (hasLeft)
        {
            // 메인으로 나갔다가 다시 들어온다.
            await _step.LeaveAsync();
            _step = new UnlockStepPageViewModel(_wizard.Context) { Host = _wizard };
        }
        else
        {
            await _step.PrevCommand.ExecuteAsync(null);
            await _step.PrevCommand.ExecuteAsync(null);
            await _step.PrevCommand.ExecuteAsync(null);
            await _step.PrevCommand.ExecuteAsync(null);
        }

        await _step.SkipCommand.ExecuteAsync(null);
        await _step.LeaveAsync();

        Assert.AreEqual(WizardStepState.Failed, _wizard.Session.Results[0].State);
        CollectionAssert.AreEqual(new[] { 2 }, _wizard.OpenedSteps);
        Assert.EndsWith("--outcome=failed --message-key=unlock.failed.body", _wizard.CallsOf("history finish").Single());
    }

    [ScreenTestMethod]
    public async Task Skipping_after_an_unlock_that_never_started_is_skipped()
    {
        _wizard.Answer("run unlock", session => session.Result(1, "device-not-found"));
        await UnlockAsync();
        await _step.LeaveAsync();
        _step = new UnlockStepPageViewModel(_wizard.Context) { Host = _wizard };
        await _step.SkipCommand.ExecuteAsync(null);

        Assert.AreEqual(WizardStepState.Skipped, _wizard.Session.Results[0].State);
    }

    [ScreenTestMethod]
    public async Task Device_found_unlocked_replaces_the_failure()
    {
        _wizard.Answer("run unlock", session =>
        {
            session.StepStart("unlock", "write", UnlockKey);
            session.Result(1, "timeout");
        });
        await UnlockAsync();
        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Failed, _wizard.Session.Results[0].State);

        Info(isLocked: false, isOemAllowed: true);
        _step = new UnlockStepPageViewModel(_wizard.Context) { Host = _wizard };
        await ConnectAsync();
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(WizardStepState.Skipped, _wizard.Session.Results[0].State);
        Assert.AreEqual("done.result.skipped.unlocked", _wizard.Session.Results[0].DetailKey);
    }

    [ScreenTestMethod]
    public async Task Changing_the_language_keeps_the_screen_and_updates_the_text()
    {
        OtherMode();
        await ConnectAsync();
        var before = _step.Connection.StatusBody;
        _wizard.Strings.SetLanguage("en-US");

        Assert.AreEqual(UnlockScreen.S010, _step.CurrentScreen);
        Assert.AreNotEqual(before, _step.Connection.StatusBody);
        Assert.AreEqual(Text("common.device.reboot"), _step.Primary?.Text);
        Assert.AreEqual(Text("common.wizard.sub.connect"), _step.Subtitle);
    }

    private string Text(string key) => _wizard.Strings.Get(key);

    private void Found() => _wizard.Answer("devices wait", session => session.Result(0, data: new { device = WizardFixture.Device() }));

    private void OtherMode() => _wizard.Answer("devices wait", session => session.Result(
        1, "device-other-mode", new { device = WizardFixture.Device("fastbootd"), otherMode = "fastbootd" }));

    private void Info(bool isLocked, bool isOemAllowed) => _wizard.Answer("devices info", session => session.Result(
        0, data: new { bootloaderLocked = isLocked, oemUnlockAllowed = isOemAllowed }));

    private void AlreadyUnlocked(int exit, string reboot) => _wizard.Answer("run unlock", session => session.Result(
        exit,
        exit == 2 ? "command-failed" : null,
        new { alreadyUnlocked = true },
        new[] { WizardFixture.Item(UnlockKey, "skipped"), WizardFixture.Item(RebootKey, reboot) },
        cancelRequested: exit == 4));

    private void MissingAdb() => _wizard.Answer("dependencies check", session => session.Result(0, items: new[]
    {
        new { id = "adb", nameKey = "deps.item.adb.name", state = "missing", required = true },
        new { id = "magisk", nameKey = "deps.item.magisk.name", state = "missing", required = false },
    }));

    private void WaitForever(string command) => _wizard.Script(command, async session =>
    {
        while (!(await session.ReceiveAsync()).Contains("cancel", StringComparison.Ordinal))
        {
        }

        session.Result(4, cancelRequested: true);
    });

    private void ExpectConnectFailure(string bodyKey)
    {
        Assert.AreEqual(UnlockScreen.S010, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.Failed, _step.Connection.State);
        Assert.AreEqual(Text(bodyKey), _step.Connection.StatusBody);
    }

    private async Task NextAsync(UnlockScreen expected)
    {
        _step.IsConsentChecked = true;
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(expected, _step.CurrentScreen);
    }

    private async Task OpenCodeAsync()
    {
        await NextAsync(UnlockScreen.S005);
        await NextAsync(UnlockScreen.S006);
    }

    private async Task OpenConnectAsync()
    {
        await OpenCodeAsync();
        _step.CodeInput = "0x0123456789abcdef";
        await NextAsync(UnlockScreen.S007);
    }

    private async Task ConnectAsync()
    {
        await OpenConnectAsync();
        await _step.CheckConnectionCommand.ExecuteAsync(null);
    }

    private async Task RebootAsync()
    {
        await ConnectAsync();
        _step.IsConsentChecked = true;
        await _step.NextCommand.ExecuteAsync(null);
    }

    private async Task UnlockAsync()
    {
        await RebootAsync();
        await _step.NextCommand.ExecuteAsync(null);
    }
}
