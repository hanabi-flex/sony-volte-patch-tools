namespace SonyVoLTE.Core.Engine;

/// <summary>엔진 작업의 종류. 이동 확인, 창 닫기와 버튼의 활성 여부를 정한다(STYLE_GUIDE '작업 보호').</summary>
public enum EngineTaskKind
{
    None,
    Read,
    Write,
}

/// <summary>엔진이 보낸 이벤트 하나(gui-planning '이벤트와 결과 형식').</summary>
public abstract record EngineEvent;

/// <param name="IsStart">시작이면 true, 끝이면 false.</param>
/// <param name="HistoryId">이 단계를 적는 작업 기록. 엔진이 결과 없이 끝나도 앱이 그 기록을 닫을 수 있게 먼저 알린다.</param>
/// <param name="Status">끝났을 때의 항목 상태(<c>done</c>, <c>failed</c>, <c>skipped</c>, <c>unknown</c>, <c>usercheck</c>).</param>
public sealed record StepEvent(
    string Id,
    bool IsStart,
    EngineTaskKind Kind,
    string? NameKey,
    IReadOnlyDictionary<string, object> Args,
    string? Status,
    string? HistoryId = null) : EngineEvent;

public sealed record LogEvent(LogLine Line) : EngineEvent;

/// <param name="Value">0~1. 모르면 null.</param>
public sealed record ProgressEvent(string Id, double? Value, int? Current, int? Total) : EngineEvent;

public sealed record ActionEvent(string Action, IReadOnlyDictionary<string, object> Args) : EngineEvent;

/// <summary>마지막 이벤트. 엔진이 결과를 내지 못하면 <see cref="EngineRun"/>이 만든다.</summary>
public sealed record ResultEvent(EngineResult Result) : EngineEvent;
