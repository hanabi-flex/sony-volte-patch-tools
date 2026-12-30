using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 드라이버 자동 연결의 대본. <c>driver=ok|slow|denied|failed</c>를 주면 Bootloader와 Fastboot의 기기에 드라이버가 없고,
/// 언락, 락, 플래싱과 재부팅이 관리자 권한을 물은 뒤 연결한다. 거부(<c>denied</c>)와 연결 실패(<c>failed</c>)는 처음 한 번만이라
/// 다시 시도까지 확인할 수 있다. <c>slow</c>는 승인과 연결을 20초씩 기다린다.
/// </summary>
internal static partial class DevEngine
{
    /// <summary>연결을 시도할 때의 상황. 드라이버가 있거나 연결을 마쳤으면 null이다.</summary>
    private static string? _driver = DevOptions.Read("driver");

    /// <summary>Bootloader나 Fastboot로 연결된 기기의 상태.</summary>
    private static string FastbootState => _driver is null ? "device" : "no-driver";

    /// <summary>모드 연결 대기 안에서 드라이버를 연결한다. 이동을 묻는 동안에는 관리자 권한을 묻지도, 이어 가지도 않는다.</summary>
    /// <returns>연결하지 못한 이유. 취소했는지는 <paramref name="cancelled"/>로 본다.</returns>
    private static async Task<string?> ConnectDriverAsync(
        ScriptedSession session, string mode, Task cancelled, Func<bool>? isHeld = null)
    {
        await WaitWhileHeldAsync();
        if (_driver is not { } situation || cancelled.IsCompleted)
        {
            return null;
        }

        var seconds = situation == "slow" ? 20 : 4;
        session.Action("admin-consent");
        await Task.WhenAny(cancelled, session.Delay(seconds));
        if (cancelled.IsCompleted)
        {
            return null;
        }

        if (situation == "denied")
        {
            _driver = "ok";
            session.Verdict("common.driver.log.denied", level: "error");
            return "uac";
        }

        session.Emit(new { type = "log", line = "check", level = "normal", key = "common.driver.log.found", args = new { mode } });
        await session.Delay(seconds);
        if (situation == "failed")
        {
            _driver = "ok";
            session.Verdict("common.driver.log.failed.code", new { code = "0xE0000203" }, "error");
            return "driver-failed";
        }

        _driver = null;
        session.Verdict("common.driver.log.ok", level: "ok");
        await WaitWhileHeldAsync();
        return null;

        async Task WaitWhileHeldAsync()
        {
            while (isHeld?.Invoke() == true && !cancelled.IsCompleted)
            {
                await session.Delay(0.1);
            }
        }
    }
}
