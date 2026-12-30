using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.Core.Settings;

public enum ToolStatus
{
    Checking,
    Ok,
    Missing,
    Invalid,
    NoFastboot,

    /// <summary>앱이 넣어 둘 ADB가 아직 없다. 필수 프로그램 설치가 복사한다.</summary>
    NotInstalled,

    /// <summary>newflasher를 고르지 않았다. 오류가 아니다.</summary>
    NotSelected,
    SaveFailed,
    QueryFailed,
}

/// <summary>도구 경로 한 줄. 검사와 저장은 <see cref="SettingsPageViewModel"/>이 한다.</summary>
public sealed partial class ToolRowViewModel : ObservableObject
{
    private readonly SettingsPageViewModel _page;
    private readonly Strings _strings;
    private readonly string _id;
    private ToolStatus _before;

    internal ToolRowViewModel(SettingsPageViewModel page, Strings strings, string id)
    {
        _page = page;
        _strings = strings;
        _id = id;
    }

    public string Key => $"tools.{_id}";

    public string Id => _id;

    public string Name => _strings.Get($"settings.tools.{_id}");

    public string Extension => _id switch
    {
        "magisk" => ".apk",
        "newflasher" => ".zip",
        _ => ".exe",
    };

    /// <summary>쓰고 있는 파일의 전체 경로. 검사에 실패해도 바뀌지 않는다.</summary>
    public string? FullPath { get; private set; }

    /// <summary>앱 폴더 안의 파일은 앱 폴더 아래의 경로만 보인다.</summary>
    public string? Path => FullPath is { } path ? _page.Shorten(path) : null;

    public string? Version { get; private set; }

    /// <summary>사용자가 기본값이 아닌 파일을 골랐다.</summary>
    public bool IsCustom { get; private set; }

    public ToolStatus Status { get; private set; }

    /// <summary>쓰고 있는 파일의 상태. 고른 파일을 저장하지 않았으면 <see cref="Status"/>와 다르다.</summary>
    public ToolStatus Current { get; private set; }

    /// <summary>사용자가 바꾼 줄의 결과만 낭독한다.</summary>
    public bool IsAnnounced { get; private set; }

    public FileCheckState CheckState => Status switch
    {
        ToolStatus.Checking => FileCheckState.Checking,
        ToolStatus.Ok => FileCheckState.Ok,
        ToolStatus.NotSelected => FileCheckState.Info,
        _ => FileCheckState.Error,
    };

    public string CheckText => Status switch
    {
        ToolStatus.Checking => _strings.Get("common.status.checking"),
        ToolStatus.Ok when Version is { } version => _strings.Format("settings.tools.ok", "version", version),
        ToolStatus.Ok => _strings.Get("settings.tools.ok.noversion"),
        ToolStatus.Missing => _strings.Get("common.file.missing"),
        ToolStatus.Invalid when _id == "magisk" => _strings.Get("settings.tools.invalid.apk"),
        ToolStatus.Invalid when IsNewflasher => _strings.Get("tools.update.newflasher.invalid"),
        ToolStatus.Invalid => _strings.Format("settings.tools.invalid", "name", Name),
        ToolStatus.NoFastboot => _strings.Get("settings.tools.nofastboot"),
        ToolStatus.NotInstalled => _strings.Get("settings.tools.notinstalled"),
        ToolStatus.NotSelected => _strings.Get("settings.tools.newflasher.none"),
        ToolStatus.SaveFailed => _strings.Get("settings.error.save"),
        _ => _strings.Get("settings.error.query"),
    };

    public string ResetText => _strings.Get("settings.tools.reset");

    /// <summary>줄마다 이름이 겹치므로 화면 읽기에는 도구 이름을 붙여 알린다.</summary>
    public string ResetName => $"{Name}, {ResetText}";

    public string InstallText => _strings.Get("common.page.deps");

    /// <summary>설치 링크가 있는 줄은 기본값을 쓰는 줄이라 둘이 함께 보이지 않는다.</summary>
    public bool ShowInstall => Status == ToolStatus.NotInstalled;

    /// <summary>쓰는 newflasher가 없으면 고른 파일이 맞지 않을 때도 <c>기본값으로</c> 자리에 보인다.</summary>
    public bool ShowDownload => IsNewflasher && !IsCustom;

    public IRelayCommand OpenDepsCommand => _page.OpenDepsCommand;

    private bool IsNewflasher => _id == "newflasher";

    private bool CanBrowse => _page.CanChangeTools && Status != ToolStatus.Checking;

    private bool CanReset => IsCustom && CanBrowse;

    /// <summary>고르거나 끌어 놓은 파일의 검사를 시작했다.</summary>
    internal void Begin()
    {
        IsAnnounced = true;
        _before = Status;
        Status = ToolStatus.Checking;
        Refresh();
    }

    /// <summary>쓰고 있는 파일의 상태를 바꾼다.</summary>
    internal void Set(string? fullPath, string? version, bool isCustom, ToolStatus status)
    {
        FullPath = fullPath;
        Version = version;
        IsCustom = isCustom;
        Status = Current = status;
        Refresh();
    }

    /// <summary>고른 파일을 저장하지 못했다. 쓰던 파일은 그대로다.</summary>
    internal void Reject(ToolStatus reason)
    {
        Status = reason;
        Refresh();
    }

    /// <summary>검사하기 전으로 되돌린다.</summary>
    internal void Restore() => Reject(_before);

    internal void Refresh()
    {
        OnPropertyChanged(string.Empty);
        BrowseCommand.NotifyCanExecuteChanged();
        DropCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanBrowse), AllowConcurrentExecutions = true)]
    private Task BrowseAsync() => _page.BrowseAsync(this);

    [RelayCommand(CanExecute = nameof(CanBrowse), AllowConcurrentExecutions = true)]
    private Task DropAsync(string path) => _page.CheckPathAsync(this, path);

    [RelayCommand(CanExecute = nameof(CanReset), AllowConcurrentExecutions = true)]
    private Task ResetAsync() => _page.CheckPathAsync(this, string.Empty);
}
