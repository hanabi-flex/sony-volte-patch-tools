using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Settings;

namespace SonyVoLTE.Core.Tests;

/// <summary>설정의 정보와 프로그램 업데이트(V07-01 '정보').</summary>
[TestClass]
public class AppUpdateTests
{
    private readonly PageFixture _app = new();
    private bool _isAvailable = true;
    private bool _canInstall = true;
    private AppUpdate? _restarted;
    private TimeSpan _answerLimit = TimeSpan.FromSeconds(30);

    [TestInitialize]
    public void Prepare()
    {
        _app.Answer("version", session => session.Result(0, data: new { cli = "1.0-dev5", compatible = true }));
        _app.Answer("config show", session => session.Result(0, data: new { locks = Array.Empty<object>() }));
        _app.Answer("patches status", session => session.Result(0, data: new { integrity = "none" }));
        _app.Answer("update check", session => session.Result(0, data: new
        {
            latest = _isAvailable ? "1.0-dev6" : "1.0-dev5",
            isAvailable = _isAvailable,
            url = "https://github.com/hanabi-flex/sony-volte-patch-tools/releases/tag/1.0-dev6",
            bytes = 1048576,
            canInstall = _canInstall,
        }));
        _app.Answer("update install", session =>
        {
            session.StepStart("download", "read", "common.step.update.download", new { version = "1.0-dev6" });
            session.Progress("download", 0.5);
            session.StepStart("prepare", "read", "common.step.update.prepare");
            session.Result(0, data: new { isReplacing = true });
        });
    }

    [TestCleanup]
    public void CleanUp() => _app.Dispose();

    [ScreenTestMethod]
    public async Task Opening_about_checks_once()
    {
        _isAvailable = false;
        var page = Create();
        await page.EnterAsync();
        Assert.IsEmpty(_app.CallsOf("update"));

        Open(page, SettingsCategory.About);
        await PageFixture.WaitForAsync(() => page.UpdateKind == StatusLineKind.Done);
        Open(page, SettingsCategory.Cli);
        Open(page, SettingsCategory.About);

        Assert.AreEqual(SettingsScreen.S005, page.CurrentScreen);
        Assert.AreEqual("최신 버전을 사용하고 있습니다.", page.UpdateText);
        Assert.AreEqual("V1.0-dev5", page.AppVersionText);
        Assert.HasCount(1, _app.CallsOf("update check"));
        Assert.IsTrue(page.ShowsCheck);
        Assert.IsFalse(page.ShowsInstall);
        Assert.IsNull(page.ReleaseAddress);

        await page.CheckUpdateCommand.ExecuteAsync(null);
        Assert.HasCount(2, _app.CallsOf("update check"));
    }

    [ScreenTestMethod]
    public async Task Repository_link_follows_the_setting()
    {
        var page = Create();
        Assert.IsNull(page.AppRepositoryAddress);

        _app.Answer("config set", session => session.Result(0));
        _app.Context.Settings.Set(("app.repository", "someone/fork"));
        await _app.Context.Settings.Saving;

        Assert.AreEqual("https://github.com/someone/fork", page.AppRepositoryAddress!.AbsoluteUri);
    }

    [ScreenTestMethod]
    public async Task Installing_closes_the_app()
    {
        var page = await OpenAboutAsync();
        Assert.AreEqual(SettingsScreen.S006, page.CurrentScreen);
        StringAssert.Contains(page.UpdateText, "1.0-dev6");
        Assert.IsTrue(page.ShowsInstall);
        var release = _app.Hold("update install");

        var installing = page.InstallUpdateCommand.ExecuteAsync(null);
        await PageFixture.WaitForAsync(() => page.RunningKind == EngineTaskKind.Read);
        Assert.AreEqual(SettingsScreen.S007, page.CurrentScreen);
        Assert.IsFalse(page.CanOpenCategory);
        Assert.IsFalse(page.Tools[0].BrowseCommand.CanExecute(null));
        release.SetResult();
        await installing;

        Assert.AreEqual(1, _app.CloseCount);
        Assert.AreEqual(0.5, page.UpdateProgress);
        Assert.AreEqual("프로그램을 다시 시작하는 중...", page.UpdateText);
        Assert.IsFalse(page.MainCommand.CanExecute(null));
        Assert.AreEqual("update install --events --yes --restart", _app.CallsOf("update install").Single());
    }

    [ScreenTestMethod]
    public async Task App_that_stays_open_tells_why()
    {
        _app.CanClose = false;
        var page = await OpenAboutAsync();

        await page.InstallUpdateCommand.ExecuteAsync(null);

        Assert.AreEqual(SettingsScreen.S008, page.CurrentScreen);
        Assert.AreEqual(_app.Strings.Get("settings.about.error.inuse"), page.UpdateText);
        Assert.IsTrue(page.InstallUpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Cancelling_goes_back_to_the_start()
    {
        var page = await OpenAboutAsync();
        _app.Hold("update install");
        var installing = page.InstallUpdateCommand.ExecuteAsync(null);
        await PageFixture.WaitForAsync(() => page.CancelUpdateCommand.CanExecute(null) && _app.CallsOf("update install").Count > 0);

        await page.CancelUpdateCommand.ExecuteAsync(null);
        await installing;

        Assert.AreEqual("업데이트를 취소했습니다.", page.UpdateText);
        Assert.IsTrue(page.ShowsInstall && page.CanOpenCategory);
        Assert.AreEqual(0, _app.CloseCount);
    }

    [ScreenTestMethod]
    [DataRow("network", "settings.about.error.download")]
    [DataRow("ratelimit", "common.profile.error.ratelimit")]
    [DataRow("integrity", "settings.about.error.integrity")]
    [DataRow("save-failed", "settings.about.error.save")]
    [DataRow("locked", "settings.about.error.locked")]
    [DataRow("command-failed", "settings.about.error.unknown")]
    public async Task Failed_install_keeps_the_app_open(string reason, string key)
    {
        _app.Answer("update install", session => session.Result(1, reason));
        var page = await OpenAboutAsync();

        await page.InstallUpdateCommand.ExecuteAsync(null);

        Assert.AreEqual(_app.Strings.Get(key), page.UpdateText);
        Assert.AreEqual(SettingsScreen.S008, page.CurrentScreen);
        Assert.AreEqual(0, _app.CloseCount);
        Assert.IsTrue(page.InstallUpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow("network", "settings.about.error.check")]
    [DataRow("ratelimit", "common.profile.error.ratelimit")]
    public async Task Failed_check_can_be_repeated(string reason, string key)
    {
        _app.Answer("update check", session => session.Result(1, reason));
        var page = await OpenAboutAsync();

        Assert.AreEqual(_app.Strings.Get(key), page.UpdateText);
        Assert.AreEqual(SettingsScreen.S008, page.CurrentScreen);
        Assert.IsTrue(page.CheckUpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Folder_that_cannot_be_updated_shows_the_release_page()
    {
        _canInstall = false;
        var page = Create();
        await page.EnterAsync(new SettingsTarget(SettingsCategory.About, StartsUpdate: true));
        await PageFixture.WaitForAsync(() => page.HasUpdate);

        Assert.AreEqual(_app.Strings.Get("settings.about.manual"), page.UpdateNote);
        Assert.IsTrue(page.ShowsCheck && !page.ShowsInstall);
        Assert.IsNotNull(page.ReleaseAddress);
        Assert.IsEmpty(_app.CallsOf("update install"));
    }

    [ScreenTestMethod]
    public async Task Notice_starts_the_update()
    {
        await _app.Context.Update.CheckAsync();

        await Create().EnterAsync(new SettingsTarget(SettingsCategory.About, StartsUpdate: true));

        Assert.AreEqual(1, _app.CloseCount);
        Assert.HasCount(1, _app.CallsOf("update check"));
    }

    [ScreenTestMethod]
    public async Task Another_process_blocks_the_update()
    {
        _app.Answer("config show", session => session.Result(0, data: new { locks = new[] { new { target = "device" } } }));
        var page = await OpenAboutAsync();

        Assert.IsTrue(page.IsEngineLocked);
        Assert.IsFalse(page.InstallUpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow("done", false, "V1.0-dev5")]
    [DataRow("failed", true, "settings.about.error.apply")]
    [DataRow("inuse", true, "settings.about.error.inuse")]
    [DataRow("incomplete", true, "settings.about.error.incomplete")]
    public async Task Restarted_app_shows_the_result(string argument, bool isAvailable, string expected)
    {
        _isAvailable = isAvailable;
        var page = Create(AppUpdate.ReadRestart(["SonyVoLTE.exe", "--update=" + argument]));

        await page.EnterAsync(new SettingsTarget(SettingsCategory.About));
        await PageFixture.WaitForAsync(() => page.UpdateKind != StatusLineKind.Running);

        StringAssert.Contains(page.UpdateText, isAvailable ? _app.Strings.Get(expected) : expected);
        await page.CheckUpdateCommand.ExecuteAsync(null);
        Assert.AreNotEqual(expected, page.UpdateText);
    }

    [ScreenTestMethod]
    public async Task Finished_update_is_shown_even_if_the_check_fails()
    {
        _app.Answer("update check", session => session.Result(1, "network"));
        var page = Create(UpdateRestart.Done);

        await page.EnterAsync(new SettingsTarget(SettingsCategory.About));
        await PageFixture.WaitForAsync(() => page.UpdateKind != StatusLineKind.Running);

        StringAssert.Contains(page.UpdateText, "V1.0-dev5");
        Assert.AreEqual(SettingsScreen.S005, page.CurrentScreen);
        await page.CheckUpdateCommand.ExecuteAsync(null);
        Assert.AreEqual(_app.Strings.Get("settings.about.error.check"), page.UpdateText);
    }

    [ScreenTestMethod]
    public async Task Result_does_not_come_back_after_a_new_check()
    {
        var page = Create(UpdateRestart.Failed);
        await page.EnterAsync(new SettingsTarget(SettingsCategory.About));
        await PageFixture.WaitForAsync(() => page.InstallUpdateCommand.CanExecute(null));
        _app.Answer("update install", session => session.Result(4, cancelRequested: true));
        await page.InstallUpdateCommand.ExecuteAsync(null);
        page.Close();

        page = Create(_restarted!);
        await page.EnterAsync(new SettingsTarget(SettingsCategory.About));

        Assert.AreEqual(SettingsScreen.S006, page.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Update_that_gets_ready_while_asking_to_leave_follows_the_answer(bool leaves)
    {
        var plan = Path.Combine(_app.Folder, "data", "update", "apply.json");
        Directory.CreateDirectory(Path.GetDirectoryName(plan)!);
        File.WriteAllText(plan, "{}");
        var page = await OpenAboutAsync();
        var release = _app.Hold("update install");
        var installing = page.InstallUpdateCommand.ExecuteAsync(null);
        await PageFixture.WaitForAsync(() => page.RunningKind == EngineTaskKind.Read && _app.CallsOf("update install").Count > 0);
        var answer = new TaskCompletionSource<bool>();
        _app.Confirm = () => answer.Task;
        var leaving = page.MainCommand.ExecuteAsync(null);
        release.SetResult();
        await Task.Delay(200);
        Assert.AreEqual(0, _app.CloseCount);

        answer.SetResult(leaves);
        await Task.WhenAll(leaving, installing);

        Assert.AreEqual(leaves ? 0 : 1, _app.CloseCount);
        Assert.HasCount(leaves ? 1 : 0, _app.Opened);
        Assert.AreEqual(!leaves, File.Exists(plan));
    }

    [ScreenTestMethod]
    public async Task App_stays_open_when_the_answer_comes_too_late()
    {
        // 기다리던 엔진이 이미 끝났으면 닫은 앱을 다시 열어 주지 않는다.
        _answerLimit = TimeSpan.FromMilliseconds(50);
        var page = await OpenAboutAsync();
        var release = _app.Hold("update install");
        var installing = page.InstallUpdateCommand.ExecuteAsync(null);
        await PageFixture.WaitForAsync(() => page.RunningKind == EngineTaskKind.Read && _app.CallsOf("update install").Count > 0);
        var answer = new TaskCompletionSource<bool>();
        _app.Confirm = () => answer.Task;
        var leaving = page.MainCommand.ExecuteAsync(null);
        release.SetResult();
        await Task.Delay(300);

        answer.SetResult(false);
        await Task.WhenAll(leaving, installing);

        Assert.AreEqual(0, _app.CloseCount);
        Assert.AreEqual(_app.Strings.Get("settings.about.error.unknown"), page.UpdateText);
    }

    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Unfinished_replacement_is_kept_when_it_cannot_go_on(bool isCancelled)
    {
        var update = Path.Combine(_app.Folder, "data", "update");
        Directory.CreateDirectory(Path.Combine(update, "old"));
        File.WriteAllText(Path.Combine(update, "apply.json"), "{}");
        _app.CanClose = false;
        var page = await OpenAboutAsync();
        var release = _app.Hold("update install");
        var installing = page.InstallUpdateCommand.ExecuteAsync(null);
        await PageFixture.WaitForAsync(() => _app.CallsOf("update install").Count > 0);

        if (isCancelled)
        {
            page.CancelUpdateCommand.Execute(null);
        }

        release.SetResult();
        await installing;

        Assert.AreEqual(_app.Strings.Get("settings.about.error.incomplete"), page.UpdateText);
        Assert.IsTrue(File.Exists(Path.Combine(update, "apply.json")));
    }

    [ScreenTestMethod]
    public async Task Update_waits_for_a_path_check()
    {
        _app.Answer("config set", session => session.Result(0));
        var page = await OpenAboutAsync();
        var release = _app.Hold("config set");

        _app.Picked = @"D:\adb.exe";
        var checking = page.Tools[0].BrowseCommand.ExecuteAsync(null);
        Assert.IsFalse(page.InstallUpdateCommand.CanExecute(null));
        release.SetResult();
        await checking;

        Assert.IsTrue(page.InstallUpdateCommand.CanExecute(null));
    }

    [TestMethod]
    public void Only_an_unfinished_update_is_resumed()
    {
        var update = Path.Combine(_app.Folder, "data", "update");
        Assert.IsFalse(AppUpdate.Resume(_app.Folder, ["SonyVoLTE.exe"]));

        // 이어서 할 엔진이 없으면 앱을 평소처럼 연다.
        Directory.CreateDirectory(update);
        File.WriteAllText(Path.Combine(update, "apply.json"), "{}");
        Assert.IsFalse(AppUpdate.Resume(_app.Folder, ["SonyVoLTE.exe"]));
        Assert.IsFalse(AppUpdate.Resume(_app.Folder, ["SonyVoLTE.exe", "--update=none"]));
        Assert.IsNull(AppUpdate.ReadRestart(["SonyVoLTE.exe", "--update=none"]));
        Assert.IsNull(AppUpdate.ReadRestart(["SonyVoLTE.exe"]));
    }

    [TestMethod]
    public async Task Finished_update_is_deleted_at_the_next_start()
    {
        var update = Path.Combine(_app.Folder, "data", "update");
        Directory.CreateDirectory(Path.Combine(update, "runner", "runtime"));
        File.WriteAllText(Path.Combine(update, "apply.json"), "{}");
        await WorkFolder.DeleteLeftovers(Path.Combine(_app.Folder, "data"), () => false);
        Assert.IsTrue(Directory.Exists(update));

        File.Delete(Path.Combine(update, "apply.json"));
        await WorkFolder.DeleteLeftovers(Path.Combine(_app.Folder, "data"), () => false);
        Assert.IsFalse(Directory.Exists(update));
    }

    private static void Open(SettingsPageViewModel page, SettingsCategory category) =>
        page.OpenCategoryCommand.Execute(page.Categories.First(item => item.Category == category));

    private SettingsPageViewModel Create(UpdateRestart? restart = null) => Create(
        _restarted = restart is null ? _app.Context.Update : new AppUpdate(_app.Context.Engine, "1.0-dev5") { Restart = restart });

    private SettingsPageViewModel Create(AppUpdate update)
    {
        var context = _app.Context with { Update = update };
        return new(context, _app.Folder, _ => true, new SystemVersions("1.0-dev5", "2.7.2", "Windows 11"))
        {
            AnswerLimit = _answerLimit,
        };
    }

    private async Task<SettingsPageViewModel> OpenAboutAsync()
    {
        var page = Create();
        await page.EnterAsync();
        Open(page, SettingsCategory.About);
        await PageFixture.WaitForAsync(() => page.UpdateKind != StatusLineKind.Running);
        return page;
    }
}
