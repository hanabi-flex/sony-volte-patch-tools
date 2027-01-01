using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Settings;

/// <summary>도구 경로, 캐시와 저장 위치, 버전 정보, CLI와 스킬 안내, 정보(V07-01). 바꾼 값은 엔진이 검사한 뒤 바로 저장한다.</summary>
public sealed partial class SettingsPageViewModel : EngineTaskViewModel
{
    private static readonly TimeSpan QueryLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan VersionLimit = TimeSpan.FromSeconds(10);

    private readonly string _folder;
    private readonly Func<string, bool> _exists;
    private readonly SystemVersions _system;

    // 여러 줄을 한꺼번에 검사하지 않는다. 엔진 명령을 차례로 부르고 멈출 때는 함께 멈춘다.
    private readonly Queue<(ToolRowViewModel Row, string Path)> _pathChecks = [];
    private Task _pathChecking = Task.CompletedTask;

    private QueryState _versionQuery;
    private QueryState _profileQuery;
    private JsonElement _version;
    private CacheState _cache;
    private int _lockQuery;
    private int _copy;

    /// <param name="folder">앱 폴더.</param>
    /// <param name="exists">폴더나 파일이 있는지 본다.</param>
    public SettingsPageViewModel(WizardContext context, string folder, Func<string, bool> exists, SystemVersions system)
        : base(context)
    {
        _folder = Path.TrimEndingDirectorySeparator(folder);
        _exists = exists;
        _system = system;
        Tools = [.. new[] { "adb", "efstools", "newflasher", "magisk" }.Select(id => new ToolRowViewModel(this, Strings, id))];
        UpdateLists();
    }

    private enum QueryState
    {
        Running,
        Done,
        Failed,
    }

    private enum CopyTarget
    {
        None,
        Info,
        Path,
        Examples,
    }

    /// <summary>복사했다는 문구를 보이는 시간.</summary>
    public TimeSpan CopiedTime { get; init; } = TimeSpan.FromSeconds(3);

    public SettingsScreen CurrentScreen => SelectedCategory switch
    {
        SettingsCategory.Cli => SettingsScreen.S002,
        SettingsCategory.Skill => SettingsScreen.S004,
        SettingsCategory.About => AboutScreen,
        _ => SettingsScreen.S001,
    };

    public IReadOnlyList<SettingsCategoryItem> Categories { get; private set; } = [];

    public SettingsCategory SelectedCategory { get; private set; }

    public SettingsCategoryItem SelectedItem => Categories.First(item => item.Category == SelectedCategory);

    public bool IsTools => SelectedCategory == SettingsCategory.Tools;

    public bool IsStorage => SelectedCategory == SettingsCategory.Storage;

    public bool IsVersion => SelectedCategory == SettingsCategory.Version;

    public bool IsCli => SelectedCategory == SettingsCategory.Cli;

    public bool IsSkill => SelectedCategory == SettingsCategory.Skill;

    /// <summary>들어올 때의 자동 조회 중이다. 묻지 않고 취소할 수 있다.</summary>
    public bool IsQuerying => _versionQuery == QueryState.Running || _profileQuery == QueryState.Running;

    public bool IsCheckingPath => !_pathChecking.IsCompleted;

    [ObservableProperty]
    public partial bool IsClearing { get; private set; }

    /// <summary>다른 프로세스(CLI)가 엔진을 쓰고 있다.</summary>
    [ObservableProperty]
    public partial bool IsEngineLocked { get; private set; }

    public IReadOnlyList<ToolRowViewModel> Tools { get; }

    public string CachePath => InFolder(@"data\cache\patches");

    public int CacheCommitCount { get; private set; }

    public long CacheSize { get; private set; }

    /// <summary>사용 중인 프로필. 태그나 커밋을 모르면 null.</summary>
    public PatchTag? CurrentProfile { get; private set; }

    public SettingsValue CacheSummary => Value(_profileQuery, () => Normal(
        _cache == CacheState.None ? Strings.Get("settings.storage.cache.empty") : Strings.Format(
            "settings.storage.cache.summary",
            new Dictionary<string, object> { ["count"] = CacheCommitCount, ["size"] = Strings.Size(CacheSize) })));

    public string CacheCurrentText => CurrentProfile is { } profile && _profileQuery == QueryState.Done
        ? Strings.Format(
            "settings.storage.cache.current",
            new Dictionary<string, object> { ["tag"] = profile.Tag, ["commit"] = profile.ShortCommit })
        : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CacheResultText), nameof(CacheResultKind))]
    public partial CacheResult? CacheResult { get; private set; }

    public string CacheResultText => CacheResult switch
    {
        Settings.CacheResult.Cleared => Strings.Get("settings.storage.cleared"),
        Settings.CacheResult.Failed => Strings.Get("settings.storage.clear.failed"),
        _ => string.Empty,
    };

    public StatusLineKind CacheResultKind =>
        CacheResult == Settings.CacheResult.Failed ? StatusLineKind.Failed : StatusLineKind.Done;

    public IReadOnlyList<FolderItem> Folders { get; private set; } = [];

    public IReadOnlyList<VersionItem> Versions { get; private set; } = [];

    public string? CliPath => _version.Text("cliPath");

    public string? CliVersion => _version.Text("cli");

    public bool IsCliCompatible => _version.ValueKind == JsonValueKind.Object
        && _version.TryGetProperty("compatible", out var compatible)
        && compatible.ValueKind == JsonValueKind.True;

    public string? SkillPath => _version.Text("skillPath");

    public SettingsValue CliPathValue => Value(
        _versionQuery, () => CliPath is { } path ? Normal(path) : Error("settings.cli.missing"));

    public SettingsValue CliVersionValue => Value(_versionQuery, () => new SettingsValue(
        IsCliCompatible ? SettingsValueKind.Normal : SettingsValueKind.Caution,
        Strings.Format(IsCliCompatible ? "settings.cli.compatible" : "settings.cli.incompatible", "version", CliVersion ?? string.Empty)));

    public SettingsValue SkillPathValue => Value(
        _versionQuery, () => SkillPath is { } path ? Normal(path) : Error("settings.skill.missing"));

    public IReadOnlyList<string> SkillSteps =>
        [Strings.Get("settings.skill.step1"), Strings.Get("settings.skill.step2"), Strings.Get("settings.skill.step3")];

    public string CliExamples =>
        $"""
        sonyvolte devices list --json
        sonyvolte patches status --json
        sonyvolte plan efs upload --serial <{Strings.Get("settings.cli.examples.serial")}> --sim 1 --carrier SKT --commit <{Strings.Get("settings.cli.examples.commit")}>
        """;

    public string LicensePath => InFolder("THIRD-PARTY-NOTICES.txt");

    /// <summary>라이선스 문서는 배포할 때 넣는다. 없으면 링크를 숨긴다.</summary>
    public bool HasLicense => _exists(LicensePath);

    /// <summary>라이선스 문서를 열지 못했다.</summary>
    [ObservableProperty]
    public partial bool HasLicenseError { get; private set; }

    public bool IsInfoCopied => Copied == CopyTarget.Info;

    public bool IsPathCopied => Copied == CopyTarget.Path;

    public bool AreExamplesCopied => Copied == CopyTarget.Examples;

    /// <summary>실행 중인 작업이 쓰는 도구와 캐시는 바꾸지 않는다.</summary>
    internal bool CanChangeTools => !IsEngineLocked && !IsLeaving && _phase == UpdatePhase.None;

    public bool CanOpenCategory => !IsChanging;

    /// <summary>복사했다는 문구를 보이는 곳.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInfoCopied), nameof(IsPathCopied), nameof(AreExamplesCopied))]
    private partial CopyTarget Copied { get; set; }

    private bool CanLeave => !IsClearing && !IsLeaving && _phase != UpdatePhase.Restart;

    private bool CanClearCache =>
        _profileQuery == QueryState.Done && _cache != CacheState.None && !IsEngineLocked && !IsChanging && !IsLeaving;

    private bool CanOpenCache => !IsClearing && _exists(CachePath);

    private bool CanCopyInfo => _versionQuery != QueryState.Running;

    private bool CanCopyCliPath => CliPath is not null;

    private bool CanOpenSkillFolder => SkillPath is not null;

    /// <summary>페이지에 들어왔다. 조회를 스스로 시작한다.</summary>
    /// <param name="target">먼저 열 분류.</param>
    public async Task EnterAsync(SettingsTarget? target = null)
    {
        Context.Desktop.Returned += OnReturned;
        Update.Changed += OnUpdateChanged;
        ShowRestart();
        if (target is not null)
        {
            SelectedCategory = target.Category;
            Refresh();
            CheckUpdateIfNeeded();
        }

        var reading = RunInBackgroundAsync(cancellation => Task.WhenAll(ReadToolsAsync(cancellation), ReadProfileAsync(cancellation)));
        if (target is { StartsUpdate: true })
        {
            await (Update.IsChecked ? Task.CompletedTask : Update.CheckAsync());
            if (InstallUpdateCommand.CanExecute(null))
            {
                await InstallUpdateCommand.ExecuteAsync(null);
            }
        }

        await reading;
    }

    /// <summary>페이지를 떠났다.</summary>
    public void Close()
    {
        Context.Desktop.Returned -= OnReturned;
        Update.Changed -= OnUpdateChanged;
        Detach();
    }

    internal async Task BrowseAsync(ToolRowViewModel row)
    {
        if (await Context.Desktop.PickFileAsync(row.Extension) is { } path)
        {
            await CheckPathAsync(row, path);
        }
    }

    /// <summary>파일을 검사하고 저장한다. 다른 줄을 검사하고 있으면 그 뒤에 이어서 한다.</summary>
    /// <param name="path">비어 있으면 기본값으로 되돌린다.</param>
    internal async Task CheckPathAsync(ToolRowViewModel row, string path)
    {
        // 파일을 고르는 동안 잠기거나 페이지를 떠났을 수 있다.
        if (!CanChangeTools || row.Status == ToolStatus.Checking)
        {
            return;
        }

        row.Begin();
        _pathChecks.Enqueue((row, path));
        if (_pathChecks.Count == 1 && !IsCheckingPath)
        {
            _pathChecking = RunWorkAsync(CheckPathsAsync);
            Refresh();
        }

        await _pathChecking;
        Refresh();
    }

    internal string Shorten(string path) =>
        path.StartsWith(_folder + '\\', StringComparison.OrdinalIgnoreCase) ? path[(_folder.Length + 1)..] : path;

    /// <summary>하단에는 <c>메인</c>만 있다.</summary>
    protected override void ShowBar() => Refresh();

    protected override void OnTaskChanged() => Refresh();

    private static SettingsValue Normal(string text) => new(SettingsValueKind.Normal, text);

    private SettingsValue Error(string key) => new(SettingsValueKind.Error, Strings.Get(key));

    private SettingsValue Value(QueryState query, Func<SettingsValue> value) => query switch
    {
        QueryState.Running => new SettingsValue(SettingsValueKind.Checking, Strings.Get("common.status.checking")),
        QueryState.Failed => Error("settings.error.query"),
        _ => value(),
    };

    private VersionItem RepositoryItem()
    {
        var repository = Context.Settings.Get("patches.repository") ?? string.Empty;
        Uri.TryCreate("https://github.com/" + repository, UriKind.Absolute, out var address);
        return new VersionItem(Strings.Get("common.profile.repo"), Normal(repository), repository.Length > 0 ? address : null);
    }

    private string InFolder(string path) => Path.Combine(_folder, path);

    [RelayCommand(CanExecute = nameof(CanOpenCategory))]
    private void OpenCategory(SettingsCategoryItem item)
    {
        SelectedCategory = item.Category;
        CacheResult = null;
        HasLicenseError = false;
        Refresh();
        CheckUpdateIfNeeded();
    }

    [RelayCommand(CanExecute = nameof(CanLeave), AllowConcurrentExecutions = true)]
    private Task MainAsync() => LeaveAsync(LeaveTarget.Home, AppPage.Home);

    [RelayCommand(CanExecute = nameof(CanLeave), AllowConcurrentExecutions = true)]
    private Task OpenDepsAsync() => LeaveAsync(LeaveTarget.Page, AppPage.Dependencies);

    private async Task LeaveAsync(LeaveTarget target, AppPage page)
    {
        if (!await Context.Dialogs.ConfirmLeaveAsync(this, target) || IsLeaving)
        {
            return;
        }

        IsLeaving = true;
        await CancelRunningAsync();
        Context.Navigator.Open(page);
    }

    // 대화상자가 떠 있는 동안 버튼이 비활성이면 닫은 뒤 포커스가 돌아오지 못한다.
    [RelayCommand(CanExecute = nameof(CanClearCache), AllowConcurrentExecutions = true)]
    private async Task ClearCacheAsync()
    {
        if (!await Context.Dialogs.ConfirmClearCacheAsync(CacheCommitCount, CacheSize) || !CanClearCache)
        {
            return;
        }

        CacheResult = null;
        IsClearing = true;
        Refresh();

        // 다른 분류에서 시작한 경로 검사가 남아 있으면 끝난 뒤에 지운다.
        await _pathChecking;
        EngineResult? result = null;
        await RunWorkAsync(async cancellation => result = await RunCommandAsync(
            EngineCommand.Query("patches cache clear", "--yes") with { Kind = EngineTaskKind.Write }, cancellation));
        IsClearing = false;
        if (result is { IsDone: true })
        {
            CacheResult = Settings.CacheResult.Cleared;
            _cache = CacheState.None;
            (CacheCommitCount, CacheSize, CurrentProfile) = (0, 0, null);
        }
        else if (result is { Reason: "locked" })
        {
            IsEngineLocked = true;
        }
        else if (result is not null)
        {
            CacheResult = Settings.CacheResult.Failed;
        }

        Refresh();
        if (result is { IsDone: false, Reason: not "locked" })
        {
            // 일부만 지워졌을 수 있다.
            await RunInBackgroundAsync(ReadProfileAsync);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenCache))]
    private void OpenCache() => _ = Context.Desktop.OpenFolderAsync(CachePath);

    [RelayCommand(CanExecute = nameof(CanOpenSkillFolder))]
    private void OpenSkillFolder() => _ = Context.Desktop.OpenFolderAsync(SkillPath!);

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private void OpenFolder(FolderItem? item) =>
        _ = item!.IsFile ? Context.Desktop.ShowFileAsync(item.Path) : Context.Desktop.OpenFolderAsync(item.Path);

    private static bool CanOpenFolder(FolderItem? item) => item is { Exists: true };

    [RelayCommand]
    private void OpenLicense()
    {
        HasLicenseError = !Context.Desktop.OpenText(LicensePath);
        if (HasLicenseError)
        {
            // 같은 자리에 보인다.
            Copied = CopyTarget.None;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCopyInfo))]
    private void CopyInfo()
    {
        if (Context.Desktop.CopyText(string.Join("\r\n", Versions.Select(item => $"{item.Name}: {item.Value.Text}"))))
        {
            HasLicenseError = false;
            _ = ShowCopiedAsync(CopyTarget.Info);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCopyCliPath))]
    private void CopyCliPath()
    {
        if (Context.Desktop.CopyText(CliPath!))
        {
            _ = ShowCopiedAsync(CopyTarget.Path);
        }
    }

    [RelayCommand]
    private void CopyExamples()
    {
        if (Context.Desktop.CopyText(CliExamples.ReplaceLineEndings("\r\n")))
        {
            _ = ShowCopiedAsync(CopyTarget.Examples);
        }
    }

    private async Task ShowCopiedAsync(CopyTarget target)
    {
        var copy = ++_copy;
        Copied = target;
        await Task.Delay(CopiedTime);
        if (copy == _copy)
        {
            Copied = CopyTarget.None;
        }
    }

    private async void OnReturned(object? sender, EventArgs e)
    {
        if (IsLeaving)
        {
            return;
        }

        // 탐색기에서 폴더를 지웠을 수 있다.
        Refresh();
        if (!IsChanging)
        {
            await RunInBackgroundAsync(ReadLocksAsync);
        }
    }

    /// <summary>제한 시간을 넘기면 취소 결과다.</summary>
    private async Task<EngineResult> QueryAsync(string command, TimeSpan time, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(time);
        return await Context.Engine.QueryAsync(EngineCommand.Query(command), limit.Token);
    }

    private async Task ReadToolsAsync(CancellationToken cancellation)
    {
        // ADB가 없을 때의 문구는 기본 위치인지에 따라 다르므로 둘 다 받은 뒤에 줄을 바꾼다.
        var version = QueryAsync("version", VersionLimit, cancellation);
        var config = await ReadLocksAsync(cancellation);
        var result = await version;
        if (cancellation.IsCancellationRequested)
        {
            return;
        }

        ApplyVersion(result);
        foreach (var row in Tools)
        {
            ApplyTool(row, IsCustom(config, row.Key) ?? false);
        }

        Refresh();
    }

    /// <summary>다른 프로세스의 잠금만 다시 정한다. 확인하지 못하면 그대로 둔다.</summary>
    private async Task<EngineResult> ReadLocksAsync(CancellationToken cancellation)
    {
        var query = ++_lockQuery;
        var config = await QueryAsync("config show", QueryLimit, cancellation);

        // 캐시를 비우거나 업데이트하는 동안 읽은 것은 이 앱의 잠금이다.
        if (config.IsDone && query == _lockQuery && !IsChanging && !cancellation.IsCancellationRequested
            && config.DataValue("locks") is { ValueKind: JsonValueKind.Array } locks)
        {
            IsEngineLocked = locks.GetArrayLength() > 0;
            Refresh();
        }

        return config;
    }

    private async Task ReadProfileAsync(CancellationToken cancellation)
    {
        var result = await QueryAsync("patches status", QueryLimit, cancellation);
        if (cancellation.IsCancellationRequested)
        {
            return;
        }

        var data = result.IsDone ? result.Data : default;
        _cache = data.Text("integrity") switch
        {
            "none" => CacheState.None,
            "ok" => CacheState.Valid,
            "damaged" => CacheState.Damaged,
            _ => CacheState.Unknown,
        };
        _profileQuery = _cache == CacheState.Unknown ? QueryState.Failed : QueryState.Done;
        CacheCommitCount = (int)Number(result, "cacheCommits");
        CacheSize = Number(result, "cacheBytes");
        CurrentProfile = data.Text("tag") is { } tag && data.Text("commit") is { } commit
            ? new PatchTag(tag, data.Text("displayVersion") ?? tag, commit)
            : null;
        Refresh();
    }

    private static long Number(EngineResult result, string name) =>
        result.DataValue(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) ? number : 0;

    /// <summary>읽지 못했으면 null.</summary>
    private static bool? IsCustom(EngineResult config, string key)
    {
        if (config.DataValue("values") is not { ValueKind: JsonValueKind.Array } values)
        {
            return null;
        }

        var value = values.EnumerateArray().FirstOrDefault(value => value.Text("key") == key);
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty("isDefault", out var isDefault)
            ? isDefault.ValueKind == JsonValueKind.False
            : null;
    }

    private void ApplyVersion(EngineResult result)
    {
        _version = result.IsDone ? result.Data : default;
        _versionQuery = _version.Text("cli") is null ? QueryState.Failed : QueryState.Done;
    }

    /// <summary>방금 읽은 <c>version</c>으로 그 줄을 바꾼다.</summary>
    private void ApplyTool(ToolRowViewModel row, bool isCustom)
    {
        var tool = _version.ValueKind == JsonValueKind.Object
            && _version.TryGetProperty("tools", out var tools)
            && tools.ValueKind == JsonValueKind.Array
            ? tools.EnumerateArray().FirstOrDefault(tool => tool.Text("id") == row.Id)
            : default;
        row.Set(tool.Text("path"), tool.Text("version"), isCustom, tool.Text("state") switch
        {
            "ok" => ToolStatus.Ok,
            "none" => ToolStatus.NotSelected,
            "missing" when row.Id == "adb" && !isCustom => ToolStatus.NotInstalled,
            "missing" => ToolStatus.Missing,
            "invalid" when tool.Text("reason") == "fastboot-missing" => ToolStatus.NoFastboot,
            "invalid" when tool.Text("reason") == "timeout" => ToolStatus.QueryFailed,
            "invalid" => ToolStatus.Invalid,
            _ => ToolStatus.QueryFailed,
        });
    }

    private async Task CheckPathsAsync(CancellationToken cancellation)
    {
        while (_pathChecks.TryDequeue(out var next))
        {
            await CheckPathAsync(next.Row, next.Path, cancellation);
            UpdateLists();
        }
    }

    private async Task CheckPathAsync(ToolRowViewModel row, string path, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested || IsEngineLocked)
        {
            row.Restore();
            return;
        }

        var result = await RunCommandAsync(EngineCommand.Query("config set", row.Key, path), cancellation);
        switch (result)
        {
            case { IsDone: true } when path.Length == 0:
                await ReadToolAgainAsync(row, isCustom: false, cancellation);
                break;
            case { IsDone: true }:
                var saved = Saved(result, row.Key);
                row.Set(
                    Path.Combine(_folder, saved.Text("value") ?? path),
                    saved.Text("version"),
                    IsCustom(result, row.Key) ?? true,
                    ToolStatus.Ok);
                break;
            case { Exit: EngineExit.Cancelled }:
                row.Restore();
                break;
            case { Reason: "locked" }:
                IsEngineLocked = true;
                row.Restore();
                break;
            case { Reason: "timeout" or EngineResult.EngineExitReason }:
                // 저장한 뒤에 멈췄을 수 있다.
                var config = await RunCommandAsync(EngineCommand.Query("config show"), cancellation);
                await ReadToolAgainAsync(row, IsCustom(config, row.Key) ?? row.IsCustom, cancellation);
                break;
            default:
                row.Reject(result.Reason switch
                {
                    "file-missing" => ToolStatus.Missing,
                    "tool-invalid" => ToolStatus.Invalid,
                    "fastboot-missing" => ToolStatus.NoFastboot,
                    "save-failed" => ToolStatus.SaveFailed,
                    _ => ToolStatus.QueryFailed,
                });
                break;
        }
    }

    private async Task ReadToolAgainAsync(ToolRowViewModel row, bool isCustom, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(VersionLimit);
        var result = await RunCommandAsync(EngineCommand.Query("version"), limit.Token);
        if (cancellation.IsCancellationRequested)
        {
            row.Restore();
            return;
        }

        if (result.IsDone)
        {
            ApplyVersion(result);
            ApplyTool(row, isCustom);
        }
        else
        {
            // 다른 줄과 버전 정보는 앞서 읽은 값을 그대로 쓴다.
            row.Set(isCustom ? row.FullPath : null, null, isCustom, ToolStatus.QueryFailed);
        }
    }

    private static JsonElement Saved(EngineResult result, string key) =>
        result.DataValue("values") is { ValueKind: JsonValueKind.Array } values
            ? values.EnumerateArray().FirstOrDefault(value => value.Text("key") == key)
            : default;

    /// <summary>함께 바뀌는 값을 한꺼번에 알린다.</summary>
    private void Refresh()
    {
        UpdateLists();
        OnPropertyChanged(string.Empty);
        foreach (var row in Tools)
        {
            row.Refresh();
        }

        OpenCategoryCommand.NotifyCanExecuteChanged();
        MainCommand.NotifyCanExecuteChanged();
        OpenDepsCommand.NotifyCanExecuteChanged();
        ClearCacheCommand.NotifyCanExecuteChanged();
        OpenCacheCommand.NotifyCanExecuteChanged();
        OpenSkillFolderCommand.NotifyCanExecuteChanged();
        CopyInfoCommand.NotifyCanExecuteChanged();
        CopyCliPathCommand.NotifyCanExecuteChanged();
        CheckUpdateCommand.NotifyCanExecuteChanged();
        InstallUpdateCommand.NotifyCanExecuteChanged();
        CancelUpdateCommand.NotifyCanExecuteChanged();
    }

    /// <summary>같은 내용이면 목록을 그대로 두어 포커스를 지킨다.</summary>
    private void UpdateLists()
    {
        Categories = Keep(
            Categories,
            [
                new(SettingsCategory.Tools, "\uE90F", Strings.Get("settings.nav.tools")),
                new(SettingsCategory.Storage, "\uE8B7", Strings.Get("settings.nav.storage")),
                new(SettingsCategory.Version, "\uE946", Strings.Get("settings.nav.version")),
                new(SettingsCategory.Cli, "\uE943", Strings.Get("settings.nav.cli")),
                new(SettingsCategory.Skill, "\uE99A", Strings.Get("settings.nav.skill")),
                new(SettingsCategory.About, "\uE897", Strings.Get("settings.nav.about")),
            ]);
        Folders = Keep(
            Folders,
            [
                Folder("settings.storage.history", @"data\history"),
                Folder("common.efs.backup.title", @"data\backup"),
                Folder("settings.storage.logs", @"data\logs"),
                Folder("settings.storage.settings", @"data\settings.json", isFile: true),
                Folder("settings.storage.tools", @"data\tools"),
            ]);
        Versions = Keep(
            Versions,
            [
                new(Strings.Get("settings.version.app"), Normal(Strings.Format("home.app.version", "version", _system.App))),
                new(Strings.Get("settings.version.engine"), Value(_versionQuery, () => Normal(_version.Text("engine") ?? string.Empty))),
                new(Strings.Get("settings.version.cli"), CliVersionValue),
                new(Strings.Get("common.profile.label"), Value(_profileQuery, () => Normal(ProfileText()))),
                RepositoryItem(),
                .. Tools.Select(row => new VersionItem(row.Name, ToolVersion(row))),
                new(Strings.Get("settings.version.runtime"), Normal(_system.Runtime)),
                new(Strings.Get("settings.version.os"), Normal(_system.Windows)),
            ]);
    }

    private static IReadOnlyList<T> Keep<T>(IReadOnlyList<T> old, IReadOnlyList<T> items) => old.SequenceEqual(items) ? old : items;

    private FolderItem Folder(string nameKey, string path, bool isFile = false)
    {
        var full = InFolder(path);
        return new FolderItem(
            Strings.Get(nameKey), full, isFile, _exists(full), Strings.Get("settings.storage.open"), OpenFolderCommand);
    }

    private string ProfileText()
    {
        if (_cache == CacheState.None)
        {
            return Strings.Get("common.status.none");
        }

        if (CurrentProfile is not { } profile)
        {
            return Strings.Get("common.profile.unknown");
        }

        return Strings.Format(
            _cache == CacheState.Damaged ? "common.profile.damaged" : "settings.version.profile.value",
            new Dictionary<string, object>
            {
                ["version"] = profile.Version,
                ["channel"] = Strings.Get(
                    profile.Channel == PatchChannel.Lab ? "common.profile.channel.lab" : "common.profile.channel.stable"),
                ["commit"] = profile.ShortCommit,
            });
    }

    /// <summary>검사 중이거나 저장하지 못한 파일이 아니라 쓰고 있는 파일의 버전이다.</summary>
    private SettingsValue ToolVersion(ToolRowViewModel row) => Value(_versionQuery, () => row.Current switch
    {
        ToolStatus.Ok => Normal(row.Version ?? Strings.Get("settings.tools.ok.noversion")),
        ToolStatus.Missing or ToolStatus.NotInstalled or ToolStatus.NotSelected => Normal(Strings.Get("common.status.none")),
        ToolStatus.Invalid => Error("settings.version.damaged"),
        ToolStatus.NoFastboot => Error("settings.tools.nofastboot"),
        _ => Error("settings.error.query"),
    });
}
