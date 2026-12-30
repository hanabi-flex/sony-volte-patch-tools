using System.Globalization;
using System.Text.Json;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;

namespace SonyVoLTE.Core.History;

/// <summary>기록에 저장한 값과 문자열 키를 지금 언어의 화면 문구로 바꾼다.</summary>
internal sealed class HistoryText(Strings strings)
{
    private static readonly string[] Inputs = ["partition", "file", "sim1", "sim2", "source", "items"];
    private static readonly string[] WideInputs = ["source", "items"];

    // fastboot와 adb가 실패를 알리는 줄. 나머지는 실패하기까지의 진행이다.
    private static readonly string[] FailureStarts = ["FAILED", "error:", "adb: error", "fastboot: error", "Failure ["];

    public IReadOnlyList<HistoryGroup> Groups(IEnumerable<HistoryRecord> records, DateTimeOffset now)
    {
        var today = now.LocalDateTime.Date;
        return
        [
            .. records.GroupBy(record => record.StartedAt.LocalDateTime.Date).Select((day, index) => new HistoryGroup(
                (today - day.Key).Days switch
                {
                    0 => strings.Get("history.group.today"),
                    1 => strings.Get("history.group.yesterday"),
                    _ => strings.Date(day.First().StartedAt),
                },
                index == 0,
                [.. day.Select(Item)])),
        ];
    }

    /// <summary>더 새로운 엔진이 남긴 이름처럼 문구가 없으면 저장된 값을 그대로 보인다.</summary>
    public string TaskName(HistoryRecord record) => Known($"common.task.{record.Task}")
        ? strings.Format($"common.task.{record.Task}", record.TaskArgs)
        : record.Task;

    public HistoryDetail Detail(HistoryEntry entry)
    {
        var record = entry.Record;
        return new HistoryDetail(
            TaskName(record),
            strings.Format("history.detail.subtitle", DateAndTime(record.StartedAt)),
            Fields(entry),
            [.. entry.Steps.Select(Step)],
            record.Outcome switch
            {
                HistoryOutcome.Done => null,
                HistoryOutcome.Failed => StatusCardKind.Failed,
                HistoryOutcome.Cancelled => StatusCardKind.Neutral,
                _ => StatusCardKind.Warning,
            },
            Summary(entry),
            entry.Error is { } error && Known(error.Key) ? strings.Format(error).Split('\n')[0] : string.Empty,
            ExitCode(entry),
            entry.Command,
            [.. entry.Output.Select(line => new LogLine(LogLineKind.Plain, IsFailure(line) ? LogLevel.Error : LogLevel.Normal, line))]);
    }

    private static bool IsFailure(string line) =>
        FailureStarts.Any(start => line.StartsWith(start, StringComparison.OrdinalIgnoreCase));

    private static (HistoryMark Mark, string Key) Result(HistoryOutcome outcome) => outcome switch
    {
        HistoryOutcome.Done => (HistoryMark.Done, "common.status.done"),
        HistoryOutcome.Partial => (HistoryMark.Warning, "common.status.partial"),
        HistoryOutcome.Cancelled => (HistoryMark.Cancelled, "history.result.cancelled"),
        HistoryOutcome.ActionNeeded => (HistoryMark.Info, "history.result.action"),
        HistoryOutcome.Interrupted => (HistoryMark.Warning, "common.status.interrupted"),
        _ => (HistoryMark.Failed, "common.status.failed"),
    };

    private bool Known(string key) => strings.Get(key) != key;

    private Dictionary<string, object> DateAndTime(DateTimeOffset time) => new()
    {
        ["date"] = strings.Date(time),
        ["time"] = time.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture),
    };

    private HistoryRecordItem Item(HistoryRecord record)
    {
        const string place = "{result}";
        var name = TaskName(record);
        var (mark, key) = Result(record.Outcome);
        var result = strings.Get(key);
        var time = DateAndTime(record.StartedAt);
        var meta = strings.Format("history.item.meta", time).Split(place, 2);
        return new HistoryRecordItem(
            record.Id, name, meta[0], mark, result, meta.ElementAtOrDefault(1) ?? string.Empty,
            strings.Format("history.item.a11y", new Dictionary<string, object>(time) { ["task"] = name, ["result"] = result }));
    }

    private List<HistoryField> Fields(HistoryEntry entry)
    {
        var record = entry.Record;
        var (mark, result) = Result(record.Outcome);
        List<HistoryField> fields =
        [
            Field("history.field.result", strings.Get(result)) with { Mark = mark },
            Field("history.field.started", strings.DateTimeWithSeconds(record.StartedAt)),
        ];
        if (record.EndedAt is { } ended)
        {
            fields.Add(Field("history.field.duration", strings.Duration(ended - record.StartedAt)));
        }

        if (entry.Source is { } source)
        {
            var key = $"history.source.{source}";
            fields.Add(Field("history.field.source", Known(key) ? strings.Get(key) : source));
        }

        if (entry.Device.ValueKind == JsonValueKind.Object)
        {
            string?[] device =
            [
                entry.Device.Text("model") ?? strings.Get("common.device.model.unknown"),
                entry.Device.Text("maskedSerial"),
                entry.Device.Text("build"),
            ];
            fields.Add(Field("history.field.device", string.Join(" · ", device.Where(part => !string.IsNullOrEmpty(part)))) with { IsWide = true });
        }

        if (entry.Versions.Text("app") is { } app && entry.Versions.Text("engine") is { } engine)
        {
            fields.Add(Field(
                "history.field.version",
                strings.Format("history.version.value", new Dictionary<string, object> { ["app"] = app, ["engine"] = engine })) with
            {
                IsWide = true,
            });
        }

        foreach (var input in Inputs)
        {
            var value = input == "items"
                ? string.Join(", ", HistoryEntry.Elements(entry.Inputs, input).Select(item => strings.Get(item.ToString())))
                : entry.Inputs.Text(input);
            if (!string.IsNullOrEmpty(value))
            {
                fields.Add(Field($"history.field.input.{input}", value) with { IsWide = WideInputs.Contains(input) });
            }
        }

        return fields;
    }

    private HistoryField Field(string key, string value) => new(strings.Get(key), value);

    private HistoryStep Step(HistoryStepRecord step)
    {
        var (mark, key) = step.Status switch
        {
            "done" => (HistoryMark.Checked, "common.status.done"),
            "failed" => (HistoryMark.Failed, "common.status.failed"),
            "skipped" => (HistoryMark.None, "common.status.skipped"),
            "unknown" => (HistoryMark.Warning, "common.status.unknown"),
            "usercheck" => (HistoryMark.Info, "common.status.usercheck"),

            // 시작만 남았다. 결과를 저장하기 전에 앱이나 PC가 꺼졌다.
            _ => (HistoryMark.Unknown, "history.step.unknown"),
        };
        return new HistoryStep(strings.Format(step.Name), mark, strings.Get(key));
    }

    private string Summary(HistoryEntry entry)
    {
        switch (entry.Record.Outcome)
        {
            case HistoryOutcome.Done:
                return string.Empty;
            case HistoryOutcome.Partial:
                return strings.Get("history.error.summary.partial");
            case HistoryOutcome.Cancelled:
                return strings.Get("history.error.summary.cancelled");
            case HistoryOutcome.ActionNeeded:
                return strings.Get("history.error.summary.action");
            case HistoryOutcome.Interrupted:
                return strings.Get("history.error.summary.interrupted");
        }

        var step = entry.Steps.FirstOrDefault(step => step.Id is not null && step.Id == entry.FailedStepId)
            ?? entry.Steps.FirstOrDefault(step => step.Status == "failed");

        // 첫 단계를 시작하기 전에 실패했으면 단계 이름이 없다.
        return step is null
            ? strings.Get("common.status.failed")
            : strings.Format("history.error.summary.failed", "step", strings.Format(step.Name));
    }

    /// <summary>실패하거나 멈춘 명령 없이 단계를 떠난 기록은 0이다. 결과와 맞지 않아 보이지 않는다.</summary>
    private string? ExitCode(HistoryEntry entry)
    {
        if (entry.ExitCode is not { } code || (code == 0 && entry.Record.Outcome != HistoryOutcome.Done))
        {
            return null;
        }

        var meaning = (EngineExit)code switch
        {
            EngineExit.Done => HistoryOutcome.Done,
            EngineExit.Partial => HistoryOutcome.Partial,
            EngineExit.ActionNeeded => HistoryOutcome.ActionNeeded,
            EngineExit.Cancelled => HistoryOutcome.Cancelled,
            _ => HistoryOutcome.Failed,
        };
        return strings.Format("history.exitcode.value", new Dictionary<string, object>
        {
            ["code"] = code,
            ["meaning"] = strings.Get(Result(meaning).Key),
        });
    }
}
