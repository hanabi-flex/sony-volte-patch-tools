using System.Windows.Input;

namespace SonyVoLTE.Core.Settings;

/// <summary>설정의 화면. 이름은 화면 ID의 끝 번호다. <c>V07-01-003</c>은 대화상자다.</summary>
public enum SettingsScreen
{
    /// <summary>도구 경로, 캐시와 저장 위치, 버전 정보.</summary>
    S001,

    /// <summary>CLI.</summary>
    S002,

    /// <summary>스킬.</summary>
    S004,

    /// <summary>정보. 새 버전이 없거나 아직 모른다.</summary>
    S005,

    /// <summary>새 버전이 있다.</summary>
    S006,

    /// <summary>업데이트 중.</summary>
    S007,

    /// <summary>확인이나 업데이트 실패.</summary>
    S008,
}

public enum SettingsCategory
{
    Tools,
    Storage,
    Version,
    Cli,
    Skill,
    About,
}

/// <summary>분류 목록의 항목.</summary>
public sealed record SettingsCategoryItem(SettingsCategory Category, string Glyph, string Name);

public enum SettingsValueKind
{
    Checking,
    Normal,
    Caution,
    Error,
}

/// <summary>조회한 값을 보일 자리의 문구.</summary>
public sealed record SettingsValue(SettingsValueKind Kind, string Text)
{
    public bool IsChecking => Kind == SettingsValueKind.Checking;
}

/// <summary>저장 위치 한 줄.</summary>
public sealed record FolderItem(string Name, string Path, bool IsFile, bool Exists, string OpenText, ICommand OpenCommand)
{
    /// <summary><c>폴더 열기</c>는 이름이 겹치므로 화면 읽기에는 줄의 이름을 붙여 알린다.</summary>
    public string OpenName => $"{Name}, {OpenText}";
}

/// <summary>버전 정보 한 줄.</summary>
/// <param name="Address">값이 외부 링크이면 그 주소.</param>
public sealed record VersionItem(string Name, SettingsValue Value, Uri? Address = null)
{
    public bool IsPlain => Address is null;

    public string? AddressText => Address?.AbsoluteUri;
}

/// <summary>엔진이 모르는 버전. 앱이 직접 읽는다.</summary>
public sealed record SystemVersions(string App, string Runtime, string Windows);

/// <summary>캐시 비우기의 결과 문구.</summary>
public enum CacheResult
{
    Cleared,
    Failed,
}
