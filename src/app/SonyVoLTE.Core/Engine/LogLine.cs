namespace SonyVoLTE.Core.Engine;

public enum LogLineKind
{
    Command,
    Output,
    Check,
    Verdict,

    /// <summary>줄머리가 없는 머리줄. 필수 프로그램 설치가 항목마다 앱에서 만든다.</summary>
    Heading,

    /// <summary>줄머리가 없는 글.</summary>
    Plain,
}

public enum LogLevel
{
    Normal,
    Ok,
    Warning,
    Error,
}

/// <summary>
/// 로그 상자의 한 줄. 명령어와 출력은 원문(<paramref name="Text"/>)이고, 확인과 판정은 화면의 언어로 만들도록
/// 문자열 키(<paramref name="Key"/>)와 인자로 받는다.
/// </summary>
public sealed record LogLine(
    LogLineKind Kind,
    LogLevel Level,
    string? Text,
    string? Key = null,
    IReadOnlyDictionary<string, object>? Args = null);
