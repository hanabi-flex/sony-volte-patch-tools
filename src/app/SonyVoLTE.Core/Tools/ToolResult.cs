using System.Text.Json;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tools;

/// <summary>실행 하나의 입력. 실행하는 동안과 <c>다시 시도</c>에서 바뀌지 않는다.</summary>
public sealed record ToolRun(ToolKind Tool)
{
    /// <summary>대상 기기. PC 작업이면 null이다.</summary>
    public string? Serial { get; init; }

    /// <summary>설치할 APK의 경로.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    public PrepareOptions? Options { get; init; }

    public static string ApkId(int index) => $"apk{index + 1}";
}

/// <summary>항목별 결과의 한 항목. 명령, 파일과 패턴의 이름은 번역하지 않는다.</summary>
/// <param name="Name">번역할 이름이나 문장이면 <see cref="Message"/>.</param>
/// <param name="StatusKey">이름 뒤에 붙일 상태. 문장이면 null이다.</param>
public sealed record ToolResultItem(object Name, string? StatusKey = null);

/// <summary>실행이 끝난 화면(<c>V05-01-010</c>, <c>V05-01-011</c>)의 내용.</summary>
public sealed record ToolResult(StatusLineKind Kind, Message Text)
{
    /// <summary>newflasher 준비 단계의 id.</summary>
    public const string NewflasherId = "newflasher";

    private const string Done = "done";

    private static readonly string[] OptimizeCommands = ["bg-dexopt-job", "compile"];

    public IReadOnlyList<ToolResultItem> Items { get; init; } = [];

    /// <summary>확인할 내용.</summary>
    public IReadOnlyList<Message> Causes { get; init; } = [];

    /// <summary>newflasher를 직접 준비하는 가이드를 함께 보인다.</summary>
    public bool ShowsGuideLink { get; init; }

    /// <summary>newflasher를 폴더에 넣었다.</summary>
    public bool HasNewflasher { get; init; }

    /// <summary>다시 시도할 실행. 다시 시도할 수 없으면 null이다.</summary>
    public ToolRun? Retry { get; init; }

    /// <param name="time">걸린 시간. 업데이트 후 최적화만 쓴다.</param>
    public static ToolResult Create(ToolRun run, EngineResult result, string time)
    {
        var newflasher = run.Tool == ToolKind.PrepareUpdate ? result.Items.FirstOrDefault(item => item.Id == NewflasherId) : null;
        if (result.IsDone)
        {
            return new ToolResult(StatusLineKind.Done, DoneText(run.Tool, time))
            {
                // 최적화와 Shizuku는 결과 문구만으로 충분하다.
                Items = run.Tool is ToolKind.Apk or ToolKind.PrepareUpdate ? ItemsOf(run, result) : [],
                HasNewflasher = newflasher is { Status: Done },
            };
        }

        var isNewflasherOnly = newflasher is { Status: "failed" }
            && result.Reason != EngineResult.EngineExitReason
            && result.Items.All(item => item == newflasher || item.Status == Done)
            && Remaining(run, result) == 0;
        var kind = result.Exit is EngineExit.Partial or EngineExit.Cancelled ? StatusLineKind.Warning : StatusLineKind.Failed;
        var retry = result.Exit == EngineExit.Cancelled ? null : RetryOf(run, result, isNewflasherOnly);
        var text = result.Reason == EngineResult.EngineExitReason && retry is null
            ? new Message("common.run.engine.finished")
            : FailedText(run.Tool, result, newflasher);
        return new ToolResult(kind, text)
        {
            Items = ItemsOf(run, result),
            Causes = CausesOf(run, result, newflasher),
            ShowsGuideLink = result.Exit != EngineExit.Cancelled && newflasher is { Status: "failed" },
            Retry = retry,
        };
    }

    private static Message DoneText(ToolKind tool, string time) => tool switch
    {
        ToolKind.Optimize => new Message("tools.optimize.result.ok", new Dictionary<string, object> { ["time"] = time }),
        ToolKind.Apk => new Message("tools.apk.result.ok"),
        ToolKind.Shizuku => new Message("tools.shizuku.result.ok"),
        _ => new Message("tools.update.result.ok"),
    };

    private static Message FailedText(ToolKind tool, EngineResult result, EngineItem? newflasher)
    {
        if (result.Exit == EngineExit.Cancelled)
        {
            return new Message("tools.fail.stopped");
        }

        // 고른 newflasher만 쓸 수 없을 때는 이유를 확인할 내용에 둔다.
        var isShared = result.Reason switch
        {
            "locked" or "history-unwritable" or EngineResult.EngineExitReason => true,
            "tool-missing" => newflasher is not { Status: "failed" },
            "timeout" or "device-lost" => tool is ToolKind.Optimize or ToolKind.Apk,
            _ => false,
        };
        return new Message(result.Reason switch
        {
            _ when isShared => RunFailure.BodyKey(result.Reason)!,
            "recheck" or "device-not-found" or "device-other-mode" or "device-other-serial" or "unauthorized" => "common.device.failed.title",
            "not-applied" when tool == ToolKind.Shizuku =>
                IsShizukuMissing(result) ? "tools.shizuku.need.app" : "tools.shizuku.error.start",
            _ => result.Exit == EngineExit.Partial ? "tools.fail.partial" : "tools.fail.title",
        });
    }

    private static IReadOnlyList<ToolResultItem> ItemsOf(ToolRun run, EngineResult result) => run switch
    {
        // 엔진이 도중에 끝나면 시작하지 않은 항목은 결과에 없다.
        _ when result.Items.Count == 0 && run.Tool != ToolKind.PrepareUpdate => [],
        { Tool: ToolKind.Optimize } =>
            [.. OptimizeCommands.Select(id => new ToolResultItem(id, StatusKey(StatusOf(result, id))))],
        { Tool: ToolKind.Apk } =>
            [.. run.Files.Select((file, index) => ApkItem(Path.GetFileName(file), StatusOf(result, ToolRun.ApkId(index))))],
        { Tool: ToolKind.PrepareUpdate, Options: { KeepOnly: true, IsNewflasherRetry: false } } => KeepOnlyItems(result),
        { Tool: ToolKind.PrepareUpdate } =>
        [
            .. PrepareOptions.Rows(result, "deleted").Select(row => new ToolResultItem(PrepareOptions.Count(
                "tools.update.result.item", PrepareOptions.Text(row, "pattern"), PrepareOptions.Number(row, "count")))),
            .. NotDone(result.Items),
        ],
        _ => [],
    };

    private static IReadOnlyList<ToolResultItem> KeepOnlyItems(EngineResult result)
    {
        List<ToolResultItem> items = [];
        if (result.IsDone)
        {
            items.AddRange(PrepareOptions.Rows(result, "kept").Select(row => new ToolResultItem(PrepareOptions.Count(
                "tools.update.result.kept", PrepareOptions.Text(row, "pattern"), PrepareOptions.Number(row, "count")))));
        }

        if (result.DataValue("deletedFiles").ValueKind == JsonValueKind.Number)
        {
            items.Add(new(new Message("tools.update.result.deleted", new Dictionary<string, object>
            {
                ["files"] = PrepareOptions.Number(result.Data, "deletedFiles"),
                ["dirs"] = PrepareOptions.Number(result.Data, "deletedDirs"),
            })));
        }

        if (PrepareOptions.Number(result.Data, "remaining") is > 0 and var remaining)
        {
            items.Add(new(new Message("tools.update.result.remain", new Dictionary<string, object> { ["count"] = remaining })));
        }

        // 지우지 못한 파일은 남은 수로 보인다.
        items.AddRange(NotDone(result.Items.Where(item => item.Id == NewflasherId || item.Status == "unknown")));
        return items;
    }

    private static IEnumerable<ToolResultItem> NotDone(IEnumerable<EngineItem> items) => items
        .Where(item => item.Status != Done)
        .Select(item => new ToolResultItem(
            item.Id == NewflasherId ? new Message("tools.update.opt.newflasher")
                : item.NameKey is { } key ? new Message(key, item.Args)
                : item.Id,
            StatusKey(item.Status)));

    private static ToolResultItem ApkItem(string file, string status) => status == "unknown"
        ? new ToolResultItem(file, StatusKey(status))
        : new ToolResultItem(new Message(
            status switch
            {
                Done => "tools.apk.result.item.ok",
                "failed" => "tools.apk.result.item.fail",
                _ => "tools.apk.result.item.skip",
            },
            new Dictionary<string, object> { ["file"] = file }));

    private static string StatusOf(EngineResult result, string id) =>
        result.Items.FirstOrDefault(item => item.Id == id)?.Status ?? "skipped";

    private static string StatusKey(string? status) => status switch
    {
        Done => "common.status.done",
        "failed" => "common.status.failed",
        "unknown" => "common.status.unknown",
        _ => "common.status.skipped",
    };

    private static int Remaining(ToolRun run, EngineResult result) =>
        run.Options is { KeepOnly: true } ? PrepareOptions.Number(result.Data, "remaining") : 0;

    private static bool IsShizukuMissing(EngineResult result) =>
        result.Reason == "not-applied" && result.Args.GetValueOrDefault("cause") is "missing";

    private static IReadOnlyList<Message> CausesOf(ToolRun run, EngineResult result, EngineItem? newflasher)
    {
        // 기기는 연결되어 있으므로 연결을 확인하라는 공통 원인은 넣지 않는다.
        if (result.Items.Select(UnreadableApp).FirstOrDefault(cause => cause is not null) is { } unreadable)
        {
            return [unreadable];
        }

        var causes = CauseKeys(run, result, newflasher).Select(key => new Message(key));
        var refused = result.Exit == EngineExit.Cancelled ? [] : RefusedApks(run, result);
        if (refused.Count == 0)
        {
            return [.. causes];
        }

        // 거부한 기기는 연결되어 있으므로 다른 실패가 함께 있을 때만 공통 원인을 이어 보인다.
        var hasOther = result.Items.Any(item => item.Status is "failed" or "unknown" && RefusalCode(item) is null);
        return [.. refused, new Message("tools.apk.cause.file"), .. hasOther ? causes : []];
    }

    /// <summary>기기가 설치를 거부한 파일마다 한 줄.</summary>
    private static List<Message> RefusedApks(ToolRun run, EngineResult result)
    {
        List<Message> refused = [];
        for (var index = 0; run.Tool == ToolKind.Apk && index < run.Files.Count; index++)
        {
            if (result.Items.FirstOrDefault(item => item.Id == ToolRun.ApkId(index)) is { } item && RefusalCode(item) is { } code)
            {
                refused.Add(new Message("tools.apk.error.refused", new Dictionary<string, object>
                {
                    ["file"] = Path.GetFileName(run.Files[index]),
                    ["code"] = code,
                }));
            }
        }

        return refused;
    }

    /// <summary>기기가 설치를 거부하며 알린 Android의 코드. 그런 실패가 아니면 null이다.</summary>
    private static string? RefusalCode(EngineItem item) =>
        item is { Status: "failed", Reason: "command-failed" }
            && item.Args.GetValueOrDefault("code") is string code
            && code.StartsWith("INSTALL_", StringComparison.Ordinal)
            ? code
            : null;

    /// <summary>정보를 읽지 못해 최적화를 막은 앱. 그런 실패가 아니면 null이다.</summary>
    private static Message? UnreadableApp(EngineItem item)
    {
        var key = item.Reason switch
        {
            "app-archived" => "tools.optimize.error.archived",
            "app-unreadable" => "tools.optimize.error.package",
            _ => null,
        };
        if (key is null || item.Args.GetValueOrDefault("package") is not string package)
        {
            return null;
        }

        var app = item.Args.GetValueOrDefault("name") is string { Length: > 0 } name ? $"{name} ({package})" : package;
        return new Message(key, new Dictionary<string, object> { ["app"] = app });
    }

    private static IReadOnlyList<string> CauseKeys(ToolRun run, EngineResult result, EngineItem? newflasher)
    {
        var isCancelled = result.Exit == EngineExit.Cancelled;
        if (run.Tool != ToolKind.PrepareUpdate)
        {
            return isCancelled || IsShizukuMissing(result) ? [] : ["common.cause.connect", "common.cause.debug"];
        }

        List<string> causes = [];
        if (Remaining(run, result) > 0)
        {
            causes.Add("tools.update.error.remain");
        }

        if (result.Reason is "plan-changed" or "folder-unusable")
        {
            causes.Add("tools.update.error.changed");
        }

        if (!isCancelled && newflasher is { Status: "failed" })
        {
            causes.Add(newflasher.Reason == "tool-missing" ? "tools.update.error.newflasher.missing" : "tools.update.error.newflasher");
        }

        return causes;
    }

    private static ToolRun? RetryOf(ToolRun run, EngineResult result, bool isNewflasherOnly) => run.Tool switch
    {
        ToolKind.Apk when run.Files.Where((_, index) => StatusOf(result, ToolRun.ApkId(index)) != Done).ToList() is { Count: > 0 } files =>
            run with { Files = files },
        // 모두 설치한 뒤에 실패했다.
        ToolKind.Apk => null,
        ToolKind.PrepareUpdate => isNewflasherOnly ? run with { Options = run.Options! with { IsNewflasherRetry = true } } : null,
        _ => run,
    };
}
