using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;
using SonyVoLTE.Core.Settings;

namespace SonyVoLTE.Core.Tests;

/// <summary>메인, 사용 동의와 앱 폴더 확인(V01-01). 태그의 커밋은 지어낸 값이다.</summary>
[TestClass]
public class HomeTests
{
    private const string SafeFolder = @"C:\SonyVoLTE";
    private const string UnsafeFolder = @"D:\다운로드\Sony VoLTE";

    private readonly Dictionary<string, Func<ScriptedSession, Task>> _script = [];
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeNavigator _navigator = new();
    private string _folder = null!;
    private ScriptedEngine _engine = null!;
    private SettingsStore _settings = null!;
    private AppStart _start = null!;
    private AppUpdate? _update;

    [TestInitialize]
    public void Prepare()
    {
        _folder = Directory.CreateTempSubdirectory("sonyvolte-home-").FullName;
        _start = new AppStart(_folder);
        _start.Pretend(SafeFolder, canWrite: true);
        Answer("config set", session => session.Result(0));
        Answer("update check", session => session.Result(0, data: new { latest = "1.0-dev5", isAvailable = false }));
        Answer("patches status", session => session.Result(0, data: Fields("261020-0410", "1111111aaaa")));
        Answer("patches list", session => session.Result(0, data: new
        {
            tags = new[] { new { tag = "261111-0655", displayVersion = "261111-0655", commit = "2222222bbbb" } },
        }));
        _engine = new ScriptedEngine(session => _script[session.Command](session));
        var client = new EngineClient(_engine) { CancelLimit = TimeSpan.FromMilliseconds(100) };
        _settings = new SettingsStore(AppSettings.Load(_folder), client);
    }

    [TestCleanup]
    public async Task DeleteFolder()
    {
        await _settings.Saving;
        Directory.Delete(_folder, recursive: true);
        Assert.IsNull(_engine.Error);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Write_check_leaves_nothing_behind(bool hasData)
    {
        var data = Path.Combine(_folder, "data");
        if (hasData)
        {
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "settings.json"), "{}");
        }

        var start = new AppStart(_folder + Path.DirectorySeparatorChar);

        Assert.IsTrue(start.CanWriteFolder);
        Assert.AreEqual(_folder, start.Folder);
        Assert.AreEqual(hasData, Directory.Exists(data));
        Assert.HasCount(hasData ? 1 : 0, Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
    }

    [TestMethod]
    public void Folder_that_cannot_hold_data_is_unwritable()
    {
        File.WriteAllText(Path.Combine(_folder, "data"), "폴더 자리에 있는 파일");

        Assert.IsFalse(new AppStart(_folder).CanWriteFolder);
        Assert.IsTrue(File.Exists(Path.Combine(_folder, "data")));
    }

    [TestMethod]
    [DataRow(@"C:\Sony-VoLTE_1.0", false)]
    [DataRow(@"C:\Program Files\SonyVoLTE", true)]
    [DataRow(@"C:\SonyVoLTE(1)", true)]
    [DataRow(@"D:\다운로드", true)]
    [DataRow(@"D:\Téléchargements", true)]
    public void Only_ascii_names_are_safe(string folder, bool isUnsafe)
    {
        _start.Pretend(folder, canWrite: true);

        Assert.AreEqual(isUnsafe, _start.HasUnsafePath);
    }

    [ScreenTestMethod]
    [DataRow(null)]
    [DataRow("0")]
    public async Task Agreement_comes_first_and_is_saved_together(string? savedVersion)
    {
        // 저장하지 못해도 이번 실행은 동의한 것으로 본다.
        Answer("config set", session => session.Result(1, "save-failed"));
        _settings.Set(("agreement.version", savedVersion ?? string.Empty));
        var home = Create();
        await home.OnShownAsync();
        Assert.AreEqual(HomeScreen.S005, home.CurrentScreen);
        Assert.IsFalse(home.AgreeCommand.CanExecute(null));
        Assert.IsFalse(Called("patches"));

        home.IsAgreeChecked = true;
        home.AgreeCommand.Execute(null);
        await home.OnShownAsync();

        Assert.IsTrue(home.IsAgreed);
        Assert.AreEqual(HomeScreen.S006, home.CurrentScreen);
        Assert.IsTrue(Called("patches"));
        await _settings.Saving;
        var saved = _engine.Calls.Last(call => call[0] == "config").ToList();
        Assert.AreEqual(AppStart.AgreementVersion, saved[saved.IndexOf("agreement.version") + 1]);
        Assert.AreEqual(TimeSpan.Zero, DateTimeOffset.Parse(saved[saved.IndexOf("agreement.acceptedAt") + 1]).Offset);
        Assert.IsTrue(Create().IsAgreed);
    }

    [ScreenTestMethod]
    public async Task Language_can_change_before_agreeing()
    {
        var home = Create();
        home.IsAgreeChecked = true;

        home.SelectedLanguage = home.Languages.Single(item => item.Language == "en-US");
        await home.OnShownAsync();

        Assert.IsTrue(home.IsAgreeChecked);
        Assert.AreEqual(HomeScreen.S005, home.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow(true, SafeFolder, true, null)]
    [DataRow(true, UnsafeFolder, true, "path")]
    [DataRow(false, UnsafeFolder, true, "path")]
    [DataRow(true, UnsafeFolder, false, "unwritable")]
    [DataRow(false, UnsafeFolder, false, null)]
    public async Task Folder_problem_is_told_once(bool isAgreed, string folder, bool canWrite, string? expected)
    {
        _start.Pretend(folder, canWrite);
        SetAgreed(isAgreed);

        await Create().OnShownAsync();
        await Create().OnShownAsync();

        Assert.AreEqual(expected is null ? string.Empty : $"{expected} {folder}", string.Join('\n', _dialogs.Shown));
    }

    [ScreenTestMethod]
    public async Task Unwritable_folder_is_told_after_agreeing()
    {
        _start.Pretend(SafeFolder, canWrite: false);
        var home = Create();
        await home.OnShownAsync();
        Assert.IsEmpty(_dialogs.Shown);

        home.IsAgreeChecked = true;
        home.AgreeCommand.Execute(null);
        await home.OnShownAsync();

        Assert.AreEqual("unwritable " + SafeFolder, _dialogs.Shown.Single());
    }

    [ScreenTestMethod]
    [DataRow(true, UnsafeFolder, 1)]
    [DataRow(true, @"D:\다른 폴더", 2)]
    [DataRow(false, UnsafeFolder, 2)]
    public async Task Path_warning_is_hidden_only_for_the_dismissed_path(bool dismiss, string nextFolder, int expected)
    {
        SetAgreed(true);
        _start.Pretend(UnsafeFolder, canWrite: true);
        _dialogs.DismissesPath = dismiss;
        await Create().OnShownAsync();
        Assert.AreEqual(dismiss ? UnsafeFolder : null, _settings.Get("pathWarning.dismissedPath"));

        // 앱을 다시 실행했다.
        _start = new AppStart(_folder);
        _start.Pretend(nextFolder, canWrite: true);
        await Create().OnShownAsync();

        Assert.HasCount(expected, _dialogs.Shown);
    }

    [ScreenTestMethod]
    public async Task Leaving_stops_the_automatic_query_without_asking()
    {
        SetAgreed(true);
        _script["patches list"] = session => session.Delay(60);
        var home = Create();
        var shown = home.OnShownAsync();
        Assert.IsTrue(home.Profile.IsQuerying);
        Assert.AreEqual(EngineTaskKind.None, home.RunningKind);

        await home.NavigateCommand.ExecuteAsync(AppPage.Wizard);
        await shown;

        Assert.AreEqual(AppPage.Wizard, _navigator.Opened.Single());
        Assert.IsEmpty(_dialogs.Shown);
        Assert.IsFalse(home.Profile.IsQuerying);
        Assert.IsFalse(home.Profile.IsAutoQueryDone);
    }

    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Leaving_a_query_the_user_started_asks_first(bool confirms)
    {
        SetAgreed(true);
        var home = Create();
        await home.OnShownAsync();
        _script["patches list"] = session => session.Delay(60);
        var check = home.Profile.CheckCommand.ExecuteAsync(null);
        Assert.AreEqual(EngineTaskKind.Read, home.RunningKind);
        _dialogs.Leaving = new TaskCompletionSource<bool>();

        var leave = home.NavigateCommand.ExecuteAsync(AppPage.Settings);
        Assert.AreEqual("leave Page", _dialogs.Shown.Single());

        // 묻는 동안 카드가 비활성이 되면 대화상자가 포커스를 되돌리지 못한다.
        Assert.IsTrue(home.NavigateCommand.CanExecute(AppPage.Settings));
        await home.NavigateCommand.ExecuteAsync(AppPage.Tools);
        Assert.HasCount(1, _dialogs.Shown);
        _dialogs.Leaving.SetResult(confirms);
        await leave;

        Assert.AreEqual(!confirms, home.Profile.IsQuerying);
        CollectionAssert.AreEqual(confirms ? new[] { AppPage.Settings } : [], _navigator.Opened);
        await home.CancelRunningAsync();
        await check;
    }

    [ScreenTestMethod]
    public async Task Update_blocks_leaving_until_it_ends()
    {
        SetAgreed(true);
        _script["patches update"] = async session =>
        {
            await session.ReceiveAsync();
            session.Result(4, cancelRequested: true);
        };
        var home = Create();
        await home.OnShownAsync();
        Assert.IsTrue(home.NavigateCommand.CanExecute(AppPage.History));
        List<string?> changes = [];
        home.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        var canExecuteChanges = 0;
        home.NavigateCommand.CanExecuteChanged += (_, _) => canExecuteChanges++;

        var update = home.Profile.UpdateCommand.ExecuteAsync(null);

        Assert.AreEqual(HomeScreen.S007, home.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.Read, home.RunningKind);
        Assert.IsFalse(home.NavigateCommand.CanExecute(AppPage.History));
        CollectionAssert.IsSubsetOf(new[] { nameof(home.RunningKind), nameof(home.CurrentScreen) }, changes);
        Assert.AreNotEqual(0, canExecuteChanges);

        await home.CancelRunningAsync();
        await update;
        Assert.AreEqual(HomeScreen.S006, home.CurrentScreen);
        Assert.IsTrue(home.NavigateCommand.CanExecute(AppPage.History));

        home.Close();
        changes.Clear();
        await home.Profile.EnterAsync();
        Assert.IsEmpty(changes);
    }

    [ScreenTestMethod]
    [DataRow("network", HomeScreen.S011)]
    [DataRow("http", HomeScreen.S009)]
    [DataRow("ratelimit", HomeScreen.S009)]
    public async Task Failed_query_decides_the_screen(string reason, HomeScreen expected)
    {
        SetAgreed(true);
        Answer("patches list", session => session.Result(1, reason));
        var home = Create();

        await home.OnShownAsync();

        Assert.AreEqual(expected, home.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow("integrity", HomeScreen.S010)]
    [DataRow("network", HomeScreen.S011)]
    [DataRow("tag-moved", HomeScreen.S009)]
    [DataRow("save-failed", HomeScreen.S009)]
    public async Task Failed_update_decides_the_screen(string reason, HomeScreen expected)
    {
        SetAgreed(true);
        Answer("patches update", session => session.Result(1, reason));
        var home = Create();
        await home.OnShownAsync();

        await home.Profile.UpdateCommand.ExecuteAsync(null);

        Assert.AreEqual(expected, home.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Damaged_and_unreadable_profiles_have_their_own_screens()
    {
        SetAgreed(true);
        Answer("patches status", session => session.Result(0, data: new { integrity = "damaged" }));
        var damaged = Create();
        await damaged.OnShownAsync();
        Assert.AreEqual(HomeScreen.S010, damaged.CurrentScreen);

        Answer("patches status", session => session.Result(1, "command-failed"));
        var unreadable = Create();
        await unreadable.OnShownAsync();
        Assert.AreEqual(HomeScreen.S009, unreadable.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task New_version_is_told_once_per_start()
    {
        SetAgreed(true);
        HasNewVersion("1.0-dev6");

        await Create().OnShownAsync();
        await Create().OnShownAsync();

        Assert.AreEqual("update 1.0-dev6", _dialogs.Shown.Single());
        Assert.HasCount(1, _engine.Calls.Where(call => call[0] == "update"));
        Assert.IsEmpty(_navigator.Opened);
        Assert.IsNull(_settings.Get("updates.dismissedVersion"));
    }

    [ScreenTestMethod]
    public async Task New_version_is_not_looked_for_before_agreeing()
    {
        HasNewVersion("1.0-dev6");

        await Create().OnShownAsync();

        Assert.IsFalse(Called("update"));
        Assert.IsEmpty(_dialogs.Shown);
    }

    [ScreenTestMethod]
    public async Task Dismissed_version_is_told_again_only_when_it_changes()
    {
        SetAgreed(true);
        HasNewVersion("1.0-dev6");
        _dialogs.UpdateAnswer = new UpdateAnswer(IsAccepted: false, IsDismissed: true);
        await Create().OnShownAsync();
        Assert.AreEqual("1.0-dev6", _settings.Get("updates.dismissedVersion"));

        // 앱을 다시 실행했다.
        _update = null;
        await Create().OnShownAsync();
        Assert.HasCount(1, _dialogs.Shown);

        HasNewVersion("1.0");
        _update = null;
        await Create().OnShownAsync();
        Assert.AreEqual("update 1.0", _dialogs.Shown[^1]);
    }

    [ScreenTestMethod]
    public async Task Accepting_opens_about_and_starts_the_update()
    {
        SetAgreed(true);
        HasNewVersion("1.0-dev6");
        _dialogs.UpdateAnswer = new UpdateAnswer(IsAccepted: true, IsDismissed: false);

        await Create().OnShownAsync();

        Assert.AreEqual(AppPage.Settings, _navigator.Opened.Single());
        Assert.AreEqual(new SettingsTarget(SettingsCategory.About, StartsUpdate: true), _navigator.Parameter);
    }

    [ScreenTestMethod]
    public async Task New_version_waits_for_an_open_dialog_or_page()
    {
        SetAgreed(true);
        HasNewVersion("1.0-dev6");
        var left = Create();
        left.Close();
        await left.OnShownAsync();
        Assert.IsEmpty(_dialogs.Shown);

        _dialogs.Other = new TaskCompletionSource();
        var shown = Create().OnShownAsync();
        await Task.Delay(100);
        Assert.IsEmpty(_dialogs.Shown);
        _dialogs.Other.SetResult();
        await shown;

        Assert.HasCount(1, _dialogs.Shown);
    }

    [ScreenTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task New_version_waits_for_the_answer_to_leave(bool closes)
    {
        SetAgreed(true);
        HasNewVersion("1.0-dev6");
        var page = Create();
        _dialogs.Other = new TaskCompletionSource();
        var shown = page.OnShownAsync();
        await Task.Delay(100);

        // 닫기로 답한 뒤에는 알리지 않고, 닫지 못하면 알린다.
        page.SetClosing(closes);
        _dialogs.Other.SetResult();
        await Task.Delay(200);
        Assert.HasCount(closes ? 0 : 1, _dialogs.Shown);
        page.SetClosing(false);
        await shown;

        Assert.HasCount(1, _dialogs.Shown);
    }

    [ScreenTestMethod]
    public async Task Failed_check_is_not_told()
    {
        SetAgreed(true);
        Answer("update check", session => session.Result(1, "network"));

        await Create().OnShownAsync();

        Assert.IsEmpty(_dialogs.Shown);
    }

    private void HasNewVersion(string version) =>
        Answer("update check", session => session.Result(0, data: new { latest = version, isAvailable = true, canInstall = true }));

    private static object Fields(string tag, string commit) =>
        new { integrity = "ok", tag, displayVersion = tag, commit, updatedAt = "2026-11-10T21:55:00Z" };

    private void Answer(string command, Action<ScriptedSession> answer) => _script[command] = session =>
    {
        answer(session);
        return Task.CompletedTask;
    };

    private bool Called(string command) => _engine.Calls.Any(call => call[0] == command);

    private void SetAgreed(bool isAgreed) =>
        _settings.Set(("agreement.version", isAgreed ? AppStart.AgreementVersion : string.Empty));

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void License_links_open_the_documents(bool canOpen)
    {
        HashSet<string> files = [Path.Combine(SafeFolder, "LICENSE")];
        _navigator.CanOpenText = canOpen;
        var home = Create(files.Contains);
        Assert.IsTrue(home.HasGpl);
        Assert.IsFalse(home.HasNotices);

        home.OpenLicenseCommand.Execute("LICENSE");
        Assert.AreEqual(Path.Combine(SafeFolder, "LICENSE"), _navigator.OpenedText);
        Assert.AreEqual(!canOpen, home.HasLicenseError);

        _navigator.CanOpenText = true;
        home.OpenLicenseCommand.Execute("LICENSE");
        Assert.IsFalse(home.HasLicenseError);
    }

    private HomePageViewModel Create(Func<string, bool>? exists = null)
    {
        var strings = Shipped.Strings("ko-KR");
        var client = new EngineClient(_engine) { CancelLimit = TimeSpan.FromMilliseconds(100) };
        var home = new HomePageViewModel(strings, _settings, "1.0")
        {
            Profile = new ProfileCardViewModel(client, _settings, strings, _ => Task.FromResult<PatchTag?>(null)),
            Startup = _start,
            Update = _update ??= new AppUpdate(client, "1.0-dev5"),
            Dialogs = _dialogs,
            Navigator = _navigator,
            Desktop = _navigator,
            Exists = exists ?? (_ => false),
        };
        home.Open();
        return home;
    }

    private sealed class FakeNavigator : FakeShell
    {
        public List<AppPage> Opened { get; } = [];

        public bool CanOpenText { get; set; }

        public string? OpenedText { get; private set; }

        public object? Parameter { get; private set; }

        public override void Open(AppPage page, object? parameter = null)
        {
            Opened.Add(page);
            Parameter = parameter;
        }

        public override bool OpenText(string path)
        {
            OpenedText = path;
            return CanOpenText;
        }
    }

    private sealed class FakeDialogs : FakeShell
    {
        public List<string> Shown { get; } = [];

        public TaskCompletionSource<bool> Leaving { get; set; } = new();

        public bool DismissesPath { get; set; }

        /// <summary>다른 대화상자가 열려 있다. 끝내면 닫힌다.</summary>
        public TaskCompletionSource? Other { get; set; }

        public override bool IsOpen => Other is { Task.IsCompleted: false };

        public override Task Closed => Other?.Task ?? Task.CompletedTask;

        public UpdateAnswer UpdateAnswer { get; set; } = new(IsAccepted: false, IsDismissed: false);

        public override Task<UpdateAnswer> ShowUpdateAsync(AppUpdate update)
        {
            Shown.Add($"update {update.Latest}");
            return Task.FromResult(UpdateAnswer);
        }

        public override async Task<bool> ConfirmLeaveAsync(IPageTask page, LeaveTarget target, string? stepKey = null)
        {
            if (page.RunningKind == EngineTaskKind.None)
            {
                return true;
            }

            Shown.Add($"leave {target}");
            return await Leaving.Task;
        }

        public override Task<bool> ShowPathWarningAsync(string path)
        {
            Shown.Add($"path {path}");
            return Task.FromResult(DismissesPath);
        }

        public override Task ShowUnwritableFolderAsync(string path)
        {
            Shown.Add($"unwritable {path}");
            return Task.CompletedTask;
        }
    }
}
