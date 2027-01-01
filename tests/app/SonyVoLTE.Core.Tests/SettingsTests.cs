using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Settings;

namespace SonyVoLTE.Core.Tests;

[TestClass]
public class SettingsTests
{
    private const string Folder = @"D:\SonyVoLTE";
    private const string Commit = "3f9c2abaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private readonly PageFixture _app = new();
    private readonly HashSet<string> _missing = [];
    private readonly HashSet<string> _custom = ["tools.magisk"];
    private object[] _locks = [];
    private object _adb = Tool("adb", @"data\tools\platform-tools\adb.exe", "1.0.41");
    private object _newflasher = Tool("newflasher", null, null, "none");
    private string? _cliPath = $@"{Folder}\cli\sonyvolte.exe";
    private string? _skillPath = $@"{Folder}\skills\sony-volte";
    private bool _isCompatible = true;

    [TestInitialize]
    public void Prepare()
    {
        _app.Answer("version", session => session.Result(0, data: new
        {
            app = "1.0.0",
            engine = "1.0.0",
            cli = "1.0.0",
            compatible = _isCompatible,
            cliPath = _cliPath,
            skillPath = _skillPath,
            tools = new[]
            {
                _adb,
                Tool("efstools", @"util\EfsTools\EfsTools.exe", "0.14"),
                _newflasher,
                Tool("magisk", @"D:\Android\Magisk-30.7(30700).apk", "30.7 (30700)"),
            },
        }));
        _app.Answer("config show", session => session.Result(0, data: new
        {
            values = new[] { "tools.adb", "tools.efstools", "tools.newflasher", "tools.magisk" }
                .Select(key => new { key, value = "", isDefault = !_custom.Contains(key) }).ToArray(),
            locks = _locks,
        }));
        _app.Answer("patches status", session => session.Result(0, data: Profile()));
    }

    [TestCleanup]
    public void CleanUp() => _app.Dispose();

    [ScreenTestMethod]
    public async Task Entering_reads_everything_quietly()
    {
        var release = _app.Hold("version");
        var page = Create();
        var entering = page.EnterAsync();
        await PageFixture.WaitForAsync(() => page.CacheSummary.Kind == SettingsValueKind.Normal);

        Assert.IsTrue(page.IsQuerying);
        Assert.AreEqual(EngineTaskKind.None, page.RunningKind);
        Assert.AreEqual(SettingsScreen.S001, page.CurrentScreen);
        Assert.IsTrue(page.ShowMain);
        Assert.IsTrue(page.Primary is null && page.Secondary is null && page.Tertiary is null && page.StatusText is null);
        Assert.IsTrue(page.Tools.All(row => row.CheckState == FileCheckState.Checking && row.CheckText == "확인 중..."));
        Assert.IsFalse(page.Tools[0].BrowseCommand.CanExecute(null));
        Assert.IsTrue(page.CliPathValue.IsChecking && page.CliVersionValue.IsChecking && page.SkillPathValue.IsChecking);
        Assert.AreEqual("확인 중...", Version(page, "작업 엔진").Text);
        Assert.IsFalse(page.CopyInfoCommand.CanExecute(null));

        release.SetResult();
        await entering;

        Assert.IsFalse(page.IsQuerying);
        CollectionAssert.AreEqual(
            new[] { "확인됨 · 버전 1.0.41", "확인됨 · 버전 0.14", _app.Strings.Get("settings.tools.newflasher.none"), "확인됨 · 버전 30.7 (30700)" },
            page.Tools.Select(row => row.CheckText).ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                @"data\tools\platform-tools\adb.exe", @"util\EfsTools\EfsTools.exe", null, @"D:\Android\Magisk-30.7(30700).apk",
            },
            page.Tools.Select(row => row.Path).ToArray());
        Assert.AreEqual(Folder + @"\util\EfsTools\EfsTools.exe", page.Tools[1].FullPath);
        Assert.IsTrue(page.Tools.All(row => !row.IsAnnounced));
        Assert.IsFalse(page.Tools[0].IsCustom);
        Assert.IsTrue(page.Tools[3].IsCustom);
        Assert.IsTrue(page.Tools[3].ResetCommand.CanExecute(null));
        CollectionAssert.AreEquivalent(
            new[] { "version --json", "config show --json", "patches status --json" },
            _app.Engine.Calls.Select(call => string.Join(' ', call)).ToArray());
    }

    [ScreenTestMethod]
    public async Task Categories_open_one_section_and_never_stop_the_queries()
    {
        var release = _app.Hold("version");
        var page = Create();
        var entering = page.EnterAsync();

        CollectionAssert.AreEqual(
            new[] { "도구 경로", "캐시와 저장 위치", "버전 정보", "CLI", "스킬", "정보" }, page.Categories.Select(item => item.Name).ToArray());
        foreach (var (category, screen) in new[]
        {
            (SettingsCategory.Storage, SettingsScreen.S001), (SettingsCategory.Version, SettingsScreen.S001),
            (SettingsCategory.Cli, SettingsScreen.S002), (SettingsCategory.Skill, SettingsScreen.S004),
            (SettingsCategory.Tools, SettingsScreen.S001),
        })
        {
            Open(page, category);
            Assert.AreEqual(screen, page.CurrentScreen);
            Assert.AreEqual(category, page.SelectedItem.Category);
        }

        Assert.IsTrue(page.IsQuerying);
        release.SetResult();
        await entering;
        Assert.AreEqual(FileCheckState.Ok, page.Tools[0].CheckState);
    }

    [ScreenTestMethod]
    public async Task Leaving_cancels_the_queries_without_asking()
    {
        _app.Hold("version");
        var page = Create();
        var entering = page.EnterAsync();
        await page.MainCommand.ExecuteAsync(null);
        await entering;

        Assert.IsEmpty(_app.Asked);
        Assert.AreEqual((AppPage.Home, null), _app.Opened.Single());
        Assert.IsFalse(page.MainCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Picking_a_file_checks_and_saves_it()
    {
        var page = await EnterAsync();
        SaveAs(@"D:\Tools\EfsTools.exe", "0.15");
        var release = _app.Hold("config set");
        _app.Picked = @"D:\Tools\EfsTools.exe";
        var checking = page.Tools[1].BrowseCommand.ExecuteAsync(null);

        Assert.IsTrue(page.IsCheckingPath);
        Assert.AreEqual(EngineTaskKind.Read, page.RunningKind);
        Assert.AreEqual(".exe", _app.PickRequests.Single());
        Assert.AreEqual(FileCheckState.Checking, page.Tools[1].CheckState);
        Assert.IsFalse(page.Tools[1].BrowseCommand.CanExecute(null));
        Assert.IsFalse(page.Tools[1].DropCommand.CanExecute(null));
        Assert.IsTrue(page.Tools[0].BrowseCommand.CanExecute(null));
        Assert.AreEqual("0.14", Version(page, "EFS Tools (EfsTools.exe)").Text);

        release.SetResult();
        await checking;

        Assert.IsFalse(page.IsCheckingPath);
        Assert.AreEqual(EngineTaskKind.None, page.RunningKind);
        Assert.AreEqual(@"D:\Tools\EfsTools.exe", page.Tools[1].Path);
        Assert.AreEqual("확인됨 · 버전 0.15", page.Tools[1].CheckText);
        Assert.IsTrue(page.Tools[1].IsCustom && page.Tools[1].IsAnnounced);
        Assert.AreEqual("0.15", Version(page, "EFS Tools (EfsTools.exe)").Text);
        Assert.AreEqual(@"config set --json tools.efstools D:\Tools\EfsTools.exe", _app.CallsOf("config set").Single());
    }

    [ScreenTestMethod]
    public async Task A_file_inside_the_app_folder_is_shown_from_the_app_folder()
    {
        var page = await EnterAsync();
        SaveAs(@"util\Magisk.apk", null);
        await page.Tools[3].DropCommand.ExecuteAsync(Folder + @"\util\Magisk.apk");

        Assert.AreEqual(@"util\Magisk.apk", page.Tools[3].Path);
        Assert.AreEqual(Folder + @"\util\Magisk.apk", page.Tools[3].FullPath);
        Assert.AreEqual("확인됨", page.Tools[3].CheckText);
        Assert.AreEqual(".apk", page.Tools[3].Extension);
    }

    [ScreenTestMethod]
    public async Task Cancelling_the_picker_changes_nothing()
    {
        var page = await EnterAsync();
        await page.Tools[0].BrowseCommand.ExecuteAsync(null);

        Assert.IsEmpty(_app.CallsOf("config set"));
        Assert.AreEqual(ToolStatus.Ok, page.Tools[0].Status);
    }

    [ScreenTestMethod]
    [DataRow(0, "file-missing", "파일을 찾을 수 없습니다.")]
    [DataRow(0, "tool-invalid", "ADB·Fastboot (adb.exe) 실행 파일이 아닙니다.")]
    [DataRow(3, "tool-invalid", "Magisk APK 파일이 아닙니다.")]
    [DataRow(0, "fastboot-missing", "같은 폴더에 fastboot.exe가 없습니다.")]
    [DataRow(1, "save-failed", "설정을 저장하지 못했습니다.")]
    [DataRow(1, "invalid-args", "확인하지 못했습니다.")]
    public async Task A_rejected_file_keeps_the_old_one(int index, string reason, string text)
    {
        var page = await EnterAsync();
        var row = page.Tools[index];
        var (path, version) = (row.Path, Version(page, row.Name));
        _app.Answer("config set", session => session.Result(1, reason));
        await row.DropCommand.ExecuteAsync(@"D:\Other\file");

        Assert.AreEqual(text, row.CheckText);
        Assert.AreEqual(FileCheckState.Error, row.CheckState);
        Assert.AreEqual(path, row.Path);
        Assert.AreEqual(version, Version(page, row.Name));
        Assert.IsTrue(row.BrowseCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task A_lock_found_while_saving_restores_the_row_and_blocks_changes()
    {
        var page = await EnterAsync();
        _app.Answer("config set", session => session.Result(1, "locked"));
        await page.Tools[3].DropCommand.ExecuteAsync(@"D:\Other\file.apk");

        Assert.IsTrue(page.IsEngineLocked);
        Assert.AreEqual("확인됨 · 버전 30.7 (30700)", page.Tools[3].CheckText);
        Assert.IsTrue(page.Tools.All(row => !row.BrowseCommand.CanExecute(null) && !row.DropCommand.CanExecute(null)));
        Assert.IsFalse(page.Tools[3].ResetCommand.CanExecute(null));
        Assert.IsFalse(page.ClearCacheCommand.CanExecute(null));
        Assert.IsTrue(page.MainCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow("timeout")]
    [DataRow(EngineResult.EngineExitReason)]
    public async Task An_unknown_outcome_is_read_again(string reason)
    {
        var page = await EnterAsync();
        _app.Answer("config set", session =>
        {
            _custom.Add("tools.adb");
            _adb = Tool("adb", @"D:\Tools\adb.exe", "1.0.40");
            if (reason == "timeout")
            {
                session.Result(1, reason);
            }
        });
        await page.Tools[0].DropCommand.ExecuteAsync(@"D:\Tools\adb.exe");

        Assert.AreEqual(@"D:\Tools\adb.exe", page.Tools[0].Path);
        Assert.AreEqual("확인됨 · 버전 1.0.40", page.Tools[0].CheckText);
        Assert.IsTrue(page.Tools[0].IsCustom);
    }

    [ScreenTestMethod]
    public async Task Resetting_uses_the_bundled_tool_whatever_its_state()
    {
        _custom.Add("tools.adb");
        _adb = Tool("adb", @"D:\Tools\adb.exe", "1.0.40");
        var page = await EnterAsync();
        _app.Answer("config set", session =>
        {
            _adb = Tool("adb", @"data\tools\platform-tools\adb.exe", null, "missing");
            session.Result(0, data: new { values = new[] { new { key = "tools.adb", value = "", isDefault = true, version = (string?)null } } });
        });
        Assert.IsFalse(page.Tools[0].ShowInstall);
        await page.Tools[0].ResetCommand.ExecuteAsync(null);

        Assert.AreEqual("config set --json tools.adb ", _app.CallsOf("config set").Single());
        Assert.AreEqual("설치되지 않았습니다.", page.Tools[0].CheckText);
        Assert.AreEqual(@"data\tools\platform-tools\adb.exe", page.Tools[0].Path);
        Assert.IsTrue(page.Tools[0].ShowInstall);
        Assert.IsFalse(page.Tools[0].IsCustom);
        Assert.AreEqual("없음", Version(page, "ADB·Fastboot (adb.exe)").Text);

        await page.OpenDepsCommand.ExecuteAsync(null);
        Assert.AreEqual((AppPage.Dependencies, null), _app.Opened.Single());
        Assert.IsEmpty(_app.Asked);
    }

    [ScreenTestMethod]
    [DataRow(false, "missing", null, "설치되지 않았습니다.")]
    [DataRow(true, "missing", null, "파일을 찾을 수 없습니다.")]
    [DataRow(false, "invalid", "fastboot-missing", "같은 폴더에 fastboot.exe가 없습니다.")]
    [DataRow(false, "invalid", "tool-invalid", "ADB·Fastboot (adb.exe) 실행 파일이 아닙니다.")]
    public async Task The_adb_row_explains_what_the_first_query_found(bool isCustom, string state, string? reason, string text)
    {
        if (isCustom)
        {
            _custom.Add("tools.adb");
        }

        _adb = Tool("adb", @"data\tools\platform-tools\adb.exe", null, state, reason);
        var page = await EnterAsync();
        Assert.AreEqual(text, page.Tools[0].CheckText);
        Assert.AreEqual(!isCustom && state == "missing", page.Tools[0].ShowInstall);
    }

    [ScreenTestMethod]
    [DataRow("ok", "58", "확인됨 · 버전 58", FileCheckState.Ok, "58")]
    [DataRow("ok", null, "확인됨", FileCheckState.Ok, "확인됨")]
    [DataRow("missing", null, "파일을 찾을 수 없습니다.", FileCheckState.Error, "없음")]
    [DataRow("invalid", null, "newflasher.exe가 들어 있는 zip 파일을 선택하세요.", FileCheckState.Error, "손상됨")]
    public async Task The_newflasher_row_shows_the_picked_file(string state, string? version, string text, FileCheckState level, string shown)
    {
        _custom.Add("tools.newflasher");
        _newflasher = Tool("newflasher", @"D:\Download\newflasher_v58.zip", version, state);
        var page = await EnterAsync();
        var row = page.Tools[2];

        Assert.AreEqual((text, level), (row.CheckText, row.CheckState));
        Assert.AreEqual(@"D:\Download\newflasher_v58.zip", row.Path);
        Assert.IsTrue(row.IsCustom);
        Assert.IsFalse(row.ShowDownload || row.ShowInstall);
        Assert.AreEqual(shown, Version(page, "newflasher (zip 파일)").Text);
    }

    [ScreenTestMethod]
    public async Task The_newflasher_download_stays_until_a_file_is_saved()
    {
        var page = await EnterAsync();
        var row = page.Tools[2];
        Assert.AreEqual((ToolStatus.NotSelected, FileCheckState.Info), (row.Status, row.CheckState));
        Assert.IsTrue(row.ShowDownload && page.Tools.Count(tool => tool.ShowDownload) == 1);
        Assert.AreEqual(".zip", row.Extension);
        Assert.AreEqual("없음", Version(page, row.Name).Text);

        _app.Answer("config set", session => session.Result(5, "tool-invalid"));
        await row.DropCommand.ExecuteAsync(@"D:\Download\other.zip");
        Assert.AreEqual("newflasher.exe가 들어 있는 zip 파일을 선택하세요.", row.CheckText);
        Assert.IsTrue(row.ShowDownload);
        Assert.IsNull(row.Path);

        SaveAs(@"D:\Download\newflasher_v58.zip", "58");
        await row.DropCommand.ExecuteAsync(@"D:\Download\newflasher_v58.zip");
        Assert.IsFalse(row.ShowDownload);
        Assert.AreEqual("확인됨 · 버전 58", row.CheckText);

        // 되돌리면 고르지 않은 상태다.
        await row.ResetCommand.ExecuteAsync(null);
        Assert.AreEqual(ToolStatus.NotSelected, row.Status);
        Assert.IsTrue(row.ShowDownload);
    }

    [ScreenTestMethod]
    public async Task Rows_picked_together_are_checked_one_after_another()
    {
        var page = await EnterAsync();
        SaveAs(@"D:\Tools\adb.exe", "1.0.40");
        var release = _app.Hold("config set");
        var first = page.Tools[0].DropCommand.ExecuteAsync(@"D:\Tools\adb.exe");
        var second = page.Tools[1].DropCommand.ExecuteAsync(@"D:\Tools\EfsTools.exe");
        Assert.HasCount(1, _app.CallsOf("config set"));
        Assert.AreEqual(ToolStatus.Checking, page.Tools[1].Status);

        SaveAs(@"D:\Tools\EfsTools.exe", "0.15");
        release.SetResult();
        await Task.WhenAll(first, second);
        Assert.HasCount(2, _app.CallsOf("config set"));
        Assert.AreEqual("확인됨 · 버전 0.15", page.Tools[1].CheckText);
        Assert.IsFalse(page.IsCheckingPath);
    }

    [ScreenTestMethod]
    public async Task Leaving_during_a_path_check_asks_first()
    {
        var page = await EnterAsync();
        SaveAs(@"D:\Tools\adb.exe", "1.0.40");
        _app.Hold("config set");
        _app.Confirm = () => Task.FromResult(false);
        var checking = page.Tools[0].DropCommand.ExecuteAsync(@"D:\Tools\adb.exe");
        await page.MainCommand.ExecuteAsync(null);
        Assert.IsEmpty(_app.Opened);
        Assert.IsTrue(page.IsCheckingPath);

        _app.Confirm = () => Task.FromResult(true);
        await page.OpenDepsCommand.ExecuteAsync(null);
        await checking;
        CollectionAssert.AreEqual(new object[] { LeaveTarget.Home, LeaveTarget.Page }, _app.Asked);
        Assert.AreEqual(AppPage.Dependencies, _app.Opened.Single().Page);
        Assert.AreEqual("확인됨 · 버전 1.0.41", page.Tools[0].CheckText);
    }

    [ScreenTestMethod]
    public async Task A_lock_is_checked_again_when_the_window_returns()
    {
        _locks = [new { target = "engine" }];
        var page = await EnterAsync();
        Assert.IsTrue(page.IsEngineLocked);
        Assert.IsFalse(page.Tools[0].BrowseCommand.CanExecute(null));

        _locks = [];
        _app.Return();
        await PageFixture.WaitForAsync(() => !page.IsEngineLocked);
        Assert.IsTrue(page.Tools[0].BrowseCommand.CanExecute(null));
        Assert.HasCount(2, _app.CallsOf("config show"));
        Assert.HasCount(1, _app.CallsOf("version"));

        page.Close();
        _app.Return();
        Assert.HasCount(2, _app.CallsOf("config show"));
    }

    [ScreenTestMethod]
    public async Task Storage_shows_the_cache_and_every_folder()
    {
        _missing.Add(@"data\backup");
        var page = await EnterAsync();
        Open(page, SettingsCategory.Storage);

        Assert.AreEqual(Folder + @"\data\cache\patches", page.CachePath);
        Assert.AreEqual("커밋 2개 · 1.2 MB", page.CacheSummary.Text);
        Assert.AreEqual("사용 중: 261111-1425 · 커밋 3f9c2ab", page.CacheCurrentText);
        CollectionAssert.AreEqual(
            new[] { "작업 기록", "모뎀 데이터 백업", "로그", "설정 파일", "도구 폴더" }, page.Folders.Select(item => item.Name).ToArray());
        CollectionAssert.AreEqual(new[] { true, false, true, true, true }, page.Folders.Select(item => item.OpenCommand.CanExecute(item)).ToArray());
        Assert.AreEqual("로그, 폴더 열기", page.Folders[2].OpenName);

        page.OpenCacheCommand.Execute(null);
        page.Folders[0].OpenCommand.Execute(page.Folders[0]);
        page.Folders[3].OpenCommand.Execute(page.Folders[3]);
        CollectionAssert.AreEqual(
            new[] { Folder + @"\data\cache\patches", Folder + @"\data\history", @"파일 " + Folder + @"\data\settings.json" }, _app.Shown);
    }

    [ScreenTestMethod]
    [DataRow("none", null, "저장된 EFS 프로필이 없습니다.", "", false, "없음")]
    [DataRow("damaged", "261111-1425", "커밋 2개 · 1.2 MB", "사용 중: 261111-1425 · 커밋 3f9c2ab", true, "261111-1425 (안정) · 손상됨")]
    [DataRow("damaged", null, "커밋 2개 · 1.2 MB", "", true, "확인할 수 없음")]
    [DataRow("ok", "261215-LAB", "커밋 2개 · 1.2 MB", "사용 중: 261215-LAB · 커밋 3f9c2ab", true, "261215-LAB (실험) · 커밋 3f9c2ab")]
    public async Task The_cache_state_decides_what_can_be_cleared(
        string integrity, string? tag, string summary, string current, bool canClear, string version)
    {
        _app.Answer("patches status", session => session.Result(0, data: Profile(integrity, tag)));
        var page = await EnterAsync();

        Assert.AreEqual(summary, page.CacheSummary.Text);
        Assert.AreEqual(current, page.CacheCurrentText);
        Assert.AreEqual(canClear, page.ClearCacheCommand.CanExecute(null));
        Assert.AreEqual(version, Version(page, "EFS 프로필").Text);
    }

    [ScreenTestMethod]
    public async Task Clearing_the_cache_blocks_the_page_until_it_ends()
    {
        var page = await EnterAsync();
        Open(page, SettingsCategory.Storage);
        _app.Answer("patches cache clear", session => session.Result(0));
        var release = _app.Hold("patches cache clear");
        var clearing = page.ClearCacheCommand.ExecuteAsync(null);

        Assert.AreEqual((2, 1258291L), _app.Asked.Single());
        Assert.IsTrue(page.IsClearing);
        Assert.AreEqual(EngineTaskKind.Write, page.RunningKind);
        Assert.IsFalse(page.CanOpenCategory || page.MainCommand.CanExecute(null) || page.OpenCacheCommand.CanExecute(null));
        Assert.IsFalse(page.ClearCacheCommand.CanExecute(null));

        // 이 앱이 잡은 잠금을 다른 프로세스의 것으로 보지 않는다.
        _app.Return();
        Assert.HasCount(1, _app.CallsOf("config show"));

        release.SetResult();
        await clearing;
        Assert.AreEqual("patches cache clear --json --yes", _app.CallsOf("patches cache clear").Single());
        Assert.AreEqual("캐시를 비웠습니다.", page.CacheResultText);
        Assert.AreEqual(StatusLineKind.Done, page.CacheResultKind);
        Assert.AreEqual("저장된 EFS 프로필이 없습니다.", page.CacheSummary.Text);
        Assert.AreEqual(string.Empty, page.CacheCurrentText);
        Assert.AreEqual("없음", Version(page, "EFS 프로필").Text);
        Assert.IsFalse(page.ClearCacheCommand.CanExecute(null));
        Assert.IsTrue(page.MainCommand.CanExecute(null));

        Open(page, SettingsCategory.Tools);
        Assert.IsNull(page.CacheResult);

        // null이면 x:Bind가 표시 함수를 부르지 않아 결과 줄이 남는다.
        Assert.AreEqual(string.Empty, page.CacheResultText);
    }

    [ScreenTestMethod]
    public async Task Declining_the_question_keeps_the_cache()
    {
        var page = await EnterAsync();
        _app.Confirm = () => Task.FromResult(false);
        await page.ClearCacheCommand.ExecuteAsync(null);
        Assert.IsEmpty(_app.CallsOf("patches cache clear"));
        Assert.IsNull(page.CacheResult);
    }

    [ScreenTestMethod]
    public async Task A_failed_clear_reads_what_is_left()
    {
        var page = await EnterAsync();
        _app.Answer("patches cache clear", session => session.Result(1, "timeout"));
        _app.Answer("patches status", session => session.Result(0, data: Profile("damaged", null)));
        await page.ClearCacheCommand.ExecuteAsync(null);

        Assert.AreEqual("캐시를 비우지 못했습니다.\n파일을 사용하는 프로그램을 닫은 후 다시 시도해 주세요.", page.CacheResultText);
        Assert.AreEqual(StatusLineKind.Failed, page.CacheResultKind);
        Assert.AreEqual(string.Empty, page.CacheCurrentText);
        Assert.IsTrue(page.ClearCacheCommand.CanExecute(null));
        Assert.HasCount(2, _app.CallsOf("patches status"));
    }

    [ScreenTestMethod]
    public async Task A_lock_found_while_clearing_is_not_a_failure()
    {
        var page = await EnterAsync();
        _app.Answer("patches cache clear", session => session.Result(1, "locked"));
        await page.ClearCacheCommand.ExecuteAsync(null);

        Assert.IsNull(page.CacheResult);
        Assert.IsTrue(page.IsEngineLocked);
        Assert.AreEqual("커밋 2개 · 1.2 MB", page.CacheSummary.Text);
        Assert.HasCount(1, _app.CallsOf("patches status"));
    }

    [ScreenTestMethod]
    public async Task Version_information_is_copied_without_paths()
    {
        var page = await EnterAsync();
        CollectionAssert.AreEqual(
            new[]
            {
                "프로그램: V1.0-beta1", "작업 엔진: 1.0.0", "CLI: 1.0.0 · 프로그램과 호환",
                "EFS 프로필: 261111-1425 (안정) · 커밋 3f9c2ab", "EFS 프로필 저장소: hellojo011/Xperia_KR_EFS_REPO",
                "ADB·Fastboot (adb.exe): 1.0.41", "EFS Tools (EfsTools.exe): 0.14",
                "newflasher (zip 파일): 없음", "Magisk APK: 30.7 (30700)", "Windows App SDK: 2.7.2", "Windows: Windows 11 x64 26100",
            },
            page.Versions.Select(item => $"{item.Name}: {item.Value.Text}").ToArray());

        page.CopyInfoCommand.Execute(null);
        Assert.IsTrue(page.IsInfoCopied);
        Assert.HasCount(11, _app.Copied.Single().Split("\r\n"));
        Assert.DoesNotContain(@":\", _app.Copied.Single());
        await PageFixture.WaitForAsync(() => !page.IsInfoCopied);
    }

    [ScreenTestMethod]
    public async Task Cli_shows_its_path_and_whether_it_matches()
    {
        var page = await EnterAsync();
        Assert.AreEqual(Folder + @"\cli\sonyvolte.exe", page.CliPathValue.Text);
        Assert.AreEqual(new SettingsValue(SettingsValueKind.Normal, "1.0.0 · 프로그램과 호환"), page.CliVersionValue);

        page.CopyCliPathCommand.Execute(null);
        Assert.IsTrue(page.IsPathCopied);
        Assert.IsFalse(page.IsInfoCopied);
        page.CopyExamplesCommand.Execute(null);
        Assert.IsTrue(page.AreExamplesCopied);
        Assert.IsFalse(page.IsPathCopied);
        Assert.AreEqual(Folder + @"\cli\sonyvolte.exe", _app.Copied[0]);
        Assert.HasCount(3, _app.Copied[1].Split("\r\n"));
        await PageFixture.WaitForAsync(() => !page.AreExamplesCopied);
    }

    [ScreenTestMethod]
    [DataRow("ko-KR", "--serial <시리얼> --sim 1 --carrier SKT --commit <커밋>")]
    [DataRow("en-US", "--serial <serial> --sim 1 --carrier SKT --commit <commit>")]
    [DataRow("ja-JP", "--serial <シリアル番号> --sim 1 --carrier SKT --commit <コミット>")]
    public async Task Cli_examples_follow_the_language(string locale, string expected)
    {
        var page = await EnterAsync();
        _app.Strings.SetLanguage(locale);
        StringAssert.EndsWith(page.CliExamples, expected);
        page.CopyExamplesCommand.Execute(null);
        StringAssert.EndsWith(_app.Copied.Single(), expected);
    }

    [ScreenTestMethod]
    public async Task Version_information_says_when_a_tool_is_damaged()
    {
        const string adb = "ADB·Fastboot (adb.exe)";
        _adb = Tool("adb", @"data\tools\platform-tools\adb.exe", null, "invalid", "tool-invalid");
        var page = await EnterAsync();
        Assert.AreEqual(new SettingsValue(SettingsValueKind.Error, "손상됨"), Version(page, adb));
        page.CopyInfoCommand.Execute(null);
        Assert.Contains($"{adb}: 손상됨", _app.Copied.Single().Split("\r\n"));

        // 파일이 없거나 확인하지 못한 것은 손상이 아니다.
        _adb = Tool("adb", @"data\tools\platform-tools\adb.exe", null, "missing", "file-missing");
        Assert.AreEqual("없음", Version(await EnterAsync(), adb).Text);
        _adb = Tool("adb", @"data\tools\platform-tools\adb.exe", null, "invalid", "fastboot-missing");
        Assert.AreEqual("같은 폴더에 fastboot.exe가 없습니다.", Version(await EnterAsync(), adb).Text);
        _adb = Tool("adb", @"data\tools\platform-tools\adb.exe", null, "invalid", "timeout");
        Assert.AreEqual("확인하지 못했습니다.", Version(await EnterAsync(), adb).Text);
    }

    [ScreenTestMethod]
    public async Task Nothing_is_announced_when_the_clipboard_is_busy()
    {
        var page = await EnterAsync();
        _app.CanCopy = false;
        page.CopyInfoCommand.Execute(null);
        page.CopyCliPathCommand.Execute(null);
        page.CopyExamplesCommand.Execute(null);
        Assert.IsFalse(page.IsInfoCopied || page.IsPathCopied || page.AreExamplesCopied);
    }

    [ScreenTestMethod]
    public async Task Missing_cli_and_skill_are_explained()
    {
        (_cliPath, _skillPath, _isCompatible) = (null, null, false);
        var page = await EnterAsync();

        Assert.AreEqual(
            new SettingsValue(
                SettingsValueKind.Error, "CLI 실행 파일을 찾을 수 없습니다. 프로그램을 다시 내려받아 압축을 푼 후 실행해 주세요."),
            page.CliPathValue);
        Assert.AreEqual(new SettingsValue(SettingsValueKind.Caution, "1.0.0 · 프로그램과 버전이 다릅니다"), page.CliVersionValue);
        Assert.AreEqual(new SettingsValue(SettingsValueKind.Error, "스킬 폴더를 찾을 수 없습니다."), page.SkillPathValue);
        Assert.IsFalse(page.CopyCliPathCommand.CanExecute(null));
        Assert.IsTrue(page.CopyExamplesCommand.CanExecute(null));
        Assert.IsFalse(page.OpenSkillFolderCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task The_skill_folder_opens()
    {
        var page = await EnterAsync();
        page.OpenSkillFolderCommand.Execute(null);
        Assert.AreEqual(Folder + @"\skills\sony-volte", _app.Shown.Single());
        Assert.HasCount(3, page.SkillSteps);
    }

    [ScreenTestMethod]
    public async Task The_license_link_appears_only_with_the_document()
    {
        var page = await EnterAsync();
        Assert.IsTrue(page.HasLicense);
        page.OpenLicenseCommand.Execute(null);
        Assert.AreEqual($@"메모장 {Folder}\THIRD-PARTY-NOTICES.txt", _app.Shown.Single());
        Assert.IsFalse(page.HasLicenseError);

        _missing.Add("THIRD-PARTY-NOTICES.txt");
        Assert.IsFalse(page.HasLicense);
    }

    [ScreenTestMethod]
    public async Task A_license_document_that_does_not_open_is_reported()
    {
        var page = await EnterAsync();
        Open(page, SettingsCategory.Version);
        page.CopyInfoCommand.Execute(null);
        _app.CanOpenText = false;
        page.OpenLicenseCommand.Execute(null);
        Assert.IsTrue(page.HasLicenseError);
        Assert.IsFalse(page.IsInfoCopied);

        page.CopyInfoCommand.Execute(null);
        Assert.IsFalse(page.HasLicenseError);
        Assert.IsTrue(page.IsInfoCopied);

        page.OpenLicenseCommand.Execute(null);
        Open(page, SettingsCategory.Cli);
        Assert.IsFalse(page.HasLicenseError);
    }

    [ScreenTestMethod]
    public async Task Failed_queries_only_mark_their_own_values()
    {
        _app.Answer("version", session => session.Result(1, "timeout"));
        var page = await EnterAsync();
        Assert.IsTrue(page.Tools.All(row => row.CheckText == "확인하지 못했습니다." && row.BrowseCommand.CanExecute(null)));
        Assert.AreEqual(SettingsValueKind.Error, page.CliPathValue.Kind);
        Assert.AreEqual(SettingsValueKind.Error, page.SkillPathValue.Kind);
        Assert.AreEqual("확인하지 못했습니다.", Version(page, "작업 엔진").Text);
        Assert.AreEqual("V1.0-beta1", Version(page, "프로그램").Text);
        Assert.AreEqual("커밋 2개 · 1.2 MB", page.CacheSummary.Text);
        Assert.IsTrue(page.CopyInfoCommand.CanExecute(null));

        _app.Answer("patches status", session => session.Result(1, "command-failed"));
        page = await EnterAsync();
        Assert.AreEqual(new SettingsValue(SettingsValueKind.Error, "확인하지 못했습니다."), page.CacheSummary);
        Assert.IsFalse(page.ClearCacheCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Changing_the_language_changes_every_text()
    {
        var page = await EnterAsync();
        _app.Strings.SetLanguage("en-US");
        Assert.AreEqual(_app.Strings.Get("settings.nav.tools"), page.SelectedItem.Name);
        Assert.AreNotEqual("도구 경로", page.SelectedItem.Name);
        Assert.AreEqual(_app.Strings.Get("settings.storage.history"), page.Folders[0].Name);
        Assert.AreEqual(_app.Strings.Format("settings.tools.ok", "version", "1.0.41"), page.Tools[0].CheckText);
    }

    private static object Tool(string id, string? path, string? version, string state = "ok", string? reason = null) =>
        new { id, path = path is null ? null : Path.Combine(Folder, path), version, state, reason };

    private static object Profile(string integrity = "ok", string? tag = "261111-1425") => new
    {
        integrity,
        tag,
        displayVersion = tag,
        commit = tag is null ? null : Commit,
        cacheCommits = integrity == "none" ? 0 : 2,
        cacheBytes = integrity == "none" ? 0 : 1258291,
    };

    private static SettingsValue Version(SettingsPageViewModel page, string name) => page.Versions.Single(item => item.Name == name).Value;

    private static void Open(SettingsPageViewModel page, SettingsCategory category) =>
        page.OpenCategoryCommand.Execute(page.Categories.Single(item => item.Category == category));

    private void SaveAs(string value, string? version) => _app.Answer("config set", session => session.Result(
        0, data: new { values = new[] { new { key = session.Arguments[^2], value, isDefault = false, version } } }));

    private SettingsPageViewModel Create() => new(
        _app.Context,
        Folder,
        path => !_missing.Contains(Path.GetRelativePath(Folder, path)),
        new SystemVersions("1.0-beta1", "2.7.2", "Windows 11 x64 26100"))
    {
        CopiedTime = TimeSpan.FromMilliseconds(30),
    };

    private async Task<SettingsPageViewModel> EnterAsync()
    {
        var page = Create();
        await page.EnterAsync();
        return page;
    }
}
