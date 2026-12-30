namespace SonyVoLTE.Core.Controls;

/// <summary>상태 카드 하나의 내용. 문구는 지금 언어로 만든 값이다.</summary>
/// <param name="Caution">설명 아래에 덧붙이는 주의. 없으면 null.</param>
public sealed record StatusCardState(StatusCardKind Kind, string Title, string Body, string? Caution = null);
