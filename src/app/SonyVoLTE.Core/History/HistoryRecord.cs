using System.Text.Json;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;

namespace SonyVoLTE.Core.History;

/// <summary><c>history list</c>의 기록 하나.</summary>
/// <param name="Task"><c>common.task.</c> 뒤의 이름.</param>
internal sealed record HistoryRecord(
    string Id,
    string Task,
    IReadOnlyDictionary<string, object> TaskArgs,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    HistoryOutcome Outcome)
{
    /// <summary>최근에 시작한 기록부터. 실행 중이거나 알 수 없는 기록은 뺀다.</summary>
    public static IReadOnlyList<HistoryRecord> ListFromJson(JsonElement records) =>
    [
        .. records.EnumerateArray().Select(FromJson).OfType<HistoryRecord>().OrderByDescending(record => record.StartedAt),
    ];

    /// <summary>약속한 형식이 아니면 null.</summary>
    public static HistoryRecord? FromJson(JsonElement content)
    {
        HistoryOutcome? outcome = content.Text("outcome") switch
        {
            "done" => HistoryOutcome.Done,
            "partial" => HistoryOutcome.Partial,
            "failed" => HistoryOutcome.Failed,
            "cancelled" => HistoryOutcome.Cancelled,
            "action-needed" => HistoryOutcome.ActionNeeded,
            "interrupted" => HistoryOutcome.Interrupted,
            _ => null,
        };
        try
        {
            return content.Text("id") is { } id && content.Text("task") is { } task && content.Time("startedAt") is { } started
                && outcome is { } known
                ? new HistoryRecord(id, task, EngineMessage.Args(content, "taskArgs"), started, content.Time("endedAt"), known)
                : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>이어 쓴 기록이면 내용을 다시 읽어야 한다.</summary>
    public bool IsSameRun(HistoryRecord other) => Id == other.Id && EndedAt == other.EndedAt && Outcome == other.Outcome;
}

internal sealed record HistoryStepRecord(string? Id, Message Name, string? Status);

/// <summary><c>history show</c>의 내용 가운데 화면에 보이는 것.</summary>
internal sealed class HistoryEntry
{
    /// <summary>이 앱이 읽을 수 있는 가장 새로운 형식.</summary>
    private const int KnownFormat = 1;

    private const string BackupStep = "common.step.efs.backup";
    private static readonly string[] AfterBackup = ["common.step.diag.open", "common.step.efs.upload"];

    public required HistoryRecord Record { get; init; }

    public required string? Source { get; init; }

    public required int? ExitCode { get; init; }

    public required JsonElement Device { get; init; }

    public required JsonElement Versions { get; init; }

    public required JsonElement Inputs { get; init; }

    public required IReadOnlyList<HistoryStepRecord> Steps { get; init; }

    public string? FailedStepId { get; private init; }

    public string? Command { get; private init; }

    public IReadOnlyList<string> Output { get; private init; } = [];

    public Message? Error { get; private init; }

    /// <summary>손상되었거나 더 새로운 형식이면 null.</summary>
    public static HistoryEntry? FromJson(JsonElement content)
    {
        try
        {
            if (HistoryRecord.FromJson(content) is not { } record
                || !content.TryGetProperty("formatVersion", out var format)
                || format.GetInt32() > KnownFormat)
            {
                return null;
            }

            var error = Part(content, "error");
            return new HistoryEntry
            {
                Record = record,
                Source = content.Text("source"),
                ExitCode = Part(content, "exitCode") is { ValueKind: JsonValueKind.Number } code ? code.GetInt32() : null,
                Device = Part(content, "device"),
                Versions = Part(content, "versions"),
                Inputs = Part(content, "inputs"),
                Steps = ReadSteps(content),
                FailedStepId = error.Text("stepId"),
                Command = error.Text("command"),
                Output = [.. Elements(error, "output").Select(line => line.ToString())],
                Error = error.Text("messageKey") is { } key ? new Message(key, EngineMessage.Args(error, "messageArgs")) : null,
            };
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    public static IEnumerable<JsonElement> Elements(JsonElement parent, string name) =>
        Part(parent, name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray() : [];

    private static JsonElement Part(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    private static List<HistoryStepRecord> ReadSteps(JsonElement content)
    {
        var steps = Elements(content, "steps")
            .Select(step => new HistoryStepRecord(
                step.Text("id"),
                new Message(step.Text("nameKey") ?? step.Text("id") ?? string.Empty, EngineMessage.Args(step)),
                step.Text("status")))
            .ToList();

        // 백업을 하지 않았거나 앞서 만든 것을 쓰면 단계 이벤트가 없다.
        var backup = Part(content, "backup").Text("state") switch
        {
            "off" => "skipped",
            "reused" => "done",
            _ => null,
        };
        if (backup is not null && steps.All(step => step.Name.Key != BackupStep))
        {
            var next = steps.FindIndex(step => AfterBackup.Contains(step.Name.Key));
            steps.Insert(next < 0 ? steps.Count : next, new HistoryStepRecord(null, new Message(BackupStep), backup));
        }

        return steps;
    }
}
