using System.Text.Json;

namespace SonyVoLTE.Core.Engine;

public enum EngineExit
{
    Done = 0,
    Failed = 1,
    Partial = 2,
    ActionNeeded = 3,
    Cancelled = 4,
    InputError = 5,
}

/// <summary>결과의 항목 하나(파티션, SIM, 설치 항목 등). 명령마다 더하는 값은 <see cref="Data"/>에서 읽는다.</summary>
public sealed record EngineItem(
    string Id,
    string? NameKey,
    IReadOnlyDictionary<string, object> Args,
    string? Status,
    string? Reason,
    JsonElement Data);

/// <summary>명령 하나의 결과.</summary>
public sealed record EngineResult
{
    /// <summary>엔진이 결과 없이 끝났거나 시작하지 못했을 때의 이유.</summary>
    public const string EngineExitReason = "engine-exit";

    private static readonly IReadOnlyDictionary<string, object> NoArgs = new Dictionary<string, object>();

    public string Command { get; init; } = string.Empty;

    public required EngineExit Exit { get; init; }

    /// <summary>0이 아닐 때의 이유 코드. 취소이면 null이다.</summary>
    public string? Reason { get; init; }

    public IReadOnlyDictionary<string, object> Args { get; init; } = NoArgs;

    public IReadOnlyList<EngineItem> Items { get; init; } = [];

    public bool CancelRequested { get; init; }

    public string? HistoryId { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>명령별 값. 없으면 <see cref="JsonValueKind.Undefined"/>다.</summary>
    public JsonElement Data { get; init; }

    public bool IsDone => Exit == EngineExit.Done;

    public bool HasWarning(string code) => Warnings.Contains(code);

    /// <summary>그 단계를 마쳤다. 재부팅만 실패한 것과 구분할 때 쓴다.</summary>
    public bool HasDone(string nameKey) => Items.Any(item => item.NameKey == nameKey && item.Status == "done");

    /// <summary><see cref="Data"/>의 문자열 값. 없거나 문자열이 아니면 null이다.</summary>
    public string? DataText(string name) =>
        DataValue(name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    /// <summary><see cref="Data"/>의 참·거짓 값. 읽지 못한 값은 null이다.</summary>
    public bool? DataFlag(string name) => DataValue(name).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    /// <summary><see cref="Data"/>의 값. 없으면 <see cref="JsonValueKind.Undefined"/>다.</summary>
    public JsonElement DataValue(string name) =>
        Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out var value) ? value : default;

    public static EngineResult EngineExited(string command, IReadOnlyList<EngineItem> items, bool cancelRequested) => new()
    {
        Command = command,
        Exit = EngineExit.Failed,
        Reason = EngineExitReason,
        Items = items,
        CancelRequested = cancelRequested,
    };

    public static EngineResult Cancelled(string command, IReadOnlyList<EngineItem> items) => new()
    {
        Command = command,
        Exit = EngineExit.Cancelled,
        Items = items,
        CancelRequested = true,
    };
}
