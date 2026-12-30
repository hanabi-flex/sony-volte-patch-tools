using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 필수 프로그램의 대본. <c>check=</c>는 점검, <c>install=</c>은 설치와 제거가 끝나는 모양을 고른다.
/// 설치 결과는 다음 점검에 보이고, 실패하는 모양은 처음 한 번만 실패해 다시 시도까지 확인할 수 있다.
/// </summary>
internal static partial class DevEngine
{
    private const string Installed = "installed";
    private const string External = "external";
    private const string Unrecorded = "unrecorded";
    private const string Missing = "missing";
    private const string CustomMissing = "custom-missing";
    private const string RebootPending = "reboot";
    private const string CheckError = "error";

    private static readonly string CheckMode = DevOptions.Read("check") ?? "ok";
    private static readonly string InstallMode = DevOptions.Read("install") ?? "ok";
    private static readonly Dictionary<string, string> DependencyStates = InitialStates();
    private static int _dependencyChecks;
    private static int _dependencyRuns;

    /// <returns>필수 프로그램의 명령이 아니면 null.</returns>
    private static Task? RunDependencies(ScriptedSession session) => session.Command switch
    {
        "dependencies check" => CheckDependenciesAsync(session),
        "dependencies install" => ChangeDependenciesAsync(session, isInstall: true),
        "dependencies remove" => ChangeDependenciesAsync(session, isInstall: false),
        _ => null,
    };

    private static Dictionary<string, string> InitialStates()
    {
        var (driver, adb) = CheckMode switch
        {
            "missing" or "changed" or "recheck-fail" => (Missing, Missing),
            "installed" => (External, Installed),
            "unrecorded" => (Unrecorded, Installed),
            "error" => (CheckError, Installed),
            "custom" => (Missing, CustomMissing),
            "reboot" => (RebootPending, Installed),
            _ => (Installed, Installed),
        };
        return new() { ["driver"] = driver, ["adb"] = adb };
    }

    private static async Task CheckDependenciesAsync(ScriptedSession session)
    {
        _dependencyChecks++;
        await DelayOrCancelAsync(session, 0.2);
        if (CheckMode == "fail")
        {
            session.Result(1, "command-failed");
            return;
        }

        foreach (var (id, _) in DependencyStates)
        {
            session.StepStart(id, "read", $"deps.item.{id}.name", new { kind = "install" });
        }

        foreach (var id in new[] { "efstools", "magisk" })
        {
            session.StepStart(id, "read", $"deps.item.{id}.name", new { kind = "bundled" });
        }

        await DelayOrCancelAsync(session, CheckMode == "slow" ? 60 : 1);
        if (CheckMode == "recheck-fail" && _dependencyChecks % 2 == 0)
        {
            session.Result(1, "command-failed");
            return;
        }

        if (CheckMode == "changed" && _dependencyChecks == 2)
        {
            DependencyStates["adb"] = Installed;
        }

        var step = ArgumentOf(session, "for");
        string[] required = step switch
        {
            "unlock" or "unroot" or "lock" => ["adb"],
            "root" => ["adb", "magisk"],
            "efs" => ["driver", "adb", "efstools"],
            _ => [],
        };
        session.Result(0, items: DependencyStates
            .Select(pair => CheckedItem(pair.Key, pair.Value, required.Contains(pair.Key)))
            .Concat(new[] { "efstools", "magisk" }.Select(id => BundledItem(id, required.Contains(id)))));
    }

    private static object CheckedItem(string id, string state, bool required) => new
    {
        id,
        nameKey = $"deps.item.{id}.name",
        kind = "install",
        required,
        state = state switch
        {
            Installed or External or Unrecorded => "installed",
            CheckError => "error",
            _ => "missing",
        },
        reason = state == CheckError ? "timeout" : null,
        path = (id, state) switch
        {
            (_, CustomMissing) => @"D:\Tools\platform-tools\adb.exe",
            ("adb", _) => @"D:\SonyVoLTE\data\tools\platform-tools\adb.exe",
            _ => null,
        },
        source = state == CustomMissing ? "custom" : "bundle",
        needsAdmin = id != "adb",
        removable = state is Installed or Unrecorded,
        unrecorded = state == Unrecorded,
        rebootPending = state == RebootPending,
    };

    private static object BundledItem(string id, bool required) => new
    {
        id,
        nameKey = $"deps.item.{id}.name",
        kind = "bundled",
        required,
        state = "installed",
        version = id == "magisk" ? "30.7" : null,
        path = id == "magisk" ? @"D:\SonyVoLTE\util\Magisk.apk" : null,
        source = "bundle",
    };

    private static async Task ChangeDependenciesAsync(ScriptedSession session, bool isInstall)
    {
        var cancelled = WatchCancelAsync(session);
        var mode = InstallMode;
        if (_dependencyRuns++ > 0 && mode is not ("slow" or "reboot" or "unsaved"))
        {
            mode = "ok";
        }

        string[] ids = [.. session.Arguments.Where(DependencyStates.ContainsKey)];
        await session.Delay(0.5);
        if (mode is "locked" or "history" or "tool-missing" or "save-failed")
        {
            session.Result(1, mode == "history" ? "history-unwritable" : mode);
            return;
        }

        if (mode == "recheck")
        {
            DependencyStates["adb"] = isInstall ? Installed : Missing;
            session.Result(1, mode, new { mismatch = "file" });
            return;
        }

        var stepKey = isInstall ? "common.step.install" : "common.step.remove";
        var hasConsent = false;
        var stopped = false;
        var wasCancelled = false;
        List<object> items = [];
        var done = 0;
        foreach (var id in ids)
        {
            if (stopped || cancelled.IsCompleted)
            {
                wasCancelled = !stopped;
                items.Add(Item(id, "skipped"));
                continue;
            }

            session.StepStart(id, "write", stepKey);
            if (id != "adb" && !hasConsent)
            {
                session.Emit(new { type = "action", action = "admin-consent" });
                hasConsent = true;
                await Task.WhenAny(cancelled, session.Delay(mode == "slow" ? 20 : 2));
                if (cancelled.IsCompleted)
                {
                    wasCancelled = true;
                    session.StepEnd(id, "write", "skipped");
                    items.Add(Item(id, "skipped"));
                    continue;
                }
            }

            // 관리자 권한 요청을 거부하면 명령을 실행하지 않는다.
            if (mode != "uac" || id == "adb")
            {
                session.Log("command", CommandOf(id, isInstall));
            }

            await session.Delay(mode == "slow" ? 20 : 2);
            if (mode == "crash" && (id == ids[^1] || done > 0))
            {
                session.ToolTime = TimeSpan.FromSeconds(1);
                return;
            }

            var reason = mode switch
            {
                "allfail" => "command-failed",
                "uac" when id != "adb" => "uac",
                "timeout" => "timeout",
                "partial" when id == ids[^1] => "command-failed",
                "verify" or "missing" or "inuse" when id == ids[^1] => mode,
                _ => null,
            };
            if (reason is null)
            {
                var needsReboot = mode == "reboot" && id == ids[0];
                session.Log("output", "작업을 완료했습니다.");
                session.Verdict(
                    needsReboot ? "deps.reason.reboot" : isInstall ? "deps.reason.ok" : "deps.reason.remove.ok",
                    level: needsReboot ? "warning" : "ok");
                session.StepEnd(id, "write");
                DependencyStates[id] = needsReboot ? RebootPending : isInstall ? Installed : Missing;
                items.Add(Item(id, "done", rebootPending: needsReboot));
                done++;
                continue;
            }

            var status = reason == "timeout" ? "unknown" : "failed";
            var code = reason == "uac" ? 1223 : 1603;
            if (reason == "timeout")
            {
                session.Verdict(
                    "common.log.verdict.timeout",
                    new { step = new { key = stepKey, args = new { name = new { key = $"deps.item.{id}.name" } } }, seconds = 600 },
                    "error");
                stopped = true;
            }
            else
            {
                session.Verdict("common.log.verdict.exitcode", new { code }, "error");
            }

            session.StepEnd(id, "write", status);
            items.Add(Item(id, status, reason, code));
        }

        var exit = done == ids.Length ? 0
            : wasCancelled ? 4
            : done == 0 ? 1
            : 2;
        session.Result(
            exit,
            exit is 0 or 4 ? null : stopped ? "timeout" : "command-failed",
            items: items,
            cancelRequested: cancelled.IsCompleted,
            historyId: "dev-deps",
            warnings: mode == "unsaved" ? ["history-unsaved"] : null);

        object Item(string id, string status, string? reason = null, int code = 0, bool rebootPending = false) =>
            new { id, nameKey = $"deps.item.{id}.name", status, reason, args = new { code }, rebootPending };
    }

    private static string CommandOf(string id, bool isInstall) => (id, isInstall) switch
    {
        ("driver", true) => "pnputil /add-driver qcfilter.inf /install",
        ("driver", false) => "pnputil /delete-driver oem42.inf /uninstall",
        (_, true) => @"platform-tools 복사 → D:\SonyVoLTE\data\tools\platform-tools",
        _ => "adb kill-server",
    };
}
