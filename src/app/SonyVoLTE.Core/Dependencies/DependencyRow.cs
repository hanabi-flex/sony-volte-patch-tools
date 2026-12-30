using CommunityToolkit.Mvvm.ComponentModel;

namespace SonyVoLTE.Core.Dependencies;

/// <summary>목록에 보이는 항목의 상태(V02-01 '상태와 엔진 값').</summary>
public enum DependencyStatus
{
    Checking,
    Installed,
    Required,
    Reboot,
    Error,
}

/// <summary>상세 패널의 안내 한 줄.</summary>
public sealed record DependencyNote(string Text, bool IsCaution)
{
    public bool IsPlain => !IsCaution;
}

/// <summary>필수 프로그램 목록의 한 줄. 다시 점검하면 같은 줄의 값만 바꿔 선택과 포커스를 지킨다.</summary>
public sealed partial class DependencyRow : ObservableObject
{
    private const string None = "common.status.none";
    private const string ToolPathNote = "deps.detail.note.toolpath";

    private readonly Strings _strings;

    public DependencyRow(string id, string nameKey, Strings strings)
    {
        Id = id;
        NameKey = nameKey;
        _strings = strings;
    }

    /// <summary>설치하거나 제거할 항목으로 골랐다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckText), nameof(AccessibleName))]
    public partial bool IsChecked { get; set; }

    /// <summary>점검하는 동안에는 고를 수 없다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheck))]
    public partial bool IsLocked { get; internal set; } = true;

    public string Id { get; }

    public string NameKey { get; }

    /// <summary>점검 결과. 점검 중이거나 점검하지 못했으면 null.</summary>
    public DependencyInfo? Info { get; private set; }

    public DependencyStatus Status { get; private set; }

    /// <summary>설정에서 경로를 지정한 도구는 설치하거나 제거해도 바뀌지 않는다.</summary>
    public bool IsCustom => Info?.Source == "custom";

    public bool CanCheck => !IsLocked && !IsCustom;

    public bool CanRemove => Status == DependencyStatus.Installed && Info!.IsRemovable;

    /// <summary>제거하면 이 앱 폴더에 설치 기록이 없는 것도 지운다.</summary>
    public bool IsUnrecorded => Info is { IsUnrecorded: true };

    public string Name => _strings.Get(NameKey);

    public string Description => _strings.Get($"deps.item.{Id}.desc");

    public string StatusText => _strings.Get(Status switch
    {
        DependencyStatus.Checking => "common.status.checking",
        DependencyStatus.Installed => "deps.status.installed",
        DependencyStatus.Required => "deps.status.required",
        DependencyStatus.Reboot => "deps.status.reboot",
        _ => "deps.status.error",
    });

    public string Location => Detail(info => info.Path);

    public string Source => Detail(info => info.Source switch
    {
        "custom" => _strings.Format("deps.source.custom", "path", info.Path ?? _strings.Get(None)),
        "bundle" => _strings.Format("deps.source.bundle", "path", BundleFolder),
        _ => null,
    });

    public string Permission => Detail(info => _strings.Get(info.NeedsAdmin ? "deps.permission.admin" : "deps.permission.none"));

    public IReadOnlyList<DependencyNote> Notes => [.. NoteKeys().Select(key => new DependencyNote(_strings.Get(key), key == ToolPathNote))];

    public string AccessibleName => _strings.Format(
        "deps.item.a11y", new Dictionary<string, object> { ["name"] = Name, ["check"] = CheckText, ["state"] = StatusText });

    /// <summary>화면 낭독기가 읽는 체크 여부.</summary>
    public string CheckText => _strings.Get(IsChecked ? "deps.item.checked" : "deps.item.unchecked");

    /// <summary>엔진은 설치된 위치만 알리므로 설치 파일이 있는 폴더는 여기서 정한다.</summary>
    private string BundleFolder => Id switch
    {
        "driver" => @"필수 프로그램\Driver",
        "adb" => @"필수 프로그램\platform-tools",
        _ => "필수 프로그램",
    };

    internal void ShowChecking() => Show(null, DependencyStatus.Checking);

    internal void ShowError() => Show(null, DependencyStatus.Error);

    internal void Show(DependencyInfo info) => Show(info, StatusOf(info));

    /// <summary>설치나 제거의 뜻이 달라지는 값이 화면에 보인 것과 다르다.</summary>
    internal bool DiffersFrom(DependencyInfo info) =>
        Status != StatusOf(info) || Info?.IsRemovable != info.IsRemovable || Info?.IsUnrecorded != info.IsUnrecorded
        || Info?.Source != info.Source;

    /// <summary>언어가 바뀌면 번역한 값을 다시 읽게 한다.</summary>
    internal void Refresh() => OnPropertyChanged(string.Empty);

    private static DependencyStatus StatusOf(DependencyInfo info) => info switch
    {
        { IsRebootPending: true } => DependencyStatus.Reboot,
        { State: DependencyState.Installed } => DependencyStatus.Installed,
        { State: DependencyState.Missing } => DependencyStatus.Required,
        _ => DependencyStatus.Error,
    };

    private void Show(DependencyInfo? info, DependencyStatus status)
    {
        Info = info;
        Status = status;
        Refresh();
    }

    private string Detail(Func<DependencyInfo, string?> read) => Status switch
    {
        DependencyStatus.Checking => _strings.Get("common.status.checking"),
        _ when Info is { } info => read(info) ?? _strings.Get(None),
        _ => _strings.Get(None),
    };

    private IEnumerable<string> NoteKeys()
    {
        if (Status == DependencyStatus.Checking)
        {
            yield break;
        }

        if (Info is { NeedsAdmin: true })
        {
            yield return "deps.detail.note.uac";
        }

        yield return "deps.detail.note.reboot";
        if (Id == "driver")
        {
            yield return "deps.detail.note.driver";
        }

        if (Status == DependencyStatus.Installed && !Info!.IsRemovable)
        {
            yield return "deps.detail.note.external";
        }

        if (Status == DependencyStatus.Required && IsCustom)
        {
            yield return ToolPathNote;
        }
    }
}
