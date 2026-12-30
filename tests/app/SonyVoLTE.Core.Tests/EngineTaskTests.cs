using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>페이지와 단계가 함께 쓰는 작업 실행기, 플래싱 결과와 세션 값.</summary>
[TestClass]
public class EngineTaskTests
{
    private WizardFixture _wizard = null!;
    private Sample _page = null!;

    [TestInitialize]
    public void Prepare()
    {
        _wizard = new WizardFixture();
        _page = new Sample(_wizard.Context);
    }

    [TestCleanup]
    public void Clean() => _wizard.Dispose();

    [ScreenTestMethod]
    public async Task Background_query_is_cancelled_without_asking()
    {
        WaitForCancel("devices list");
        EngineResult? result = null;
        var work = _page.InBackgroundAsync(async cancellation =>
            result = await _wizard.Context.Engine.QueryAsync(EngineCommand.Query("devices list"), cancellation));

        Assert.AreEqual(EngineTaskKind.None, _page.RunningKind);
        Assert.IsFalse(_page.IsBusy);
        Assert.IsTrue(await ((IDialogs)_wizard).ConfirmLeaveAsync(_page, LeaveTarget.Home));
        Assert.IsEmpty(_wizard.Asked);

        await _page.CancelRunningAsync();
        Assert.IsTrue(work.IsCompleted);
        Assert.AreEqual(EngineExit.Cancelled, result!.Exit);

        // 취소한 뒤에도 새 조회를 시작할 수 있다.
        _wizard.Answer("devices list", session => session.Result(0));
        await _page.InBackgroundAsync(async cancellation =>
            result = await _wizard.Context.Engine.QueryAsync(EngineCommand.Query("devices list"), cancellation));
        Assert.IsTrue(result.IsDone);
    }

    [ScreenTestMethod]
    [DataRow("read", "common.step.efs.backup", EngineTaskKind.Read)]
    [DataRow("write", "common.step.flash", EngineTaskKind.Write)]
    public async Task Recheck_stays_quiet_until_the_work_begins(string kind, string nameKey, EngineTaskKind expected)
    {
        var isChecked = new TaskCompletionSource();
        var isEnded = new TaskCompletionSource();
        _wizard.Script("run efs", async session =>
        {
            session.StepStart("check", "read", "common.step.recheck", historyId: "h1");
            await isChecked.Task;
            session.StepStart("work", kind, nameKey);
            await isEnded.Task;
            session.Result(0, historyId: "h1");
        });

        var work = _page.QuietlyAsync("run efs", step => step.NameKey == "common.step.efs.backup");
        await WizardFixture.WaitForAsync(() => _page.Opened.Count > 0);
        Assert.IsTrue(_page.IsBusy);
        Assert.AreEqual(EngineTaskKind.None, _page.RunningKind);

        isChecked.SetResult();
        await WizardFixture.WaitForAsync(() => _page.RunningKind == expected);
        isEnded.SetResult();
        await work;
        Assert.IsFalse(_page.IsBusy);
        Assert.AreEqual(EngineTaskKind.None, _page.RunningKind);
    }

    [ScreenTestMethod]
    public async Task History_is_known_even_if_the_engine_dies()
    {
        _wizard.Answer("run flash", session => session.StepStart("check", "read", "common.step.recheck", historyId: "h7"));

        var result = await _page.QuietlyAsync("run flash", _ => false);

        Assert.AreEqual(EngineResult.EngineExitReason, result.Reason);
        Assert.AreEqual("h7", result.HistoryId);
        CollectionAssert.Contains(_page.Opened, "h7");
    }

    [ScreenTestMethod]
    public async Task Closing_a_history_passes_nested_arguments()
    {
        _wizard.Session.KeepHistory("h1");
        await _wizard.Session.CloseHistoryAsync("partial", new Message(
            "efs.upload.partial", new Dictionary<string, object> { ["name"] = new Message("common.carrier.skt"), ["slot"] = 1 }));

        var call = _wizard.CallsOf("history finish").Single();
        StringAssert.Contains(call, "--message-key=efs.upload.partial");
        StringAssert.Contains(call, """--message-args={"name":{"key":"common.carrier.skt"},"slot":"1"}""");
    }

    [TestMethod]
    [DataRow("done", "done", true, true)]
    [DataRow("done", "failed", false, true)]
    [DataRow("done", "unknown", false, true)]
    [DataRow("unknown", "skipped", false, true)]
    [DataRow("failed", "skipped", false, false)]
    public void Flash_result_remembers_unfinished_devices(string first, string second, bool isComplete, bool hasWritten)
    {
        var slots = FlashSlots.Read(new EngineResult
        {
            Exit = EngineExit.Failed,
            Items = [Slot("init_boot_a", first), Slot("init_boot_b", second), Item("common.step.reboot.system", "failed")],
        });
        _wizard.Session.TrackFlash(WizardFixture.Serial, slots);

        Assert.AreEqual(isComplete, slots.IsComplete);
        Assert.AreEqual(hasWritten, slots.HasWritten);
        Assert.AreEqual((first, second) == ("done", "failed"), slots.IsPartial);
        Assert.AreEqual(hasWritten && !isComplete, _wizard.Session.UnfinishedFlashSerials.Contains(WizardFixture.Serial));
        Assert.AreEqual(first == "done" ? "init_boot_a" : null, slots.Written?.Partition);

        // 다시 시도해 두 슬롯을 모두 마치면 지운다.
        _wizard.Session.TrackFlash(WizardFixture.Serial, FlashSlots.Read(new EngineResult
        {
            Exit = EngineExit.Done,
            Items = [Slot("init_boot_a", "done"), Slot("init_boot_b", "done")],
        }));
        Assert.IsEmpty(_wizard.Session.UnfinishedFlashSerials);
    }

    private static EngineItem Slot(string partition, string status) => new(
        "flash-" + partition, FlashSlots.StepKey, new Dictionary<string, object> { ["partition"] = partition }, status, null, default);

    private static EngineItem Item(string nameKey, string status) =>
        new(nameKey, nameKey, new Dictionary<string, object>(), status, null, default);

    private void WaitForCancel(string command) => _wizard.Script(command, async session =>
    {
        while (await session.ReceiveAsync() != EngineMessage.Cancel)
        {
        }

        session.Result(4, cancelRequested: true);
    });

    private sealed class Sample(WizardContext context) : EngineTaskViewModel(context)
    {
        public List<string> Opened { get; } = [];

        public Task InBackgroundAsync(Func<CancellationToken, Task> work) => RunInBackgroundAsync(work);

        public async Task<EngineResult> QuietlyAsync(string command, Func<StepEvent, bool> endsQuiet)
        {
            EngineResult result = null!;
            await RunWorkAsync(
                async cancellation => result = await RunCommandAsync(
                    EngineCommand.Run(command) with { History = Context.Session.History("efs") }, cancellation),
                endsQuiet);
            return result;
        }

        protected override void ShowBar()
        {
        }

        protected override void OnHistoryOpened(string id) => Opened.Add(id);
    }
}
