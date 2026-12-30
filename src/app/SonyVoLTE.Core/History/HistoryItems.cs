using System.Windows.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.History;

/// <summary>작업 기록의 상태. 값은 화면 ID <c>V06-01-00N</c>의 끝 번호다.</summary>
public enum HistoryScreen
{
    S001 = 1,
    S002,
    S003,
    S004,
}

public enum HistoryOutcome
{
    Done,
    Partial,
    Failed,
    Cancelled,
    ActionNeeded,
    Interrupted,
}

/// <summary>결과와 단계 상태 앞에 두는 글리프(V06-01 '결과와 단계 상태 문구').</summary>
public enum HistoryMark
{
    /// <summary>글리프 없이 문구만 보조 색으로 보인다.</summary>
    None,

    /// <summary>원 안의 체크. 기록의 결과다.</summary>
    Done,

    /// <summary>체크. 단계의 결과다.</summary>
    Checked,
    Warning,
    Failed,
    Cancelled,
    Info,
    Unknown,
}

public enum ExportSaveState
{
    None,
    Saved,
    Failed,
}

/// <summary>목록의 한 줄.</summary>
/// <param name="MetaStart">시각과 결과를 적는 문구에서 결과의 앞부분. 결과 앞에 글리프를 두려고 나눈다.</param>
public sealed record HistoryRecordItem(
    string Id, string Name, string MetaStart, HistoryMark Mark, string Result, string MetaEnd, string AccessibleName);

/// <summary>날짜 묶음.</summary>
/// <param name="IsFirst">목록의 맨 위에 있어 앞 묶음과 띄우지 않는다.</param>
public sealed record HistoryGroup(string Key, bool IsFirst, IReadOnlyList<HistoryRecordItem> Items)
{
    public bool Equals(HistoryGroup? other) =>
        other is not null && Key == other.Key && IsFirst == other.IsFirst && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Key, Items.Count);

    /// <summary>화면 읽기 프로그램이 묶음의 이름으로 읽는다.</summary>
    public override string ToString() => Key;
}

/// <summary>상세의 이름과 값 한 쌍.</summary>
/// <param name="IsWide">한 줄을 모두 쓴다.</param>
public sealed record HistoryField(string Name, string Value, HistoryMark Mark = HistoryMark.None, bool IsWide = false);

public sealed record HistoryStep(string Name, HistoryMark Mark, string Status);

/// <summary>고른 기록의 상세. 저장된 값이 없는 자리는 null이거나 비어 있다.</summary>
/// <param name="ErrorKind">완료한 기록이면 null.</param>
/// <param name="ErrorBody">기록한 문구의 첫 줄. 그 아래의 조작 안내는 이 화면에 없는 버튼을 가리킨다.</param>
public sealed record HistoryDetail(
    string TaskName,
    string StartedText,
    IReadOnlyList<HistoryField> Fields,
    IReadOnlyList<HistoryStep> Steps,
    StatusCardKind? ErrorKind,
    string ErrorTitle,
    string ErrorBody,
    string? ExitCodeText,
    string? Command,
    IReadOnlyList<LogLine> OutputLines);

/// <summary>하단 버튼 줄의 상태 자리에 보일 저장 결과.</summary>
/// <param name="Path">저장하지 못했으면 null.</param>
public sealed record HistorySaveStatus(StatusLineKind Kind, string Text, string? Path, string OpenText, ICommand OpenCommand)
{
    public bool IsSaved => Path is not null;
}
