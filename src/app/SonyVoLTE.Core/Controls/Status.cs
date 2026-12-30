namespace SonyVoLTE.Core.Controls;

public enum StatusCardKind
{
    Running,
    Done,
    Failed,
    Warning,
    Neutral,
}

public enum StatusLineKind
{
    Running,
    Done,
    Failed,
    Warning,

    /// <summary>실행 중인 작업 없이 사용자의 조작을 기다린다.</summary>
    Waiting,
}

/// <summary>상태 카드의 제목 줄에 두는 도움말 링크.</summary>
/// <param name="TextKey">링크 글자의 문자열 키.</param>
/// <param name="UrlKey">주소를 읽을 <c>urls.*</c> 설정 키.</param>
public sealed record StatusLink(string TextKey, string UrlKey);
