using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>5단계 부트로더 락.</summary>
[TestClass]
public class LockTests
{
    private const string LockKey = "common.step.lock";
    private const string RebootKey = "common.step.reboot.system";

    private WizardFixture _wizard = null!;
    private LockStepPageViewModel _step = null!;

    [TestInitialize]
    public void Prepare()
    {
        _wizard = new WizardFixture();
        _wizard.Answer("devices wait", session => session.Result(0, data: new { device = WizardFixture.Device() }));
        Boot("stock");
        _wizard.Answer("device reboot", session => session.Result(0, historyId: "h1"));
        _wizard.Answer("run lock", session => session.Result(
            0, items: new[] { WizardFixture.Item(LockKey, "done"), WizardFixture.Item(RebootKey, "done") }));
        _step = new LockStepPageViewModel(_wizard.Context) { Host = _wizard };
    }

    [TestCleanup]
    public void Clean() => _wizard.Dispose();

    [ScreenTestMethod]
    public async Task Intro_asks_for_consent_every_time()
    {
        Assert.AreEqual("V03-06-001", _step.ScreenId);
        Assert.AreEqual(Text("lock.agree"), _step.ConsentText);
        Assert.IsTrue(_step.MovesConsentToBody);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));

        await ConnectAsync();
        Assert.IsNull(_step.ConsentText);
        await _step.PrevCommand.ExecuteAsync(null);

        Assert.AreEqual(LockScreen.S001, _step.CurrentScreen);
        Assert.IsFalse(_step.IsConsentChecked);
        Assert.IsEmpty(_wizard.Asked);
    }

    [ScreenTestMethod]
    [DataRow(WizardStepState.Done, WizardStepState.Todo, true)]
    [DataRow(WizardStepState.Done, WizardStepState.Failed, true)]
    [DataRow(WizardStepState.Done, WizardStepState.Done, false)]
    [DataRow(WizardStepState.Todo, WizardStepState.Todo, false)]
    public void Unfinished_unrooting_is_pointed_out(WizardStepState root, WizardStepState unroot, bool isShown)
    {
        _wizard.Session.SetResult(2, root);
        _wizard.Session.SetResult(4, unroot);

        Assert.AreEqual(isShown, new LockStepPageViewModel(_wizard.Context).ShowUnrootPending);
    }

    [ScreenTestMethod]
    public async Task Skipping_shows_the_result()
    {
        await _step.SkipCommand.ExecuteAsync(null);

        Assert.AreEqual(WizardStepState.Skipped, _wizard.Session.Results[4].State);
        Assert.AreEqual("done.result.skipped.keepunlock", _wizard.Session.Results[4].DetailKey);
        CollectionAssert.AreEqual(new[] { 0 }, _wizard.OpenedSteps);
    }

    [ScreenTestMethod]
    public async Task Connection_is_checked_on_arrival()
    {
        await ConnectAsync();

        Assert.AreEqual("V03-06-002", _step.ScreenId);
        Assert.AreEqual(DeviceConnectState.Ok, _step.Connection.State);
        Assert.AreEqual(Text("lock.connect.ok.body"), _step.Connection.StatusBody);
        Assert.AreEqual(Text("lock.connect.subtitle"), _step.Subtitle);
        Assert.AreEqual("devices wait --events --mode=adb --fail-on-other-mode --timeout=60", _wizard.CallsOf("devices wait").Single());
    }

    [ScreenTestMethod]
    public async Task Cancelled_check_stays_with_a_retry()
    {
        WaitForever("devices wait");
        _step.IsConsentChecked = true;
        var work = _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(DeviceConnectState.Checking, _step.Connection.State);
        Assert.IsFalse(_step.Primary!.IsAccent);

        await _step.CancelCheckCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(LockScreen.S002, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.None, _step.Connection.State);
        Assert.AreEqual(Text("common.button.retry"), _step.Primary!.Text);
        Assert.IsTrue(_step.RetryCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Going_back_during_the_check_is_confirmed()
    {
        WaitForever("devices wait");
        _step.IsConsentChecked = true;
        var work = _step.NextCommand.ExecuteAsync(null);

        _wizard.Confirm = () => Task.FromResult(false);
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(LockScreen.S002, _step.CurrentScreen);

        _wizard.Confirm = () => Task.FromResult(true);
        await _step.PrevCommand.ExecuteAsync(null);
        await work;
        Assert.AreEqual(LockScreen.S001, _step.CurrentScreen);
        Assert.HasCount(2, _wizard.Asked);
    }

    [ScreenTestMethod]
    public async Task Missing_programs_are_shown_before_the_check()
    {
        _wizard.Answer("dependencies check", session => session.Result(
            0, items: new[] { new { id = "adb", nameKey = "deps.item.adb.name", state = "missing", required = true } }));
        _wizard.Session.StartDependencyCheck(5);
        await ConnectAsync();

        Assert.HasCount(1, _wizard.MissingItems!);
        Assert.AreEqual(LockScreen.S002, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.None, _step.Connection.State);
        Assert.IsEmpty(_wizard.CallsOf("devices wait"));

        // 설치하고 돌아오면 다시 점검하고 바로 연결을 확인한다.
        _wizard.Answer("dependencies check", session => session.Result(0));
        _wizard.Session.StartDependencyCheck(5);
        _step.Resume();
        await WizardFixture.WaitForAsync(() => _step.Connection.State == DeviceConnectState.Ok);
    }

    /// <summary>연결을 확인한 뒤 기기가 드라이버 없는 Bootloader로 바뀌면 재부팅 명령이 드라이버부터 연결한다.</summary>
    [ScreenTestMethod]
    public async Task Bootloader_reboot_that_connects_the_driver_cannot_be_left()
    {
        await ConnectAsync();
        var driver = new DriverScript(session => session.Result(0));
        _wizard.Script("device reboot", driver.RunAsync);
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.RunningKind == EngineTaskKind.Read);

        Assert.AreEqual(LockScreen.S003, _step.CurrentScreen);
        Assert.IsFalse(_step.PrevCommand.CanExecute(null));
        Assert.IsFalse(_step.NextCommand.CanExecute(null));

        await driver.ApproveAsync(() => _step.RunText, _step.RunText);
        driver.Bind();
        await work;
        Assert.AreEqual(LockScreen.S003, _step.CurrentScreen);
        Assert.IsTrue(_step.PrevCommand.CanExecute(null));
    }

    /// <summary>취소가 닿기 전에 재부팅이 시작됐으면 끝날 때까지 이 화면에 머문다.</summary>
    [ScreenTestMethod]
    public async Task Going_back_too_late_stays_until_the_reboot_ends()
    {
        _wizard.Answer("devices wait", session => session.Result(
            1, "device-other-mode", new { device = WizardFixture.Device("bootloader"), otherMode = "bootloader" }));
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
        Assert.AreEqual(LockScreen.S002, _step.CurrentScreen);

        release.SetResult();
        await work;
        Assert.AreEqual(LockScreen.S002, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow("stock", 0, "common.boot.stock")]
    [DataRow("unknown", 0, "common.lock.unverified.log.accepted")]
    [DataRow("later", 0, "common.lock.unverified.log.accepted")]
    [DataRow("stock", 1, "common.lock.unverified.log.accepted")]
    public async Task Boot_image_is_checked_before_rebooting(string state, int exit, string note)
    {
        _wizard.Answer("boot check", session => session.Result(exit, exit == 0 ? null : "command-failed", new { state }));
        _wizard.AcceptsLock = true;
        await RebootAsync();

        Assert.AreEqual(LockScreen.S003, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Waiting, _step.RunStatusKind);
        Assert.AreEqual(Text("common.reboot.driver.note"), _step.RunAppendedText);
        CollectionAssert.AreEqual(note == BootCheck.StockNote ? [] : new[] { "unverified" }, _wizard.Asked);
        Assert.EndsWith($"--serial={WizardFixture.Serial}", _wizard.CallsOf("boot check").Single());
        var reboot = _wizard.CallsOf("device reboot").Single();
        StringAssert.Contains(reboot, "--task=lock --source=wizard --history=new", StringComparison.Ordinal);
        StringAssert.Contains(reboot, "--note=" + note, StringComparison.Ordinal);
        Assert.IsEmpty(_wizard.CallsOf("run lock"));
    }

    [ScreenTestMethod]
    [DataRow("modified", "blocked")]
    [DataRow("unknown", "unverified")]
    public async Task Closing_the_boot_image_dialog_stays_and_checks_again(string state, string dialog)
    {
        Boot(state);
        var declined = 0;
        _step.NextDeclined += () => declined++;
        await RebootAsync();

        Assert.AreEqual(1, declined);
        Assert.AreEqual(LockScreen.S002, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.Ok, _step.Connection.State);
        CollectionAssert.AreEqual(new[] { dialog }, _wizard.Asked);
        Assert.IsEmpty(_wizard.CallsOf("device reboot"));
        Assert.IsEmpty(_wizard.OpenedSteps);

        // 결과를 저장하지 않으므로 다시 누르면 새로 확인한다.
        Boot("stock");
        await _step.NextCommand.ExecuteAsync(null);
        Assert.HasCount(2, _wizard.CallsOf("boot check"));
        Assert.AreEqual(LockScreen.S003, _step.CurrentScreen);
        StringAssert.Contains(_wizard.CallsOf("device reboot").Single(), "--note=common.boot.stock", StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    public async Task Device_that_is_not_stock_can_go_to_unrooting()
    {
        _wizard.Answer("boot check", session => session.Result(
            0, data: new { state = "modified", cause = "digest", partitions = new[] { "init_boot" } }));
        _wizard.AcceptsLock = true;
        var isDeclined = false;
        _step.NextDeclined += () => isDeclined = true;
        await RebootAsync();

        CollectionAssert.AreEqual(new[] { "init_boot" }, _wizard.ShownBoot!.Partitions.ToArray());
        CollectionAssert.AreEqual(new[] { 4 }, _wizard.OpenedSteps);
        Assert.IsFalse(isDeclined);
        Assert.IsEmpty(_wizard.CallsOf("device reboot"));
        Assert.IsTrue(_wizard.Session.Results.All(result => result.State == WizardStepState.Todo));
    }

    [ScreenTestMethod]
    public async Task Boot_check_is_cancelled_without_asking()
    {
        WaitForever("boot check");
        await ConnectAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _wizard.CallsOf("boot check").Count == 1);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));

        await _step.PrevCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(LockScreen.S001, _step.CurrentScreen);
        Assert.IsEmpty(_wizard.Asked);
        Assert.IsEmpty(_wizard.CallsOf("device reboot"));
    }

    [ScreenTestMethod]
    [DataRow("command-failed", "common.device.failed.body")]
    [DataRow("device-not-found", "common.device.notfound.body")]
    [DataRow("timeout", "common.run.timeout.body")]
    [DataRow("locked", "common.run.locked.body")]
    public async Task Failed_reboot_returns_to_the_connection(string reason, string bodyKey)
    {
        _wizard.Answer("device reboot", session => session.Result(1, reason));
        await RebootAsync();

        Assert.AreEqual(LockScreen.S002, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.Failed, _step.Connection.State);
        Assert.AreEqual(Text(bodyKey), _step.Connection.StatusBody);
        Assert.HasCount(1, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Unsaved_history_of_the_reboot_is_told_with_the_result()
    {
        _wizard.Answer("device reboot", session => session.Result(0, warnings: ["history-unsaved"]));
        await LockAsync();

        Assert.AreEqual(LockScreen.S005, _step.CurrentScreen);
        Assert.AreEqual(Text("common.run.historyunsaved.body"), _step.RunAppendedText);
    }

    [ScreenTestMethod]
    public async Task Locking_finishes_the_step()
    {
        await LockAsync();

        Assert.AreEqual(LockScreen.S005, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Done, _step.RunStatusKind);
        Assert.AreEqual(Text("lock.done.body"), _step.RunText);
        Assert.IsNull(_step.Secondary);
        Assert.IsEmpty(_step.LogLines);
        Assert.AreEqual(WizardStepState.Done, _wizard.Session.Results[4].State);
        var run = _wizard.CallsOf("run lock").Single();
        StringAssert.Contains(run, "--history=h1", StringComparison.Ordinal);
        Assert.EndsWith($"--serial={WizardFixture.Serial} --reboot-after --allow-unverified --yes", run);
        Assert.EndsWith("h1 --outcome=done --message-key=lock.done.body", _wizard.CallsOf("history finish").Single());

        await _step.NextCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { 0 }, _wizard.OpenedSteps);
    }

    [ScreenTestMethod]
    [DataRow(4, null, "skipped", "lock.done.stopped")]
    [DataRow(2, "command-failed", "failed", "lock.done.rebootfailed")]
    public async Task Locked_device_that_did_not_restart_is_noted_in_the_status_and_the_log(int exit, string? reason, string reboot, string key)
    {
        _wizard.Answer("run lock", session => session.Result(
            exit, reason, items: new[] { WizardFixture.Item(LockKey, "done"), WizardFixture.Item(RebootKey, reboot) }));
        await LockAsync();

        Assert.AreEqual(LockScreen.S005, _step.CurrentScreen);
        Assert.AreEqual(key, _step.LogLines.Single().Key);
        Assert.AreEqual(StatusLineKind.Warning, _step.RunStatusKind);
        Assert.AreEqual(Text("lock.done.body"), _step.RunText);
        Assert.AreEqual(Text(key), _step.RunAppendedText);
        Assert.AreEqual(WizardStepState.Done, _wizard.Session.Results[4].State);
    }

    [ScreenTestMethod]
    [DataRow("command-failed", "lock.failed.body")]
    [DataRow("device-not-found", "lock.failed.nodevice")]
    [DataRow("uac", "common.run.uac.body")]
    [DataRow("driver-failed", "common.run.driver.body")]
    [DataRow("driver-missing", "common.run.driver.body")]
    [DataRow("timeout", "common.run.timeout.body")]
    [DataRow("device-lost", "common.run.devicelost.body")]
    [DataRow("history-unwritable", "common.run.history.body")]
    [DataRow("tool-missing", "common.run.toolmissing.body")]
    [DataRow("engine-exit", "common.run.engine.body")]
    public async Task Failed_lock_explains_the_reason_and_can_be_retried(string reason, string bodyKey)
    {
        _wizard.Answer("run lock", session => session.Result(1, reason));
        await LockAsync();

        Assert.AreEqual(LockScreen.S006, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Failed, _step.RunStatusKind);
        Assert.AreEqual(Text(bodyKey), _step.RunText);

        await _step.RetryCommand.ExecuteAsync(null);
        Assert.HasCount(2, _wizard.CallsOf("run lock"));
        Assert.HasCount(1, _wizard.CallsOf("device reboot"));

        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(LockScreen.S002, _step.CurrentScreen);
        Assert.HasCount(2, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    [DataRow("device-other-serial", null)]
    [DataRow("recheck", "serial")]
    public async Task Another_device_is_refused(string reason, string? mismatch)
    {
        _wizard.Answer("run lock", session => session.Result(1, reason, mismatch is null ? null : new { mismatch }));
        await LockAsync();

        Assert.AreEqual(LockScreen.S002, _step.CurrentScreen);
        Assert.AreEqual(Text("common.device.changed.body"), _step.Connection.StatusBody);
        Assert.HasCount(1, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Device_that_left_the_bootloader_is_checked_again()
    {
        _wizard.Answer("run lock", session => session.Result(1, "recheck", new { mismatch = "mode" }));
        await LockAsync();

        Assert.AreEqual(LockScreen.S002, _step.CurrentScreen);
        Assert.AreEqual(DeviceConnectState.Ok, _step.Connection.State);
        Assert.HasCount(2, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Stopping_before_the_lock_keeps_the_bootloader_mode()
    {
        _wizard.Script("run lock", async session =>
        {
            session.StepStart("wait", "read");
            await session.ReceiveAsync();
            session.Result(4, items: new[] { WizardFixture.Item(LockKey, "skipped") }, cancelRequested: true);
        });
        await RebootAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(LockScreen.S004, _step.CurrentScreen);
        Assert.AreEqual(StopKind.Task, _step.StopKind);

        await _step.StopCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(LockScreen.S003, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Waiting, _step.RunStatusKind);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
        Assert.HasCount(1, _wizard.CallsOf("device reboot"));
        Assert.IsEmpty(_wizard.Asked);
        Assert.AreEqual(WizardStepState.Todo, _wizard.Session.Results[4].State);
    }

    [ScreenTestMethod]
    public async Task Driver_consent_replaces_the_status_until_the_next_event()
    {
        var driver = new DriverScript(session => session.Result(
            0, items: new[] { WizardFixture.Item(LockKey, "done"), WizardFixture.Item(RebootKey, "done") }));
        _wizard.Script("run lock", driver.RunAsync);
        await RebootAsync();
        CollectionAssert.IsSubsetOf(DriverScript.StatusTexts, _step.RunTexts.ToArray());
        CollectionAssert.DoesNotContain(_step.RunTexts.ToArray(), DriverScript.ConsentText);

        var work = _step.NextCommand.ExecuteAsync(null);
        await driver.ApproveAsync(() => _step.RunText, Text("lock.run.body"));

        Assert.AreEqual(LockScreen.S004, _step.CurrentScreen);
        Assert.IsNull(_step.RunAppendedText);
        Assert.IsTrue(_step.StopCommand.CanExecute(null));
        driver.Bind();
        await work;
        Assert.AreEqual(LockScreen.S005, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Leaving_after_a_failed_write_fails_the_step()
    {
        _wizard.Script("run lock", session =>
        {
            session.StepStart("lock", "write", LockKey);
            session.StepEnd("lock", "write", "failed", LockKey);
            session.Result(1, "command-failed", items: new[] { WizardFixture.Item(LockKey, "failed") });
            return Task.CompletedTask;
        });
        await LockAsync();
        await _step.LeaveAsync();

        Assert.AreEqual(WizardStepState.Failed, _wizard.Session.Results[4].State);
        StringAssert.Contains(
            _wizard.CallsOf("history finish").Single(), "--outcome=failed --message-key=lock.failed.body", StringComparison.Ordinal);

        // 다시 들어와 건너뛰어도 실패로 남는다.
        _step = new LockStepPageViewModel(_wizard.Context) { Host = _wizard };
        await _step.SkipCommand.ExecuteAsync(null);
        Assert.AreEqual(WizardStepState.Failed, _wizard.Session.Results[4].State);
        CollectionAssert.AreEqual(new[] { 0 }, _wizard.OpenedSteps);
    }

    private string Text(string key) => _wizard.Strings.Get(key);

    private void Boot(string state) => _wizard.Answer("boot check", session => session.Result(0, data: new { state }));

    private void WaitForever(string command) => _wizard.Script(command, async session =>
    {
        while (!(await session.ReceiveAsync()).Contains("cancel", StringComparison.Ordinal))
        {
        }

        session.Result(4, cancelRequested: true);
    });

    private async Task ConnectAsync()
    {
        _step.IsConsentChecked = true;
        await _step.NextCommand.ExecuteAsync(null);
    }

    private async Task RebootAsync()
    {
        await ConnectAsync();
        await _step.NextCommand.ExecuteAsync(null);
    }

    private async Task LockAsync()
    {
        await RebootAsync();
        await _step.NextCommand.ExecuteAsync(null);
    }
}
