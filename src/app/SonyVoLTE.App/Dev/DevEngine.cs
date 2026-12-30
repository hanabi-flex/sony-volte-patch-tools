using SonyVoLTE.Core;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 확인용 화면의 시험용 엔진. 기기, 네트워크와 PC를 건드리지 않고 정해 둔 이벤트와 결과를 돌려준다.
/// 시리얼과 커밋은 지어낸 값이다.
/// </summary>
internal static partial class DevEngine
{
    private const string StableTag = "261111-0655";
    private const string StableCommit = "1111111aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string OldTag = "261020-0410";
    private const string OldCommit = "2222222bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    /// <summary>프로필 카드의 상황. 화면을 열 때 정한다.</summary>
    public static string Profile { get; set; } = "latest";

    /// <summary><c>patches update</c>의 결과.</summary>
    public static string Update { get; set; } = "ok";

    /// <summary>기기 목록의 상황. 페이지를 열 때 <c>devices=</c>로 고르고, 기타 도구는 한 대가 기본이다.</summary>
    public static string Devices { get; set; } =
        DevOptions.Read("devices") ?? (DevOptions.Page == AppPage.Tools ? "one" : "four");

    private static int _deviceQueries;

    public static ScriptedEngine Create() => new(session => RunAdvanced(session) ?? session.Command switch
    {
        "patches status" => StatusAsync(session),
        "patches list" => ListAsync(session),
        "patches update" => UpdateAsync(session),
        "devices list" => DevicesAsync(session),
        "dev run" => RunAsync(session),
        _ => RunPixelIms(session) ?? RunHistory(session) ?? RunSettings(session) ?? RunFinish(session) ?? RunRoot(session) ?? RunEfs(session)
            ?? RunTools(session) ?? RunDependencies(session) ?? RunUnlock(session) ?? ResultAsync(session, 0),
    });

    public static object[] DeviceFields(string kind) => kind switch
    {
        "none" => [],
        "one" => [TargetDevice("adb")],
        "unauthorized" => [Device("HQ63TEST00K9", "HQ63••••K9", "adb", "unauthorized", null)],
        "nodriver" =>
        [
            TargetDevice("adb"),
            Device("AB12TEST00C3", "AB12••••C3", "bootloader", "no-driver", null),
            Device("EF56TEST00E5", "EF56••••E5", "fastbootd", "no-driver", null),
        ],
        "fastboot" => [Device("EF56TEST00E5", "EF56••••E5", "fastbootd", "device", "Xperia 5 V")],
        "six" =>
        [
            .. DeviceFields("four"),
            Device("AB12TEST00C3", "AB12••••C3", "bootloader", "device", null),
            Device("CD34TEST00D4", "CD34••••D4", "adb", "device", "Xperia 10 III Lite"),
        ],
        _ =>
        [
            TargetDevice("adb"),
            Device("HQ63TEST00K9", "HQ63••••K9", "adb", "unauthorized", null),
            Device("EF56TEST00E5", "EF56••••E5", "fastbootd", "device", "Xperia 5 V"),
            Device("GH78TEST00F6", "GH78••••F6", "adb", "device", "Xperia 10 Plus"),
        ],
    };

    private static object Device(string serial, string masked, string mode, string state, string? model) =>
        new { serial, maskedSerial = masked, mode, state, modelName = model, modelCode = (string?)null, modelTraits = TraitsOf(model) };

    /// <summary>기종에 따라 다르게 할 일. 모르는 기종이면 null이다.</summary>
    private static string[]? TraitsOf(string? model) => model switch
    {
        null => null,
        "Xperia 1 III" or "Xperia 10 III Lite" => ["pixel-ims"],
        "Xperia 1 IV" => ["softbank-modem"],
        "Xperia 1 VIII" => ["roaming-toggle"],
        _ => [],
    };

    /// <summary><c>--이름=값</c>의 값. 없으면 null.</summary>
    private static string? ArgumentOf(ScriptedSession session, string name) =>
        session.Arguments.FirstOrDefault(argument => argument.StartsWith($"--{name}=", StringComparison.Ordinal))?[(name.Length + 3)..];

    private static async Task ResultAsync(ScriptedSession session, int exitCode)
    {
        await session.Delay(0.1);
        session.Result(exitCode);
    }

    private static async Task StatusAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, Profile == "slow" ? 60 : 0.2);
        switch (Profile)
        {
            case "none" or "nocache-error":
                session.Result(0, data: new { integrity = "none" });
                break;
            case "damaged":
                session.Result(0, data: CacheFields("damaged", StableTag, StableCommit));
                break;
            case "damaged-unknown":
                session.Result(0, data: new { integrity = "damaged" });
                break;
            case "status-error":
                session.Result(1, "command-failed");
                break;
            case "outdated" or "ratelimit" or "querying":
                session.Result(0, data: CacheFields("ok", OldTag, OldCommit));
                break;
            default:
                session.Result(0, data: CacheFields("ok", StableTag, StableCommit));
                break;
        }
    }

    private static object CacheFields(string integrity, string tag, string commit) =>
        new { integrity, tag, displayVersion = tag, commit, updatedAt = "2026-11-10T21:55:00Z", cacheCommits = 3, cacheBytes = 1258291, bandsetSame = BandsetSame() };

    private static async Task ListAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, Profile is "slow" or "querying" ? 60 : 0.4);
        if (session.Arguments.Contains("--channel=lab"))
        {
            await session.Delay(1);
            if (Profile is "offline")
            {
                session.Result(1, "network");
                return;
            }

            session.Result(0, data: new
            {
                tags = Profile == "nostable" ? [] : new[] { "261215-LAB", "261208-LAB", "261201-LAB" }
                    .Select(tag => new { tag, displayVersion = tag, commit = tag[..6] + "cccccccccccc" }).ToArray(),
            });
            return;
        }

        switch (Profile)
        {
            case "offline" or "nocache-error":
                session.Result(1, "network");
                break;
            case "ratelimit":
                session.Result(1, "ratelimit");
                break;
            case "nostable":
                session.Result(0, data: new { tags = Array.Empty<object>() });
                break;
            default:
                session.Result(0, data: new
                {
                    tags = new[] { new { tag = StableTag, displayVersion = StableTag, commit = StableCommit } },
                });
                break;
        }
    }

    private static async Task UpdateAsync(ScriptedSession session)
    {
        var cancelled = WatchCancelAsync(session);
        session.StepStart("download", "read", "common.step.profile.download");
        for (var value = 0.0; value <= 1; value += 0.05)
        {
            session.Progress("download", value);
            await Task.WhenAny(cancelled, session.Delay(0.2));
            if (cancelled.IsCompleted)
            {
                session.Result(4, cancelRequested: true);
                return;
            }
        }

        session.StepEnd("download", "read");
        session.StepStart("verify", "read", "common.step.profile.verify");
        await session.Delay(1);
        session.StepEnd("verify", "read");
        if (Update == "ok")
        {
            session.Result(0, data: CacheFields("ok", StableTag, StableCommit));
        }
        else
        {
            session.Result(1, Update);
        }
    }

    private static async Task DevicesAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.3);
        _deviceQueries++;

        // 연결이 바뀌는 상황: 처음 두 번 뒤에 첫 기기가 빠졌다가 다시 붙고, 조회가 한 번 실패한다.
        if (Devices == "changing" && _deviceQueries % 6 == 5)
        {
            session.Result(1, "tool-missing");
            return;
        }

        var devices = DeviceFields(Devices == "changing" ? "four" : Devices);
        if (Devices == "changing" && _deviceQueries % 6 is 3 or 4)
        {
            devices = devices[1..];
        }

        session.Result(0, data: new { devices });
    }

    /// <summary>확인 단계 하나와 기록 단계 둘을 실행한다. 마지막 인수로 끝나는 모양을 고른다.</summary>
    private static async Task RunAsync(ScriptedSession session)
    {
        var ending = session.Arguments[^1].Replace("--ending=", string.Empty, StringComparison.Ordinal);
        var cancelled = WatchCancelAsync(session);

        session.StepStart("check", "read", "common.wizard.sub.connect");
        session.Log("command", "adb devices");
        await DelayAsync(ending == "slow-read" ? 30 : 3);
        if (cancelled.IsCompleted)
        {
            session.StepEnd("check", "read", "skipped");
            session.Result(4, cancelRequested: true);
            return;
        }

        session.Log("output", "List of devices attached\nQV71••••A2\tdevice");
        session.Verdict("common.device.ok.title", level: "ok");
        session.StepEnd("check", "read");

        if (ending == "flood")
        {
            session.StepStart("write", "write", "common.wizard.step.efs");
            for (var line = 1; line <= 5000; line++)
            {
                session.Log("output", $"{line}: /nv/item_files/ims/example_{line} 0123456789abcdef");
                if (line % 100 == 0)
                {
                    await session.Delay(0.05);
                }
            }

            session.StepEnd("write", "write");
            session.Result(0);
            return;
        }

        foreach (var name in new[] { "sim1", "sim2" })
        {
            session.StepStart(name, "write", "common.wizard.step.efs");
            session.Log("command", OpenDiagCommand);
            await session.Delay(4);
            if (ending == "crash")
            {
                session.ToolTime = TimeSpan.FromSeconds(3);
                return;
            }

            if (ending == "fail" && name == "sim2")
            {
                session.Log("output", "error: device not found", "error");
                session.Verdict("common.log.verdict.exitcode", new { code = 1 }, "error");
                session.StepEnd(name, "write", "failed");
                session.Result(1, "command-failed", cancelRequested: cancelled.IsCompleted);
                return;
            }

            session.Log("output", "warning: 응답이 늦습니다", "warning");
            session.Verdict("common.status.done", level: "ok");
            session.StepEnd(name, "write");
            if (cancelled.IsCompleted)
            {
                session.Result(4, cancelRequested: true);
                return;
            }
        }

        session.Result(0);

        Task DelayAsync(double seconds) => Task.WhenAny(cancelled, session.Delay(seconds));
    }

    private static async Task DelayOrCancelAsync(ScriptedSession session, double seconds)
    {
        var cancelled = WatchCancelAsync(session);
        if (await Task.WhenAny(cancelled, session.Delay(seconds)) == cancelled)
        {
            session.Result(4, cancelRequested: true);
            throw new OperationCanceledException();
        }
    }

    /// <param name="hold">기록을 미루라거나 이어 가라는 메시지를 받으면 부른다.</param>
    private static async Task WatchCancelAsync(ScriptedSession session, Action<bool>? hold = null)
    {
        while (await session.ReceiveAsync() is var line && line != EngineMessage.Cancel)
        {
            if (line == EngineMessage.Hold || line == EngineMessage.Resume)
            {
                hold?.Invoke(line == EngineMessage.Hold);
            }
        }
    }
}

/// <summary>브라우저를 열지 않는다. 주소의 끝이 <c>guide</c>이면 실패한 것으로 답한다.</summary>
internal sealed class DevLinkOpener : ILinkOpener
{
    public Task<bool> OpenAsync(Uri address) =>
        Task.FromResult(!address.AbsolutePath.EndsWith("guide", StringComparison.Ordinal));
}
