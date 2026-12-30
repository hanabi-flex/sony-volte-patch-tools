using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// Pixel IMS 설정의 대본. EFS 패치와 기타 도구가 함께 쓴다.
/// <list type="bullet">
/// <item><c>pixelims=</c> 처음 상태: <c>none</c>(아무것도 없음), <c>partial</c>(기본값. Shizuku만 설치됨), <c>older</c>, <c>ready</c>,
/// <c>newer</c>, <c>noversion</c>(버전을 읽지 못함), <c>unread</c>(상태를 읽지 못함), <c>slow</c></item>
/// <item><c>setup=</c> 설치 및 활성화: <c>slow</c>(내려받기가 끝나지 않음), <c>slowinstall</c>, <c>network</c>, <c>hash</c>, <c>refused</c>, <c>start</c>,
/// <c>device</c>, <c>serial</c>, <c>locked</c>, <c>crash</c>, <c>unsaved</c>. 처음 한 번만 그렇고 다시 시도하면 성공한다.</item>
/// </list>
/// </summary>
internal static partial class DevEngine
{
    private const string PixelImsVersion = "1.3.2";

    private static readonly string PixelIms = DevOptions.Read("pixelims") ?? "partial";
    private static string _setup = DevOptions.Read("setup") ?? "ok";
    private static bool _hasShizuku = PixelIms != "none";
    private static bool _isShizukuRunning = PixelIms is "ready" or "newer" or "noversion";

    // 설치된 버전. 설치되지 않았으면 null이고 읽지 못했으면 비어 있다.
    private static string? _pixelIms = PixelIms switch
    {
        "older" => "1.3.0",
        "ready" => PixelImsVersion,
        "newer" => "1.4.0",
        "noversion" => string.Empty,
        _ => null,
    };

    /// <returns>이 화면의 명령이 아니면 null.</returns>
    private static Task? RunPixelIms(ScriptedSession session) => session.Command switch
    {
        "tools pixelims-status" => PixelImsStatusAsync(session),
        "tools pixelims-setup" => SetUpPixelImsAsync(session),
        _ => null,
    };

    private static object PixelImsFields() => new
    {
        device = TargetDevice("adb"),
        shizuku = new { installed = _hasShizuku, running = _isShizukuRunning, version = _hasShizuku ? "13.6.0" : null },
        pixelIms = new
        {
            installed = _pixelIms is not null,
            version = string.IsNullOrEmpty(_pixelIms) ? null : _pixelIms,
            expected = PixelImsVersion,
            state = _pixelIms switch
            {
                null => "missing",
                "" => null,
                var version => string.CompareOrdinal(version, PixelImsVersion) switch { < 0 => "older", 0 => "same", _ => "newer" },
            },
        },
    };

    private static async Task PixelImsStatusAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, PixelIms == "slow" ? 60 : 0.8);
        if (PixelIms == "unread")
        {
            session.Result(1, "command-failed");
            return;
        }

        session.Result(0, data: PixelImsFields());
    }

    private static async Task SetUpPixelImsAsync(ScriptedSession session)
    {
        var ending = _setup;
        _setup = "ok";
        if (ending == "locked")
        {
            await session.Delay(0.3);
            session.Result(1, "locked");
            return;
        }

        var cancelled = WatchCancelAsync(session);
        var hasInstalled = false;
        // 끝낸 단계의 상태. 없는 단계는 건너뛴 것이다.
        Dictionary<string, string> statuses = [];
        (string Id, string Name)[] apps =
        [
            .. _hasShizuku ? [] : new[] { ("shizuku", "Shizuku") },
            .. _pixelIms is null or "1.3.0" ? new[] { ("pixelims", "Pixel IMS") } : [],
        ];
        foreach (var (id, name) in apps)
        {
            session.StepStart($"download-{id}", "write", "common.step.pixelims.download", new { name }, HistoryOf(session));
            for (var value = 0.0; value <= 1; value += 0.05)
            {
                session.Progress($"download-{id}", value);
                await Task.WhenAny(cancelled, session.Delay(ending == "slow" ? 3 : 0.15));
                if (cancelled.IsCompleted)
                {
                    End($"download-{id}", "skipped", 4);
                    return;
                }
            }

            if (ending is "network" or "hash")
            {
                End($"download-{id}", "failed", 1, ending == "hash" ? "integrity" : ending);
                return;
            }

            Finish($"download-{id}");
        }

        foreach (var (id, name) in apps)
        {
            session.StepStart($"install-{id}", "write", "common.step.install", new { name });
            await session.Delay(ending == "slowinstall" ? 15 : 2);
            if (ending == "crash")
            {
                return;
            }

            if (ending is "refused" or "device" or "serial")
            {
                var reason = ending switch { "refused" => "command-failed", "device" => "device-not-found", _ => "device-other-serial" };
                var code = ending == "refused" ? "INSTALL_FAILED_INSUFFICIENT_STORAGE" : null;
                End($"install-{id}", "failed", hasInstalled ? 2 : 1, reason, code);
                return;
            }

            _hasShizuku |= id == "shizuku";
            _pixelIms = id == "pixelims" ? PixelImsVersion : _pixelIms;
            hasInstalled = true;
            Finish($"install-{id}");
            if (cancelled.IsCompleted)
            {
                Close(4);
                return;
            }
        }

        if (!_isShizukuRunning)
        {
            session.StepStart("shizuku", "write", "common.step.shizuku", historyId: HistoryOf(session));
            await session.Delay(3);
            if (ending == "start")
            {
                End("shizuku", "failed", hasInstalled ? 2 : 1, "not-applied");
                return;
            }

            _isShizukuRunning = true;
            Finish("shizuku");
        }

        session.StepStart("open", "write", "common.step.pixelims.open", historyId: HistoryOf(session));
        await session.Delay(0.5);
        Finish("open");
        Close(0);

        void End(string id, string status, int exit, string? reason = null, string? code = null)
        {
            Finish(id, status);
            Close(exit, reason, code);
        }

        void Finish(string id, string status = "done")
        {
            session.StepEnd(id, "write", status);
            statuses[id] = status;
        }

        void Close(int exit, string? reason = null, string? code = null)
        {
            object[] items =
            [
                Item("download-shizuku", "common.step.pixelims.download", "Shizuku"),
                Item("download-pixelims", "common.step.pixelims.download", "Pixel IMS"),
                Item("install-shizuku", "common.step.install", "Shizuku"),
                Item("install-pixelims", "common.step.install", "Pixel IMS"),
                Item("shizuku", "common.step.shizuku"),
                Item("open", "common.step.pixelims.open"),
            ];
            session.Result(
                exit, reason, PixelImsFields(), items, historyId: HistoryOf(session), cancelRequested: cancelled.IsCompleted,
                warnings: ending == "unsaved" ? ["history-unsaved"] : null);

            object Item(string id, string nameKey, string? name = null)
            {
                var status = statuses.GetValueOrDefault(id, "skipped");
                Dictionary<string, string> args = name is null ? [] : new() { ["name"] = name };
                if (status == "failed" && code is not null)
                {
                    args["code"] = code;
                }

                return new { id, nameKey, args, status, reason = status == "failed" ? reason : null };
            }
        }
    }
}
