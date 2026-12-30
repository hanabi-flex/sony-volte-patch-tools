using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Dependencies;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

[TestClass]
public class DependenciesTests
{
    private static readonly WizardReturnTarget UnlockTarget = new(1, "V03-02-007");

    private readonly Dictionary<string, Func<ScriptedSession, Task>> _script = [];
    private readonly Fakes _app = new();
    private readonly List<DependenciesScreen> _switched = [];
    private readonly Strings _strings = Shipped.Strings("ko-KR");
    private DependencyData[] _checked = [];
    private string _folder = null!;
    private ScriptedEngine _engine = null!;
    private EngineClient _client = null!;
    private WizardSession _session = null!;
    private bool _allowsReboot = true;
    private int _reboots;

    [TestInitialize]
    public void Prepare()
    {
        _folder = Directory.CreateTempSubdirectory("sonyvolte-deps-").FullName;
        _script["history finish"] = session =>
        {
            session.Result(0);
            return Task.CompletedTask;
        };
        Check(Driver(), Adb());
    }

    [TestCleanup]
    public void DeleteFolder()
    {
        Directory.Delete(_folder, recursive: true);
        Assert.IsNull(_engine.Error);
    }

    [ScreenTestMethod]
    public async Task Entering_checks_quietly_and_selects_what_is_missing()
    {
        Check(Driver() with { State = "installed" }, Adb());
        var release = Hold("dependencies check");
        var page = Create();
        var entering = page.EnterAsync(null);
        await Until(() => page.Items.Count == 2);

        Assert.AreEqual(DependenciesScreen.S008, page.CurrentScreen);
        Assert.IsTrue(page.IsAutoChecking);
        Assert.AreEqual(EngineTaskKind.None, page.RunningKind);
        CollectionAssert.AreEqual(new[] { "driver", "adb" }, page.Items.Select(row => row.Id).ToArray());
        Assert.AreEqual("확인 중...", page.SelectedItem?.Location);
        Assert.IsEmpty(page.SelectedItem!.Notes);
        Assert.IsFalse(page.Items[0].CanCheck);
        Assert.IsNull(page.Tertiary);
        Assert.IsFalse(page.InstallCommand.CanExecute(null));
        Assert.IsTrue(page.MainCommand.CanExecute(null));

        release.SetResult();
        await entering;

        Assert.AreEqual(DependenciesScreen.S009, page.CurrentScreen);
        CollectionAssert.AreEqual(new[] { "adb" }, CheckedIds(page));
        Assert.IsNull(page.AllChecked);
        Assert.IsTrue(page.HasCheckResult);
        Assert.IsTrue(page.InstallCommand.CanExecute(null));
        Assert.IsFalse(page.RemoveCommand.CanExecute(null));
        Assert.IsTrue(page.ShowRemoveHint);
        Assert.AreEqual("다시 점검", page.Tertiary?.Text);
        CollectionAssert.AreEqual(new[] { "dependencies", "check", "--events" }, _engine.Calls[0].ToArray());
    }

    [ScreenTestMethod]
    public async Task Step_selects_only_what_it_needs()
    {
        Check(Driver(), Adb(required: true));
        var page = Create();

        await page.EnterAsync(UnlockTarget);

        CollectionAssert.AreEqual(new[] { "adb" }, CheckedIds(page));
        CollectionAssert.Contains(_engine.Calls[0].ToArray(), "--for=unlock");
    }

    [ScreenTestMethod]
    [DataRow("installed", false, "deps.status.installed", "deps.detail.note.external")]
    [DataRow("missing", false, "deps.status.required", "deps.detail.note.uac")]
    [DataRow("missing", true, "deps.status.reboot", "deps.detail.note.uac")]
    [DataRow("error", false, "deps.status.error", "deps.detail.note.driver")]
    public async Task Engine_values_become_a_status(string state, bool rebootPending, string status, string note)
    {
        Check(new DependencyData("driver", state, NeedsAdmin: true, RebootPending: rebootPending));
        var page = Create();

        await page.EnterAsync(null);

        var row = page.Items[0];
        Assert.AreEqual(_strings.Get(status), row.StatusText);
        var isChosen = row.IsChecked;
        row.IsChecked = false;
        Assert.AreEqual($"필수 드라이버, 체크 안 됨, {_strings.Get(status)}", row.AccessibleName);
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        row.IsChecked = true;
        Assert.AreEqual($"필수 드라이버, 체크됨, {_strings.Get(status)}", row.AccessibleName);
        CollectionAssert.Contains(changed, nameof(row.AccessibleName));
        CollectionAssert.Contains(row.Notes.Select(item => item.Text).ToArray(), _strings.Get(note));
        CollectionAssert.Contains(row.Notes.Select(item => item.Text).ToArray(), _strings.Get("deps.detail.note.uac"));
        Assert.AreEqual("관리자 권한 필요", row.Permission);
        Assert.AreEqual(state == "missing" && !rebootPending, isChosen);
    }

    [ScreenTestMethod]
    public async Task Adb_from_settings_cannot_be_chosen()
    {
        Check(Driver(), Adb() with { Source = "custom", Path = @"D:\Tools" });
        var page = Create();
        await page.EnterAsync(null);
        var adb = page.Items[1];

        Assert.IsFalse(adb.CanCheck);
        Assert.IsFalse(adb.IsChecked);
        Assert.AreEqual(@"설정에서 지정한 경로 (D:\Tools)", adb.Source);
        Assert.IsTrue(adb.Notes.Single(note => note.IsCaution).Text.Contains("adb.exe", StringComparison.Ordinal));

        Assert.IsTrue(page.AllChecked);
        page.ToggleAllCommand.Execute(null);
        Assert.IsFalse(page.AllChecked);
        page.ToggleAllCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { "driver" }, CheckedIds(page));
    }

    [ScreenTestMethod]
    [DataRow("result")]
    [DataRow("timeout")]
    public async Task Failed_check_marks_every_item(string failure)
    {
        _script["dependencies check"] = async session =>
        {
            Steps(session);
            if (failure == "timeout")
            {
                await session.Delay(60);
            }

            session.Result(1, "command-failed");
        };
        var page = Create(checkLimit: failure == "timeout" ? 0.2 : 30);

        await page.EnterAsync(null);

        Assert.AreEqual(DependenciesScreen.S009, page.CurrentScreen);
        Assert.IsTrue(page.HasCheckError);
        Assert.IsFalse(page.HasCheckResult);
        Assert.IsTrue(page.Items.All(row => row is { Status: DependencyStatus.Error, IsChecked: false, CanCheck: true }));
        Assert.AreEqual("없음", page.SelectedItem?.Source);

        // 확인하지 못한 항목도 설치를 시도할 수 있고, 다시 점검하면 상태를 되찾는다.
        page.Items[0].IsChecked = true;
        Assert.IsTrue(page.InstallCommand.CanExecute(null));
        Check(Driver(), Adb());
        await page.RecheckCommand.ExecuteAsync(null);
        Assert.IsFalse(page.HasCheckError);
    }

    [ScreenTestMethod]
    public async Task Failed_check_without_items_leaves_only_recheck()
    {
        Answer("dependencies check", session => session.Result(1, "command-failed"));
        var page = Create();

        await page.EnterAsync(null);

        Assert.IsTrue(page.HasCheckError);
        Assert.IsFalse(page.ShowToggleAll);
        Assert.IsFalse(page.HasSelectedItem);
        Assert.IsTrue(page.RecheckCommand.CanExecute(null));
        Assert.IsFalse(page.InstallCommand.CanExecute(null));
        Assert.IsFalse(page.RemoveCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Recheck_keeps_the_shown_item_and_asks_before_leaving()
    {
        var page = Create();
        await page.EnterAsync(null);
        page.SelectedItem = page.Items[1];
        _script["dependencies check"] = async session => await session.ReceiveAsync();

        var checking = page.RecheckCommand.ExecuteAsync(null);
        Assert.AreEqual(DependenciesScreen.S008, page.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.Read, page.RunningKind);
        Assert.IsEmpty(CheckedIds(page));
        Assert.AreEqual("adb", page.SelectedItem?.Id);

        _app.Answers = false;
        await page.MainCommand.ExecuteAsync(null);
        Assert.IsNull(_app.Opened);

        _app.Answers = true;
        await page.MainCommand.ExecuteAsync(null);
        await checking;
        Assert.AreEqual(AppPage.Home, _app.Opened?.Page);
        Assert.IsFalse(page.HasCheckError);
    }

    [ScreenTestMethod]
    public async Task Install_runs_the_chosen_items_and_returns_to_the_step()
    {
        Check(Driver(required: true), Adb(required: true));
        List<string?> texts = [];
        List<double> progress = [];
        var page = Create();
        _script["dependencies install"] = session =>
        {
            session.StepStart("driver", "write", "common.step.install");
            session.Emit(new { type = "action", action = "admin-consent" });
            session.Log("command", "pnputil /add-driver");
            session.StepEnd("driver", "write");
            session.StepStart("adb", "write", "common.step.install");
            session.StepEnd("adb", "write");
            session.Result(0, items: new[] { Done("driver"), Done("adb") }, historyId: "h1", warnings: ["history-unsaved"]);
            return Task.CompletedTask;
        };
        await page.EnterAsync(UnlockTarget);
        page.PropertyChanged += (_, _) =>
        {
            texts.Add(page.StatusText);
            progress.Add(page.Progress?.Value ?? 0);
        };

        await page.InstallCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(
            new[] { "dependencies", "install", "--events", "--task=deps.install", "--source=deps", "--history=new", "--yes", "driver", "adb" },
            _engine.Calls.Single(call => call[1] == "install").ToArray());
        CollectionAssert.IsSubsetOf(
            new[]
            {
                "필수 드라이버 설치 중... (1/2)",
                "관리자 권한 승인 대기 중... SmartScreen 경고 창이 먼저 나오면 추가 정보 > 실행을, UAC 창에서는 예를 선택해 주세요.",
                "ADB (Android Debug Bridge) 설치 중... (2/2)",
            },
            texts);
        CollectionAssert.IsSubsetOf(new[] { 0, 0.5, 1 }, progress);
        CollectionAssert.AreEqual(new[] { DependenciesScreen.S009, DependenciesScreen.S010, DependenciesScreen.S012 }, _switched);
        Assert.AreEqual("[1/2] 필수 드라이버 설치", LogFormat.Body(page.LogLines[0], _strings)[0]);
        Assert.AreEqual("[2/2] ADB (Android Debug Bridge) 설치", LogFormat.Body(page.LogLines[2], _strings)[0]);
        Assert.AreEqual(("deps.done.summary", LogLevel.Ok), (page.LogLines[^1].Key, page.LogLines[^1].Level));
        Assert.AreEqual("필수 프로그램 설치 완료", page.PageTitle);
        Assert.AreEqual("설치 완료 (2/2)\n" + _strings.Get("common.run.historyunsaved.body"), page.StatusText);
        Assert.IsFalse(page.HasResultCard);
        Assert.IsFalse(page.ShowMain);
        CollectionAssert.IsSubsetOf(
            new[] { "h1", "--outcome=done", "--message-key=deps.done.status" }, _engine.Calls.Single(call => call[0] == "history").ToArray());

        await page.OkCommand.ExecuteAsync(null);
        Assert.AreEqual((AppPage.Wizard, UnlockTarget), _app.Opened);
    }

    [ScreenTestMethod]
    public async Task Changed_state_is_shown_instead_of_running()
    {
        var page = Create();
        await page.EnterAsync(null);
        Check(Driver(), Adb() with { State = "installed", Removable = true });

        await page.InstallCommand.ExecuteAsync(null);

        Assert.AreEqual(DependenciesScreen.S009, page.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.None, page.RunningKind);
        CollectionAssert.AreEqual(new[] { "driver" }, CheckedIds(page));
        Assert.HasCount(3, _engine.Calls);
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task State_changed_at_the_engine_recheck_is_checked_again(bool isRetry)
    {
        var page = Create();
        await page.EnterAsync(null);
        if (isRetry)
        {
            Finish("dependencies install", 1, "locked");
            await page.InstallCommand.ExecuteAsync(null);
            Assert.AreEqual(DependenciesScreen.S013, page.CurrentScreen);
        }

        Answer("dependencies install", session =>
        {
            Check(Driver(), Adb() with { State = "installed", Removable = true });
            session.Result(1, "recheck", new { mismatch = "file" }, historyId: "h1");
        });
        _switched.Clear();
        await (isRetry ? page.RetryCommand : page.InstallCommand).ExecuteAsync(null);

        Assert.AreEqual(DependenciesScreen.S009, page.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.None, page.RunningKind);
        Assert.IsFalse(page.HasCheckError);
        CollectionAssert.AreEqual(new[] { "driver" }, CheckedIds(page));
        CollectionAssert.DoesNotContain(_switched, DependenciesScreen.S013);
        CollectionAssert.IsSubsetOf(new[] { "h1", "--outcome=failed" }, _engine.Calls.Single(call => call[0] == "history").ToArray());
    }

    [ScreenTestMethod]
    public async Task Failed_verification_does_not_run()
    {
        var page = Create();
        await page.EnterAsync(null);
        var release = Hold("dependencies check", exit: 1);

        var installing = page.InstallCommand.ExecuteAsync(null);
        Assert.AreEqual(DependenciesScreen.S009, page.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.Read, page.RunningKind);
        Assert.IsFalse(page.Items[0].CanCheck);
        Assert.IsFalse(page.RecheckCommand.CanExecute(null));
        Assert.IsFalse(page.CanToggleAll);
        release.SetResult();
        await installing;

        Assert.IsTrue(page.HasCheckError);
        Assert.IsTrue(page.RecheckCommand.CanExecute(null));
        Assert.IsFalse(_engine.Calls.Any(call => call[1] == "install"));
    }

    [ScreenTestMethod]
    public async Task Leaving_while_verifying_never_installs()
    {
        var page = Create();
        await page.EnterAsync(null);
        var release = Hold("dependencies check");
        var installing = page.InstallCommand.ExecuteAsync(null);

        var leaving = page.CancelRunningAsync();
        release.SetResult();
        await leaving;
        await installing;

        Assert.IsFalse(_engine.Calls.Any(call => call[1] == "install"));
        Assert.AreEqual(EngineTaskKind.None, page.RunningKind);
    }

    [ScreenTestMethod]
    public async Task Unrecorded_driver_can_be_removed_after_a_warning()
    {
        var recorded = Driver() with { State = "installed", Removable = true };
        var unrecorded = recorded with { Unrecorded = true };
        var adb = Adb() with { State = "installed", Removable = true };
        Check(unrecorded, adb);
        Finish("dependencies remove", 0, null, Done("driver"), Done("adb"));
        var page = Create();
        await page.EnterAsync(null);
        _app.Answers = false;

        // 드라이버를 고르지 않았으면 알릴 것이 없다.
        page.Items[1].IsChecked = true;
        await page.RemoveCommand.ExecuteAsync(null);
        Assert.IsFalse(_app.WarnedUnrecorded);

        page.Items[0].IsChecked = true;
        Assert.IsTrue(page.RemoveCommand.CanExecute(null));
        Assert.IsFalse(page.ShowRemoveHint);
        Assert.IsFalse(page.Items[0].Notes.Any(note => note.Text.Contains("제거할 수 없습니다", StringComparison.Ordinal)));
        await page.RemoveCommand.ExecuteAsync(null);
        Assert.IsTrue(_app.WarnedUnrecorded);

        // 알리지 않은 채 물은 뒤 기록이 없어졌으면 제거하지 않고 다시 점검한다.
        Check(recorded, adb);
        await page.RecheckCommand.ExecuteAsync(null);
        page.Items[0].IsChecked = true;
        Check(unrecorded, adb);
        _app.Answers = true;
        await page.RemoveCommand.ExecuteAsync(null);
        Assert.IsFalse(_app.WarnedUnrecorded);
        Assert.IsFalse(_engine.Calls.Any(call => call[1] == "remove"));

        page.Items[0].IsChecked = true;
        await page.RemoveCommand.ExecuteAsync(null);
        Assert.IsTrue(_app.WarnedUnrecorded);
        Assert.AreEqual(DependenciesScreen.S012, page.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Only_removable_items_can_be_removed_after_asking()
    {
        Check(Driver() with { State = "installed" }, Adb() with { State = "installed", Removable = true });
        Finish("dependencies remove", 0, null, Done("driver"), Done("adb"));
        var page = Create();
        await page.EnterAsync(UnlockTarget);
        page.ToggleAllCommand.Execute(null);
        Assert.IsFalse(page.RemoveCommand.CanExecute(null));
        Assert.IsTrue(page.ShowRemoveHint);
        page.Items[0].IsChecked = false;
        Assert.IsFalse(page.ShowRemoveHint);
        Assert.IsTrue(page.RemoveCommand.CanExecute(null));

        // 드라이버도 제거할 수 있으면 함께 제거한다.
        Check(Driver() with { State = "installed", Removable = true }, Adb() with { State = "installed", Removable = true });
        await page.RecheckCommand.ExecuteAsync(null);
        page.ToggleAllCommand.Execute(null);
        Assert.IsFalse(page.ShowRemoveHint);
        _switched.Clear();

        _app.Answers = false;
        await page.RemoveCommand.ExecuteAsync(null);
        Assert.AreEqual(DependenciesScreen.S009, page.CurrentScreen);
        CollectionAssert.AreEqual(new[] { "driver", "adb" }, CheckedIds(page));

        _app.Answers = true;
        await page.RemoveCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { "deps.item.driver.name", "deps.item.adb.name" }, _app.Removed?.ToArray());
        CollectionAssert.AreEqual(new[] { DependenciesScreen.S009, DependenciesScreen.S011, DependenciesScreen.S012 }, _switched);
        Assert.AreEqual("필수 프로그램 제거 완료", page.PageTitle);
        Assert.AreEqual("제거 완료 (2/2)", page.StatusText);
        Assert.AreEqual("제거 로그", page.LogLabel);
        CollectionAssert.Contains(_engine.Calls.Single(call => call[1] == "remove").ToArray(), "--task=deps.remove");

        // 제거를 마친 것은 돌아갈 이유가 아니다.
        await page.OkCommand.ExecuteAsync(null);
        Assert.IsNull(_app.Opened);
        Assert.AreEqual(DependenciesScreen.S009, page.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Pending_reboot_is_offered_and_a_refusal_is_shown()
    {
        Finish("dependencies install", 0, null, Done("driver", rebootPending: true), Done("adb"));
        var page = Create();
        await page.EnterAsync(UnlockTarget);
        page.Items[0].IsChecked = page.Items[1].IsChecked = true;
        await page.InstallCommand.ExecuteAsync(null);

        Assert.AreEqual(DependenciesScreen.S005, page.CurrentScreen);
        Assert.AreEqual(StatusCardKind.Warning, page.ResultCardKind);
        Assert.IsTrue(page.ResultCardBody.StartsWith("필수 드라이버 작업을", StringComparison.Ordinal));
        Assert.AreEqual("설치 완료 (2/2) · 재부팅 필요", page.StatusText);
        Assert.AreEqual(StatusLineKind.Warning, page.StatusKind);
        Assert.AreEqual(("deps.reboot.summary", LogLevel.Warning), (page.LogLines[^1].Key, page.LogLines[^1].Level));
        Assert.AreEqual(("확인", "지금 재부팅"), (page.Secondary?.Text, page.Primary?.Text));

        _app.Answers = false;
        await page.RebootCommand.ExecuteAsync(null);
        Assert.AreEqual(0, _reboots);

        _app.Answers = true;
        _allowsReboot = false;
        await page.RebootCommand.ExecuteAsync(null);
        Assert.AreEqual(1, _reboots);
        Assert.AreEqual(_strings.Get("deps.reboot.failed"), page.StatusText);
        Assert.AreEqual(StatusLineKind.Failed, page.StatusKind);

        // 재부팅하기 전에는 단계로 돌아가지 않는다.
        await page.OkCommand.ExecuteAsync(null);
        Assert.IsNull(_app.Opened);
    }

    [ScreenTestMethod]
    [DataRow("failed", "uac", "관리자 권한 요청이 거부되었습니다. 다시 시도를 누른 후 UAC 창에서 예를 선택해 주세요.")]
    [DataRow("failed", "command-failed", "설치 프로그램이 실패했습니다(오류 코드 1603).")]
    [DataRow("failed", "verify", "설치 후 확인되지 않았습니다. 다시 점검해 주세요.")]
    [DataRow("failed", "missing", "설치 파일을 찾을 수 없습니다. 프로그램을 다시 내려받아 주세요.")]
    [DataRow("failed", "other", "실패")]
    [DataRow("unknown", "timeout", "적용 여부 알 수 없음")]
    public async Task Partial_failure_lists_reasons_and_retries_the_rest(string status, string reason, string text)
    {
        Finish("dependencies install", 2, reason, Done("driver"), Item("adb", status, reason, new { code = 1603 }));
        var page = Create();
        await page.EnterAsync(null);
        await page.InstallCommand.ExecuteAsync(null);

        Assert.AreEqual(DependenciesScreen.S013, page.CurrentScreen);
        Assert.AreEqual("필수 프로그램 설치 실패", page.PageTitle);
        Assert.AreEqual(StatusCardKind.Failed, page.ResultCardKind);
        Assert.AreEqual("일부 항목을 설치하지 못했습니다", page.ResultCardTitle);
        Assert.AreEqual($"필수 드라이버 — 설치 완료\nADB (Android Debug Bridge) — {text}", page.ResultCardBody);
        Assert.AreEqual("설치 실패 (1/2 완료)", page.StatusText);
        Assert.AreEqual(new BottomBarProgress(0.5, BottomBarProgressState.Error), page.Progress);

        var checks = _engine.Calls.Count(call => call[1] == "check");
        Finish("dependencies install", 0, null, Done("adb"));
        await page.RetryCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { "--yes", "adb" }, _engine.Calls.Last(call => call[1] == "install").TakeLast(2).ToArray());
        Assert.AreEqual(checks, _engine.Calls.Count(call => call[1] == "check"));
        Assert.AreEqual("설치 완료 (1/1)", page.StatusText);
    }

    [ScreenTestMethod]
    public async Task Retrying_the_rest_does_not_forget_the_reboot()
    {
        Finish("dependencies install", 2, "verify", Done("driver", rebootPending: true), Item("adb", "failed", "verify"));
        var page = Create();
        await page.EnterAsync(null);
        await page.InstallCommand.ExecuteAsync(null);
        Assert.AreEqual(DependenciesScreen.S013, page.CurrentScreen);

        Finish("dependencies install", 0, null, Done("adb"));
        await page.RetryCommand.ExecuteAsync(null);

        Assert.AreEqual(DependenciesScreen.S005, page.CurrentScreen);
        StringAssert.StartsWith(page.ResultCardBody, "필수 드라이버 ", StringComparison.Ordinal);
        await page.OkCommand.ExecuteAsync(null);
        Assert.IsNull(_app.Opened);

        // 새로 시작한 작업은 앞의 재부팅을 이어받지 않는다.
        await page.InstallCommand.ExecuteAsync(null);
        Assert.AreEqual(DependenciesScreen.S012, page.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Step_is_not_reopened_while_it_still_needs_a_reboot(bool isRequired)
    {
        Check(Driver(isRequired) with { RebootPending = true }, Adb(required: true));
        Finish("dependencies install", 0, null, Done("adb"));
        var page = Create();
        await page.EnterAsync(UnlockTarget);
        CollectionAssert.AreEqual(new[] { "adb" }, CheckedIds(page));
        await page.InstallCommand.ExecuteAsync(null);
        await page.OkCommand.ExecuteAsync(null);

        Assert.AreEqual(isRequired ? DependenciesScreen.S009 : DependenciesScreen.S012, page.CurrentScreen);
        Assert.AreEqual(isRequired, _app.Opened is null);
    }

    [ScreenTestMethod]
    [DataRow(1, "locked", "common.run.locked.body")]
    [DataRow(1, "history-unwritable", "common.run.history.body")]
    [DataRow(1, "tool-missing", "common.run.toolmissing.body")]
    [DataRow(1, "timeout", "common.run.timeout.body")]
    [DataRow(5, "invalid-args", "common.run.engine.body")]
    public async Task Work_that_did_not_start_shows_why(int exit, string reason, string bodyKey)
    {
        Finish("dependencies install", exit, reason);
        var page = Create();
        await page.EnterAsync(null);
        await page.InstallCommand.ExecuteAsync(null);

        Assert.AreEqual(DependenciesScreen.S013, page.CurrentScreen);
        Assert.AreEqual("선택한 항목을 설치하지 못했습니다", page.ResultCardTitle);
        Assert.AreEqual(_strings.Get(bodyKey), page.ResultCardBody);
        Assert.AreEqual("설치 실패 (0/2 완료)", page.StatusText);

        await page.RetryCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { "driver", "adb" }, _engine.Calls.Last(call => call[1] == "install").TakeLast(2).ToArray());
    }

    [ScreenTestMethod]
    public async Task Dead_engine_retries_only_what_was_not_confirmed()
    {
        Answer("dependencies install", session =>
        {
            session.StepStart("driver", "write");
            session.StepEnd("driver", "write");
            session.StepStart("adb", "write");
        });
        var page = Create();
        await page.EnterAsync(null);
        await page.InstallCommand.ExecuteAsync(null);

        Assert.AreEqual(_strings.Get("common.run.engine.body"), page.ResultCardBody);
        Assert.AreEqual("설치 실패 (1/2 완료)", page.StatusText);

        await page.RetryCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { "--yes", "adb" }, _engine.Calls.Last(call => call[1] == "install").TakeLast(2).ToArray());
    }

    [ScreenTestMethod]
    public async Task Cancelling_finishes_the_current_item_and_skips_the_rest()
    {
        var started = new TaskCompletionSource();
        _script["dependencies install"] = async session =>
        {
            await started.Task;
            session.StepStart("driver", "write");
            await session.ReceiveAsync();
            session.StepEnd("driver", "write");
            session.Result(4, items: new[] { Done("driver"), Item("adb", "skipped") }, cancelRequested: true, historyId: "h1");
        };
        var page = Create();
        await page.EnterAsync(null);
        var installing = page.InstallCommand.ExecuteAsync(null);
        await Until(() => page.CancelCommand.CanExecute(null));

        // 첫 항목을 알리기 전에도 기록 중이라 창을 닫거나 취소해도 설치 프로그램을 끊지 않는다.
        Assert.AreEqual(EngineTaskKind.Write, _client.Writing?.Kind);
        started.SetResult();
        Assert.AreEqual(StopKind.Install, page.StopKind);
        Assert.AreEqual(EngineTaskKind.Write, page.RunningKind);
        Assert.IsFalse(page.Primary!.IsAccent);

        _app.Answers = false;
        await page.CancelCommand.ExecuteAsync(null);
        Assert.IsFalse(page.IsStopping);

        _app.Answers = true;
        await page.CancelCommand.ExecuteAsync(null);
        Assert.IsTrue(page.IsStopping);
        Assert.IsFalse(page.CancelCommand.CanExecute(null));
        Assert.AreEqual(_strings.Get("deps.install.cancelling"), page.StatusText);
        await installing;

        Assert.AreEqual("필수 프로그램 설치 중단", page.PageTitle);
        Assert.AreEqual((StatusCardKind.Warning, "작업을 중단했습니다"), (page.ResultCardKind, page.ResultCardTitle));
        Assert.AreEqual("필수 드라이버 — 설치 완료\nADB (Android Debug Bridge) — 건너뜀", page.ResultCardBody);
        Assert.AreEqual("중단 (1/2 완료)", page.StatusText);
        Assert.AreEqual(BottomBarProgressState.Paused, page.Progress?.State);
        Assert.IsNull(page.StopKind);
        Assert.IsFalse(page.IsStopping);
        CollectionAssert.Contains(_engine.Calls.Single(call => call[0] == "history").ToArray(), "--outcome=cancelled");
    }

    [ScreenTestMethod]
    [DataRow("install")]
    [DataRow("remove")]
    public async Task Cancelling_while_waiting_for_consent_does_not_ask(string name)
    {
        var isInstall = name == "install";
        if (!isInstall)
        {
            Check(Driver() with { State = "installed", Removable = true }, Adb() with { State = "installed", Removable = true });
        }

        _script[$"dependencies {name}"] = async session =>
        {
            session.StepStart("driver", "write");
            session.Emit(new { type = "action", action = "admin-consent" });
            while (await session.ReceiveAsync() != EngineMessage.Cancel)
            {
            }

            session.StepEnd("driver", "write", "skipped");
            session.Result(4, items: new[] { Item("driver", "skipped"), Item("adb", "skipped") }, cancelRequested: true, historyId: "h1");
        };
        var page = Create();
        await page.EnterAsync(null);
        if (!isInstall)
        {
            page.ToggleAllCommand.Execute(null);
        }

        var running = (isInstall ? page.InstallCommand : page.RemoveCommand).ExecuteAsync(null);
        await Until(() => page.StatusText == _strings.Get("deps.install.uac"));

        // 물으면 취소하지 않는 쪽으로 답한다.
        _app.Answers = false;
        await page.CancelCommand.ExecuteAsync(null);
        await running;

        Assert.AreEqual(0, _app.StopQuestions);
        Assert.AreEqual(DependenciesScreen.S013, page.CurrentScreen);
        Assert.AreEqual((StatusCardKind.Warning, "작업을 중단했습니다"), (page.ResultCardKind, page.ResultCardTitle));
        Assert.AreEqual("필수 드라이버 — 건너뜀\nADB (Android Debug Bridge) — 건너뜀", page.ResultCardBody);
        Assert.AreEqual("중단 (0/2 완료)", page.StatusText);
        Assert.IsTrue(page.RetryCommand.CanExecute(null));
    }

    /// <summary>승인을 받은 뒤에는 설치 프로그램이 실행 중이므로 다시 묻는다.</summary>
    [ScreenTestMethod]
    public async Task Cancelling_after_consent_asks_again()
    {
        var finish = new TaskCompletionSource();
        _script["dependencies install"] = async session =>
        {
            session.StepStart("driver", "write");
            session.Emit(new { type = "action", action = "admin-consent" });
            session.Log("command", "setup.exe");
            await finish.Task;
            session.StepEnd("driver", "write");
            session.Result(0, items: new[] { Done("driver"), Done("adb") });
        };
        var page = Create();
        await page.EnterAsync(null);
        var installing = page.InstallCommand.ExecuteAsync(null);
        await Until(() => page.LogLines.Count == 2);

        _app.Answers = false;
        await page.CancelCommand.ExecuteAsync(null);

        Assert.AreEqual(1, _app.StopQuestions);
        Assert.IsFalse(page.IsStopping);
        finish.SetResult();
        await installing;
        Assert.AreEqual(DependenciesScreen.S012, page.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Going_home_drops_the_step_that_was_waiting()
    {
        var page = Create();
        _session.PausedStep = new BlankStepViewModel(1, Context());
        await page.EnterAsync(UnlockTarget);

        await page.MainCommand.ExecuteAsync(null);

        Assert.AreEqual(AppPage.Home, _app.Opened?.Page);
        Assert.IsNull(_session.PausedStep);
    }

    [ScreenTestMethod]
    public async Task Language_change_rewrites_results_until_the_page_is_left()
    {
        Finish("dependencies install", 1, "command-failed", Item("driver", "failed", "uac"), Item("adb", "skipped"));
        var page = Create();
        await page.EnterAsync(null);
        await page.InstallCommand.ExecuteAsync(null);
        var changes = 0;
        page.PropertyChanged += (_, _) => changes++;

        _strings.SetLanguage("en-US");

        Assert.AreNotEqual(0, changes);
        Assert.IsTrue(page.ResultCardBody.EndsWith(_strings.Get("common.status.skipped"), StringComparison.Ordinal));
        Assert.AreEqual(_strings.Get("deps.failed.title"), page.PageTitle);

        page.Close();
        changes = 0;
        _strings.SetLanguage("ko-KR");
        Assert.AreEqual(0, changes);
    }

    private static string[] CheckedIds(DependenciesPageViewModel page) =>
        [.. page.Items.Where(row => row.IsChecked).Select(row => row.Id)];

    private static DependencyData Driver(bool required = false) => new("driver", "missing", required, NeedsAdmin: true);

    private static DependencyData Adb(bool required = false) => new("adb", "missing", required);

    private static object Done(string id, bool rebootPending = false) => new { id, status = "done", rebootPending };

    private static object Item(string id, string status, string? reason = null, object? args = null) => new { id, status, reason, args };

    private static void Steps(ScriptedSession session)
    {
        foreach (var id in new[] { "driver", "adb" })
        {
            session.StepStart(id, "read", $"deps.item.{id}.name", new { kind = "install" });
        }

        session.StepStart("magisk", "read", "deps.item.magisk.name", new { kind = "bundled" });
    }

    private static async Task Until(Func<bool> isReached)
    {
        for (var tries = 0; !isReached(); tries++)
        {
            Assert.IsLessThan(200, tries, "기다린 상태가 되지 않았다.");
            await Task.Delay(10);
        }
    }

    private void Check(params DependencyData[] items)
    {
        _checked = items;
        Answer("dependencies check", session => ReportCheck(session, items));
    }

    private void ReportCheck(ScriptedSession session, DependencyData[] items) => session.Result(0, items: items
        .Select(item => new
        {
            id = item.Id, nameKey = $"deps.item.{item.Id}.name", kind = "install", required = item.Required, state = item.State,
            path = item.Path, source = item.Source, needsAdmin = item.NeedsAdmin, removable = item.Removable,
            unrecorded = item.Unrecorded, rebootPending = item.RebootPending,
        })
        .Append<object>(new { id = "magisk", nameKey = "deps.item.magisk.name", kind = "bundled", required = true, state = "missing" }));

    /// <summary>항목을 알린 뒤 풀어 줄 때까지 끝나지 않는 점검. 결과는 앞에서 <see cref="Check"/>로 정한 것이다.</summary>
    private TaskCompletionSource Hold(string command, int exit = 0)
    {
        var release = new TaskCompletionSource();
        _script[command] = async session =>
        {
            Steps(session);
            await release.Task;
            if (exit == 0)
            {
                ReportCheck(session, _checked);
            }
            else
            {
                session.Result(exit, "command-failed");
            }
        };
        return release;
    }

    private void Finish(string command, int exit, string? reason, params object[] items) =>
        Answer(command, session => session.Result(exit, reason, items: items));

    private void Answer(string command, Action<ScriptedSession> answer) => _script[command] = session =>
    {
        answer(session);
        return Task.CompletedTask;
    };

    private DependenciesPageViewModel Create(double checkLimit = 30)
    {
        Assert.IsNotNull(SynchronizationContext.Current);
        _engine = new ScriptedEngine(session => _script[session.Command](session));
        _client = new EngineClient(_engine) { CancelLimit = TimeSpan.FromMilliseconds(100) };
        _session = new WizardSession(_client);
        var page = new DependenciesPageViewModel(Context(), () =>
        {
            _reboots++;
            return _allowsReboot;
        })
        {
            CheckLimit = TimeSpan.FromSeconds(checkLimit),
        };
        page.PropertyChanged += (_, _) =>
        {
            if (page.CurrentScreen != (_switched.Count > 0 ? _switched[^1] : DependenciesScreen.S008))
            {
                _switched.Add(page.CurrentScreen);
            }
        };
        return page;
    }

    private WizardContext Context() =>
        new(_client, _strings, new SettingsStore(AppSettings.Load(_folder), _client), _session, _app, _app, _app);

    private sealed record DependencyData(
        string Id,
        string State,
        bool Required = false,
        bool NeedsAdmin = false,
        bool Removable = false,
        bool Unrecorded = false,
        bool RebootPending = false,
        string Source = "bundle",
        string? Path = null);

    /// <summary>대화상자에 <see cref="Answers"/>로 답하고 연 페이지를 적어 둔다.</summary>
    private sealed class Fakes : FakeShell
    {
        public bool Answers { get; set; } = true;

        public (AppPage Page, object? Parameter)? Opened { get; private set; }

        public IReadOnlyList<string>? Removed { get; private set; }

        /// <summary>제거를 물을 때 설치 기록이 없는 드라이버를 알렸다.</summary>
        public bool WarnedUnrecorded { get; private set; }

        public override void Open(AppPage page, object? parameter = null) => Opened = (page, parameter);

        public override Task<bool> ConfirmLeaveAsync(IPageTask page, LeaveTarget target, string? stepKey = null) =>
            Task.FromResult(page.RunningKind == EngineTaskKind.None || Answers);

        public int StopQuestions { get; private set; }

        public override Task<bool> ConfirmStopAsync(IPageTask page)
        {
            StopQuestions++;
            return Task.FromResult(Answers);
        }

        public override Task<bool> ConfirmRemoveDependenciesAsync(IReadOnlyList<string> nameKeys, bool hasUnrecorded)
        {
            Removed = nameKeys;
            WarnedUnrecorded = hasUnrecorded;
            return Task.FromResult(Answers);
        }

        public override Task<bool> ConfirmRebootAsync() => Task.FromResult(Answers);
    }
}
