using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Tools;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>기타 도구(V05-01). 시리얼은 지어낸 값이다.</summary>
[TestClass]
public class ToolsTests
{
    private const string Serial = "QV71TEST00A2";
    private const string Other = "EF56TEST00E5";
    private const string Firmware = @"C:\Firmware\XQ-EC72";
    private const string Hash = "3333333ddddddd";
    private const string Newflasher = @"D:\Download\newflasher_v58.zip";

    private readonly Dictionary<string, Func<ScriptedSession, Task>> _script = [];
    private readonly Fakes _app = new();
    private readonly FakeCompanion _companion = new();
    private readonly Strings _strings = Shipped.Strings("ko-KR");
    private string _folder = null!;
    private ScriptedEngine _engine = null!;
    private ToolsPageViewModel _page = null!;

    [TestInitialize]
    public void Prepare()
    {
        _folder = Directory.CreateTempSubdirectory("sonyvolte-tools-").FullName;
        _engine = new ScriptedEngine(session =>
        {
            if (_script.TryGetValue(session.Command, out var script))
            {
                return script(session);
            }

            session.Result(0);
            return Task.CompletedTask;
        });
        var client = new EngineClient(_engine) { CancelLimit = TimeSpan.FromSeconds(1) };
        _page = new ToolsPageViewModel(
            new WizardContext(
                client, _strings, new SettingsStore(AppSettings.Load(_folder), client), new WizardSession(client), _app, _app, _app),
            _companion);
        Tools(adb: "installed");
        Connect(Device(Serial));
        Answer("tools shizuku-status", session => session.Result(0, data: new { installed = true, running = false }));
        Answer("plan tools shizuku-start", session => session.Result(0, data: new { commands = new[] { "adb shell sh start.sh" } }));
        Inspect("ok");
        AnswerNewflasher("ok", Newflasher, "58");
        Answer("plan firmware prepare-update", session => session.Result(0, data: new
        {
            deletes = new[] { Row("*.ta"), Row("*.ta"), Row("userdata*.sin"), Row("dsp*.sin") },
            deleteFiles = 46,
            deleteDirs = 2,
            keeps = new[] { new { pattern = "modem*.sin", count = 2 }, new { pattern = "dsp*.sin", count = 1 } },
            planHash = Hash,
        }));

        static object Row(string pattern) => new { path = "a", bytes = 1, pattern };
    }

    [TestCleanup]
    public void DeleteFolder()
    {
        _page.Close();
        Directory.Delete(_folder, recursive: true);
        Assert.IsNull(_engine.Error);
    }

    [ScreenTestMethod]
    public async Task Entering_opens_the_first_tool_and_checks_the_tools()
    {
        await EnterAsync(null);

        Assert.AreEqual(ToolsScreen.S004, _page.CurrentScreen);
        Assert.AreEqual(ToolKind.Optimize, _page.SelectedTool.Kind);
        Assert.AreEqual("유지보수", _page.SelectedTool.GroupName);
        CollectionAssert.AreEqual(new[] { "유지보수", "펌웨어" }, _page.ToolGroups.Select(group => group.Name).ToArray());
        CollectionAssert.AreEqual(
            new[] { "업데이트 후 최적화", "APK 설치", "Shizuku 활성화", "Pixel IMS 설정", "수동 업데이트 준비", "순정 복구" },
            _page.ToolGroups.SelectMany(group => group).Select(tool => tool.Name).ToArray());
        StringAssert.Contains(Calls("dependencies check").Single(), "--for=tools");
        Assert.IsTrue(_page.HasDeviceArea);
        Assert.IsTrue(_page.IsListEnabled);
        Assert.IsNull(_page.StopKind);
        Assert.AreEqual("실행", _page.Primary?.Text);
        Assert.IsNull(_page.Secondary);
        Assert.IsTrue(_page.RunOptimizeCommand.CanExecute(null));
        CollectionAssert.AreEqual(new[] { "Magisk.apk" }, _page.ApkItems.Select(item => item.Name).ToArray());
    }

    [ScreenTestMethod]
    [DataRow("V05-01-004", ToolsScreen.S004, true, "실행")]
    [DataRow("V05-01-006", ToolsScreen.S006, true, "설치")]
    [DataRow("V05-01-007", ToolsScreen.S007, true, "활성화")]
    [DataRow("V05-01-008", ToolsScreen.S008, false, "준비")]
    [DataRow("V05-01-009", ToolsScreen.S009, false, null)]
    [DataRow("V05-01-012", ToolsScreen.S012, true, null)]
    public async Task Screen_id_opens_its_tool(string id, ToolsScreen screen, bool hasDevice, string? button)
    {
        await _page.EnterAsync(id);

        Assert.AreEqual(screen, _page.CurrentScreen);
        Assert.AreEqual(hasDevice, _page.HasDeviceArea);
        Assert.AreEqual(!hasDevice, _page.Monitor.IsPaused);
        Assert.AreEqual(button, _page.Primary?.Text);
    }

    [ScreenTestMethod]
    public async Task Missing_adb_shows_a_link_and_stops_watching_devices()
    {
        Tools(adb: "missing");
        await _page.EnterAsync(null);

        Assert.IsTrue(_page.IsAdbMissing);
        Assert.IsTrue(_page.Monitor.IsPaused);
        Assert.IsFalse(_page.RunOptimizeCommand.CanExecute(null));

        await _page.OpenDepsCommand.ExecuteAsync(null);
        Assert.AreEqual((AppPage.Dependencies, (object?)null), _app.Opened.Single());
        Assert.IsEmpty(_app.Asked);
    }

    [ScreenTestMethod]
    public async Task Failed_tool_check_does_not_count_as_missing_adb()
    {
        Answer("dependencies check", session => session.Result(1, "command-failed"));
        await EnterAsync(null);

        Assert.IsFalse(_page.IsAdbMissing);
        Assert.IsTrue(_page.RunOptimizeCommand.CanExecute(null));
        Assert.IsTrue(_page.IsApkListEmpty);
    }

    [ScreenTestMethod]
    [DataRow("none", "연결된 기기 없음")]
    [DataRow("unauthorized", "확인 안 됨 · USB 디버깅 승인 대기")]
    [DataRow("fastboot", "사용할 수 있는 기기 없음")]
    public async Task Without_a_usable_device_nothing_runs(string kind, string text)
    {
        Connect(kind switch
        {
            "unauthorized" => [Device(Serial, state: "unauthorized")],
            "fastboot" => [Device(Serial, mode: "fastbootd")],
            _ => [],
        });
        await EnterAsync(null);

        Assert.AreEqual(text, _page.Monitor.ConnectedText);
        Assert.IsFalse(_page.RunOptimizeCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Several_devices_are_asked_when_running()
    {
        Connect(Device(Serial), Device(Other));
        await EnterAsync(null);
        Assert.AreEqual("2대 연결됨 · 실행할 때 선택", _page.Monitor.ConnectedText);

        await _page.RunOptimizeCommand.ExecuteAsync(null);
        Assert.AreEqual(ToolsScreen.S004, _page.CurrentScreen);
        Assert.HasCount(2, _app.Offered!);
        Assert.IsEmpty(Calls("tools optimize-apps"));

        _app.PickedSerial = Other;
        await _page.RunOptimizeCommand.ExecuteAsync(null);
        StringAssert.Contains(Calls("tools optimize-apps").Single(), $"--serial={Other}");
    }

    [ScreenTestMethod]
    public async Task Optimizing_blocks_the_page_and_reports_the_time()
    {
        var release = new TaskCompletionSource();
        Script("tools optimize-apps", async session =>
        {
            session.StepStart("bg-dexopt-job", "write", "common.step.optimize", historyId: "h1");
            session.Log("command", "adb shell cmd package bg-dexopt-job");
            await release.Task;
            session.Result(0, items: Items(("bg-dexopt-job", "done"), ("compile", "done")), warnings: ["history-unsaved"]);
        });
        await EnterAsync(null);
        var running = _page.RunOptimizeCommand.ExecuteAsync(null);
        await Until(() => _page.LogLines.Count > 0);

        Assert.AreEqual(ToolsScreen.S005, _page.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.Write, _page.RunningKind);
        Assert.IsFalse(_page.IsListEnabled);
        Assert.IsFalse(_page.MainCommand.CanExecute(null));
        Assert.IsFalse(_page.SelectToolCommand.CanExecute(Tool(ToolKind.Apk)));
        Assert.IsTrue(_page.Monitor.IsPaused);
        Assert.IsFalse(_page.HasProgress);
        Assert.AreEqual(StatusLineKind.Running, _page.RunStatusKind);
        StringAssert.StartsWith(_page.RunText, "앱을 컴파일하는 중... (경과 시간 00:0");
        Assert.AreEqual("중지", _page.Primary?.Text);
        Assert.IsFalse(_page.Primary!.IsAccent);

        release.SetResult();
        await running;

        Assert.AreEqual(ToolsScreen.S010, _page.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Done, _page.RunStatusKind);
        StringAssert.StartsWith(_page.RunText, "앱 최적화를 완료했습니다. (소요 시간 00:0");
        Assert.AreNotEqual(string.Empty, _page.RunAppendedText);
        Assert.AreEqual(string.Empty, _page.ResultItemsText);
        Assert.IsFalse(_page.HasDeviceArea);
        Assert.IsTrue(_page.IsListEnabled);
        Assert.AreEqual("확인", _page.Primary?.Text);
        var call = Calls("tools optimize-apps").Single();
        StringAssert.Contains(call, "--source=tools");
        StringAssert.Contains(call, "--task=tools.optimize");
        StringAssert.Contains(call, "--yes");
        await _page.CloseHistoryAsync();
        StringAssert.Contains(Calls("history finish").Single(), "tools.optimize.result.ok");

        await _page.ConfirmCommand.ExecuteAsync(null);
        Assert.AreEqual(ToolsScreen.S004, _page.CurrentScreen);
    }

    [TestMethod]
    [DataRow(0, "00:00")]
    [DataRow(192, "03:12")]
    [DataRow(3661, "1:01:01")]
    public void Time_shows_hours_only_when_needed(int seconds, string text) =>
        Assert.AreEqual(text, ToolsPageViewModel.FormatTime(TimeSpan.FromSeconds(seconds)));

    [ScreenTestMethod]
    public async Task Stopping_asks_first_and_shows_what_was_skipped()
    {
        Script("tools optimize-apps", async session =>
        {
            session.StepStart("bg-dexopt-job", "write", "common.step.optimize");
            StringAssert.Contains(await session.ReceiveAsync(), "cancel");
            session.Result(4, items: Items(("bg-dexopt-job", "done"), ("compile", "skipped")), cancelRequested: true);
        });
        await EnterAsync(null);
        _app.Confirms = false;
        var running = _page.RunOptimizeCommand.ExecuteAsync(null);
        await Until(() => _page.StopCommand.CanExecute(null) && _page.RunningKind == EngineTaskKind.Write);

        await _page.StopCommand.ExecuteAsync(null);
        Assert.IsTrue(_page.StopCommand.CanExecute(null));

        _app.Confirms = true;
        var stopping = _page.StopCommand.ExecuteAsync(null);
        await running;
        await stopping;

        Assert.HasCount(2, _app.Asked);
        Assert.AreEqual(ToolsScreen.S011, _page.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Warning, _page.RunStatusKind);
        Assert.AreEqual(_strings.Get("tools.fail.stopped"), _page.RunText);
        Assert.AreEqual("bg-dexopt-job 완료 · compile 건너뜀", _page.ResultItemsText);
        Assert.IsEmpty(_page.Causes);
        Assert.AreEqual("확인", _page.Primary?.Text);
        Assert.IsNull(_page.Secondary);
    }

    [ScreenTestMethod]
    [DataRow(1, "command-failed", "tools.fail.title", StatusLineKind.Failed)]
    [DataRow(2, "command-failed", "tools.fail.partial", StatusLineKind.Warning)]
    [DataRow(2, "timeout", "common.run.timeout.body", StatusLineKind.Warning)]
    [DataRow(1, "device-lost", "common.run.devicelost.body", StatusLineKind.Failed)]
    [DataRow(1, "locked", "common.run.locked.body", StatusLineKind.Failed)]
    [DataRow(1, "history-unwritable", "common.run.history.body", StatusLineKind.Failed)]
    [DataRow(1, "tool-missing", "common.run.toolmissing.body", StatusLineKind.Failed)]
    [DataRow(1, "recheck", "common.device.failed.title", StatusLineKind.Failed)]
    [DataRow(1, "device-not-found", "common.device.failed.title", StatusLineKind.Failed)]
    [DataRow(1, "device-other-mode", "common.device.failed.title", StatusLineKind.Failed)]
    [DataRow(1, "device-other-serial", "common.device.failed.title", StatusLineKind.Failed)]
    [DataRow(1, "unauthorized", "common.device.failed.title", StatusLineKind.Failed)]
    public async Task Reason_chooses_the_failure_text(int exit, string reason, string key, StatusLineKind kind)
    {
        Answer("tools optimize-apps", session => session.Result(exit, reason));
        await EnterAsync(null);
        await _page.RunOptimizeCommand.ExecuteAsync(null);

        Assert.AreEqual(ToolsScreen.S011, _page.CurrentScreen);
        Assert.AreEqual(_strings.Get(key), _page.RunText);
        Assert.AreEqual(kind, _page.RunStatusKind);
        CollectionAssert.AreEqual(
            new[] { _strings.Get("common.cause.connect"), _strings.Get("common.cause.debug") }, _page.Causes.ToArray());
        Assert.AreEqual("다시 시도", _page.Primary?.Text);
        Assert.AreEqual("확인", _page.Secondary?.Text);
    }

    /// <summary>기기는 연결되어 있으므로 최적화를 막은 앱만 알린다.</summary>
    [ScreenTestMethod]
    [DataRow("app-archived", "예시 앱", "보관 처리된 앱이 있어 최적화하지 못했습니다: 예시 앱 (com.example.app)\n앱을 복원하거나 삭제한 후 다시 시도해 주세요.")]
    [DataRow("app-archived", null, "보관 처리된 앱이 있어 최적화하지 못했습니다: com.example.app\n앱을 복원하거나 삭제한 후 다시 시도해 주세요.")]
    [DataRow("app-unreadable", null, "정보를 읽을 수 없는 앱이 있어 최적화하지 못했습니다: com.example.app")]
    public async Task App_that_stops_the_optimization_is_named(string reason, string? name, string cause)
    {
        Answer("tools optimize-apps", session => session.Result(
            2,
            reason,
            args: new { package = "com.example.app", name },
            items: new object[]
            {
                new { id = "bg-dexopt-job", nameKey = "common.step.optimize", status = "done", args = new { current = 1, total = 2 } },
                new
                {
                    id = "compile", nameKey = "common.step.optimize", status = "failed", reason,
                    args = new { current = 2, total = 2, package = "com.example.app", name },
                },
            }));
        await EnterAsync(null);
        await _page.RunOptimizeCommand.ExecuteAsync(null);

        Assert.AreEqual(ToolsScreen.S011, _page.CurrentScreen);
        Assert.AreEqual(_strings.Get("tools.fail.partial"), _page.RunText);
        Assert.AreEqual("bg-dexopt-job 완료 · compile 실패", _page.ResultItemsText);
        CollectionAssert.AreEqual(new[] { cause }, _page.Causes.ToArray());
        Assert.AreEqual("다시 시도", _page.Primary?.Text);

        _strings.SetLanguage("en-US");
        StringAssert.Contains(_page.Causes.Single(), "com.example.app");
        Assert.AreNotEqual(cause, _page.Causes.Single());
    }

    [ScreenTestMethod]
    public async Task Dead_engine_is_a_failure_and_retry_uses_the_same_device()
    {
        Script("tools optimize-apps", _ => Task.CompletedTask);
        await EnterAsync(null);
        await _page.RunOptimizeCommand.ExecuteAsync(null);
        Assert.AreEqual(_strings.Get("common.run.engine.body"), _page.RunText);

        Connect(Device(Other));
        Answer("tools optimize-apps", session => session.Result(0));
        await _page.RetryCommand.ExecuteAsync(null);

        Assert.AreEqual(ToolsScreen.S010, _page.CurrentScreen);
        Assert.IsTrue(Calls("tools optimize-apps").All(call => call.Contains($"--serial={Serial}", StringComparison.Ordinal)));
        Assert.IsNull(_app.Offered);
    }

    [ScreenTestMethod]
    public async Task Unknown_and_never_started_commands_are_named()
    {
        Answer("tools optimize-apps", session => session.Result(1, "timeout", items: Items(("bg-dexopt-job", "unknown"))));
        await EnterAsync(null);
        await _page.RunOptimizeCommand.ExecuteAsync(null);

        Assert.AreEqual("bg-dexopt-job 적용 여부 알 수 없음 · compile 건너뜀", _page.ResultItemsText);
    }

    [ScreenTestMethod]
    public async Task Apk_list_keeps_the_bundled_file_and_adds_each_path_once()
    {
        await EnterAsync("V05-01-006");
        var bundled = _page.ApkItems.Single();
        Assert.IsTrue(bundled.IsBundled);
        Assert.IsFalse(bundled.IsChecked);
        Assert.IsFalse(_page.InstallApkCommand.CanExecute(null));
        _page.SelectedApk = bundled;
        Assert.IsFalse(_page.RemoveApkCommand.CanExecute(null));

        _app.PickedFiles = [NewFile("a.apk"), NewFile("b.apk")];
        await _page.AddApkCommand.ExecuteAsync(null);
        _page.AddApkFiles([Path.Combine(_folder, "A.APK"), NewFile("note.txt")]);

        CollectionAssert.AreEqual(new[] { "Magisk.apk", "a.apk", "b.apk" }, _page.ApkItems.Select(item => item.Name).ToArray());
        Assert.IsTrue(_page.ApkItems[1].IsChecked);
        Assert.IsTrue(_page.InstallApkCommand.CanExecute(null));
        Assert.AreEqual("Magisk.apk, 체크 안 됨, 기본 제공", bundled.AccessibleName);

        _page.SelectedApk = _page.ApkItems[2];
        _page.RemoveApkCommand.Execute(null);
        Assert.AreEqual("a.apk", _page.SelectedApk?.Name);
        Assert.IsTrue(File.Exists(Path.Combine(_folder, "b.apk")));
        _page.ApkItems[1].IsChecked = false;
        Assert.IsFalse(_page.InstallApkCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Apk_install_that_does_not_start_returns_to_the_button()
    {
        Connect(Device(Serial), Device(Other));
        await EnterAsync("V05-01-006");
        _page.AddApkFiles([NewFile("a.apk"), NewFile("b.apk")]);
        var declined = 0;
        _page.RunDeclined += (_, _) => declined++;

        await _page.InstallApkCommand.ExecuteAsync(null);
        Assert.IsNotNull(_app.Offered);
        Assert.AreEqual(1, declined);
        Assert.AreEqual(ToolsScreen.S006, _page.CurrentScreen);
        Assert.IsTrue(_page.InstallApkCommand.CanExecute(null));

        File.Delete(Path.Combine(_folder, "b.apk"));
        _app.PickedSerial = Other;
        await _page.InstallApkCommand.ExecuteAsync(null);
        Assert.AreEqual(2, declined);
        Assert.IsEmpty(Calls("apk install"));

        await _page.InstallApkCommand.ExecuteAsync(null);
        Assert.AreEqual(2, declined);
        Assert.HasCount(1, Calls("apk install"));
    }

    [ScreenTestMethod]
    public async Task Bundled_file_added_before_the_check_stays_one_row()
    {
        var checking = new TaskCompletionSource();
        var magisk = NewFile("Magisk.apk");
        Script("dependencies check", async session =>
        {
            await checking.Task;
            session.Result(0, items: new object[] { new { id = "magisk", kind = "bundled", state = "installed", path = magisk } });
        });
        var entering = _page.EnterAsync("V05-01-006");
        _page.AddApkFiles([NewFile("a.apk"), magisk.ToUpperInvariant()[..^4] + ".apk"]);
        _page.SelectedApk = _page.ApkItems[1];
        checking.SetResult();
        await entering;

        Assert.HasCount(2, _page.ApkItems);
        var bundled = _page.ApkItems[0];
        Assert.IsTrue(bundled.IsBundled);
        Assert.IsTrue(bundled.IsChecked);
        Assert.AreEqual("a.apk", _page.ApkItems[1].Name);
        Assert.AreSame(bundled, _page.SelectedApk);
        Assert.IsFalse(_page.RemoveApkCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Installing_retries_only_what_is_not_done()
    {
        Script("apk install", session =>
        {
            session.StepStart("apk1", "write", "common.step.install");
            session.Progress("apk1", 0.5, 1, 2);
            session.StepStart("apk2", "write", "common.step.install");
            session.Result(2, "command-failed", items: Items(("apk1", "done"), ("apk2", "failed")));
            return Task.CompletedTask;
        });
        await EnterAsync("V05-01-006");
        _page.AddApkFiles([NewFile("a.apk"), NewFile("b.apk")]);
        List<string> texts = [];
        List<double?> progress = [];
        _page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_page.RunAnnouncement))
            {
                texts.Add(_page.RunAnnouncement);
            }
            else if (e.PropertyName == nameof(_page.ProgressValue))
            {
                progress.Add(_page.ProgressValue);
            }
        };

        await _page.InstallApkCommand.ExecuteAsync(null);

        var first = Calls("apk install").Single();
        StringAssert.Contains(first, $"--file={Path.Combine(_folder, "a.apk")} --file={Path.Combine(_folder, "b.apk")} --yes");
        Assert.DoesNotContain("--replace", first);
        StringAssert.Contains(first, "--task=tools.apk");
        CollectionAssert.AreEqual(
            new[] { "a.apk 설치하는 중... (1/2)", "a.apk 설치하는 중... (1/2)", "b.apk 설치하는 중... (2/2)", "일부만 적용했습니다." }, texts);
        CollectionAssert.AreEqual(new double?[] { 0, 0.5 }, progress);
        Assert.AreEqual("a.apk 완료 · b.apk 실패", _page.ResultItemsText);

        Answer("apk install", session => session.Result(0, items: Items(("apk1", "done"))));
        await _page.RetryCommand.ExecuteAsync(null);
        var second = Calls("apk install")[1];
        Assert.DoesNotContain("a.apk", second);
        StringAssert.Contains(second, "b.apk --yes");
        Assert.AreEqual("b.apk 완료", _page.ResultItemsText);

        await _page.ConfirmCommand.ExecuteAsync(null);
        Assert.AreEqual(ToolsScreen.S006, _page.CurrentScreen);
        Assert.HasCount(3, _page.ApkItems);
    }

    [ScreenTestMethod]
    public async Task Stopped_install_names_the_skipped_files_and_cannot_retry()
    {
        Answer("apk install", session => session.Result(4, items: Items(("apk1", "done")), cancelRequested: true));
        await EnterAsync("V05-01-006");
        _page.AddApkFiles([NewFile("a.apk"), NewFile("b.apk")]);
        await _page.InstallApkCommand.ExecuteAsync(null);

        Assert.AreEqual("a.apk 완료 · b.apk 건너뜀", _page.ResultItemsText);
        Assert.IsNull(_page.Secondary);
    }

    /// <summary>거부한 기기는 연결되어 있으므로 다른 실패가 있을 때만 연결을 확인하게 한다.</summary>
    [ScreenTestMethod]
    [DataRow(1, "command-failed", "failed INSTALL_PARSE_FAILED_NOT_APK", null, new[] { "a.apk INSTALL_PARSE_FAILED_NOT_APK" }, false)]
    [DataRow(
        1, "command-failed", "failed INSTALL_PARSE_FAILED_NOT_APK", "failed INSTALL_FAILED_VERSION_DOWNGRADE",
        new[] { "a.apk INSTALL_PARSE_FAILED_NOT_APK", "b.apk INSTALL_FAILED_VERSION_DOWNGRADE" }, false)]
    [DataRow(2, "command-failed", "done", "failed INSTALL_FAILED_VERSION_DOWNGRADE", new[] { "b.apk INSTALL_FAILED_VERSION_DOWNGRADE" }, false)]
    [DataRow(1, "device-lost", "failed INSTALL_PARSE_FAILED_NOT_APK", "unknown", new[] { "a.apk INSTALL_PARSE_FAILED_NOT_APK" }, true)]
    [DataRow(1, "command-failed", "failed INSTALL_PARSE_FAILED_NOT_APK", "failed 1", new[] { "a.apk INSTALL_PARSE_FAILED_NOT_APK" }, true)]
    [DataRow(1, "command-failed", "failed 1", null, new string[0], true)]
    [DataRow(4, null, "failed INSTALL_PARSE_FAILED_NOT_APK", "skipped", new string[0], false)]
    public async Task Refused_apk_is_named_with_its_code(
        int exit, string? reason, string first, string? second, string[] refused, bool hasCommon)
    {
        var results = new[] { first, second }.OfType<string>().Select(text => text.Split(' ')).ToArray();
        Answer("apk install", session => session.Result(
            exit,
            reason,
            items: results.Select((result, index) => new
            {
                id = $"apk{index + 1}",
                status = result[0],
                reason = result[0] switch { "failed" => "command-failed", "unknown" => "device-lost", _ => null },
                args = new { code = result.ElementAtOrDefault(1) is "1" ? 1 : (object?)result.ElementAtOrDefault(1) },
            }).ToArray(),
            cancelRequested: exit == 4));
        await EnterAsync("V05-01-006");
        _page.AddApkFiles([.. new[] { "a.apk", "b.apk" }.Take(results.Length).Select(NewFile)]);
        await _page.InstallApkCommand.ExecuteAsync(null);

        List<string> expected = [.. refused.Select(text => text.Split(' ')).Select(row => $"Xperia가 설치를 거부했습니다: {row[0]} ({row[1]})")];
        if (refused.Length > 0)
        {
            expected.Add(_strings.Get("tools.apk.cause.file"));
        }

        if (hasCommon)
        {
            expected.AddRange([_strings.Get("common.cause.connect"), _strings.Get("common.cause.debug")]);
        }

        Assert.AreEqual(ToolsScreen.S011, _page.CurrentScreen);
        CollectionAssert.AreEqual(expected, _page.Causes.ToArray());
    }

    [ScreenTestMethod]
    public async Task Vanished_file_is_marked_instead_of_installed()
    {
        await EnterAsync("V05-01-006");
        _page.AddApkFiles([NewFile("a.apk")]);
        File.Delete(Path.Combine(_folder, "a.apk"));

        await _page.InstallApkCommand.ExecuteAsync(null);

        var item = _page.ApkItems[1];
        Assert.IsTrue(item.IsMissing);
        Assert.IsFalse(item.CanCheck);
        Assert.IsFalse(item.IsChecked);
        Assert.AreEqual("a.apk, 체크 안 됨, 파일을 찾을 수 없습니다.", item.AccessibleName);
        Assert.IsEmpty(Calls("apk install"));
        Assert.AreEqual(ToolsScreen.S006, _page.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow(true, false, "설치됨", "실행 중 아님", true)]
    [DataRow(true, true, "설치됨", "실행 중", true)]
    [DataRow(false, false, "설치 안 됨", "실행 중 아님", false)]
    public async Task Shizuku_state_decides_the_button(bool installed, bool running, string app, string service, bool canStart)
    {
        Answer("tools shizuku-status", session => session.Result(0, data: new { installed, running }));
        await EnterAsync("V05-01-007");
        await Until(() => _page.ShizukuApp is ShizukuAppState.Installed or ShizukuAppState.Missing && _page.HasShizukuCommand == installed);

        Assert.AreEqual(app, _page.ShizukuAppText);
        Assert.AreEqual(service, _page.ShizukuServiceText);
        Assert.AreEqual(running, _page.IsShizukuRunning);
        Assert.AreEqual(!installed, _page.IsShizukuMissing);
        Assert.AreEqual(installed ? "adb shell sh start.sh" : null, _page.ShizukuCommandLine);
        Assert.AreEqual(canStart, _page.ActivateShizukuCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Shizuku_waits_for_the_state_and_links_to_apk()
    {
        var release = new TaskCompletionSource();
        Script("tools shizuku-status", async session =>
        {
            await release.Task;
            session.Result(0, data: new { installed = true, running = false });
        });
        await EnterAsync("V05-01-007");
        await Until(() => _page.ShizukuApp == ShizukuAppState.Checking);
        Assert.AreEqual("확인 중...", _page.ShizukuAppText);
        Assert.AreEqual("확인 중...", _page.ShizukuServiceText);
        Assert.IsFalse(_page.ActivateShizukuCommand.CanExecute(null));

        await _page.OpenApkCommand.ExecuteAsync(null);
        release.SetResult();
        Assert.AreEqual(ToolsScreen.S006, _page.CurrentScreen);
        Assert.IsEmpty(_app.Asked);
    }

    [ScreenTestMethod]
    public async Task Shizuku_that_cannot_be_read_says_so_until_it_is_read()
    {
        Answer("tools shizuku-status", session => session.Result(1, "command-failed"));
        await EnterAsync("V05-01-007");
        await Until(() => _page.ShizukuApp == ShizukuAppState.Failed);
        Assert.AreEqual("확인하지 못함", _page.ShizukuAppText);
        Assert.AreEqual("확인하지 못함", _page.ShizukuServiceText);
        Assert.IsFalse(_page.IsShizukuMissing || _page.HasShizukuCommand);
        Assert.IsFalse(_page.ActivateShizukuCommand.CanExecute(null));

        // 다시 읽는 동안에도 그대로 두어 3초마다 바뀌어 보이거나 낭독되지 않게 한다.
        List<string> texts = [];
        _page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_page.ShizukuAppText))
            {
                texts.Add(_page.ShizukuAppText);
            }
        };
        await Until(() => Calls("tools shizuku-status").Count > 1);
        Answer("tools shizuku-status", session => session.Result(0, data: new { installed = true, running = true }));
        await Until(() => _page.ActivateShizukuCommand.CanExecute(null));
        CollectionAssert.AreEqual(new[] { "설치됨" }, texts);
        Assert.AreEqual("실행 중", _page.ShizukuServiceText);
    }

    [ScreenTestMethod]
    public async Task Unread_shizuku_is_checked_again_when_the_device_or_the_screen_changes()
    {
        Answer("tools shizuku-status", session => session.Result(1, "command-failed"));
        await EnterAsync("V05-01-007");
        await Until(() => _page.ShizukuApp == ShizukuAppState.Failed);

        Connect();
        await Until(() => _page.ShizukuApp == ShizukuAppState.Unknown);
        Assert.AreEqual("-", _page.ShizukuServiceText);

        await _page.OpenApkCommand.ExecuteAsync(null);
        Connect(Device(Serial));
        Answer("tools shizuku-status", session => session.Result(0, data: new { installed = true, running = false }));
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Shizuku));
        await Until(() => _page.ShizukuApp == ShizukuAppState.Installed);
    }

    [ScreenTestMethod]
    public async Task Chosen_device_whose_shizuku_is_not_read_is_not_started()
    {
        Connect(Device(Serial), Device(Other));
        Answer("tools shizuku-status", session => session.Result(1, "command-failed"));
        await EnterAsync("V05-01-007");
        _app.PickedSerial = Other;
        await _page.ActivateShizukuCommand.ExecuteAsync(null);

        Assert.AreEqual("확인하지 못함", _page.ShizukuAppText);
        Assert.AreEqual("확인하지 못함", _page.ShizukuServiceText);
        Assert.IsEmpty(Calls("tools shizuku-start"));
        Assert.IsTrue(_page.ActivateShizukuCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Shizuku_asks_for_the_device_and_checks_the_app_first()
    {
        Connect(Device(Serial), Device(Other));
        Answer("tools shizuku-status", session => session.Result(
            0, data: new { installed = session.Arguments.Contains($"--serial={Other}"), running = false }));
        await EnterAsync("V05-01-007");
        Assert.AreEqual("-", _page.ShizukuAppText);
        Assert.AreEqual("-", _page.ShizukuServiceText);
        Assert.IsFalse(_page.HasShizukuCommand);

        var declined = 0;
        _page.RunDeclined += (_, _) => declined++;
        _app.PickedSerial = Serial;
        await _page.ActivateShizukuCommand.ExecuteAsync(null);
        Assert.AreEqual(1, declined);
        Assert.AreEqual(ToolsScreen.S007, _page.CurrentScreen);
        Assert.IsTrue(_page.IsShizukuMissing);
        Assert.IsTrue(_page.ActivateShizukuCommand.CanExecute(null));

        _app.PickedSerial = Other;
        await _page.ActivateShizukuCommand.ExecuteAsync(null);
        Assert.AreEqual(1, declined);
        Assert.AreEqual(ToolsScreen.S010, _page.CurrentScreen);
        Assert.AreEqual("Shizuku 서비스를 시작했습니다.", _page.RunText);
        StringAssert.Contains(Calls("tools shizuku-start").Single(), $"--serial={Other}");
        StringAssert.Contains(Calls("tools shizuku-start").Single(), "--timeout=30");
    }

    [ScreenTestMethod]
    public async Task Shizuku_that_did_not_start_says_why()
    {
        Answer("tools shizuku-start", session => session.Result(1, "not-applied"));
        await EnterAsync("V05-01-007");
        await Until(() => _page.ActivateShizukuCommand.CanExecute(null));
        await _page.ActivateShizukuCommand.ExecuteAsync(null);

        Assert.AreEqual(_strings.Get("tools.shizuku.error.start"), _page.RunText);
        Assert.HasCount(2, _page.Causes);
        Assert.AreEqual("다시 시도", _page.Primary?.Text);
    }

    [ScreenTestMethod]
    public async Task Shizuku_app_removed_before_starting_is_told()
    {
        Answer("tools shizuku-start", session => session.Result(1, "not-applied", args: new { cause = "missing" }));
        await EnterAsync("V05-01-007");
        await Until(() => _page.ActivateShizukuCommand.CanExecute(null));
        await _page.ActivateShizukuCommand.ExecuteAsync(null);

        Assert.AreEqual(_strings.Get("tools.shizuku.need.app"), _page.RunText);
        Assert.IsEmpty(_page.Causes);
        Assert.AreEqual("다시 시도", _page.Primary?.Text);
    }

    [ScreenTestMethod]
    public async Task Stopping_shizuku_returns_without_asking()
    {
        Script("tools shizuku-start", async session =>
        {
            await session.ReceiveAsync();
            session.Result(4, cancelRequested: true);
        });
        await EnterAsync("V05-01-007");
        await Until(() => _page.ActivateShizukuCommand.CanExecute(null));
        var running = _page.ActivateShizukuCommand.ExecuteAsync(null);
        await Until(() => _page.RunningKind == EngineTaskKind.Read);

        Assert.IsTrue(_page.IsListEnabled);
        Assert.IsTrue(_page.MainCommand.CanExecute(null));
        await _page.StopCommand.ExecuteAsync(null);
        await running;

        Assert.IsEmpty(_app.Asked);
        Assert.AreEqual(ToolsScreen.S007, _page.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Leaving_while_shizuku_starts_asks_and_cancels()
    {
        Script("tools shizuku-start", async session =>
        {
            await session.ReceiveAsync();
            session.Result(4, cancelRequested: true);
        });
        await EnterAsync("V05-01-007");
        await Until(() => _page.ActivateShizukuCommand.CanExecute(null));
        var running = _page.ActivateShizukuCommand.ExecuteAsync(null);
        await Until(() => _page.RunningKind == EngineTaskKind.Read);

        _app.Confirms = false;
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Apk));
        Assert.AreEqual(ToolsScreen.S005, _page.CurrentScreen);

        _app.Confirms = true;
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Apk));
        await running;
        Assert.AreEqual(ToolsScreen.S006, _page.CurrentScreen);
        CollectionAssert.AreEqual(new object[] { LeaveTarget.Page, LeaveTarget.Page }, _app.Asked);

        await _page.MainCommand.ExecuteAsync(null);
        Assert.AreEqual(AppPage.Home, _app.Opened.Single().Page);
        Assert.HasCount(2, _app.Asked);
    }

    [ScreenTestMethod]
    public async Task Dead_engine_after_the_last_apk_leaves_no_retry()
    {
        Script("apk install", session =>
        {
            session.StepStart("apk1", "write", "common.step.install");
            session.StepEnd("apk1", "write", nameKey: "common.step.install");
            return Task.CompletedTask;
        });
        await EnterAsync("V05-01-006");
        _page.AddApkFiles([NewFile("a.apk")]);
        await _page.InstallApkCommand.ExecuteAsync(null);

        Assert.AreEqual(ToolsScreen.S011, _page.CurrentScreen);
        Assert.AreEqual(_strings.Get("common.run.engine.finished"), _page.RunText);
        Assert.IsNull(_page.Secondary);
        Assert.AreEqual(_strings.Get("common.button.ok"), _page.Primary?.Text);
    }

    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Late_write_keeps_the_page(bool isMain)
    {
        var finish = new TaskCompletionSource();
        Script("apk install", async session =>
        {
            session.StepStart("check", "read", "common.step.install");
            await session.ReceiveAsync();
            await session.ReceiveAsync();
            session.StepStart("apk1", "write", "common.step.install");
            await finish.Task;
            session.Result(0, items: Items(("apk1", "done")));
        });
        await EnterAsync("V05-01-006");
        _page.AddApkFiles([NewFile("a.apk")]);
        var running = _page.InstallApkCommand.ExecuteAsync(null);
        await Until(() => _page.RunningKind == EngineTaskKind.Read);

        await (isMain ? _page.MainCommand.ExecuteAsync(null) : _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Restore)));

        Assert.HasCount(1, _app.Asked);
        Assert.IsEmpty(_app.Opened);
        Assert.AreEqual(EngineTaskKind.Write, _page.RunningKind);
        Assert.AreEqual(ToolsScreen.S005, _page.CurrentScreen);
        Assert.IsFalse(_page.IsLeaving);
        Assert.IsFalse(_page.IsListEnabled);
        Assert.IsFalse(_page.MainCommand.CanExecute(null));

        finish.SetResult();
        await running;
        Assert.AreEqual(ToolsScreen.S010, _page.CurrentScreen);
        Assert.AreEqual(ToolKind.Apk, _page.SelectedTool.Kind);
        Assert.IsTrue(_page.ConfirmCommand.CanExecute(null));
        Assert.IsTrue(_page.MainCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow("ok", FileCheckState.Ok, ".sin 파일 42개", true)]
    [DataRow("nosin", FileCheckState.Error, "tools.update.folder.nosin", false)]
    [DataRow("readonly", FileCheckState.Error, "tools.update.folder.readonly", false)]
    [DataRow("unsafe", FileCheckState.Error, "tools.update.folder.unsafe", false)]
    [DataRow("failed", FileCheckState.Error, "tools.update.folder.failed", false)]
    public async Task Folder_check_decides_the_button(string check, FileCheckState level, string text, bool canPrepare)
    {
        if (check == "failed")
        {
            Answer("firmware inspect-folder", session => session.Result(5, "folder-unusable"));
        }
        else
        {
            Inspect(check);
        }

        await EnterAsync("V05-01-008");
        Assert.IsFalse(_page.PrepareUpdateCommand.CanExecute(null));
        Assert.IsNull(_page.FolderCheckText);
        Assert.IsFalse(_page.CanKeepOnly);
        Assert.AreEqual(_strings.Get("tools.update.opt.keeponly.desc"), _page.KeepOnlyText);

        await _page.BrowseFolderCommand.ExecuteAsync(null);

        Assert.AreEqual(Firmware, _page.FirmwareFolder);
        Assert.AreEqual(level, _page.FolderCheckLevel);
        Assert.AreEqual(text.StartsWith("tools.", StringComparison.Ordinal) ? _strings.Get(text) : text, _page.FolderCheckText);
        Assert.AreEqual(canPrepare, _page.PrepareUpdateCommand.CanExecute(null));
        Assert.IsTrue(_page.BrowseFolderCommand.CanExecute(null));
        Assert.AreEqual(canPrepare, _page.CanKeepOnly);
        Assert.IsNull(_page.KeepOnlyReason);
        StringAssert.Contains(Calls("firmware inspect-folder").Single(), $"--folder={Firmware}");
    }

    [ScreenTestMethod]
    [DataRow(0, 1, false, "tools.update.opt.keeponly.missing")]
    [DataRow(2, 0, true, "tools.update.opt.keeponly.missing")]
    [DataRow(2, 1, true, "tools.update.opt.keeponly.tadump")]
    public async Task Keep_only_says_why_it_is_unavailable(int modem, int dsp, bool taDump, string key)
    {
        Inspect("ok", modem, dsp, taDump);
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);

        Assert.IsFalse(_page.CanKeepOnly);
        Assert.AreEqual(_strings.Get(key), _page.KeepOnlyText);
        Assert.IsTrue(_page.PrepareUpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Keep_only_replaces_the_other_options_and_gives_them_back()
    {
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        _page.ExcludeDsp = false;

        _page.KeepOnly = true;
        Assert.IsFalse(_page.AreDeleteOptionsEnabled);
        Assert.IsFalse(_page.KeepData || _page.ExcludeModem || _page.ExcludeDsp);
        Assert.IsTrue(_page.PrepareNewflasher);

        _page.KeepOnly = false;
        Assert.IsTrue(_page.KeepData && _page.ExcludeModem);
        Assert.IsFalse(_page.ExcludeDsp);

        _page.KeepOnly = true;
        await _page.DropFolderCommand.ExecuteAsync(@"C:\Firmware\Other");
        Assert.IsFalse(_page.KeepOnly);
        Assert.IsTrue(_page.KeepData);

        _page.KeepData = _page.ExcludeModem = _page.PrepareNewflasher = false;
        Assert.IsFalse(_page.PrepareUpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Preparing_confirms_the_plan_and_passes_its_hash()
    {
        Script("firmware prepare-update", session =>
        {
            session.StepStart("keep-data", "write", "common.step.prepare.delete");
            session.StepStart("newflasher", "write", "common.step.prepare.newflasher");
            session.Result(
                0,
                items: Items(("keep-data", "done"), ("newflasher", "done")),
                data: new { deleted = new[] { new { pattern = "*.ta", count = 3 }, new { pattern = "userdata*.sin", count = 1 } } });
            return Task.CompletedTask;
        });
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        var declined = 0;
        _page.RunDeclined += (_, _) => declined++;
        _app.Confirms = false;
        await _page.PrepareUpdateCommand.ExecuteAsync(null);
        Assert.AreEqual(1, declined);
        Assert.IsTrue(_page.PrepareUpdateCommand.CanExecute(null));

        var request = _app.Requests.Single();
        Assert.AreEqual("tools.update.confirm.title", request.TitleKey);
        Assert.AreEqual("tools.update.confirm.ok", request.PrimaryKey);
        CollectionAssert.AreEqual(
            new[] { "tools.update.confirm.folder", "tools.update.confirm.delete", "tools.update.confirm.newflasher" },
            request.Fields.Select(field => field.NameKey).ToArray());
        Assert.IsTrue(request.Fields[1].IsList);
        var rows = ((object[])request.Fields[1].Value).Cast<object[]>()
            .Select(row => string.Join(", ", row.Cast<Message>().Select(_strings.Format))).ToArray();
        CollectionAssert.AreEqual(new[] { "*.ta 2개, userdata*.sin 1개", "modem*.sin 0개", "dsp*.sin 1개" }, rows);
        Assert.IsTrue(request.Notes.Single().IsCaution);
        Assert.IsFalse(request.IsPrimaryDefault);
        Assert.AreEqual(ToolsScreen.S008, _page.CurrentScreen);
        Assert.IsEmpty(Calls("firmware prepare-update"));

        _app.Confirms = true;
        await _page.PrepareUpdateCommand.ExecuteAsync(null);

        StringAssert.Contains(
            Calls("firmware prepare-update").Single(),
            $"--folder={Firmware} --keep-data --exclude=modem,dsp --newflasher --expect-plan={Hash}");
        Assert.AreEqual(1, declined);
        Assert.AreEqual(ToolsScreen.S010, _page.CurrentScreen);
        Assert.AreEqual("*.ta 3개 삭제 · userdata*.sin 1개 삭제", _page.ResultItemsText);
        Assert.IsTrue(_page.HasGuideCard);
        Assert.IsFalse(_page.HasOpenFolder);
        Assert.HasCount(4, _page.GuideLines);
        Assert.AreEqual(_strings.Get("tools.update.result.guide.done"), _page.GuideLines[^1]);

        await _page.OpenFolderCommand.ExecuteAsync(null);
        _page.RunNewflasherCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { Firmware, Path.Combine(Firmware, "newflasher.exe") }, _app.Started);
        Assert.AreEqual(string.Empty, _page.OpenErrorText);

        _app.Starts = false;
        await _page.OpenFolderCommand.ExecuteAsync(null);
        Assert.AreEqual("폴더를 열지 못했습니다.", _page.OpenErrorText);
        _page.RunNewflasherCommand.Execute(null);
        Assert.AreEqual("newflasher를 실행하지 못했습니다.", _page.OpenErrorText);
        _app.Starts = true;
        _page.RunNewflasherCommand.Execute(null);
        Assert.AreEqual(string.Empty, _page.OpenErrorText);

        await _page.ConfirmCommand.ExecuteAsync(null);
        Assert.AreEqual(ToolsScreen.S008, _page.CurrentScreen);
        Assert.HasCount(2, Calls("firmware inspect-folder"));
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Preparing_only_newflasher_does_not_warn_about_deleting(bool hasOptions)
    {
        Answer("plan firmware prepare-update", session => session.Result(
            0, data: new { deletes = Array.Empty<object>(), deleteFiles = 0, deleteDirs = 0, planHash = Hash }));
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        _page.KeepData = _page.ExcludeModem = _page.ExcludeDsp = hasOptions;
        await _page.PrepareUpdateCommand.ExecuteAsync(null);

        var request = _app.Requests.Single();
        Assert.AreEqual("newflasher를 준비할까요?", _strings.Get(request.TitleKey));
        Assert.AreEqual("준비", _strings.Get(request.PrimaryKey));
        CollectionAssert.AreEqual(
            new[] { "tools.update.confirm.folder", "tools.update.confirm.newflasher" },
            request.Fields.Select(field => field.NameKey).ToArray());
        Assert.IsEmpty(request.Notes);
        Assert.IsTrue(request.IsPrimaryDefault);
        StringAssert.Contains(Calls("firmware prepare-update").Single(), $"--newflasher --expect-plan={Hash}");
    }

    [ScreenTestMethod]
    public async Task Nothing_to_delete_or_prepare_keeps_the_usual_confirmation()
    {
        Answer("plan firmware prepare-update", session => session.Result(
            0, data: new { deletes = Array.Empty<object>(), deleteFiles = 0, deleteDirs = 0, planHash = Hash }));
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        _page.PrepareNewflasher = false;
        await _page.PrepareUpdateCommand.ExecuteAsync(null);
        Assert.AreEqual("tools.update.confirm.title", _app.Requests.Single().TitleKey);
    }

    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Keep_only_has_its_own_confirmation_and_guide(bool newflasher)
    {
        Answer("firmware prepare-update", session => session.Result(
            0,
            items: newflasher ? Items(("delete", "done"), ("newflasher", "done")) : Items(("delete", "done")),
            data: new
            {
                kept = new[] { new { pattern = "modem*.sin", count = 2 }, new { pattern = "dsp*.sin", count = 1 } },
                deletedFiles = 46,
                deletedDirs = 2,
                remaining = 0,
            }));
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        _page.KeepOnly = true;
        _page.PrepareNewflasher = newflasher;
        await _page.PrepareUpdateCommand.ExecuteAsync(null);

        var request = _app.Requests.Single();
        Assert.AreEqual("tools.update.confirm.keeponly.title", request.TitleKey);
        Assert.AreEqual("tools.update.confirm.keeponly.ok", request.PrimaryKey);
        Assert.HasCount(3, request.Notes);
        Assert.HasCount(newflasher ? 4 : 3, request.Fields);
        Assert.AreEqual("파일 46개, 폴더 2개", _strings.Format((Message)request.Fields[2].Value));
        var call = Calls("firmware prepare-update").Single();
        StringAssert.Contains(call, "--keep-only=modem,dsp");
        Assert.DoesNotContain("--keep-data", call);
        Assert.DoesNotContain("--exclude", call);
        Assert.AreEqual("modem*.sin 2개 남김 · dsp*.sin 1개 남김 · 파일 46개, 폴더 2개 삭제", _page.ResultItemsText);
        Assert.AreEqual(newflasher, _page.HasGuideCard);
        Assert.AreEqual(!newflasher, _page.HasResetNote);
        Assert.AreEqual(!newflasher, _page.HasOpenFolder);
        Assert.HasCount(5, _page.GuideLines);
        Assert.AreEqual(_strings.Get("tools.update.result.guide.done"), _page.GuideLines[3]);
        Assert.AreEqual(_strings.Get("tools.update.result.reset"), _page.GuideLines[4]);
    }

    [ScreenTestMethod]
    public async Task Dead_engine_does_not_ask_to_retry_the_preparation()
    {
        Script("firmware prepare-update", _ => Task.CompletedTask);
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        await _page.PrepareUpdateCommand.ExecuteAsync(null);

        Assert.AreEqual(ToolsScreen.S011, _page.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Failed, _page.RunStatusKind);
        Assert.AreEqual(_strings.Get("common.run.engine.finished"), _page.RunText);
        Assert.IsNull(_page.Secondary);
        Assert.AreEqual(_strings.Get("common.button.ok"), _page.Primary?.Text);
    }

    [ScreenTestMethod]
    [DataRow("command-failed", "tools.update.error.newflasher")]
    [DataRow("tool-missing", "tools.update.error.newflasher.missing")]
    public async Task Failed_newflasher_is_retried_alone(string reason, string cause)
    {
        Answer("firmware prepare-update", session => session.Result(
            2,
            reason,
            items: new object[] { new { id = "keep-data", status = "done" }, new { id = "newflasher", status = "failed", reason } },
            data: new { deleted = new[] { new { pattern = "*.ta", count = 3 } } }));
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        await _page.PrepareUpdateCommand.ExecuteAsync(null);

        Assert.AreEqual("일부만 적용했습니다.", _page.RunText);
        Assert.AreEqual("*.ta 3개 삭제 · newflasher 준비 실패", _page.ResultItemsText);
        CollectionAssert.AreEqual(new[] { _strings.Get(cause) }, _page.Causes.ToArray());
        Assert.IsTrue(_page.HasCauseGuide);
        Assert.AreEqual("다시 시도", _page.Primary?.Text);

        Answer("firmware prepare-update", session => session.Result(0, items: Items(("newflasher", "done"))));
        await _page.RetryCommand.ExecuteAsync(null);

        Assert.HasCount(1, _app.Requests);
        StringAssert.Contains(Calls("plan firmware prepare-update")[1], $"--folder={Firmware} --newflasher");
        StringAssert.Contains(Calls("firmware prepare-update")[1], $"--folder={Firmware} --newflasher --expect-plan={Hash}");
        Assert.AreEqual(ToolsScreen.S010, _page.CurrentScreen);
        Assert.IsTrue(_page.HasGuideCard);
    }

    [ScreenTestMethod]
    public async Task Remaining_files_are_counted_and_cannot_be_retried()
    {
        Answer("firmware prepare-update", session => session.Result(
            4,
            items: Items(("delete", "skipped"), ("newflasher", "skipped")),
            data: new { deletedFiles = 20, deletedDirs = 0, remaining = 26 },
            cancelRequested: true));
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        _page.KeepOnly = true;
        await _page.PrepareUpdateCommand.ExecuteAsync(null);

        Assert.AreEqual("파일 20개, 폴더 0개 삭제 · 26개 남음 · newflasher 준비 건너뜀", _page.ResultItemsText);
        CollectionAssert.AreEqual(new[] { _strings.Get("tools.update.error.remain") }, _page.Causes.ToArray());
        Assert.AreEqual("확인", _page.Primary?.Text);
        Assert.IsNull(_page.Secondary);
    }

    [ScreenTestMethod]
    [DataRow("plan-changed", "tools.update.error.changed")]
    [DataRow("folder-unusable", "tools.update.error.changed")]
    [DataRow("invalid-args", null)]
    public async Task Changed_folder_is_not_cleaned(string reason, string? cause)
    {
        Answer("firmware prepare-update", session => session.Result(5, reason));
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        await _page.PrepareUpdateCommand.ExecuteAsync(null);

        Assert.AreEqual(ToolsScreen.S011, _page.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Failed, _page.RunStatusKind);
        Assert.AreEqual("작업을 완료하지 못했습니다.", _page.RunText);
        CollectionAssert.AreEqual(cause is null ? [] : new[] { _strings.Get(cause) }, _page.Causes.ToArray());
        Assert.IsNull(_page.Secondary);
    }

    [ScreenTestMethod]
    [DataRow(5, 2, "tools.update.folder.nosin")]
    [DataRow(1, 1, "tools.update.folder.failed")]
    public async Task Failed_plan_is_shown_on_the_input_screen(int exit, int inspections, string key)
    {
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        Answer("plan firmware prepare-update", session => session.Result(exit, "folder-unusable"));
        Inspect("nosin");
        await _page.PrepareUpdateCommand.ExecuteAsync(null);

        Assert.IsEmpty(_app.Requests);
        Assert.AreEqual(ToolsScreen.S008, _page.CurrentScreen);
        Assert.AreEqual(_strings.Get(key), _page.FolderCheckText);
        Assert.HasCount(inspections, Calls("firmware inspect-folder"));
    }

    [ScreenTestMethod]
    public async Task Leaving_during_the_folder_check_asks_and_the_check_runs_again()
    {
        Script("firmware inspect-folder", async session =>
        {
            await session.ReceiveAsync();
            session.Result(4, cancelRequested: true);
        });
        await EnterAsync("V05-01-008");
        var browsing = _page.BrowseFolderCommand.ExecuteAsync(null);
        await Until(() => _page.RunningKind == EngineTaskKind.Read);
        Assert.AreEqual("확인 중...", _page.FolderCheckText);
        Assert.IsFalse(_page.DropFolderCommand.CanExecute(Firmware));

        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Restore));
        await browsing;
        Assert.AreEqual(LeaveTarget.Page, _app.Asked.Single());
        Assert.AreEqual(ToolsScreen.S009, _page.CurrentScreen);

        Inspect("ok");
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.PrepareUpdate));
        Assert.AreEqual(Firmware, _page.FirmwareFolder);
        Assert.AreEqual(".sin 파일 42개", _page.FolderCheckText);
    }

    [ScreenTestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(4)]
    public async Task Prepared_folder_is_checked_again_when_coming_back_from_another_tool(int exit)
    {
        Answer("firmware prepare-update", session => session.Result(exit, cancelRequested: exit == 4));
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        Assert.IsTrue(_page.CanKeepOnly);
        await _page.PrepareUpdateCommand.ExecuteAsync(null);
        Inspect("ok", modem: 0);

        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Restore));
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.PrepareUpdate));
        Assert.HasCount(2, Calls("firmware inspect-folder"));
        Assert.IsFalse(_page.CanKeepOnly);

        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Restore));
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.PrepareUpdate));
        Assert.HasCount(2, Calls("firmware inspect-folder"));
    }

    [ScreenTestMethod]
    [DataRow("ok", Newflasher, "58", "newflasher_v58.zip · v58")]
    [DataRow("ok", @"D:\Download\newflasher.zip", null, "newflasher.zip")]
    [DataRow("none", null, null, "tools.update.newflasher.none")]
    [DataRow("missing", Newflasher, null, "common.file.missing")]
    [DataRow("invalid", Newflasher, null, "tools.update.newflasher.invalid")]
    [DataRow("", null, null, "settings.error.query")]
    public async Task Newflasher_can_be_prepared_only_with_a_usable_file(string state, string? path, string? version, string text)
    {
        AnswerNewflasher(state, path, version);
        await EnterAsync("V05-01-008");
        await _page.BrowseFolderCommand.ExecuteAsync(null);

        Assert.AreEqual(text.Contains(".zip", StringComparison.Ordinal) ? text : _strings.Get(text), _page.NewflasherText);
        Assert.AreEqual(path, _page.NewflasherPath);
        Assert.AreEqual(state is "missing" or "invalid" or "", _page.HasNewflasherError);
        Assert.AreEqual(state == "ok", _page.CanPrepareNewflasher);
        Assert.AreEqual(state == "ok", _page.PrepareNewflasher);
        Assert.IsTrue(_page.BrowseNewflasherCommand.CanExecute(null));

        // newflasher가 없어도 폴더는 정리할 수 있다.
        await _page.PrepareUpdateCommand.ExecuteAsync(null);
        Assert.AreEqual(state == "ok", Calls("plan firmware prepare-update").Single().Contains("--newflasher", StringComparison.Ordinal));
    }

    [ScreenTestMethod]
    public async Task Picked_newflasher_is_checked_and_turned_on()
    {
        AnswerNewflasher("none");
        await EnterAsync("V05-01-008");
        await _page.BrowseNewflasherCommand.ExecuteAsync(null);
        Assert.IsEmpty(Calls("config set"));

        var release = new TaskCompletionSource();
        Script("config set", async session =>
        {
            await release.Task;
            session.Result(0, data: new { values = new[] { new { key = "tools.newflasher", value = Newflasher, isDefault = false, version = "58" } } });
        });
        _app.PickedFile = Newflasher;
        var picking = _page.BrowseNewflasherCommand.ExecuteAsync(null);
        Assert.AreEqual("확인 중...", _page.NewflasherText);
        Assert.IsFalse(_page.HasNewflasherError);
        Assert.AreEqual(EngineTaskKind.Read, _page.RunningKind);
        Assert.IsFalse(_page.BrowseNewflasherCommand.CanExecute(null));
        Assert.IsNull(_page.StopKind);

        release.SetResult();
        await picking;
        Assert.AreEqual($"config set --json tools.newflasher {Newflasher}", Calls("config set").Single());
        Assert.AreEqual("newflasher_v58.zip · v58", _page.NewflasherText);
        Assert.AreEqual(Newflasher, _page.NewflasherPath);
        Assert.IsTrue(_page.CanPrepareNewflasher && _page.PrepareNewflasher);
    }

    [ScreenTestMethod]
    [DataRow("file-missing", "common.file.missing")]
    [DataRow("tool-invalid", "tools.update.newflasher.invalid")]
    [DataRow("save-failed", "settings.error.save")]
    [DataRow("locked", "settings.error.save")]
    [DataRow("command-failed", "settings.error.query")]
    public async Task Rejected_newflasher_keeps_the_old_one(string reason, string key)
    {
        await EnterAsync("V05-01-008");
        Answer("config set", session => session.Result(1, reason));
        _app.PickedFile = @"D:\Download\other.zip";
        await _page.BrowseNewflasherCommand.ExecuteAsync(null);

        Assert.AreEqual(_strings.Get(key), _page.NewflasherText);
        Assert.IsTrue(_page.HasNewflasherError);
        Assert.AreEqual(Newflasher, _page.NewflasherPath);
        Assert.IsTrue(_page.CanPrepareNewflasher && _page.PrepareNewflasher);

        // 창에 돌아와 다시 읽어도 이유는 남는다.
        _app.Return();
        Assert.AreEqual(_strings.Get(key), _page.NewflasherText);

        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Restore));
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.PrepareUpdate));
        Assert.AreEqual("newflasher_v58.zip · v58", _page.NewflasherText);
    }

    [ScreenTestMethod]
    public async Task Leaving_the_newflasher_check_asks_and_reads_what_was_saved()
    {
        AnswerNewflasher("none");
        await EnterAsync("V05-01-008");
        Script("config set", async session =>
        {
            await session.ReceiveAsync();
            AnswerNewflasher("ok", Newflasher, "58");
            session.Result(4, cancelRequested: true);
        });
        _app.PickedFile = Newflasher;
        var picking = _page.BrowseNewflasherCommand.ExecuteAsync(null);
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Restore));
        await picking;
        Assert.AreEqual(LeaveTarget.Page, _app.Asked.Single());

        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.PrepareUpdate));
        Assert.AreEqual("newflasher_v58.zip · v58", _page.NewflasherText);
    }

    [ScreenTestMethod]
    public async Task Coming_back_to_the_window_reads_newflasher_again()
    {
        await EnterAsync("V05-01-008");
        _page.PrepareNewflasher = false;
        _app.Return();
        Assert.IsFalse(_page.PrepareNewflasher);

        AnswerNewflasher("missing", Newflasher);
        _app.Return();
        Assert.IsFalse(_page.CanPrepareNewflasher);
        AnswerNewflasher("ok", Newflasher, "58");
        _app.Return();
        Assert.IsTrue(_page.PrepareNewflasher);
        Assert.HasCount(4, Calls("version"));
        Assert.IsEmpty(_app.Asked);

        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Restore));
        _app.Return();
        Assert.HasCount(4, Calls("version"));
    }

    [ScreenTestMethod]
    public async Task Modem_cleanup_starts_turned_on_until_the_user_turns_it_off()
    {
        await _page.EnterAsync("V05-01-008", startsKeepOnly: true);
        Assert.IsTrue(_page.KeepData);
        Assert.IsFalse(_page.ExcludeModem || _page.ExcludeDsp || _page.KeepOnly);

        Inspect("ok", modem: 0);
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        Assert.IsFalse(_page.KeepOnly);

        // 조건에 맞는 폴더로 바꾸면 켜지고, 폴더를 다시 바꿔도 켜진다.
        Inspect("ok");
        await _page.BrowseFolderCommand.ExecuteAsync(null);
        Assert.IsTrue(_page.KeepOnly);
        await _page.DropFolderCommand.ExecuteAsync(@"C:\Firmware\Other");
        Assert.IsTrue(_page.KeepOnly);

        _page.KeepOnly = false;
        Assert.IsTrue(_page.KeepData);
        Assert.IsFalse(_page.ExcludeModem || _page.ExcludeDsp);
        await _page.DropFolderCommand.ExecuteAsync(Firmware);
        Assert.IsFalse(_page.KeepOnly);
    }

    [ScreenTestMethod]
    public async Task Pixel_ims_follows_the_connected_device()
    {
        PixelIms(traits: []);
        await EnterAsync("V05-01-012");
        await Until(() => _page.PixelIms.PixelImsApp.Text == "설치 안 됨");
        Assert.IsNull(_page.Primary);
        Assert.IsTrue(_page.PixelIms.IsNotNeeded);
        Assert.IsTrue(_page.PixelIms.SetupCommand.CanExecute(null));
        Assert.HasCount(1, Calls("tools pixelims-status"));

        Connect();
        await _page.Monitor.RefreshAsync();
        Assert.AreEqual("-", _page.PixelIms.PixelImsApp.Text);
        Assert.IsFalse(_page.PixelIms.IsNotNeeded);
        Assert.IsFalse(_page.PixelIms.SetupCommand.CanExecute(null));

        // 읽지 못하면 다음 갱신 때 다시 읽는다.
        Answer("tools pixelims-status", session => session.Result(1, "command-failed"));
        Connect(Device(Serial));
        await _page.Monitor.RefreshAsync();
        Assert.AreEqual("확인하지 못함", _page.PixelIms.PixelImsApp.Text);
        PixelIms();
        await _page.Monitor.RefreshAsync();
        Assert.AreEqual("설치 안 됨", _page.PixelIms.PixelImsApp.Text);
    }

    [ScreenTestMethod]
    public async Task Pixel_ims_runs_in_place_and_keeps_one_record()
    {
        PixelIms();
        Connect(Device(Serial), Device(Other));
        var release = new TaskCompletionSource();
        Script("tools pixelims-setup", async session =>
        {
            session.StepStart("install-pixelims", "write", "common.step.install", new { name = "Pixel IMS 1.3.2" }, "h9");
            await release.Task;
            session.Result(1, "not-applied", historyId: "h9");
        });
        await EnterAsync("V05-01-012");
        Assert.AreEqual("-", _page.PixelIms.ShizukuApp.Text);

        _app.PickedSerial = Other;
        var running = _page.PixelIms.SetupCommand.ExecuteAsync(null);
        await Until(() => _page.PixelIms.PixelImsApp.Text == "설치하는 중...");
        Assert.AreEqual(ToolsScreen.S012, _page.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.Write, _page.RunningKind);
        Assert.AreEqual(StopKind.Task, _page.StopKind);
        Assert.IsFalse(_page.IsListEnabled || _page.MainCommand.CanExecute(null));
        Assert.IsTrue(_page.Monitor.IsPaused);

        release.SetResult();
        await running;
        Assert.AreEqual(ToolsScreen.S012, _page.CurrentScreen);
        Assert.IsNull(_page.StopKind);
        Assert.AreEqual(_strings.Get("tools.shizuku.error.start"), _page.PixelIms.ErrorText);
        var call = Calls("tools pixelims-setup").Single();
        StringAssert.Contains(call, "--task=tools.pixelims --source=tools --history=new");
        StringAssert.Contains(call, $"--serial={Other}");
        await _page.CloseHistoryAsync();
        StringAssert.Contains(Calls("history finish").Single(), "h9");

        // 화면을 떠났다 돌아오면 오류를 없앤다.
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Restore));
        Assert.IsEmpty(_app.Asked);
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.PixelIms));
        Assert.IsNull(_page.PixelIms.ErrorText);
        Assert.AreEqual("-", _page.PixelIms.ShizukuApp.Text);
    }

    [ScreenTestMethod]
    public async Task Restore_links_open_other_pages_and_start_companion()
    {
        await EnterAsync("V05-01-009");
        Assert.IsFalse(_page.IsCompanionInstalled);
        Assert.IsNull(_page.Primary);

        _companion.Path = @"C:\Companion\companion.exe";
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Optimize));
        await _page.SelectToolCommand.ExecuteAsync(Tool(ToolKind.Restore));
        Assert.IsTrue(_page.IsCompanionInstalled);
        _app.Starts = false;
        _page.RunCompanionCommand.Execute(null);
        Assert.IsTrue(_page.HasCompanionError);
        _app.Starts = true;
        _page.RunCompanionCommand.Execute(null);
        Assert.IsFalse(_page.HasCompanionError);

        await _page.OpenUnrootCommand.ExecuteAsync(null);
        Assert.AreEqual((AppPage.Wizard, (object?)new WizardReturnTarget(4, "V03-05-001")), _app.Opened.Single());
        Assert.IsFalse(_page.OpenFlashCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Flash_link_opens_the_advanced_page()
    {
        await EnterAsync("V05-01-009");
        await _page.OpenFlashCommand.ExecuteAsync(null);

        Assert.AreEqual((AppPage.Advanced, (object?)"V04-01-007"), _app.Opened.Single());
    }

    private static object Device(string serial, string mode = "adb", string state = "device") =>
        new { serial, maskedSerial = $"{serial[..4]}••••{serial[^2..]}", mode, state };

    private static object[] Items(params (string Id, string Status)[] items) =>
        [.. items.Select(item => new { id = item.Id, status = item.Status })];

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.IsTrue(condition());
    }

    private async Task EnterAsync(string? screenId)
    {
        await _page.EnterAsync(screenId);
        if (_page.HasDeviceArea && _page.IsAdbReady)
        {
            await Until(() => _page.Monitor.HasResult);
        }
    }

    private ToolItem Tool(ToolKind kind) => _page.ToolGroups.SelectMany(group => group).First(tool => tool.Kind == kind);

    private string NewFile(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, []);
        return path;
    }

    private void Script(string command, Func<ScriptedSession, Task> script) => _script[command] = script;

    private void Answer(string command, Action<ScriptedSession> answer) => Script(command, session =>
    {
        answer(session);
        return Task.CompletedTask;
    });

    private void Tools(string adb) => Answer("dependencies check", session => session.Result(0, items: new object[]
    {
        new { id = "adb", kind = "install", state = adb },
        new { id = "magisk", kind = "bundled", state = "installed", path = NewFile("Magisk.apk") },
    }));

    private void AnswerNewflasher(string state, string? path = null, string? version = null) => Answer(
        "version", session => session.Result(0, data: new { tools = new[] { new { id = "newflasher", path, version, state } } }));

    private void PixelIms(string[]? traits = null) => Answer("tools pixelims-status", session => session.Result(0, data: new
    {
        device = new { serial = Serial, maskedSerial = "QV71••••A2", mode = "adb", state = "device", modelTraits = traits },
        shizuku = new { installed = true, running = false, version = "13.6.0" },
        pixelIms = new { installed = false, version = (string?)null, expected = "1.3.2", state = "missing" },
    }));

    private void Connect(params object[] devices) => Answer("devices list", session => session.Result(0, data: new { devices }));

    private void Inspect(string check, int modem = 2, int dsp = 1, bool taDump = false) => Answer(
        "firmware inspect-folder",
        session => session.Result(0, data: new { check, sinCount = 42, modemCount = modem, dspCount = dsp, hasTaDump = taDump }));

    /// <summary>명령을 부른 인수. 부른 순서다.</summary>
    private IReadOnlyList<string> Calls(string command) =>
        [.. _engine.Calls.ToList().Select(call => string.Join(' ', call)).Where(call => call.StartsWith(command + " ", StringComparison.Ordinal))];

    private sealed class FakeCompanion : IXperiaCompanion
    {
        public string? Path { get; set; }

        public string? Find() => Path;
    }

    private sealed class Fakes : FakeShell
    {
        /// <summary>이동, 중지와 실행 확인의 답.</summary>
        public bool Confirms { get; set; } = true;

        public bool Starts { get; set; } = true;

        public List<object> Asked { get; } = [];

        public List<ConfirmRequest> Requests { get; } = [];

        public List<(AppPage Page, object? Parameter)> Opened { get; } = [];

        public List<string> Started { get; } = [];

        public IReadOnlyList<string> PickedFiles { get; set; } = [];

        public string? PickedFile { get; set; }

        public string? PickedSerial { get; set; }

        public IReadOnlyList<DeviceInfo>? Offered { get; private set; }

        public override Task<bool> ConfirmLeaveAsync(IPageTask page, LeaveTarget target, string? stepKey = null) => page.AskToLeaveAsync(() =>
        {
            Asked.Add(target);
            return Task.FromResult(Confirms);
        });

        public override Task<bool> ConfirmStopAsync(IPageTask page)
        {
            Asked.Add(page.StopKind!);
            return Task.FromResult(Confirms);
        }

        public override Task<bool> ConfirmRunAsync(ConfirmRequest request)
        {
            Requests.Add(request);
            return Task.FromResult(Confirms);
        }

        public override Task<string?> SelectDeviceAsync(DeviceModes allowed, IReadOnlyList<DeviceInfo> devices)
        {
            Assert.AreEqual(DeviceModes.Adb, allowed);
            Offered = devices;
            return Task.FromResult(PickedSerial);
        }

        public override Task<IReadOnlyList<string>> PickFilesAsync(params IReadOnlyList<string> extensions) => Task.FromResult(PickedFiles);

        public override Task<string?> PickFileAsync(params IReadOnlyList<string> extensions)
        {
            Assert.AreEqual(".zip", extensions.Single());
            return Task.FromResult(PickedFile);
        }

        public override Task<string?> PickFolderAsync() => Task.FromResult<string?>(Firmware);

        public override Task<bool> OpenFolderAsync(string path)
        {
            Started.Add(path);
            return Task.FromResult(Starts);
        }

        public override bool Start(string path)
        {
            Started.Add(path);
            return Starts;
        }

        public override void Open(AppPage page, object? parameter) => Opened.Add((page, parameter));
    }
}
