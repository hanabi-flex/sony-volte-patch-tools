using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SonyVoLTE.Core.Engine;

/// <summary>엔진과 주고받는 한 줄짜리 JSON을 읽고 쓴다.</summary>
public static class EngineMessage
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Cancel { get; } = Write(new { type = "cancel" });

    /// <summary>언락과 락을 <see cref="Resume"/>을 받을 때까지 시작하지 않게 한다. 다른 명령은 무시한다.</summary>
    public static string Hold { get; } = Write(new { type = "hold" });

    public static string Resume { get; } = Write(new { type = "resume" });

    public static string ActionDone(string action) => Write(new { type = "action-done", action });

    /// <summary>언락 코드는 명령줄에 보이지 않게 표준 입력으로만 보낸다.</summary>
    public static string UnlockCode(string code) => Write(new { type = "unlock-code", code });

    /// <summary>문구의 인자. 값이 문구이면 이벤트와 같게 <c>key</c>와 <c>args</c>로 적는다.</summary>
    public static string WriteArgs(IReadOnlyDictionary<string, object> args) => Write(ToPlain(args));

    /// <summary>모르는 이벤트, JSON이 아닌 줄과 꼭 있어야 할 값이 없는 줄은 null이다.</summary>
    public static EngineEvent? Parse(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            return Text(root, "type") switch
            {
                "step" => ParseStep(root),
                "log" => ParseLog(root),
                "progress" => new ProgressEvent(
                    Required(root, "id"), Number(root, "value"), (int?)Number(root, "current"), (int?)Number(root, "total")),
                "action" => new ActionEvent(Required(root, "action"), Args(root)),
                "result" => new ResultEvent(ParseResult(root)),
                _ => null,
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            return null;
        }
    }

    private static StepEvent ParseStep(JsonElement root) => new(
        Required(root, "id"),
        Required(root, "phase") == "start",
        Text(root, "kind") == "write" ? EngineTaskKind.Write : EngineTaskKind.Read,
        Text(root, "nameKey"),
        Args(root),
        Text(root, "status"),
        Text(root, "historyId"));

    private static LogEvent ParseLog(JsonElement root)
    {
        var kind = Text(root, "line") switch
        {
            "command" => LogLineKind.Command,
            "check" => LogLineKind.Check,
            "verdict" => LogLineKind.Verdict,
            _ => LogLineKind.Output,
        };
        var level = Text(root, "level") switch
        {
            "ok" => LogLevel.Ok,
            "warning" => LogLevel.Warning,
            "error" => LogLevel.Error,
            _ => LogLevel.Normal,
        };
        var key = Text(root, "key");
        return new LogEvent(new LogLine(kind, level, key is null ? Text(root, "text") ?? string.Empty : null, key, Args(root)));
    }

    private static EngineResult ParseResult(JsonElement root)
    {
        var exit = root.GetProperty("exitCode").GetInt32();
        return new EngineResult
        {
            Command = Text(root, "command") ?? string.Empty,
            Exit = Enum.IsDefined((EngineExit)exit) ? (EngineExit)exit : EngineExit.Failed,
            Reason = Text(root, "reason"),
            Args = Args(root),
            Items = [.. Elements(root, "items").Where(item => item.ValueKind == JsonValueKind.Object).Select(ParseItem)],
            CancelRequested = root.TryGetProperty("cancelRequested", out var cancel) && cancel.ValueKind == JsonValueKind.True,
            HistoryId = Text(root, "historyId"),
            Warnings = [.. Elements(root, "warnings").Select(AsText)],
            Data = root.TryGetProperty("data", out var data) ? data.Clone() : default,
        };
    }

    private static EngineItem ParseItem(JsonElement item) => new(
        Text(item, "id") ?? string.Empty,
        Text(item, "nameKey"),
        Args(item),
        Text(item, "status"),
        Text(item, "reason"),
        item.Clone());

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Required(JsonElement parent, string name) =>
        Text(parent, name) ?? throw new FormatException(name);

    private static double? Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static IEnumerable<JsonElement> Elements(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    /// <summary>문구의 인자. 저장된 작업 기록도 이벤트와 같은 형식이다.</summary>
    /// <exception cref="FormatException">인자로 넣은 문구에 키가 없다.</exception>
    internal static Dictionary<string, object> Args(JsonElement parent, string name = "args")
    {
        var args = new Dictionary<string, object>(StringComparer.Ordinal);
        if (parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in value.EnumerateObject().Where(entry => entry.Value.ValueKind != JsonValueKind.Null))
            {
                args[entry.Name] = entry.Value.ValueKind == JsonValueKind.Object
                    ? new Message(Required(entry.Value, "key"), Args(entry.Value))
                    : AsText(entry.Value);
            }
        }

        return args;
    }

    private static Dictionary<string, object> ToPlain(IReadOnlyDictionary<string, object> args) =>
        args.ToDictionary(entry => entry.Key, entry => ToPlain(entry.Value));

    private static object ToPlain(object value) => value switch
    {
        Message { Args: { } args } message => new { key = message.Key, args = ToPlain(args) },
        Message message => new { key = message.Key },
        _ => value.ToString() ?? string.Empty,
    };

    private static string AsText(JsonElement value) => value.ToString();

    private static string Write(object message) => JsonSerializer.Serialize(message, WriteOptions);
}
