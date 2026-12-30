namespace SonyVoLTE.Core.Engine;

/// <summary>기기에 드라이버를 연결할 관리자 권한을 기다리는 동안의 안내(gui-planning '드라이버 자동 연결').</summary>
internal static class DriverConsent
{
    public const string TextKey = "common.driver.uac";

    /// <summary>로그 상자의 자리를 잡을 때 세는 드라이버 연결 문구. 승인 대기 안내는 세지 않고, 보이는 동안에만 로그 상자를 내린다.</summary>
    public static readonly string[] RunTextKeys = ["common.run.uac.body", "common.run.driver.body"];

    /// <summary>엔진은 승인을 기다리는 동안 다른 이벤트를 보내지 않으므로 다음 이벤트에서 안내를 되돌린다.</summary>
    public static bool IsAsked(EngineEvent message) => message is ActionEvent { Action: "admin-consent" };
}
