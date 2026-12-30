using System.Windows.Input;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.Core.Advanced;

/// <summary>고급 모드의 화면 상태. 이름은 화면 ID의 끝자리다. 실행 전 확인(<c>V04-01-008</c>)은 대화상자라 없다.</summary>
public enum AdvancedScreen
{
    S004,
    S005,
    S006,
    S007,
    S009,
    S010,
    S011,
    S012,
    S013,
    S014,
    S015,
}

/// <summary>다른 페이지로 가는 앱 안 링크. 글자는 그 페이지의 이름이다.</summary>
public sealed record AdvancedPageLink(string TextKey, AppPage Page);

/// <summary>결과 화면의 추가 문구에 붙는 앱 안 링크.</summary>
/// <param name="Placeholder">문장 안에서 링크가 들어갈 자리 표시자. 없으면 문장 뒤에 둔다.</param>
public sealed record AdvancedNoteLink(string TextKey, ICommand Command, string? Placeholder = null);

/// <summary>결과 화면의 항목별 결과 아래에 한 줄씩 두는 문구. 링크만 있는 줄은 <paramref name="Text"/>가 null이다.</summary>
public sealed record AdvancedNote(Message? Text, bool IsCaution, params IReadOnlyList<AdvancedNoteLink> Links);

/// <summary>실행이 끝난 화면(<c>V04-01-009</c>와 <c>V04-01-015</c>)의 내용(V04-01 '결과에 따른 화면과 문구').</summary>
public sealed record AdvancedOutcome(AdvancedScreen Screen, StatusLineKind Kind, Message Text)
{
    /// <summary>파티션이나 슬롯마다의 결과. 언어를 바꾸면 다시 만든다.</summary>
    public IReadOnlyList<Func<Strings, string>> Items { get; init; } = [];

    /// <summary>확인할 내용의 문자열 키.</summary>
    public IReadOnlyList<string> Causes { get; init; } = [];

    public IReadOnlyList<AdvancedNote> Notes { get; init; } = [];

    /// <summary>상태 문구 끝에 두는 앱 안 링크.</summary>
    public AdvancedPageLink? Link { get; init; }

    /// <summary>사용자가 중지했다. 다시 시도를 두지 않는다.</summary>
    public bool IsStopped { get; init; }
}
