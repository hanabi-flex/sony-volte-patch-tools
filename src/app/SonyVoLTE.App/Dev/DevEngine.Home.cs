using SonyVoLTE.Core;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 메인의 상황. <c>home=</c>에 <c>agree</c>, <c>unwritable</c>, <c>path</c>를 쓰고 <c>agree-path</c>처럼 이을 수 있다.
/// </summary>
internal static partial class DevEngine
{
    private static readonly string[] Home = (DevOptions.Read("home") ?? string.Empty).Split('-');

    /// <summary>설정의 상황을 정하고 주소가 정해지지 않은 링크도 보이게 한다.</summary>
    public static void Prepare(SettingsStore settings)
    {
        Profile = DevOptions.Read("profile") ?? Profile;
        Update = DevOptions.Read("update") ?? Update;
        settings.Set(
            ("agreement.version", Home.Contains("agree") ? string.Empty : AppStart.AgreementVersion),
            ("pathWarning.dismissedPath", string.Empty),
            ("updates.dismissedVersion", string.Empty),
            ("urls.guide", "https://example.com/guide"),
            ("urls.download", "https://example.com/download"),
            ("urls.magiskRootGuide", "https://example.com/magisk"),
            ("urls.cliGuide", "https://example.com/cli"),
            ("urls.skillGuide", "https://example.com/skill"));
    }

    /// <summary>실제 앱 폴더와 관계없이 고른 상황을 보이게 한다.</summary>
    public static void Prepare(AppStart startup)
    {
        var canWrite = !Home.Contains("unwritable");
        startup.Pretend(
            !canWrite ? @"C:\Program Files\SonyVoLTE" : Home.Contains("path") ? @"D:\다운로드\Sony VoLTE" : @"C:\SonyVoLTE",
            canWrite);
    }
}
