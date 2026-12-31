using System.Text.RegularExpressions;
using SonyVoLTE.Core.Advanced;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

/// <summary>고급 모드(V04-01)의 활성 조건, 실행, 결과와 이동. 언락 코드는 명백한 예시 값이다.</summary>
[TestClass]
public sealed class AdvancedTests
{
    private const string Code = "0123456789ABCDEF";
    private const string RebootKey = "common.step.reboot.system";
    private const string WaitKey = "common.step.wait";
    private const string VolteKey = "common.step.volte";
    private const string FlashKey = "common.step.flash";

    private static readonly Strings Texts = Shipped.Strings("ko-KR");

    private AdvancedFixture _shell = null!;

    private AdvancedPageViewModel Page => _shell.Page;

    private IEnumerable<string> NoteKeys => Page.Notes.Select(note => note.Text?.Key ?? "-");

    [TestInitialize]
    public void Prepare() => _shell = new AdvancedFixture();

    [TestCleanup]
    public void Clean() => _shell.Dispose();

    // 페이지, 대상 기기와 필수 프로그램

    [ScreenTestMethod]
    [DataRow(null, AdvancedScreen.S004)]
    [DataRow("V04-01-010", AdvancedScreen.S010)]
    [DataRow("V04-01-999", AdvancedScreen.S004)]
    public async Task Opens_the_requested_feature(string? screenId, AdvancedScreen expected)
    {
        await _shell.OpenAsync(screenId!);

        Assert.AreEqual(expected, Page.CurrentScreen);
        Assert.IsFalse(Page.EntersByAction);
        Assert.HasCount(1, _shell.CallsOf("dependencies check"));
        Assert.HasCount(1, _shell.CallsOf("patches status"));
    }

    [ScreenTestMethod]
    [DataRow("V04-01-005", "adb,bootloader,fastbootd", "")]
    [DataRow("V04-01-006", "adb,bootloader", "adv.bootloader.need.bootloader")]
    [DataRow("V04-01-007", "fastbootd", "adv.flash.need.fastboot")]
    [DataRow("V04-01-010", "adb", "adv.efs.need.adb")]
    [DataRow("V04-01-012", "adb", "adv.efs.need.adb")]
    [DataRow("V04-01-013", "adb", "adv.efs.need.adb")]
    public async Task Each_feature_takes_only_its_modes(string screenId, string allowed, string needKey)
    {
        await _shell.OpenAsync(screenId);
        FillInputs();
        foreach (var mode in new[] { "adb", "bootloader", "fastbootd", "recovery" })
        {
            _shell.Show(AdvancedFixture.Device(mode));
            await Page.Monitor.RefreshAsync();
            await WizardFixture.WaitForAsync(() => Page.Diag.CommandText.Length > 0 || screenId != "V04-01-012");

            var isAllowed = allowed.Split(',').Contains(mode);
            Assert.AreEqual(isAllowed && screenId != "V04-01-007", Page.RunCommand.CanExecute(null), mode);
            string[] needs = isAllowed || mode == "recovery" || needKey.Length == 0 ? [] : [needKey];
            CollectionAssert.AreEqual(needs, Page.NeedKeys.ToArray(), mode);
        }
    }

    [ScreenTestMethod]
    [DataRow("adb", "install", "V04-01-005,V04-01-006,V04-01-007,V04-01-010,V04-01-012,V04-01-013", AppPage.Dependencies)]
    [DataRow("driver", "install", "V04-01-010,V04-01-012", AppPage.Dependencies)]
    [DataRow("efstools", "bundled", "V04-01-010", AppPage.Settings)]
    public async Task A_missing_tool_blocks_only_the_features_that_need_it(string id, string kind, string blocked, AppPage page)
    {
        _shell.Answer("dependencies check", session => session.Result(0, items: new[] { AdvancedFixture.Tool(id, kind) }));
        await _shell.OpenAsync("V04-01-004");
        await WizardFixture.WaitForAsync(() => _shell.CallsOf("dependencies check").Count == 1);
        foreach (var feature in Page.Groups.SelectMany(group => group.Items).ToList())
        {
            await Page.SelectFeatureCommand.ExecuteAsync(feature);
            Assert.AreEqual(blocked.Split(',').Contains(feature.ScreenId), Page.HasMissingTool, feature.ScreenId);
            if (Page.HasMissingTool)
            {
                Assert.AreNotEqual(string.Empty, Page.MissingToolText);
                Assert.DoesNotStartWith("adv.", Page.MissingToolText);
                Assert.IsFalse(Page.RunCommand.CanExecute(null));
            }
        }

        await Page.SelectFeatureCommand.ExecuteAsync(Page.Groups.SelectMany(group => group.Items).First(item => blocked.Contains(item.ScreenId, StringComparison.Ordinal)));
        await Page.OpenMissingToolCommand.ExecuteAsync(null);
        Assert.AreEqual(page, _shell.Opened.Single().Page);
    }

    [ScreenTestMethod]
    [DataRow("driver", "installed", "필수 드라이버 — PC를 다시 시작한 후 사용할 수 있습니다.")]
    [DataRow("driver", "missing", "필수 드라이버 — PC를 다시 시작한 후 사용할 수 있습니다.")]
    public async Task A_tool_waiting_for_a_restart_is_not_reported_as_missing(string id, string state, string text)
    {
        _shell.Answer("dependencies check", session => session.Result(
            0, items: new[] { AdvancedFixture.Tool(id, state: state, rebootPending: true) }));
        await _shell.OpenAsync("V04-01-010");
        Page.Efs.Sim1 = Carrier.Skt;
        await WizardFixture.WaitForAsync(() => Page.HasMissingTool);

        Assert.AreEqual(text, Page.MissingToolText);
        Assert.AreEqual(Texts.Get("common.page.deps"), Page.MissingToolLinkText);
        Assert.IsFalse(Page.RunCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow("bootloader", "no-driver", false, true)]
    [DataRow("fastbootd", "no-driver", false, false)]
    [DataRow("fastbootd", "no-driver", true, true)]
    [DataRow("fastbootd", "device", true, false)]
    public async Task Bootloader_that_looks_like_fastboot_is_taken_only_for_flashing(
        string mode, string state, bool isFlashing, bool canRun)
    {
        _shell.Show(AdvancedFixture.Device(mode, state: state));
        await _shell.OpenAsync("V04-01-006");
        Page.Bootloader.IsAgreed = true;
        Page.Bootloader.UseFlashing = isFlashing;

        Assert.AreEqual(canRun, Page.RunCommand.CanExecute(null));
        CollectionAssert.AreEqual(canRun ? [] : new[] { "adv.bootloader.need.bootloader" }, Page.NeedKeys.ToArray());
    }

    [ScreenTestMethod]
    public async Task Fastboot_that_looks_like_bootloader_can_be_chosen_among_several()
    {
        _shell.Show(
            AdvancedFixture.Device("fastbootd", "SERIAL-A", "no-driver"), AdvancedFixture.Device("fastbootd", "SERIAL-B", "no-driver"));
        await _shell.OpenAsync("V04-01-006");
        Page.Bootloader.IsAgreed = true;
        Page.Bootloader.UseFlashing = true;
        _shell.PickedSerial = "SERIAL-B";
        await _shell.RunAsync();

        Assert.Contains("--serial=SERIAL-B", _shell.CallsOf("run unlock").Single());
    }

    [ScreenTestMethod]
    public async Task Asks_which_device_to_use_when_there_are_several()
    {
        _shell.Show(AdvancedFixture.Device(serial: "SERIAL-A"), AdvancedFixture.Device(serial: "SERIAL-B"));
        _shell.Answer("device reboot", session => session.Result(0));
        await _shell.OpenAsync("V04-01-005");

        await _shell.RunAsync();
        Assert.AreEqual(AdvancedScreen.S005, Page.CurrentScreen);
        Assert.HasCount(2, _shell.OfferedDevices!);
        Assert.HasCount(0, _shell.CallsOf("device reboot"));

        _shell.PickedSerial = "SERIAL-B";
        await _shell.RunAsync();
        Assert.Contains("--serial=SERIAL-B", _shell.CallsOf("device reboot").Single());
        Assert.AreEqual("SERIAL-B", Page.Monitor.Target?.Serial);
    }

    [ScreenTestMethod]
    public async Task Device_table_shows_what_each_tool_found()
    {
        await _shell.OpenAsync("V04-01-004");
        Assert.AreEqual("Fastboot 연결된 기기 없음", Page.Devices.EmptyLines.Single());

        _shell.Show(AdvancedFixture.Device("bootloader", state: "no-driver"));
        await Page.RefreshCommand.ExecuteAsync(null);
        Assert.AreEqual("ADB 연결된 기기 없음", Page.Devices.EmptyLines.Single());
        Assert.IsTrue(Page.Monitor.Devices.Single().IsSelectable);

        _shell.Answer("devices list", session => session.Result(1, "tool-missing"));
        await Page.RefreshCommand.ExecuteAsync(null);
        StringAssert.StartsWith(Page.Devices.ErrorText, "ADB 또는 Fastboot");
        Assert.AreEqual("필수 프로그램 설치", Page.Devices.ErrorLinkText);

        _shell.Answer("devices list", session => session.Result(1, "timeout"));
        await Page.RefreshCommand.ExecuteAsync(null);
        Assert.AreNotEqual(string.Empty, Page.Devices.ErrorText);
        Assert.IsNull(Page.Devices.ErrorLinkText);
    }

    // 재부팅과 공통 흐름

    [ScreenTestMethod]
    [DataRow(RebootTarget.System, "", "adb reboot", "--to=system --yes --wait=180")]
    [DataRow(RebootTarget.Bootloader, "", "adb reboot bootloader", "--to=bootloader --yes --wait=60")]
    [DataRow(RebootTarget.Fastboot, "", "adb reboot fastboot", "--to=fastboot --yes --wait=60")]
    [DataRow(RebootTarget.Recovery, "", "adb reboot recovery", "--to=recovery --yes")]
    [DataRow(RebootTarget.Custom, "edl", "adb reboot edl", "--to=edl --yes")]
    [DataRow(RebootTarget.Custom, "system", "adb reboot", "--to=system --yes")]
    public async Task Reboot_sends_the_shown_command(RebootTarget target, string custom, string shown, string arguments)
    {
        _shell.Answer("device reboot", session => session.Result(0));
        await _shell.OpenAsync("V04-01-005");
        Page.Reboot.Target = target;
        Page.Reboot.CustomValue = custom;
        Assert.AreEqual(shown, Page.Reboot.CommandText);

        await _shell.RunAsync();

        var call = _shell.CallsOf("device reboot").Single();
        Assert.Contains(arguments, call);
        Assert.AreEqual(target is RebootTarget.Recovery or RebootTarget.Custom, !call.Contains("--wait=", StringComparison.Ordinal));
        Assert.Contains("--task=adv.reboot", call);
        Assert.HasCount(0, _shell.Requests);
    }

    [ScreenTestMethod]
    [DataRow("adb", "a", "A")]
    [DataRow("adb", "b", "B")]
    [DataRow("adb", null, "확인 불가")]
    [DataRow("bootloader", "b", "B")]
    [DataRow("fastbootd", null, "확인 불가")]
    public async Task Reboot_shows_the_boot_slot_of_the_target(string mode, string? slot, string shown)
    {
        _shell.Show(SlotDevice(mode, slot));
        await _shell.OpenAsync("V04-01-005");

        Assert.AreEqual("부팅 슬롯", Page.ExtraLabel);
        Assert.AreEqual(shown, Page.ExtraText);
        Assert.IsTrue(Page.RunCommand.CanExecute(null));
        Assert.AreEqual(mode == "adb" ? "adb reboot" : "fastboot reboot", Page.Reboot.CommandText);

        await Page.SelectFeatureCommand.ExecuteAsync(Page.Volte);
        Assert.IsEmpty(Page.ExtraLabel);
    }

    [ScreenTestMethod]
    public async Task Boot_slot_follows_the_device_and_is_hidden_without_a_target()
    {
        _shell.Show(SlotDevice("adb", "a"));
        await _shell.OpenAsync("V04-01-005");
        List<string?> changes = [];
        Page.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        _shell.Show(SlotDevice("bootloader", "b"));
        await Page.Monitor.RefreshAsync();
        Assert.AreEqual("B", Page.ExtraText);
        Assert.Contains(nameof(Page.ExtraText), changes);
        Assert.Contains(nameof(Page.ExtraLabel), changes);

        foreach (var devices in new object[][]
        {
            [],
            [SlotDevice("adb", null, state: "unauthorized")],
            [SlotDevice("adb", null, state: "offline")],
            [SlotDevice("recovery", "a")],
            [SlotDevice("bootloader", null, state: "no-driver")],
            [SlotDevice("adb", "a", "SERIAL-A"), SlotDevice("adb", "b", "SERIAL-B")],
        })
        {
            _shell.Show(devices);
            await Page.Monitor.RefreshAsync();
            Assert.IsEmpty(Page.ExtraLabel);
            Assert.IsEmpty(Page.ExtraText);
        }

        Page.Monitor.Choose("SERIAL-B");
        Assert.AreEqual("B", Page.ExtraText);
    }

    [ScreenTestMethod]
    [DataRow("", false, false)]
    [DataRow("edl", true, false)]
    [DataRow("EDL", false, true)]
    [DataRow("a b", false, true)]
    [DataRow("a;b", false, true)]
    [DataRow("-w", false, true)]
    [DataRow("oem-78", true, false)]
    public async Task Custom_reboot_target_is_checked(string value, bool canRun, bool hasError)
    {
        await _shell.OpenAsync("V04-01-005");
        Page.Reboot.Target = RebootTarget.Custom;
        Page.Reboot.CustomValue = value;

        Assert.AreEqual(canRun, Page.RunCommand.CanExecute(null));
        Assert.AreEqual(hasError, Page.Reboot.CustomErrorText.Length > 0);
    }

    [ScreenTestMethod]
    [DataRow("done", StatusLineKind.Done, "adv.reboot.result.reconnected")]
    [DataRow("skipped", StatusLineKind.Done, "adv.reboot.result.sent")]
    [DataRow("failed", StatusLineKind.Warning, "adv.reboot.result.timeout")]
    public async Task Reboot_succeeds_even_if_the_device_does_not_return(string wait, StatusLineKind kind, string key)
    {
        _shell.Answer("device reboot", session => session.Result(
            wait == "done" ? 0 : wait == "skipped" ? 4 : 2,
            wait == "failed" ? "timeout" : null,
            items: new[] { AdvancedFixture.Item(RebootKey, "done"), AdvancedFixture.Item(WaitKey, wait) },
            historyId: "h1"));
        await _shell.OpenAsync("V04-01-005");
        await _shell.RunAsync();

        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
        Assert.AreEqual(kind, Page.RunStatusKind);
        AssertRunText(key);
        await Page.CloseHistoryAsync();
        Assert.Contains("--outcome=done", _shell.CallsOf("history finish").Single());
    }

    /// <summary>다시 연결된 뒤에 드라이버를 연결하지 못해도 재부팅은 했다.</summary>
    [ScreenTestMethod]
    [DataRow("uac")]
    [DataRow("driver-failed")]
    [DataRow("driver-missing")]
    [DataRow("locked")]
    public async Task Reboot_without_a_driver_is_told_as_a_warning(string reason)
    {
        _shell.Answer("device reboot", session => session.Result(
            1, reason, items: new[] { AdvancedFixture.Item(RebootKey, "done"), AdvancedFixture.Item(WaitKey, "failed") }));
        await _shell.OpenAsync("V04-01-005");
        await _shell.RunAsync();

        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Warning, Page.RunStatusKind);
        AssertRunText("adv.reboot.result.driver");
    }

    [ScreenTestMethod]
    public async Task Driver_connected_before_the_reboot_is_not_taken_as_the_reconnection()
    {
        var driver = new DriverScript(session =>
        {
            session.StepStart("reboot", "write", RebootKey);
            session.StepStart("wait", "read", WaitKey);
            session.Result(2, "device-not-found", items: new[]
            {
                AdvancedFixture.Item(WaitKey, "done"), AdvancedFixture.Item(RebootKey, "done"), AdvancedFixture.Item(WaitKey, "failed"),
            });
        });
        _shell.Script("device reboot", driver.RunAsync);
        _shell.Show(AdvancedFixture.Device("bootloader", state: "no-driver"));
        await _shell.OpenAsync("V04-01-005");

        var running = _shell.RunAsync();
        await driver.ApproveAsync(() => Page.RunText, Texts.Get("common.flash.status.rebooting"));
        Assert.AreEqual(EngineTaskKind.Read, Page.RunningKind);
        driver.Bind();
        await running;

        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
        AssertRunText("adv.reboot.result.timeout");
    }

    [ScreenTestMethod]
    [DataRow("V04-01-006", "run unlock", "adv.bootloader.run.reboot")]
    [DataRow("V04-01-007", "run flash", "adv.reboot.run.wait")]
    public async Task Driver_consent_replaces_the_status_until_the_next_event(string screenId, string command, string normalKey)
    {
        var driver = new DriverScript(session => session.Result(4));
        _shell.Script(command, driver.RunAsync);
        if (screenId == "V04-01-007")
        {
            await OpenFlashAsync();
            Page.Flash.InitBootA.IsChecked = true;
        }
        else
        {
            await _shell.OpenAsync(screenId);
            Page.Bootloader.IsAgreed = true;
        }

        var running = _shell.RunAsync();
        await driver.ApproveAsync(() => Page.RunText, Texts.Get(normalKey));

        // 연결하는 중의 중지는 묻지 않고 연결이 끝난 뒤 멈춘다.
        await Page.StopCommand.ExecuteAsync(null);
        Assert.HasCount(0, _shell.Asked);
        Assert.IsFalse(Page.StopCommand.CanExecute(null));
        Assert.AreEqual(Texts.Get("common.status.stopping"), Page.StatusText);
        driver.Bind();
        await running;
        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);
        AssertRunText("adv.fail.stopped");
    }

    [ScreenTestMethod]
    [DataRow("uac", "common.run.uac.body", 0)]
    [DataRow("driver-failed", "common.run.driver.body", 1)]
    [DataRow("driver-missing", "common.run.driver.body", 1)]
    [DataRow("timeout", "common.run.timeout.body", 2)]
    [DataRow("device-lost", "common.run.devicelost.body", 2)]
    [DataRow("device-not-found", "common.device.failed.title", 0)]
    [DataRow("unauthorized", "common.device.failed.title", 0)]
    [DataRow("recheck", "common.device.failed.title", 0)]
    [DataRow("tool-missing", "common.run.toolmissing.body", 0)]
    [DataRow("locked", "common.run.locked.body", 0)]
    [DataRow("history-unwritable", "common.run.history.body", 0)]
    [DataRow("save-failed", "common.run.savefailed.body", 0)]
    [DataRow("command-failed", "adv.fail.title", 2)]
    public async Task Failure_text_follows_the_reason(string reason, string key, int causes)
    {
        _shell.Answer("device reboot", session => session.Result(1, reason));
        await _shell.OpenAsync("V04-01-005");
        await _shell.RunAsync();

        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Failed, Page.RunStatusKind);
        AssertRunText(key);
        Assert.HasCount(causes, Page.Causes);
        Assert.IsNotNull(Page.Secondary);
        Assert.IsTrue(Page.RetryCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Retry_runs_the_same_input_and_ok_returns_to_it()
    {
        var exit = 1;
        _shell.Answer("device reboot", session => session.Result(exit));
        await _shell.OpenAsync("V04-01-005");
        Page.Reboot.Target = RebootTarget.Recovery;
        await _shell.RunAsync();

        exit = 0;
        await Page.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
        Assert.IsTrue(_shell.CallsOf("device reboot").All(call => call.Contains("--to=recovery", StringComparison.Ordinal)));

        Page.ConfirmResultCommand.Execute(null);
        Assert.AreEqual(AdvancedScreen.S005, Page.CurrentScreen);
        Assert.IsTrue(Page.EntersByAction);
        Assert.AreEqual(RebootTarget.System, Page.Reboot.Target);
    }

    [ScreenTestMethod]
    public async Task Writing_locks_the_page_and_waiting_does_not()
    {
        var next = new TaskCompletionSource();
        _shell.Script("device reboot", async session =>
        {
            session.StepStart("reboot", "write", RebootKey);
            await next.Task;
            session.StepEnd("reboot", "write");
            session.StepStart("wait", "read", WaitKey);
            await session.ReceiveAsync();
            session.Result(4, items: new[] { AdvancedFixture.Item(RebootKey, "done"), AdvancedFixture.Item(WaitKey, "skipped") });
        });
        await _shell.OpenAsync("V04-01-005");
        var running = _shell.RunAsync();
        await WizardFixture.WaitForAsync(() => Page.RunningKind == EngineTaskKind.Write);

        Assert.AreEqual(AdvancedScreen.S014, Page.CurrentScreen);
        Assert.IsFalse(Page.IsListEnabled);
        Assert.IsFalse(Page.MainCommand.CanExecute(null));
        Assert.IsTrue(Page.Monitor.IsPaused);
        Assert.IsFalse(Page.HasProgress);

        next.SetResult();
        await WizardFixture.WaitForAsync(() => IsRunText("adv.reboot.run.wait"));
        Assert.IsTrue(Page.IsListEnabled);

        // 대기는 조회라 묻지 않고 멈춘다.
        await Page.StopCommand.ExecuteAsync(null);
        await running;
        Assert.HasCount(0, _shell.Asked);
        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
        AssertRunText("adv.reboot.result.sent");
    }

    [ScreenTestMethod]
    public async Task Leaving_while_waiting_asks_first()
    {
        _shell.Script("device reboot", async session =>
        {
            session.StepStart("reboot", "write", RebootKey);
            session.StepStart("wait", "read", WaitKey);
            await session.ReceiveAsync();
            session.Result(4);
        });
        await _shell.OpenAsync("V04-01-005");
        var running = _shell.RunAsync();
        await WizardFixture.WaitForAsync(() => Page.RunningKind == EngineTaskKind.Read && IsRunText("adv.reboot.run.wait"));

        _shell.Confirm = () => Task.FromResult(false);
        await Page.SelectFeatureCommand.ExecuteAsync(Page.Sin);
        Assert.AreEqual(AdvancedScreen.S014, Page.CurrentScreen);

        _shell.Confirm = () => Task.FromResult(true);
        await Page.SelectFeatureCommand.ExecuteAsync(Page.Sin);
        await running;
        Assert.AreEqual(AdvancedScreen.S011, Page.CurrentScreen);
        CollectionAssert.AreEqual(new object[] { LeaveTarget.Page, LeaveTarget.Page }, _shell.Asked);
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Leaving_stays_when_the_write_has_started(bool goesHome)
    {
        var next = new TaskCompletionSource();
        _shell.Script("run volte", async session =>
        {
            session.StepStart("root", "read", "common.step.root");
            await WaitForCancelAsync(session);
            session.StepStart("volte", "write", VolteKey);
            await next.Task;
            session.Result(0);
        });
        await _shell.OpenAsync("V04-01-013");
        var running = _shell.RunAsync();
        await WizardFixture.WaitForAsync(() => IsRunText("adv.run.root"));

        await (goesHome ? Page.MainCommand.ExecuteAsync(null) : Page.SelectFeatureCommand.ExecuteAsync(Page.Reboot));

        Assert.HasCount(1, _shell.Asked);
        Assert.HasCount(0, _shell.Opened);
        Assert.AreEqual(AdvancedScreen.S014, Page.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.Write, Page.RunningKind);
        Assert.IsFalse(Page.MainCommand.CanExecute(null));
        Assert.IsFalse(Page.IsListEnabled);

        next.SetResult();
        await running;
        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
        Assert.AreSame(Page.Volte, Page.SelectedFeature);
        Assert.IsTrue(Page.MainCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Moving_while_reading_the_chosen_device_runs_nothing()
    {
        _shell.Show(AdvancedFixture.Device(serial: "SERIAL-A"), AdvancedFixture.Device(serial: "SERIAL-B"));
        await _shell.OpenAsync("V04-01-005");
        var next = new TaskCompletionSource();
        _shell.Script("devices list", async session =>
        {
            await next.Task;
            session.Result(0, data: new { devices = new[] { AdvancedFixture.Device(serial: "SERIAL-A"), AdvancedFixture.Device(serial: "SERIAL-C") } });
        });
        _shell.PickedSerial = "SERIAL-C";
        var running = _shell.RunAsync();
        Assert.IsTrue(Page.Monitor.IsRefreshing);
        Assert.IsTrue(Page.IsPreparing);
        Assert.IsFalse(Page.RunCommand.CanExecute(null));

        await Page.SelectFeatureCommand.ExecuteAsync(Page.Volte);
        next.SetResult();
        await running;

        Assert.AreEqual(AdvancedScreen.S013, Page.CurrentScreen);
        Assert.HasCount(0, _shell.CallsOf("device reboot"));
        Assert.HasCount(0, _shell.CallsOf("run volte"));
    }

    [ScreenTestMethod]
    public async Task Moving_while_preparing_leaves_the_next_feature_alone()
    {
        var boot = new TaskCompletionSource();
        _shell.Script("boot check", async session =>
        {
            // 취소에 늦게 답하는 엔진이다.
            await boot.Task;
            session.Result(4);
        });
        var plan = new TaskCompletionSource();
        _shell.Script("plan firmware convert-sin", async session =>
        {
            await plan.Task;
            session.Result(0);
        });
        var declined = 0;
        Page.RunDeclined += (_, _) => declined++;
        await _shell.OpenAsync("V04-01-006");
        Page.Bootloader.IsLock = true;
        Page.Bootloader.IsAgreed = true;
        var first = _shell.RunAsync();
        Assert.IsTrue(Page.IsPreparing);

        await Page.SelectFeatureCommand.ExecuteAsync(Page.Sin);
        await Page.Sin.PickSinCommand.ExecuteAsync(_shell.NewFile("boot.sin"));
        await WizardFixture.WaitForAsync(() => Page.RunCommand.CanExecute(null));
        var second = _shell.RunAsync();
        boot.SetResult();
        await first;

        Assert.AreEqual(0, declined);
        Assert.IsTrue(Page.IsPreparing);
        Assert.IsFalse(Page.RunCommand.CanExecute(null));

        plan.SetResult();
        await second;
        Assert.HasCount(1, _shell.CallsOf("firmware convert-sin"));
        Assert.HasCount(0, _shell.CallsOf("run lock"));
        Assert.HasCount(0, _shell.LockDialogs);
    }

    // 부트로더

    [ScreenTestMethod]
    [DataRow("", true, "adv.bootloader.code.note")]
    [DataRow("0x0123 4567 89ab cdef", true, "adv.bootloader.code.note")]
    [DataRow("12", false, "adv.bootloader.code.invalid")]
    [DataRow("0123456789ABCDEG", false, "adv.bootloader.code.invalid")]
    public async Task Unlock_code_is_optional_but_must_be_valid(string input, bool canRun, string noteKey)
    {
        await _shell.OpenAsync("V04-01-006");
        Page.Bootloader.CodeInput = input;
        Assert.IsFalse(Page.RunCommand.CanExecute(null));

        Page.Bootloader.IsAgreed = true;

        Assert.AreEqual(canRun, Page.RunCommand.CanExecute(null));
        Assert.AreEqual(Texts.Get(noteKey), Page.Bootloader.CodeNoteText);
    }

    [ScreenTestMethod]
    public async Task Unlock_sends_the_code_only_through_the_input()
    {
        string? received = null;
        _shell.Answer("plan run unlock", session => session.Result(0, data: new
        {
            commands = new[] { "adb reboot bootloader", "fastboot oem unlock 0x••••" },
        }));
        _shell.Script("run unlock", async session =>
        {
            received = await session.ReceiveAsync();
            session.Result(0, items: new[] { AdvancedFixture.Item("common.step.unlock", "done") });
        });
        await _shell.OpenAsync("V04-01-006");
        Page.Bootloader.CodeInput = "0x" + Code.ToLowerInvariant();
        Page.Bootloader.IsAgreed = true;
        await _shell.RunAsync();

        var request = _shell.Requests.Single();
        Assert.AreEqual("adv.bootloader.confirm.title.unlock", request.TitleKey);
        CollectionAssert.AreEqual(
            new[] { "adv.confirm.device", "common.bootloader.code.label", "common.command.label" },
            request.Fields.Select(field => field.NameKey).ToArray());
        Assert.AreEqual("fastboot oem unlock 0x••••", request.Fields[2].Value);
        CollectionAssert.AreEqual(
            new[] { "adv.bootloader.confirm.wipe", "adv.bootloader.confirm.reboot" }, request.Notes.Select(note => note.Text.Key).ToArray());
        Assert.IsNotNull(request.Target);
        Assert.Contains(Code, received!);
        Assert.IsFalse(_shell.Engine.Calls.SelectMany(call => call).Any(argument => argument.Contains(Code, StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("--code-stdin --reboot-first --yes", _shell.CallsOf("run unlock").Single());
        AssertRunText("adv.bootloader.result.unlock");
        Assert.AreEqual(string.Empty, Page.Bootloader.CodeInput);
        Assert.IsFalse(Page.Bootloader.IsAgreed);
    }

    /// <summary>언락한 것으로 알리지 않는다. 기기는 Bootloader 모드에 남으므로 재부팅 안내는 그대로다.</summary>
    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Unlocked_device_is_told_instead_of_unlocked_again(bool isFlashing)
    {
        _shell.Answer("run unlock", session => session.Result(
            0, data: new { alreadyUnlocked = true }, items: new[] { AdvancedFixture.Item("common.step.unlock", "skipped") }));
        await _shell.OpenAsync("V04-01-006");
        Page.Bootloader.UseFlashing = isFlashing;
        Page.Bootloader.IsAgreed = true;
        await _shell.RunAsync();

        AssertRunText("adv.bootloader.result.already");
        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Done, Page.RunStatusKind);
        Assert.AreEqual("adv.bootloader.result.reboot", NoteKeys.Single());
    }

    [ScreenTestMethod]
    [DataRow(false, "stock", null, null, "common.boot.stock")]
    [DataRow(true, "stock", null, null, "common.boot.stock")]
    [DataRow(false, "unknown", "no-digest", "nodigest", "common.lock.unverified.log.accepted")]
    [DataRow(true, "unknown", "timeout", "failed", "common.lock.unverified.log.accepted")]
    public async Task Lock_runs_after_the_boot_image_is_checked(
        bool isFlashing, string state, string? cause, string? dialog, string note)
    {
        Boot(state, cause);
        await OpenLockAsync(isFlashing);
        await _shell.RunAsync();

        CollectionAssert.AreEqual(dialog is null ? [] : new[] { dialog }, _shell.LockDialogs);
        var method = isFlashing ? " --method=flashing" : string.Empty;
        var arguments = $"--serial={AdvancedFixture.Serial}{method} --reboot-first --allow-unverified";
        Assert.EndsWith(arguments, _shell.CallsOf("plan run lock").Single());
        var call = _shell.CallsOf("run lock").Single();
        Assert.EndsWith(arguments + " --yes", call);
        Assert.Contains("--note=" + note, call);
        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow("modified", "blocked")]
    [DataRow("unknown", "failed")]
    public async Task Closing_the_boot_image_dialog_keeps_the_input(string state, string dialog)
    {
        Boot(state);
        _shell.AcceptsLock = false;
        var declined = 0;
        Page.RunDeclined += (_, _) => declined++;
        await OpenLockAsync();
        await _shell.RunAsync();

        CollectionAssert.AreEqual(new[] { dialog }, _shell.LockDialogs);
        Assert.AreEqual(AdvancedScreen.S006, Page.CurrentScreen);
        Assert.IsTrue(Page.Bootloader.IsAgreed);
        Assert.IsTrue(Page.RunCommand.CanExecute(null));
        Assert.AreEqual(1, declined);
        Assert.HasCount(0, _shell.Requests);
        Assert.HasCount(0, _shell.CallsOf("plan run lock"));
        Assert.HasCount(0, _shell.CallsOf("run lock"));
    }

    /// <summary>Android가 아니면 확인할 수 없다. 언루팅 기록을 얻으려고 명령은 부른다.</summary>
    [ScreenTestMethod]
    [DataRow("bootloader", "device", false)]
    [DataRow("fastbootd", "no-driver", true)]
    public async Task Lock_outside_android_is_always_unverified(string mode, string state, bool isFlashing)
    {
        _shell.Show(AdvancedFixture.Device(mode, state: state));
        Boot("unknown", "not-connected");
        await OpenLockAsync(isFlashing);
        await _shell.RunAsync();
        Page.ConfirmResultCommand.Execute(null);
        FillLock(isFlashing);
        await _shell.RunAsync();

        CollectionAssert.AreEqual(new[] { "bootloader", "bootloader" }, _shell.LockDialogs);
        Assert.HasCount(2, _shell.CallsOf("boot check"));
        Assert.HasCount(2, _shell.CallsOf("run lock"));
    }

    [ScreenTestMethod]
    public async Task Retried_lock_checks_a_device_on_android_again()
    {
        Boot("stock");
        _shell.Answer("run lock", session => session.Result(1, "command-failed"));
        await OpenLockAsync();
        await _shell.RunAsync();
        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);

        Boot("unknown", "no-reference");
        await Page.RetryCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { "noreference" }, _shell.LockDialogs);
        Assert.HasCount(2, _shell.CallsOf("boot check"));
        Assert.Contains("--note=common.lock.unverified.log.accepted", _shell.CallsOf("run lock")[1]);
    }

    /// <summary>앞 실행이 Bootloader로 재부팅했다. 순정으로 확인했거나 체크를 받은 결과를 이어 쓴다.</summary>
    [ScreenTestMethod]
    [DataRow("stock", 0, "common.boot.stock")]
    [DataRow("unknown", 1, "common.lock.unverified.log.accepted")]
    public async Task Retried_lock_keeps_the_answer_once_the_device_left_android(string state, int dialogs, string note)
    {
        Boot(state);
        await FailLockAsync("command-failed");
        await Page.RetryCommand.ExecuteAsync(null);

        Assert.HasCount(dialogs, _shell.LockDialogs);
        Assert.HasCount(1, _shell.CallsOf("boot check"));
        Assert.HasCount(2, _shell.Requests);
        Assert.HasCount(2, _shell.CallsOf("run lock"));
        Assert.IsTrue(_shell.CallsOf("run lock").All(call => call.Contains("--note=" + note, StringComparison.Ordinal)));
    }

    [ScreenTestMethod]
    public async Task Lock_refused_by_the_engine_asks_again()
    {
        Boot("stock");
        await FailLockAsync("boot-modified");
        AssertRunText("common.run.bootmodified.body");
        Assert.HasCount(0, Page.Causes);

        Boot("unknown", "not-connected");
        await Page.RetryCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { "bootloader" }, _shell.LockDialogs);
        Assert.HasCount(2, _shell.CallsOf("run lock"));
        Assert.Contains("--note=common.lock.unverified.log.accepted", _shell.CallsOf("run lock")[1]);
    }

    /// <summary>실패 화면은 그대로여도 앞의 확인 결과는 남지 않는다.</summary>
    [ScreenTestMethod]
    [DataRow("modified", "blocked")]
    [DataRow("unknown", "failed")]
    public async Task Later_check_replaces_the_first_answer(string state, string dialog)
    {
        Boot("stock");
        _shell.Answer("run lock", session => session.Result(1, "command-failed"));
        await OpenLockAsync();
        await _shell.RunAsync();

        Boot(state);
        _shell.AcceptsLock = false;
        await Page.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);
        Assert.IsTrue(Page.RetryCommand.CanExecute(null));

        await ShowBootloaderAsync();
        Boot("unknown", "not-connected");
        await Page.RetryCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { dialog, "bootloader" }, _shell.LockDialogs);
        Assert.HasCount(1, _shell.CallsOf("run lock"));
    }

    [ScreenTestMethod]
    public async Task Unlock_does_not_check_the_boot_image()
    {
        await _shell.OpenAsync("V04-01-006");
        Page.Bootloader.IsAgreed = true;
        await _shell.RunAsync();

        Assert.HasCount(0, _shell.CallsOf("boot check"));
        var call = _shell.CallsOf("run unlock").Single();
        Assert.DoesNotContain("--allow-unverified", call);
        Assert.DoesNotContain("--note", call);
    }

    [ScreenTestMethod]
    public async Task Declining_a_confirmation_runs_nothing()
    {
        _shell.Confirm = () => Task.FromResult(false);
        var declined = 0;
        Page.RunDeclined += (_, _) => declined++;
        await _shell.OpenAsync("V04-01-006");
        Page.Bootloader.IsAgreed = true;
        await _shell.RunAsync();

        Assert.AreEqual(AdvancedScreen.S006, Page.CurrentScreen);
        Assert.IsTrue(Page.Bootloader.IsAgreed);
        Assert.IsTrue(Page.RunCommand.CanExecute(null));
        Assert.AreEqual(1, declined);
        Assert.HasCount(0, _shell.CallsOf("run unlock"));
    }

    [ScreenTestMethod]
    [DataRow("device-not-found", false, "adv.bootloader.error.wait", 2)]
    [DataRow("device-not-found", true, "adv.bootloader.error.wait", 3)]
    [DataRow("uac", false, "common.run.uac.body", 0)]
    [DataRow("driver-failed", true, "common.run.driver.body", 1)]
    [DataRow("not-applied", false, "adv.bootloader.error.rejected", 0)]
    [DataRow("command-failed", false, "adv.bootloader.error.command", 1)]
    [DataRow("command-failed", true, "adv.bootloader.error.command", 2)]
    public async Task Bootloader_failures_have_their_own_causes(string reason, bool isFlashing, string key, int causes)
    {
        _shell.Answer("run unlock", session => session.Result(1, reason));
        await _shell.OpenAsync("V04-01-006");
        Page.Bootloader.UseFlashing = isFlashing;
        Page.Bootloader.IsAgreed = true;
        await _shell.RunAsync();

        AssertRunText(key);
        Assert.HasCount(causes, Page.Causes);
        Assert.IsNull(Page.ResultLinkText);
    }

    [ScreenTestMethod]
    public async Task Failed_plan_shows_the_failure_without_running()
    {
        _shell.Answer("plan run unlock", session => session.Result(1, "device-not-found"));
        await _shell.OpenAsync("V04-01-006");
        Page.Bootloader.UseFlashing = true;
        Page.Bootloader.IsAgreed = true;
        var declined = 0;
        Page.RunDeclined += (_, _) => declined++;
        await _shell.RunAsync();

        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);
        Assert.HasCount(0, _shell.Requests);
        Assert.HasCount(0, _shell.CallsOf("run unlock"));
        Assert.HasCount(0, _shell.CallsOf("history"));
        Assert.AreEqual(0, declined);

        // 다시 시도해도 받지 못하면 같은 화면의 결과가 바뀐다. 대화상자를 취소했을 때만 누른 버튼으로 돌아간다.
        var replaced = 0;
        Page.ResultReplaced += (_, _) => replaced++;
        await Page.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual((0, 1), (declined, replaced));

        _shell.Answer("plan run unlock", session => session.Result(0));
        _shell.Confirm = () => Task.FromResult(false);
        await Page.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual((1, 1), (declined, replaced));
        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);
    }

    // 플래싱

    [ScreenTestMethod]
    public async Task Flash_needs_partitions_and_a_checked_file()
    {
        await OpenFlashAsync();
        Assert.IsFalse(Page.RunCommand.CanExecute(null));

        Page.Flash.InitBootA.IsChecked = true;
        Assert.IsTrue(Page.RunCommand.CanExecute(null));

        Page.Flash.IsCustomChecked = true;
        Assert.IsFalse(Page.RunCommand.CanExecute(null));
        Assert.AreEqual(Texts.Get("adv.flash.partition.custom.empty"), Page.Flash.PartitionNoteText);

        Page.Flash.CustomText = "vendor_boot_a, Bad-Name";
        Assert.IsTrue(Page.Flash.HasPartitionError);
        Assert.Contains("Bad-Name", Page.Flash.PartitionNoteText);
        Assert.IsFalse(Page.RunCommand.CanExecute(null));

        Page.Flash.CustomText = " vendor_boot_a,, init_boot_a,vendor_boot_a ";
        CollectionAssert.AreEqual(new[] { "init_boot_a", "vendor_boot_a" }, Page.Flash.SelectedPartitions.ToArray());
        Assert.IsTrue(Page.RunCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow(0, 16, true, FileCheckState.Ok)]
    [DataRow(0, 16, false, FileCheckState.Warning)]
    [DataRow(0, 0, true, FileCheckState.Error)]
    [DataRow(1, 16, true, FileCheckState.Error)]
    public async Task Image_check_warns_about_other_images(int exit, int bytes, bool isBootImage, FileCheckState expected)
    {
        await OpenFlashAsync(exit, bytes, isBootImage);
        Page.Flash.BootB.IsChecked = true;

        Assert.AreEqual(expected, Page.Flash.ImageCheck);
        Assert.AreEqual(expected != FileCheckState.Error, Page.RunCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow(true, "init_boot_a, init_boot")]
    [DataRow(false, "boot_a")]
    [DataRow(null, null)]
    public async Task Image_of_another_partition_is_a_caution_only(bool? hasKernel, string? names)
    {
        await OpenFlashAsync(hasKernel: hasKernel);
        Page.Flash.InitBootA.IsChecked = true;
        Page.Flash.BootA.IsChecked = true;
        Page.Flash.IsCustomChecked = true;
        Page.Flash.CustomText = "vendor_boot_a, init_boot";

        Assert.AreEqual(names is null ? FileCheckState.Ok : FileCheckState.Warning, Page.Flash.ImageCheck);
        var caution = Texts.Format("common.partition.mismatch.file", "partition", names ?? string.Empty);
        Assert.AreEqual(names is not null, Page.Flash.ImageCheckText == caution);
        Assert.IsTrue(Page.RunCommand.CanExecute(null));
        await _shell.RunAsync();
        Assert.IsNull(_shell.Requests.Single().AgreeKey);

        // 맞지 않는 파티션을 빼면 주의도 없어진다.
        Page.Flash.InitBootA.IsChecked = Page.Flash.BootA.IsChecked = Page.Flash.IsCustomChecked = false;
        Assert.AreEqual(FileCheckState.Ok, Page.Flash.ImageCheck);
    }

    [ScreenTestMethod]
    public async Task Image_cannot_be_changed_while_the_confirmation_is_prepared()
    {
        var plan = new TaskCompletionSource();
        _shell.Script("plan run flash", async session =>
        {
            await plan.Task;
            session.Result(0);
        });
        await OpenFlashAsync();
        Page.Flash.InitBootA.IsChecked = true;
        var notified = 0;
        Page.Flash.BrowseCommand.CanExecuteChanged += (_, _) => notified++;
        _shell.Confirm = () => Task.FromResult(false);
        var running = _shell.RunAsync();

        Assert.IsTrue(Page.IsPreparing);
        Assert.IsFalse(Page.Flash.BrowseCommand.CanExecute(null));
        Assert.IsFalse(Page.Flash.PickCommand.CanExecute("other.img"));
        Assert.AreNotEqual(0, notified);

        notified = 0;
        plan.SetResult();
        await running;
        Assert.IsTrue(Page.Flash.BrowseCommand.CanExecute(null));
        Assert.IsTrue(Page.Flash.PickCommand.CanExecute("other.img"));
        Assert.AreNotEqual(0, notified);
    }

    [ScreenTestMethod]
    public async Task Risky_partitions_need_an_agreement()
    {
        _shell.Answer("plan run flash", session => session.Result(0, warnings: ["partition-risk"]));
        await OpenFlashAsync();
        Page.Flash.IsCustomChecked = true;
        Page.Flash.CustomText = "xbl_a";
        await _shell.RunAsync();

        Assert.AreEqual("adv.flash.confirm.risk.agree", _shell.Requests.Single().AgreeKey);
        Assert.IsTrue(_shell.Requests.Single().Notes.Single().IsCaution);
    }

    [ScreenTestMethod]
    public async Task Flash_retries_only_what_is_not_done()
    {
        _shell.Answer("run flash", session =>
        {
            session.StepStart("p1", "write", FlashKey, new { partition = "init_boot_a" });
            session.StepEnd("p1", "write");
            session.StepStart("p2", "write", FlashKey, new { partition = "init_boot_b" });
            session.StepEnd("p2", "write", "failed");
            session.Result(2, "command-failed", items: new[]
            {
                AdvancedFixture.Item(FlashKey, "done", new { partition = "init_boot_a" }),
                AdvancedFixture.Item(FlashKey, "failed", new { partition = "init_boot_b" }),
            });
        });
        await OpenFlashAsync();
        Page.Flash.InitBootA.IsChecked = true;
        Page.Flash.InitBootB.IsChecked = true;
        Page.Flash.BootA.IsChecked = true;
        await _shell.RunAsync();

        Assert.AreEqual(StatusLineKind.Warning, Page.RunStatusKind);
        AssertRunText("adv.fail.partial");
        Assert.AreEqual("init_boot_a OK · init_boot_b 실패 · boot_a 건너뜀", Page.ItemsText.Replace('\u00A0', ' '));

        await Page.RetryCommand.ExecuteAsync(null);
        Assert.Contains("--partition=init_boot_b,boot_a ", _shell.CallsOf("run flash")[1]);
        Assert.HasCount(2, _shell.Requests);
    }

    [ScreenTestMethod]
    [DataRow("done", "unknown", 2, StatusLineKind.Failed)]
    [DataRow("done", "failed", 1, StatusLineKind.Warning)]
    [DataRow("done", "failed", 2, StatusLineKind.Warning)]
    [DataRow("failed", "skipped", 1, StatusLineKind.Failed)]
    [DataRow("done", "skipped", 4, StatusLineKind.Warning)]
    public async Task Flash_warns_only_when_every_partition_is_known(string first, string second, int exit, StatusLineKind kind)
    {
        _shell.Answer("run flash", session => session.Result(exit, "command-failed", items: new[]
        {
            AdvancedFixture.Item(FlashKey, first, new { partition = "init_boot_a" }),
            AdvancedFixture.Item(FlashKey, second, new { partition = "init_boot_b" }),
        }));
        await OpenFlashAsync();
        Page.Flash.InitBootA.IsChecked = true;
        Page.Flash.InitBootB.IsChecked = true;
        await _shell.RunAsync();

        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);
        Assert.AreEqual(kind, Page.RunStatusKind);
    }

    [ScreenTestMethod]
    public async Task Flash_that_died_after_the_last_partition_leaves_no_retry()
    {
        _shell.Answer("run flash", session =>
        {
            session.StepStart("p1", "write", FlashKey, new { partition = "boot_a" }, historyId: "h1");
            session.StepEnd("p1", "write", nameKey: FlashKey, args: new { partition = "boot_a" });
        });
        await OpenFlashAsync();
        Page.Flash.BootA.IsChecked = true;
        await _shell.RunAsync();

        AssertNoRetry("boot_a OK");
        await Page.CloseHistoryAsync();
        Assert.Contains("--outcome=partial", _shell.CallsOf("history finish").Single());
    }

    [ScreenTestMethod]
    public async Task Stopping_a_write_asks_and_leaves_no_retry()
    {
        _shell.Script("run flash", async session =>
        {
            session.StepStart("p1", "write", FlashKey, new { partition = "init_boot_a" });
            await session.ReceiveAsync();
            session.Result(4, items: new[] { AdvancedFixture.Item(FlashKey, "done", new { partition = "init_boot_a" }) });
        });
        await OpenFlashAsync();
        Page.Flash.InitBootA.IsChecked = true;
        Page.Flash.InitBootB.IsChecked = true;
        var running = _shell.RunAsync();
        await WizardFixture.WaitForAsync(() => IsRunText("adv.flash.run"));
        Assert.IsTrue(Page.HasProgress);

        await Page.StopCommand.ExecuteAsync(null);
        await running;

        Assert.HasCount(1, _shell.Asked);
        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);
        AssertRunText("adv.fail.stopped");
        Assert.IsNull(Page.Secondary);
        Assert.IsFalse(Page.RetryCommand.CanExecute(null));
        Assert.IsFalse(Page.HasProgress);
    }

    [ScreenTestMethod]
    [DataRow("recheck", "file", "adv.flash.error.file")]
    [DataRow("partition-check", null, "common.flash.error.partition")]
    public async Task Flash_failures_name_the_cause(string reason, string? mismatch, string key)
    {
        _shell.Answer("run flash", session => session.Result(1, reason, data: new { mismatch }));
        await OpenFlashAsync();
        Page.Flash.InitBootA.IsChecked = true;
        await _shell.RunAsync();

        AssertRunText(key);
    }

    // 진단 포트

    [ScreenTestMethod]
    public async Task Diag_shows_the_command_of_the_chosen_variant()
    {
        AnswerDiagPlan();
        _shell.Answer("efs diag-status", session => session.Result(0, data: new { port = "closed" }));
        await _shell.OpenAsync("V04-01-012");
        await WizardFixture.WaitForAsync(() => Page.Diag.CommandText == "standard" && Page.ExtraText == "닫힘");

        // 새 명령어를 받을 때까지 앞의 명령어로 실행하지 못한다.
        var next = new TaskCompletionSource();
        _shell.Script("plan efs open-diag", async session =>
        {
            await next.Task;
            session.Result(0, data: new { commands = new[] { "mark4" } });
        });
        Page.Diag.UseMark4 = true;
        Assert.IsFalse(Page.RunCommand.CanExecute(null));
        next.SetResult();
        await WizardFixture.WaitForAsync(() => Page.Diag.CommandText == "mark4");

        await _shell.RunAsync();
        Assert.Contains("--variant=mark4", _shell.CallsOf("efs open-diag").Single());
        AssertRunText("adv.diag.result.ok");
    }

    [ScreenTestMethod]
    public async Task Diag_cannot_run_without_its_command()
    {
        _shell.Answer("plan efs open-diag", session => session.Result(1));
        await _shell.OpenAsync("V04-01-012");
        await WizardFixture.WaitForAsync(() => Page.Diag.CommandErrorText.Length > 0);

        Assert.IsFalse(Page.RunCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow("diag-not-found", "adv.diag.error.port", 2, false)]
    [DataRow("root-denied", "adv.error.root", 3, true)]
    public async Task Diag_failures(string reason, string key, int causes, bool showsGuide)
    {
        AnswerDiagPlan();
        _shell.Answer("efs open-diag", session => session.Result(1, reason));
        await _shell.OpenAsync("V04-01-012");
        await WizardFixture.WaitForAsync(() => Page.RunCommand.CanExecute(null));
        await _shell.RunAsync();

        AssertRunText(key);
        Assert.HasCount(causes, Page.Causes);
        Assert.AreEqual(showsGuide, Page.ShowsRootGuide);
    }

    [ScreenTestMethod]
    [DataRow("V04-01-012", "efs open-diag")]
    [DataRow("V04-01-010", "run efs")]
    public async Task Guide_to_switch_the_usb_mode_replaces_the_run_text(string screenId, string command)
    {
        AnswerDiagPlan();
        var next = new SemaphoreSlim(0);
        _shell.Script(command, async session =>
        {
            session.StepStart("open", "write", "common.step.diag.open");
            await next.WaitAsync();
            session.Action("usb-mode");
            await next.WaitAsync();
            session.Result(0);
        });
        await _shell.OpenAsync(screenId);
        Page.Efs.Sim1 = Carrier.Skt;
        await WizardFixture.WaitForAsync(() => Page.RunCommand.CanExecute(null));
        var running = _shell.RunAsync();
        await WizardFixture.WaitForAsync(() => IsRunText("adv.diag.run"));

        next.Release();
        await WizardFixture.WaitForAsync(() => IsRunText("common.efs.diagguide.body"));
        Assert.AreEqual(AdvancedScreen.S014, Page.CurrentScreen);
        Assert.IsNotNull(Page.StopKind);

        next.Release();
        await running;
        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
        Assert.Contains("timeout=180 ", _shell.CallsOf(command).Single());
    }

    // EFS 업로드

    [ScreenTestMethod]
    public async Task Efs_sends_every_choice()
    {
        await _shell.OpenAsync("V04-01-010");
        Assert.IsFalse(Page.RunCommand.CanExecute(null));
        Page.Efs.Sim1 = Carrier.Skt;
        Page.Efs.Sim2 = Carrier.Lgu;
        Page.Efs.Fixes2 = true;
        Page.Efs.UsesGlobalBandset = true;
        Page.Efs.BacksUp = false;
        Page.Efs.OpensDiag = false;
        await _shell.RunAsync();

        var call = _shell.CallsOf("run efs").Single();
        Assert.Contains($"--sim1=SKT --sim2=LGU --commit={AdvancedFixture.Commit} --no-backup --bandset=global --fixed=2 --open-diag=never --diag-timeout=180", call);
        CollectionAssert.AreEqual(
            new[]
            {
                "adv.confirm.device", "adv.efs.confirm.profile", "common.efs.sim1", "common.efs.sim2", "adv.efs.confirm.options",
                "common.efs.backup.title",
            },
            _shell.Requests.Single().Fields.Select(field => field.NameKey).ToArray());
        Assert.HasCount(2, (object[])_shell.Requests.Single().Fields[4].Value);
        AssertRunText("adv.efs.result.ok");
        CollectionAssert.AreEqual(new[] { "adv.efs.result.next" }, NoteKeys.ToArray());

        Page.ConfirmResultCommand.Execute(null);
        Assert.AreEqual(Carrier.Skt, Page.Efs.Sim1);
        Page.Efs.Sim2 = Carrier.None;
        Assert.IsFalse(Page.Efs.Fixes2);
        Assert.IsFalse(Page.Efs.CanFix2);
    }

    [ScreenTestMethod]
    public async Task Efs_uses_the_fixed_patch_on_softbank_models()
    {
        await _shell.OpenAsync("V04-01-010");
        Page.Efs.Sim1 = Carrier.Skt;
        Page.Efs.Sim2 = Carrier.Kt;
        Assert.IsFalse(Page.Efs.Fixes1 || Page.Efs.Fixes2);
        Page.Efs.Fixes2 = true;
        Page.Efs.Fixes2 = false;

        // 기종을 알게 되면 사용자가 정하지 않은 SIM만 켠다.
        _shell.Show(AdvancedFixture.Device(modelTraits: "softbank-modem"));
        await Page.Monitor.RefreshAsync();
        Assert.IsTrue(Page.Efs.Fixes1);
        Assert.IsFalse(Page.Efs.Fixes2);

        await _shell.RunAsync();
        Assert.Contains(" --fixed=1 ", _shell.CallsOf("run efs").Single());
        var note = _shell.Requests.Single().Notes.Single();
        Assert.AreEqual("adv.efs.confirm.modem", note.Text.Key);
        Assert.IsTrue(note.IsCaution);
    }

    [ScreenTestMethod]
    [DataRow("ok", null)]
    [DataRow("damaged", "adv.efs.error.cache")]
    [DataRow("none", "adv.efs.profile.need")]
    [DataRow("unknown", "adv.efs.profile.error")]
    public async Task Efs_needs_a_sound_profile(string integrity, string? needKey)
    {
        _shell.Answer("patches status", session => session.Result(0, data: new { tag = "261111-0655", commit = AdvancedFixture.Commit, integrity }));
        await _shell.OpenAsync("V04-01-010");
        Page.Efs.Sim1 = Carrier.Kt;

        Assert.AreEqual(needKey, Page.Efs.InputNeedKey);
        Assert.AreEqual(needKey is null, Page.RunCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Efs_bandset_is_off_when_the_profile_already_has_it()
    {
        _shell.Answer("patches status", session => session.Result(0, data: new
        {
            tag = "261111-0655",
            commit = AdvancedFixture.Commit,
            integrity = "ok",
            bandsetSame = new[] { new { carrier = "SKT", sim = 1, same = true }, new { carrier = "KT", sim = 2, same = false } },
        }));
        await _shell.OpenAsync("V04-01-010");
        Page.Efs.UsesGlobalBandset = true;
        Page.Efs.Sim1 = Carrier.Skt;
        Assert.IsFalse(Page.Efs.CanUseBandset);
        Assert.IsFalse(Page.Efs.UsesGlobalBandset);

        Page.Efs.Sim2 = Carrier.Kt;
        Assert.IsTrue(Page.Efs.CanUseBandset);
    }

    [ScreenTestMethod]
    public async Task Efs_result_links_to_the_backup_and_the_next_task()
    {
        _shell.Answer("run efs", session => session.Result(0, data: new
        {
            sims = new[] { new { slot = 1, status = "done" } },
            diagReset = "failed",
            backup = new { state = "saved", path = @"D:\backup\one" },
        }));
        await _shell.OpenAsync("V04-01-010");
        Page.Efs.Sim1 = Carrier.Skt;
        await _shell.RunAsync();

        CollectionAssert.AreEqual(
            new[] { "common.efs.diagreset.failed", "common.efs.backup.keep", "adv.efs.result.next" }, NoteKeys.ToArray());
        Page.Notes[1].Links.Single().Command.Execute(null);
        await WizardFixture.WaitForAsync(() => _shell.OpenedFolders.Count == 1);
        Page.Notes[2].Links.Single().Command.Execute(null);
        await WizardFixture.WaitForAsync(() => Page.CurrentScreen == AdvancedScreen.S013);
        Assert.IsTrue(Page.EntersByAction);
    }

    [ScreenTestMethod]
    public async Task Efs_reports_each_sim_and_cannot_stop_while_closing_the_port()
    {
        var next = new TaskCompletionSource();
        _shell.Script("run efs", async session =>
        {
            session.StepStart("b", "read", "common.step.efs.backup");
            session.Progress("b", 0.25, 2, 4);
            session.StepEnd("b", "read");
            session.StepStart("u", "write", "common.step.efs.upload", new { slot = 1 });
            session.StepEnd("u", "write");
            session.StepStart("v", "write", "common.step.efs.upload", new { slot = 2 });
            session.StepStart("c", "write", "common.step.diag.close");
            await next.Task;
            session.Result(0);
        });
        await _shell.OpenAsync("V04-01-010");
        (Page.Efs.Sim1, Page.Efs.Sim2) = (Carrier.Skt, Carrier.Kt);
        HashSet<string> shown = [];
        Page.PropertyChanged += (_, _) => shown.Add(Page.RunText);
        var running = _shell.RunAsync();
        await WizardFixture.WaitForAsync(() => Page.CurrentScreen == AdvancedScreen.S014 && Page.StopKind is null);

        AssertRunText("adv.efs.run.upload");
        Assert.Contains("SIM 2", Page.RunText);
        Assert.Contains("2/2", Page.RunText);
        Assert.AreEqual(0.5, Page.ProgressValue);
        Assert.IsFalse(Page.StopCommand.CanExecute(null));
        Assert.IsTrue(shown.Any(text => Matches("common.efs.backup.running", text)));

        next.SetResult();
        await running;
        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow("backup-failed", "common.efs.backup.failed.body", 0)]
    [DataRow("diag-not-found", "adv.diag.error.port", 1)]
    [DataRow("diag-multiple", "common.efs.diagmultiple.body", 0)]
    [DataRow("diag-open-failed", "common.efs.diagopen.body", 0)]
    [DataRow("command-failed", "adv.fail.title", 3)]
    public async Task Efs_failures(string reason, string key, int causes)
    {
        _shell.Answer("run efs", session => session.Result(1, reason));
        await _shell.OpenAsync("V04-01-010");
        Page.Efs.Sim1 = Carrier.Skt;
        await _shell.RunAsync();

        AssertRunText(key);
        Assert.HasCount(causes, Page.Causes);
        Assert.AreEqual("SIM 1 SKT 건너뜀", Page.ItemsText.Replace('\u00A0', ' '));
    }

    [ScreenTestMethod]
    public async Task Efs_does_not_blame_the_usb_mode_when_it_did_not_open_the_port()
    {
        _shell.Answer("run efs", session => session.Result(1, "diag-not-found"));
        await _shell.OpenAsync("V04-01-010");
        Page.Efs.Sim1 = Carrier.Skt;
        Page.Efs.OpensDiag = false;
        await _shell.RunAsync();

        AssertRunText("adv.diag.error.port");
        Assert.IsEmpty(Page.Causes);
    }

    [ScreenTestMethod]
    public async Task Efs_that_died_after_the_last_slot_leaves_no_retry()
    {
        _shell.Answer("run efs", session =>
        {
            session.StepStart("u", "write", "common.step.efs.upload", new { slot = 1 });
            session.StepEnd("u", "write", nameKey: "common.step.efs.upload", args: new { slot = 1 });
            session.StepStart("c", "write", "common.step.diag.close");
        });
        await _shell.OpenAsync("V04-01-010");
        Page.Efs.Sim1 = Carrier.Skt;
        await _shell.RunAsync();

        AssertNoRetry("SIM 1 SKT 완료");
    }

    [ScreenTestMethod]
    public async Task Efs_that_died_before_the_last_slot_can_be_run_again()
    {
        _shell.Answer("run efs", session =>
        {
            session.StepStart("u", "write", "common.step.efs.upload", new { slot = 1 });
            session.StepEnd("u", "write", nameKey: "common.step.efs.upload", args: new { slot = 1 });
            session.StepStart("v", "write", "common.step.efs.upload", new { slot = 2 });
        });
        await _shell.OpenAsync("V04-01-010");
        (Page.Efs.Sim1, Page.Efs.Sim2) = (Carrier.Skt, Carrier.Kt);
        await _shell.RunAsync();

        AssertRunText("common.run.engine.body");
        Assert.AreEqual(Texts.Get("common.button.retry"), Page.Primary?.Text);
    }

    // VoLTE 활성화 설정

    [ScreenTestMethod]
    [DataRow(true, "done", "done", "adv.reboot.result.reconnected")]
    [DataRow(true, "done", "failed", "adv.reboot.result.timeout")]
    [DataRow(true, "failed", "skipped", "adv.volte.result.reboot")]
    [DataRow(false, null, null, "adv.volte.result.reboot")]
    public async Task Volte_is_applied_whatever_happens_after(bool reboots, string? reboot, string? wait, string note)
    {
        _shell.Answer("run volte", session => session.Result(
            reboot == "done" && wait == "done" || !reboots ? 0 : 2,
            items: new[] { AdvancedFixture.Item(VolteKey, "done") }
                .Concat(reboot is null ? [] : [AdvancedFixture.Item(RebootKey, reboot), AdvancedFixture.Item(WaitKey, wait!)])));
        await _shell.OpenAsync("V04-01-013");
        Page.Volte.RebootsAfter = reboots;
        Assert.AreEqual(reboots, Page.Volte.CommandText.EndsWith("adb reboot", StringComparison.Ordinal));
        await _shell.RunAsync();

        Assert.AreEqual(reboots, _shell.CallsOf("run volte").Single().Contains("--reboot-after", StringComparison.Ordinal));
        Assert.AreEqual(AdvancedScreen.S009, Page.CurrentScreen);
        AssertRunText("adv.volte.result.ok");
        CollectionAssert.AreEqual(new[] { note, "adv.volte.result.call" }, NoteKeys.ToArray());
    }

    [ScreenTestMethod]
    public async Task Volte_fails_when_the_setting_was_not_applied()
    {
        _shell.Answer("run volte", session => session.Result(1, "command-failed", items: new[] { AdvancedFixture.Item(VolteKey, "failed") }));
        await _shell.OpenAsync("V04-01-013");
        await _shell.RunAsync();

        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);
        Assert.IsTrue(Page.ShowsRootGuide);
    }

    // sin 변환

    [ScreenTestMethod]
    public async Task Sin_converts_without_a_device_and_hands_the_image_over()
    {
        var image = Path.Combine(_shell.Folder, "data", "output", "boot.img");
        _shell.Show();
        _shell.Answer("firmware convert-sin", session => session.Result(0, data: new { path = image }));
        await _shell.OpenAsync("V04-01-011");
        Assert.IsFalse(Page.RunCommand.CanExecute(null));

        _shell.PickedFile = _shell.NewFile("boot.sin");
        await Page.Sin.BrowseSinCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => Page.RunCommand.CanExecute(null));
        await _shell.RunAsync();

        Assert.HasCount(0, _shell.Requests);
        Assert.DoesNotContain("--overwrite", _shell.CallsOf("firmware convert-sin").Single());
        AssertRunText("adv.sin.result.ok");

        _shell.Answer("image inspect", session => session.Result(0, data: new { bytes = 16, sha256 = "00", isBootImage = true }));
        Page.Notes.Single().Links[1].Command.Execute(null);
        await WizardFixture.WaitForAsync(() => Page.CurrentScreen == AdvancedScreen.S007 && Page.Flash.ImageCheck == FileCheckState.Ok);
        Assert.AreEqual(image, Page.Flash.ImagePath);
    }

    [ScreenTestMethod]
    public async Task Sin_asks_before_overwriting()
    {
        _shell.Answer("plan firmware convert-sin", session => session.Result(0, data: new { outputs = new[] { new { path = "boot.img", exists = true } } }));
        await _shell.OpenAsync("V04-01-011");
        await Page.Sin.PickSinCommand.ExecuteAsync(_shell.NewFile("boot.sin"));
        await WizardFixture.WaitForAsync(() => Page.RunCommand.CanExecute(null));

        _shell.Confirm = () => Task.FromResult(false);
        await _shell.RunAsync();
        Assert.AreEqual(AdvancedScreen.S011, Page.CurrentScreen);

        _shell.Confirm = () => Task.FromResult(true);
        await _shell.RunAsync();
        Assert.Contains("--overwrite", _shell.CallsOf("firmware convert-sin").Single());
        Assert.IsNull(_shell.Requests[0].Target);
    }

    [ScreenTestMethod]
    public async Task Sin_inputs_cannot_be_changed_while_the_plan_is_read()
    {
        var plan = new TaskCompletionSource();
        _shell.Script("plan firmware convert-sin", async session =>
        {
            await plan.Task;
            session.Result(0, data: new { outputs = new[] { new { path = "boot.img", exists = true } } });
        });
        await _shell.OpenAsync("V04-01-011");
        await Page.Sin.PickSinCommand.ExecuteAsync(_shell.NewFile("boot.sin"));
        await WizardFixture.WaitForAsync(() => Page.RunCommand.CanExecute(null));
        _shell.Confirm = () => Task.FromResult(false);
        var running = _shell.RunAsync();

        Assert.IsTrue(Page.IsPreparing);
        Assert.IsFalse(CanChange());

        plan.SetResult();
        await running;
        Assert.IsTrue(CanChange());

        bool CanChange()
        {
            var states = new[]
            {
                Page.Sin.BrowseSinCommand.CanExecute(null),
                Page.Sin.PickSinCommand.CanExecute("other.sin"),
                Page.Sin.BrowseOutputCommand.CanExecute(null),
                Page.Sin.PickOutputCommand.CanExecute(_shell.Folder),
            };
            Assert.HasCount(1, states.Distinct());
            return states[0];
        }
    }

    [ScreenTestMethod]
    [DataRow("output-exists", "adv.sin.error.exists")]
    [DataRow("command-failed", "adv.sin.error.convert")]
    public async Task Sin_failures(string reason, string key)
    {
        _shell.Answer("firmware convert-sin", session => session.Result(1, reason));
        await _shell.OpenAsync("V04-01-011");
        await Page.Sin.PickSinCommand.ExecuteAsync(_shell.NewFile("boot.sin"));
        await WizardFixture.WaitForAsync(() => Page.RunCommand.CanExecute(null));
        await _shell.RunAsync();

        AssertRunText(key);
    }

    [ScreenTestMethod]
    public async Task Sin_checks_the_file_and_the_folder()
    {
        await _shell.OpenAsync("V04-01-011");
        await Page.Sin.PickSinCommand.ExecuteAsync(_shell.NewFile("empty.sin", 0));
        Assert.AreEqual(FileCheckState.Error, Page.Sin.SinCheck);
        Assert.AreEqual("프로그램 폴더의 data\\output", Page.Sin.OutputText);

        var missingDrive = "ZYXWVUTSRQPONMLKJIHGFED".First(letter => !Directory.Exists($@"{letter}:\"));
        await Page.Sin.PickOutputCommand.ExecuteAsync($@"{missingDrive}:\output");
        Assert.AreEqual(FileCheckState.Error, Page.Sin.OutputCheck);
        Assert.IsNotNull(Page.Sin.OutputErrorText);
    }

    [ScreenTestMethod]
    public async Task Sin_forgets_the_last_check_when_another_path_is_picked()
    {
        await _shell.OpenAsync("V04-01-011");
        await Page.Sin.PickSinCommand.ExecuteAsync(_shell.NewFile("boot.sin"));
        await WizardFixture.WaitForAsync(() => Page.RunCommand.CanExecute(null));

        var picking = Page.Sin.PickSinCommand.ExecuteAsync(Path.Combine(_shell.Folder, "missing.sin"));
        Assert.IsNull(Page.Sin.SinCheckText);
        Assert.IsFalse(Page.RunCommand.CanExecute(null));
        await picking;
        Assert.AreEqual(FileCheckState.Error, Page.Sin.SinCheck);

        await Page.Sin.PickSinCommand.ExecuteAsync(_shell.NewFile("boot.sin"));
        Assert.IsTrue(Page.RunCommand.CanExecute(null));
        picking = Page.Sin.PickOutputCommand.ExecuteAsync(_shell.Folder);
        Assert.IsFalse(Page.RunCommand.CanExecute(null));
        await picking;
        Assert.IsTrue(Page.RunCommand.CanExecute(null));
    }

    private static async Task WaitForCancelAsync(ScriptedSession session)
    {
        while (await session.ReceiveAsync() != EngineMessage.Cancel)
        {
        }
    }

    /// <summary>모두 마친 뒤 엔진이 끝나 다시 할 일이 없다.</summary>
    private void Boot(string state, string? cause = null) =>
        _shell.Answer("boot check", session => session.Result(0, data: new { state, cause }));

    private async Task OpenLockAsync(bool isFlashing = false)
    {
        await _shell.OpenAsync("V04-01-006");
        FillLock(isFlashing);
    }

    private void FillLock(bool isFlashing)
    {
        Page.Bootloader.IsLock = true;
        Page.Bootloader.UseFlashing = isFlashing;
        Page.Bootloader.IsAgreed = true;
    }

    /// <summary>Bootloader로 재부팅한 뒤 락이 실패한 화면을 연다.</summary>
    private async Task FailLockAsync(string reason)
    {
        _shell.Answer("run lock", session => session.Result(1, reason));
        await OpenLockAsync();
        await _shell.RunAsync();
        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);
        await ShowBootloaderAsync();
    }

    private async Task ShowBootloaderAsync()
    {
        _shell.Show(AdvancedFixture.Device("bootloader"));
        await Page.Monitor.RefreshAsync();
        Assert.AreEqual("bootloader", Page.Monitor.Devices.Single().Info.Mode);
    }

    private void AssertNoRetry(string items)
    {
        Assert.AreEqual(AdvancedScreen.S015, Page.CurrentScreen);
        Assert.AreEqual(items, Page.ItemsText.Replace('\u00A0', ' '));
        AssertRunText("common.run.engine.finished");
        Assert.DoesNotContain(Texts.Get("common.button.retry"), Page.RunText);
        Assert.IsNull(Page.Secondary);
        Assert.AreEqual(Texts.Get("common.button.ok"), Page.Primary?.Text);
        Assert.IsFalse(Page.RetryCommand.CanExecute(null));
    }

    /// <summary>문구의 자리 표시자에는 아무 값이나 들어갈 수 있다.</summary>
    private static bool Matches(string key, string text) =>
        Regex.IsMatch(text, $"^{string.Join(".+?", Regex.Split(Texts.Get(key), @"\{\w+\}").Select(Regex.Escape))}$", RegexOptions.Singleline);

    private bool IsRunText(string key) => Matches(key, Page.RunText);

    private void AssertRunText(string key) => Assert.IsTrue(IsRunText(key), $"{key}: {Page.RunText}");

    private static object SlotDevice(string mode, string? slot, string serial = AdvancedFixture.Serial, string state = "device") =>
        new { serial, maskedSerial = "QV71••••A2", mode, state, slot };

    /// <summary>플래싱을 뺀 기능의 입력을 실행할 수 있게 채운다.</summary>
    private void FillInputs()
    {
        AnswerDiagPlan();
        Page.Diag.UseMark4 = true;
        Page.Bootloader.IsAgreed = true;
        Page.Efs.Sim1 = Carrier.Skt;
    }

    private void AnswerDiagPlan() => _shell.Answer("plan efs open-diag", session => session.Result(0, data: new
    {
        commands = new[] { session.Arguments.Contains("--variant=mark4") ? "mark4" : "standard" },
    }));

    private async Task OpenFlashAsync(int exit = 0, int bytes = 16, bool isBootImage = true, bool? hasKernel = null)
    {
        _shell.Show(AdvancedFixture.Device("fastbootd"));
        _shell.Answer("image inspect", session => session.Result(exit, data: new { bytes, sha256 = "00", isBootImage, hasKernel }));
        await _shell.OpenAsync("V04-01-007");
        await Page.Flash.PickCommand.ExecuteAsync(_shell.NewFile("boot.img"));
    }
}
