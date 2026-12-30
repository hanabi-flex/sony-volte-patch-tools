namespace SonyVoLTE.Core.Profile;

public enum ProfileStatusKind
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>EFS 프로필 카드의 상태 줄.</summary>
/// <param name="Detail">작은 글자로 덧붙이는 둘째 줄. 없으면 null.</param>
public sealed record ProfileStatus(ProfileStatusKind Kind, string Key, Message? Detail = null);

/// <summary>PC에 받아 둔 EFS 프로필의 상태.</summary>
public enum CacheState
{
    /// <summary>읽는 중이거나 읽지 못했다.</summary>
    Unknown,
    None,
    Valid,
    Damaged,
}

public enum UpdateStage
{
    Resolve,
    Download,
    Verify,
}
