using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>VoLTE 패치의 틀과 단계 결과.</summary>
[TestClass]
public class WizardTests
{
    private WizardFixture _wizard = null!;

    private WizardSession Session => _wizard.Session;

    [TestInitialize]
    public void Prepare() => _wizard = new WizardFixture();

    [TestCleanup]
    public void Clean() => _wizard.Dispose();

    [ScreenTestMethod]
    [DataRow(1)]
    [DataRow(2, WizardStepState.Done)]
    [DataRow(4, WizardStepState.Skipped, WizardStepState.Done, WizardStepState.Partial)]
    [DataRow(2, WizardStepState.Done, WizardStepState.Failed, WizardStepState.Done)]
    [DataRow(0, WizardStepState.Done, WizardStepState.Done, WizardStepState.Partial, WizardStepState.Skipped, WizardStepState.Skipped)]
    public void Entering_opens_the_first_unfinished_step(int expected, params WizardStepState[] results)
    {
        for (var index = 0; index < results.Length; index++)
        {
            Session.SetResult(index + 1, results[index]);
        }

        Assert.AreEqual(expected, Open().CurrentStep);
    }

    [ScreenTestMethod]
    [DataRow(WizardStepState.Done, WizardStepState.Skipped, WizardStepState.Done)]
    [DataRow(WizardStepState.Partial, WizardStepState.Failed, WizardStepState.Partial)]
    [DataRow(WizardStepState.Partial, WizardStepState.Done, WizardStepState.Done)]
    [DataRow(WizardStepState.Skipped, WizardStepState.Failed, WizardStepState.Failed)]
    public void Only_a_finished_run_replaces_a_finished_result(WizardStepState before, WizardStepState after, WizardStepState expected)
    {
        Session.SetResult(1, before);
        Session.SetResult(1, after);

        Assert.AreEqual(expected, Session.Results[0].State);
    }

    [ScreenTestMethod]
    public void Finished_step_that_turned_out_wrong_stays_failed_until_it_is_finished_again()
    {
        Session.UseDevice(WizardFixture.Serial);
        Session.SetResult(4, WizardStepState.Done);
        Session.FailFinished(4);
        Session.Skip(4);

        Assert.AreEqual(WizardStepState.Failed, Session.Results[3].State);
        Assert.AreEqual(WizardFixture.Serial, Session.Results[3].Serial);
        Assert.AreEqual(1, Session.FirstUnfinishedStep);

        Session.SetResult(4, WizardStepState.Done);
        Assert.AreEqual(WizardStepState.Done, Session.Results[3].State);
        Assert.IsFalse(Session.Results[3].HasChangedDevice);
    }

    [ScreenTestMethod]
    [DataRow(WizardFixture.Serial, WizardStepState.Done)]
    [DataRow("GH78TEST00F6", WizardStepState.Todo)]
    public void Another_device_starts_a_new_patch(string serial, WizardStepState expected)
    {
        Session.UseDevice(WizardFixture.Serial);
        Session.SetResult(1, WizardStepState.Done);
        Session.KeepHistory("old");
        _ = Session.CloseHistoryAsync("done");
        Session.ClearTarget();
        var group = Session.GroupId;

        Session.UseDevice(serial);

        Assert.AreEqual(expected, Session.Results[0].State);
        Assert.AreEqual(expected == WizardStepState.Done, group == Session.GroupId);
        Assert.HasCount(expected == WizardStepState.Done ? 1 : 0, Session.HistoryIds);
        Assert.AreEqual(serial, Session.TargetSerial);
    }

    [ScreenTestMethod]
    public async Task Leaving_waits_for_a_history_that_is_being_closed()
    {
        var release = new TaskCompletionSource();
        _wizard.Script("history finish", async session =>
        {
            await release.Task;
            session.Result(0);
        });
        Session.KeepHistory("h1");
        _ = Session.CloseHistoryAsync("done");

        var closing = Session.CloseHistoryAsync("cancelled");
        Assert.IsFalse(closing.IsCompleted);
        release.SetResult();
        await closing;
        Assert.HasCount(1, _wizard.CallsOf("history finish"));
    }

    [ScreenTestMethod]
    public async Task Moving_during_a_check_asks_and_cancels()
    {
        var page = Open();
        var step = (UnlockStepPageViewModel)page.Current!;
        var isCancelled = false;
        _wizard.Script("devices wait", async session =>
        {
            while (await session.ReceiveAsync() != EngineMessage.Cancel)
            {
            }

            isCancelled = true;
            session.Result(4, cancelRequested: true);
        });
        var work = CheckAsync(step);
        await WizardFixture.WaitForAsync(() => _wizard.CallsOf("devices wait").Count == 1);

        // 묻는 동안 비활성이 되면 대화상자를 닫은 뒤 포커스가 버튼으로 돌아오지 못한다.
        var staysEnabled = false;
        _wizard.Confirm = () =>
        {
            staysEnabled = page.MainCommand.CanExecute(null);
            return Task.FromResult(false);
        };
        await page.MainCommand.ExecuteAsync(null);
        Assert.IsTrue(staysEnabled);
        await page.GoToStepCommand.ExecuteAsync(3);
        Assert.AreSame(step, page.Current);
        Assert.IsFalse(isCancelled);

        _wizard.Confirm = () => Task.FromResult(true);
        await page.GoToStepCommand.ExecuteAsync(3);
        await work;
        Assert.IsTrue(isCancelled);
        Assert.AreEqual(3, page.CurrentStep);
        Assert.IsEmpty(step.CodeInput);
        CollectionAssert.AreEqual(new object[] { LeaveTarget.Home, LeaveTarget.Step, LeaveTarget.Step }, _wizard.Asked);
    }

    [ScreenTestMethod]
    public async Task Moving_without_work_does_not_ask_and_restarts_the_same_step()
    {
        var page = Open();
        var step = page.Current;

        await page.GoToStepCommand.ExecuteAsync(1);
        Assert.AreNotSame(step, page.Current);
        Assert.AreEqual(1, page.CurrentStep);

        await page.MainCommand.ExecuteAsync(null);
        Assert.AreEqual((AppPage.Home, (object?)null), _wizard.Opened.Single());
        Assert.IsEmpty(_wizard.Asked);
    }

    [ScreenTestMethod]
    public async Task Writing_blocks_moving()
    {
        var page = Open();
        var step = (UnlockStepPageViewModel)page.Current!;
        var release = new TaskCompletionSource();
        _wizard.Answer("devices wait", session => session.Result(0, data: new { device = WizardFixture.Device() }));
        _wizard.Script("device reboot", async session =>
        {
            await release.Task;
            session.Result(0);
        });
        await CheckAsync(step);
        step.IsConsentChecked = true;
        var work = step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EngineTaskKind.Write, page.RunningKind);
        Assert.IsFalse(page.MainCommand.CanExecute(null));
        Assert.IsFalse(page.GoToStepCommand.CanExecute(2));
        Assert.IsFalse(page.CanNavigateSteps);

        release.SetResult();
        await work;
        Assert.IsTrue(page.MainCommand.CanExecute(null));
        Assert.IsTrue(page.CanNavigateSteps);
    }

    [ScreenTestMethod]
    public async Task Coming_back_from_the_programs_keeps_the_step()
    {
        _wizard.GoesToDependencies = true;
        _wizard.Answer("dependencies check", session => session.Result(0, items: new[]
        {
            new { id = "adb", nameKey = "deps.item.adb.name", state = "missing", required = true },
        }));
        var page = Open();
        var step = (UnlockStepPageViewModel)page.Current!;
        await CheckAsync(step);
        page.Close();
        var target = (WizardReturnTarget)_wizard.Opened.Single().Parameter!;

        // 다녀오는 동안 언어를 바꿔도 돌아온 화면이 따라간다.
        _wizard.Strings.SetLanguage("en-US");
        Assert.AreEqual(_wizard.Strings.Get("unlock.connect.check"), step.Primary!.Text);

        _wizard.Answer("dependencies check", session => session.Result(0));
        var returned = new WizardPageViewModel(_wizard.Context, CreateStep);
        returned.Enter(target);

        Assert.AreSame(step, returned.Current);
        Assert.AreSame(returned, step.Host);
        Assert.AreEqual(UnlockScreen.S007, step.CurrentScreen);
        Assert.IsNotEmpty(step.CodeInput);
        Assert.IsNull(Session.PausedStep);

        // 돌아오면 다시 점검하므로 이제 연결을 확인한다.
        await step.CheckConnectionCommand.ExecuteAsync(null);
        Assert.HasCount(1, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public void Closed_page_stops_following_the_language()
    {
        var page = Open();
        var step = page.Current!;
        var changes = 0;
        page.Close();
        step.PropertyChanged += (_, _) => changes++;

        _wizard.Strings.SetLanguage("en-US");
        Assert.AreEqual(0, changes);
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Declining_the_programs_returns_the_focus(bool goes)
    {
        _wizard.GoesToDependencies = goes;
        _wizard.Answer("dependencies check", session => session.Result(0, items: new[]
        {
            new { id = "adb", nameKey = "deps.item.adb.name", state = "missing", required = true },
        }));
        var step = (UnlockStepPageViewModel)Open().Current!;
        List<UnlockScreen> declined = [];
        step.StartDeclined += () => declined.Add(step.CurrentScreen);
        await CheckAsync(step);

        // 작업 전 화면으로 되돌린 뒤에 알린다.
        CollectionAssert.AreEqual(goes ? [] : new[] { UnlockScreen.S007 }, declined);
    }

    [ScreenTestMethod]
    public async Task Not_coming_back_clears_the_step()
    {
        var step = new UnlockStepPageViewModel(_wizard.Context) { CodeInput = "0123456789ABCDEF" };
        Session.UseDevice(WizardFixture.Serial);
        Session.PausedStep = step;

        await Session.DropPausedStepAsync();

        Assert.IsEmpty(step.CodeInput);
        Assert.IsNull(Session.TargetSerial);
        Assert.IsNull(Session.PausedStep);
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Nothing_starts_while_the_step_is_being_left(bool isClosing)
    {
        var release = new TaskCompletionSource();
        _wizard.Script("history finish", async session =>
        {
            await release.Task;
            session.Result(0);
        });
        _wizard.Answer("devices wait", session => session.Result(0, data: new { device = WizardFixture.Device() }));
        var page = Open();
        var step = (UnlockStepPageViewModel)page.Current!;
        await CheckAsync(step);
        step.IsConsentChecked = true;
        await step.NextCommand.ExecuteAsync(null);
        Session.KeepHistory("h1");
        Assert.AreEqual(UnlockScreen.S011, step.CurrentScreen);

        page.SetClosing(true);
        Assert.IsFalse(step.NextCommand.CanExecute(null));
        page.SetClosing(false);
        Assert.IsTrue(step.NextCommand.CanExecute(null));

        if (isClosing)
        {
            page.SetClosing(true);
        }

        var leaving = isClosing ? page.CloseHistoryAsync() : page.MainCommand.ExecuteAsync(null);
        Assert.IsFalse(leaving.IsCompleted);
        Assert.IsFalse(step.NextCommand.CanExecute(null));
        Assert.IsFalse(step.PrevCommand.CanExecute(null));
        Assert.IsFalse(page.MainCommand.CanExecute(null));
        Assert.IsFalse(page.CanNavigateSteps);

        // 활성 여부와 관계없이 명령이 나가지 않는다.
        await step.NextCommand.ExecuteAsync(null);
        release.SetResult();
        await leaving;
        Assert.IsEmpty(_wizard.CallsOf("run unlock"));
        Assert.HasCount(isClosing ? 0 : 1, _wizard.Opened);
    }

    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Unlock_waits_for_the_answer_while_leaving_is_asked(bool leaves)
    {
        List<string> received = [];
        var found = new TaskCompletionSource();
        var isUnlocked = false;
        _wizard.Script("run unlock", async session =>
        {
            await session.ReceiveAsync();
            session.StepStart("wait", "read", "common.step.wait");
            await found.Task;
            do
            {
                received.Add(await session.ReceiveAsync());
            }
            while (received[^1] == EngineMessage.Hold);
            if (received[^1] == EngineMessage.Cancel)
            {
                session.Result(4, cancelRequested: true);
                return;
            }

            isUnlocked = true;
            session.StepStart("unlock", "write", "common.step.unlock");
            session.StepEnd("unlock", "write");
            session.Result(0, items: new[] { WizardFixture.Item("common.step.unlock", "done") });
        });
        _wizard.Answer("devices wait", session => session.Result(0, data: new { device = WizardFixture.Device() }));
        var page = Open();
        var step = (UnlockStepPageViewModel)page.Current!;
        await CheckAsync(step);
        step.IsConsentChecked = true;
        await step.NextCommand.ExecuteAsync(null);
        var unlocking = step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => step.RunningKind == EngineTaskKind.Read);

        var answer = new TaskCompletionSource<bool>();
        _wizard.Confirm = () => answer.Task;
        var leaving = page.MainCommand.ExecuteAsync(null);

        // 묻는 동안 기기를 찾아도 언락하지 않는다.
        found.SetResult();
        await WizardFixture.WaitForAsync(() => received.Count == 1);
        await Task.Delay(50);
        CollectionAssert.AreEqual(new[] { EngineMessage.Hold }, received);
        Assert.AreEqual(EngineTaskKind.Read, page.RunningKind);

        answer.SetResult(leaves);
        await leaving;
        await unlocking;

        // 이동할 때는 미룬 것을 풀지 않고 바로 취소한다.
        CollectionAssert.AreEqual(new[] { EngineMessage.Hold, leaves ? EngineMessage.Cancel : EngineMessage.Resume }, received);
        Assert.AreEqual(!leaves, isUnlocked);
        Assert.HasCount(leaves ? 1 : 0, _wizard.Opened);
        Assert.AreEqual(leaves ? WizardStepState.Todo : WizardStepState.Done, Session.Results[0].State);
    }

    [ScreenTestMethod]
    public async Task Opening_the_tools_closes_the_step()
    {
        var page = Open();
        Session.UseDevice(WizardFixture.Serial);
        await page.OpenToolsAsync(new ToolsTarget("V05-01-008", StartsKeepOnly: true));

        Assert.AreEqual((AppPage.Tools, new ToolsTarget("V05-01-008", StartsKeepOnly: true)), _wizard.Opened.Single());
        Assert.IsNull(Session.TargetSerial);
        Assert.IsEmpty(_wizard.Asked);
    }

    [TestMethod]
    public void Last_device_keeps_the_model_that_was_read()
    {
        Assert.AreEqual(ModelTraits.SoftbankModem | ModelTraits.PixelIms, Read(WizardFixture.KnownDevice("softbank-modem", "pixel-ims", "new-trait")).ModelTraits);
        Session.UseDevice(Read(WizardFixture.KnownDevice("softbank-modem")));
        Session.ClearTarget();
        Assert.IsTrue(Session.LastDevice!.Has(ModelTraits.SoftbankModem));

        // Fastboot 모드에서는 모델을 읽지 못한다.
        Session.UseDevice(Read(WizardFixture.Device("bootloader")));
        Assert.AreEqual(new LastDevice(WizardFixture.Serial, "Xperia TEST", ModelTraits.SoftbankModem), Session.LastDevice);

        Session.UseDevice(Read(WizardFixture.Device(serial: "HQ63TEST00K9")));
        Assert.AreEqual(new LastDevice("HQ63TEST00K9", null, null), Session.LastDevice);
        Assert.IsFalse(Session.LastDevice.Has(ModelTraits.SoftbankModem));

        static DeviceInfo Read(object device) => DeviceInfo.FromJson(System.Text.Json.JsonSerializer.SerializeToElement(device))!;
    }

    private static async Task CheckAsync(UnlockStepPageViewModel step)
    {
        step.IsConsentChecked = true;
        await step.NextCommand.ExecuteAsync(null);
        await step.NextCommand.ExecuteAsync(null);
        step.CodeInput = "0123456789ABCDEF";
        await step.NextCommand.ExecuteAsync(null);
        await step.CheckConnectionCommand.ExecuteAsync(null);
    }

    private WizardStepViewModel CreateStep(int number) => number == 1
        ? new UnlockStepPageViewModel(_wizard.Context)
        : new BlankStepViewModel(number, _wizard.Context);

    private WizardPageViewModel Open()
    {
        var page = new WizardPageViewModel(_wizard.Context, CreateStep);
        page.Enter(null);
        return page;
    }
}
