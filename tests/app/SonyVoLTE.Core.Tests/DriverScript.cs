using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

/// <summary>모드 연결 대기 안에서 드라이버를 연결하는 엔진의 대본(gui-planning '드라이버 자동 연결'). 승인과 연결이 끝나는 때를 시험이 정한다.</summary>
internal sealed class DriverScript(Action<ScriptedSession> rest)
{
    public const string ConsentKey = "common.driver.uac";

    /// <summary>실행 화면의 상태 줄이 자리를 잡아 두어야 하는 문구.</summary>
    public static string[] StatusTexts =>
        [.. new[] { "common.run.uac.body", "common.run.driver.body" }.Select(Shipped.Strings("ko-KR").Get)];

    /// <summary>자리를 잡지 않는 승인 대기 문구. 보이는 동안에만 로그 상자를 내린다.</summary>
    public static string ConsentText => Shipped.Strings("ko-KR").Get(ConsentKey);

    private readonly TaskCompletionSource _approval = new();
    private readonly TaskCompletionSource _binding = new();

    /// <summary>앱이 보낸 취소를 받았다.</summary>
    public bool IsCancelled { get; private set; }

    public async Task RunAsync(ScriptedSession session)
    {
        if (session.Arguments.Contains("--code-stdin"))
        {
            await session.ReceiveAsync();
        }

        _ = WatchCancelAsync(session);
        session.StepStart("driver", "read", "common.step.wait", new { mode = "Bootloader" });
        session.Action("admin-consent");
        await _approval.Task;
        session.Emit(new { type = "log", line = "check", key = "common.driver.log.found", args = new { mode = "Bootloader" } });
        await _binding.Task;
        session.Verdict("common.driver.log.ok", level: "ok");
        rest(session);
    }

    /// <summary>승인을 기다리는 동안에만 안내가 보이는지 확인하고 승인한다.</summary>
    /// <param name="text">화면의 상태 문구.</param>
    /// <param name="normal">되돌아올 문구. 단계가 바뀌지 않아도 되돌아와야 한다.</param>
    public async Task ApproveAsync(Func<string> text, string normal)
    {
        await WizardFixture.WaitForAsync(() => text() == ConsentText);
        _approval.SetResult();
        await WizardFixture.WaitForAsync(() => text() == normal);
    }

    public void Bind() => _binding.SetResult();

    private async Task WatchCancelAsync(ScriptedSession session)
    {
        while (await session.ReceiveAsync() != EngineMessage.Cancel)
        {
        }

        IsCancelled = true;
    }
}
