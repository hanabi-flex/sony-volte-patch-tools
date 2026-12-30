using SonyVoLTE.Core;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Tools;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 기타 도구의 대본. 기기 목록은 <c>devices=one|none|unauthorized|fastboot|four</c>, ADB는 <c>check=missing|fail</c>로 고른다.
/// <c>shizuku=stopped|running|missing|fail</c>은 Shizuku 상태, <c>folder=ok|nosin|readonly|unsafe|failed|tadump|nomodem</c>은 폴더 검사,
/// <c>plan=input|fail</c>은 정리 계획, <c>companion=installed</c>는 Xperia Companion이다.
/// <c>run=ok|fail|partial|timeout|lost|locked|recheck|missing|crash|remain|changed|newflasher|newflasher-missing|unsaved|noapp|archived|unreadable</c>은
/// 실행이 끝나는 모양이고, 실패하는 모양은 처음 한 번만 실패해 다시 시도까지 확인할 수 있다. <c>slow=초</c>는 항목 하나에 걸리는 시간이다.
/// </summary>
internal static partial class DevEngine
{
    private static readonly string ToolEnding = DevOptions.Read("run") ?? "ok";
    private static readonly string ShizukuMode = DevOptions.Read("shizuku") ?? "stopped";
    private static readonly string FolderMode = DevOptions.Read("folder") ?? "ok";
    private static readonly string? PlanMode = DevOptions.Read("plan");
    private static readonly double ToolSeconds = double.Parse(DevOptions.Read("slow") ?? "2", System.Globalization.CultureInfo.InvariantCulture);
    private static bool _hasToolFailed;
    private static bool _isShizukuStarted;

    /// <returns>이 화면의 명령이 아니면 null.</returns>
    private static Task? RunTools(ScriptedSession session) => DevOptions.Page != AppPage.Tools ? null : session.Command switch
    {
        "dependencies check" => CheckToolsAsync(session),
        "tools optimize-apps" => OptimizeAsync(session),
        "apk install" => InstallApksAsync(session),
        "tools shizuku-status" => ShizukuStatusAsync(session),
        "plan tools shizuku-start" => ShizukuPlanAsync(session),
        "tools shizuku-start" => StartShizukuAsync(session),
        "firmware inspect-folder" => InspectFolderAsync(session),
        "plan firmware prepare-update" => PreparePlanAsync(session),
        "firmware prepare-update" => PrepareUpdateAsync(session),
        _ => null,
    };

    private static string TakeToolEnding()
    {
        var ending = _hasToolFailed ? "ok" : ToolEnding;
        _hasToolFailed = true;
        return ending;
    }

    /// <summary>시작하기 전에 끝나는 모양이면 결과를 내고 true.</summary>
    private static bool EndsEarly(ScriptedSession session, string ending)
    {
        var reason = ending switch
        {
            "locked" => "locked",
            "recheck" => "device-not-found",
            "missing" => "tool-missing",
            _ => null,
        };
        if (reason is not null)
        {
            session.Result(1, reason);
        }

        return reason is not null;
    }

    private static string[]? ToolWarnings(string ending) => ending == "unsaved" ? ["history-unsaved"] : null;

    private static async Task CheckToolsAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.5);
        if (CheckMode == "fail")
        {
            session.Result(1, "command-failed");
            return;
        }

        // 목록이 없어진 파일로 보지 않게 빈 파일을 만들어 둔다.
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "SonyVoLTE-dev")).FullName;
        var magisk = Path.Combine(folder, "Magisk-30.7(30700).apk");
        if (!File.Exists(magisk))
        {
            await File.WriteAllBytesAsync(magisk, []);
        }

        session.Result(0, items: new object[]
        {
            new { id = "adb", nameKey = "deps.item.adb.name", kind = "install", required = false, state = CheckMode == "missing" ? "missing" : "installed" },
            new { id = "magisk", nameKey = "deps.item.magisk.name", kind = "bundled", required = false, state = "installed", path = magisk, source = "bundle" },
        });
    }

    private static async Task OptimizeAsync(ScriptedSession session)
    {
        var ending = TakeToolEnding();
        if (EndsEarly(session, ending))
        {
            return;
        }

        var cancelled = WatchCancelAsync(session);
        var commands = new[] { ("bg-dexopt-job", "adb shell cmd package bg-dexopt-job"), ("compile", "adb shell cmd package compile -m everything -f -a") };
        var statuses = commands.ToDictionary(command => command.Item1, _ => "skipped");
        string? reason = null;
        for (var index = 0; index < commands.Length; index++)
        {
            var (id, text) = commands[index];
            session.StepStart(id, "write", "common.step.optimize", new { current = index + 1, total = 2 }, "dev-tools");
            session.Log("command", text);
            await session.Delay(ToolSeconds);
            if (ending == "crash")
            {
                return;
            }

            if (index == 1 && ending is "fail" or "partial" or "timeout" or "lost" && index == 1)
            {
                statuses[id] = ending is "timeout" or "lost" ? "unknown" : "failed";
                EndToolStep(session, id, ending, "common.step.optimize", new { current = 2, total = 2 });
                session.Result(2, ToolReason(ending), items: Items());
                return;
            }

            if (index == 1 && ending is "archived" or "unreadable" && index == 1)
            {
                statuses[id] = "failed";
                session.Log("output", "Error: Unable to get package com.example.app", "error");
                EndToolStep(session, id, ending, "common.step.optimize", new { current = 2, total = 2 });
                reason = $"app-{ending}";
                session.Result(2, reason, items: Items());
                return;
            }

            session.Log("output", index == 0 ? "Success" : "Success\nDone");
            statuses[id] = "done";
            session.StepEnd(id, "write");
            if (cancelled.IsCompleted && index == 0)
            {
                session.Result(4, items: Items(), cancelRequested: true);
                return;
            }
        }

        session.Result(0, items: Items(), warnings: ToolWarnings(ending));

        object Items() => statuses.Select(pair => new
        {
            id = pair.Key,
            nameKey = "common.step.optimize",
            status = pair.Value,
            reason = pair.Value == "failed" ? reason : null,
            args = new { package = "com.example.app", name = ending == "archived" ? "예시 앱" : null },
        }).ToArray();
    }

    private static string ToolReason(string ending) => ending switch
    {
        "timeout" => "timeout",
        "lost" => "device-lost",
        _ => "command-failed",
    };

    private static void EndToolStep(ScriptedSession session, string id, string ending, string nameKey, object args)
    {
        if (ending is "timeout" or "lost")
        {
            var step = new { key = nameKey, args };
            session.Verdict(
                ending == "timeout" ? "common.log.verdict.timeout" : "common.log.verdict.devicelost",
                ending == "timeout" ? new { step, seconds = id.StartsWith("apk", StringComparison.Ordinal) ? 120 : 600 } : new { step },
                "error");
            session.StepEnd(id, "write", "unknown");
            return;
        }

        session.Verdict("common.log.verdict.exitcode", new { code = 1 }, "error");
        session.StepEnd(id, "write", "failed");
    }

    private static async Task InstallApksAsync(ScriptedSession session)
    {
        var ending = TakeToolEnding();
        if (EndsEarly(session, ending))
        {
            return;
        }

        var cancelled = WatchCancelAsync(session);
        var files = session.Arguments.Where(argument => argument.StartsWith("--file=", StringComparison.Ordinal))
            .Select(argument => Path.GetFileName(argument[7..])).ToArray();
        const string RefusalCode = "INSTALL_FAILED_UPDATE_INCOMPATIBLE";
        var statuses = files.Select(_ => "skipped").ToArray();
        for (var index = 0; index < files.Length; index++)
        {
            var id = $"apk{index + 1}";
            var isLast = index == files.Length - 1;
            session.StepStart(id, "write", "common.step.install", new { name = files[index] }, "dev-tools");
            session.Log("command", $"adb install \"{files[index]}\"");
            await session.Delay(ToolSeconds);
            if (ending == "crash")
            {
                return;
            }

            if (ending is "timeout" or "lost" && index == 0)
            {
                statuses[index] = "unknown";
                EndToolStep(session, id, ending, "common.step.install", new { name = files[index] });
                session.Result(1, ToolReason(ending), items: Items());
                return;
            }

            if (ending == "fail" || (ending == "partial" && isLast))
            {
                statuses[index] = "failed";
                session.Log("output", $"adb: failed to install {files[index]}: Failure [{RefusalCode}]", "error");
                EndToolStep(session, id, ending, "common.step.install", new { name = files[index] });
            }
            else
            {
                statuses[index] = "done";
                session.Log("output", "Performing Streamed Install\nSuccess");
                session.StepEnd(id, "write");
            }

            session.Progress(id, (index + 1.0) / files.Length, index + 1, files.Length);
            if (cancelled.IsCompleted && !isLast)
            {
                session.Result(4, items: Items(), cancelRequested: true);
                return;
            }
        }

        var failed = statuses.Count(status => status == "failed");
        session.Result(
            failed == 0 ? 0 : failed == files.Length ? 1 : 2, failed == 0 ? null : "command-failed", items: Items(), warnings: ToolWarnings(ending));

        object Items() => files.Select((file, index) => new
        {
            id = $"apk{index + 1}",
            nameKey = "common.step.install",
            args = new { name = file, code = statuses[index] == "failed" ? RefusalCode : null },
            status = statuses[index],
            reason = statuses[index] switch { "failed" => "command-failed", "unknown" => ToolReason(ending), _ => null },
        }).ToArray();
    }

    private static async Task ShizukuStatusAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.6);
        if (ShizukuMode == "fail")
        {
            session.Result(1, "command-failed");
            return;
        }

        var isInstalled = ShizukuMode != "missing";
        session.Result(0, data: new
        {
            installed = isInstalled,
            running = isInstalled && (ShizukuMode == "running" || _isShizukuStarted),
            version = isInstalled ? "13.5.4" : null,
        });
    }

    private static async Task ShizukuPlanAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.2);
        session.Result(0, data: new { commands = new[] { ShizukuCommand } });
    }

    private const string ShizukuCommand =
        "adb shell sh /storage/emulated/0/Android/data/moe.shizuku.privileged.api/start.sh";

    private static async Task StartShizukuAsync(ScriptedSession session)
    {
        var ending = TakeToolEnding();
        if (EndsEarly(session, ending))
        {
            return;
        }

        var cancelled = WatchCancelAsync(session);
        session.StepStart("shizuku", "read", "common.step.shizuku", historyId: "dev-tools");
        session.Log("command", ShizukuCommand);
        await Task.WhenAny(cancelled, session.Delay(ToolSeconds));
        if (cancelled.IsCompleted)
        {
            session.StepEnd("shizuku", "read", "skipped");
            session.Result(4, cancelRequested: true);
            return;
        }

        if (ending == "crash")
        {
            return;
        }

        session.Log("output", "info: start.sh begin\ninfo: starter begin");
        _isShizukuStarted = ending == "ok";
        session.StepEnd("shizuku", "read", _isShizukuStarted ? "done" : "failed");
        session.Result(
            _isShizukuStarted ? 0 : 1,
            _isShizukuStarted ? null : "not-applied",
            args: ending == "noapp" ? new { cause = "missing" } : null);
    }

    private static async Task InspectFolderAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, ToolSeconds / 2);
        if (FolderMode == "failed")
        {
            session.Result(5, "folder-unusable");
            return;
        }

        session.Result(0, data: new
        {
            check = FolderMode is "nosin" or "readonly" or "unsafe" ? FolderMode : "ok",
            sinCount = FolderMode == "nosin" ? 0 : 42,
            modemCount = FolderMode == "nomodem" ? 0 : 2,
            dspCount = 1,
            hasTaDump = FolderMode == "tadump",
        });
    }

    private static readonly (string Option, string Pattern, int Count)[] DeletePatterns =
    [
        ("--keep-data", "*.ta", 3),
        ("--keep-data", "userdata*.sin", 1),
        ("modem", "modem*.sin", 2),
        ("dsp", "dsp*.sin", 1),
    ];

    private static async Task PreparePlanAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.5);
        if (PlanMode is not null)
        {
            session.Result(PlanMode == "input" ? 5 : 1, PlanMode == "input" ? "folder-unusable" : "command-failed");
            return;
        }

        session.Result(0, data: new
        {
            deletes = ChosenPatterns(session).SelectMany(row => Enumerable.Range(1, row.Count)
                .Select(number => new { path = row.Pattern.Replace("*", $"_{number}", StringComparison.Ordinal), bytes = 1024, pattern = row.Pattern })).ToArray(),
            deleteFiles = 46,
            deleteDirs = 2,
            keeps = new[] { new { pattern = "modem*.sin", count = 2 }, new { pattern = "dsp*.sin", count = 1 } },
            planHash = "3333333ddddddddddddddddddddddddddddddddd",
        });
    }

    private static (string Option, string Pattern, int Count)[] ChosenPatterns(ScriptedSession session) =>
    [
        .. DeletePatterns.Where(row => session.Arguments.Any(argument =>
            argument == row.Option || (argument.StartsWith("--exclude=", StringComparison.Ordinal) && argument.Contains(row.Option, StringComparison.Ordinal)))),
    ];

    private static async Task PrepareUpdateAsync(ScriptedSession session)
    {
        var ending = TakeToolEnding();
        if (EndsEarly(session, ending))
        {
            return;
        }

        if (ending == "changed")
        {
            session.Result(5, "plan-changed");
            return;
        }

        var cancelled = WatchCancelAsync(session);
        var isKeepOnly = session.Arguments.Contains("--keep-only=modem,dsp");
        var hasNewflasher = session.Arguments.Contains("--newflasher");
        var options = isKeepOnly
            ? [("delete", "common.step.prepare", "*")]
            : ChosenPatterns(session).GroupBy(row => row.Option)
                .Select(group => (group.Key.TrimStart('-'), "common.step.prepare.delete", string.Join(", ", group.Select(row => row.Pattern)))).ToArray();
        List<object> items = [];
        List<object> deleted = [];
        var total = options.Length + (hasNewflasher ? 1 : 0);
        for (var index = 0; index < options.Length; index++)
        {
            var (id, nameKey, pattern) = options[index];
            session.StepStart(id, "write", nameKey, new { pattern }, "dev-tools");
            await session.Delay(ToolSeconds);
            if (ending == "crash")
            {
                return;
            }

            if (isKeepOnly && (cancelled.IsCompleted || ending is "remain" or "timeout"))
            {
                var isStopped = cancelled.IsCompleted;
                var status = ending == "timeout" ? "unknown" : "failed";
                session.Log("output", "boot_X-FLASH-ALL-C93B.sin 삭제");
                session.StepEnd(id, "write", status);
                items.Add(Item(id, nameKey, pattern, isStopped ? "skipped" : status));
                AddNewflasher("skipped");
                session.Result(
                    isStopped ? 4 : 2,
                    isStopped ? null : ending == "timeout" ? "timeout" : "command-failed",
                    items: items,
                    data: new { deletedFiles = 20, deletedDirs = 0, remaining = 26 },
                    cancelRequested: isStopped);
                return;
            }

            foreach (var row in DeletePatterns.Where(row => row.Option.TrimStart('-') == id))
            {
                deleted.Add(new { pattern = row.Pattern, count = row.Count });
                for (var number = 1; number <= row.Count; number++)
                {
                    session.Log("output", row.Pattern.Replace("*", row.Count > 1 ? $"_{number}" : string.Empty, StringComparison.Ordinal) + " 삭제");
                }
            }

            session.StepEnd(id, "write");
            session.Progress(id, (index + 1.0) / total, index + 1, total);
            items.Add(Item(id, nameKey, pattern, "done"));
            if (cancelled.IsCompleted && index + 1 < total)
            {
                items.AddRange(options[(index + 1)..].Select(option => Item(option.Item1, option.Item2, option.Item3, "skipped")));
                AddNewflasher("skipped");
                session.Result(4, items: items, data: Data(), cancelRequested: true);
                return;
            }
        }

        var isPrepared = ending is not ("newflasher" or "newflasher-missing");
        if (hasNewflasher)
        {
            session.StepStart(ToolResult.NewflasherId, "write", "common.step.prepare.newflasher", historyId: "dev-tools");
            await session.Delay(ToolSeconds);
            session.Log("output", isPrepared ? "newflasher.exe 준비" : "newflasher.exe: 파일을 쓸 수 없습니다", isPrepared ? "normal" : "error");
            session.StepEnd(ToolResult.NewflasherId, "write", isPrepared ? "done" : "failed");
            AddNewflasher(isPrepared ? "done" : "failed", ending == "newflasher-missing" ? "tool-missing" : "command-failed");
        }

        session.Result(
            isPrepared ? 0 : options.Length > 0 ? 2 : 1,
            isPrepared ? null : ending == "newflasher-missing" ? "tool-missing" : "command-failed",
            items: items,
            data: Data(),
            warnings: ToolWarnings(ending));

        void AddNewflasher(string status, string? reason = null)
        {
            if (hasNewflasher)
            {
                items.Add(new { id = ToolResult.NewflasherId, nameKey = "common.step.prepare.newflasher", status, reason = status == "failed" ? reason : null });
            }
        }

        object Data() => isKeepOnly
            ? new
            {
                kept = new[] { new { pattern = "modem*.sin", count = 2 }, new { pattern = "dsp*.sin", count = 1 } },
                deletedFiles = 46,
                deletedDirs = 2,
                remaining = 0,
            }
            : new { deleted };

        static object Item(string id, string nameKey, string pattern, string status) => new { id, nameKey, args = new { pattern }, status };
    }
}

/// <summary><c>companion=installed</c>이면 설치된 것으로 답한다. 실행은 <see cref="DevDesktop"/>이 흉내 낸다.</summary>
internal sealed class DevCompanion : IXperiaCompanion
{
    public string? Find() => DevOptions.Read("companion") == "installed" ? @"C:\Sony\Xperia Companion\Xperia Companion.exe" : null;
}
