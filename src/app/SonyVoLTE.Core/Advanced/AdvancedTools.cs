using SonyVoLTE.Core.Dependencies;

namespace SonyVoLTE.Core.Advanced;

/// <summary>기능마다 필요한 프로그램과 없을 때의 문구(V04-01 '필수 프로그램 누락').</summary>
public static class AdvancedTools
{
    public const string Adb = "adb";
    public const string Driver = "driver";
    public const string EfsTools = "efstools";

    public static string MissingKey(string id) => id switch
    {
        Driver => "adv.error.driver",
        EfsTools => "adv.efs.error.tool",
        _ => "adv.devices.error.tool",
    };

    /// <summary>앱에 넣은 도구는 설정의 도구 경로에서, 나머지는 필수 프로그램 설치에서 확인한다.</summary>
    /// <param name="info">점검 결과. 점검하지 못했으면 null이다.</param>
    public static AdvancedPageLink Link(string id, DependencyInfo? info) =>
        info?.IsBundled ?? id == EfsTools
            ? new AdvancedPageLink("common.page.settings", AppPage.Settings)
            : new AdvancedPageLink("common.page.deps", AppPage.Dependencies);

    /// <summary>엔진이 찾지 못한 실행 파일의 항목. 이름을 모르면 null이다.</summary>
    public static string? FromFileName(string? name) => name?.ToLowerInvariant() switch
    {
        null => null,
        var file when file.StartsWith("adb", StringComparison.Ordinal) || file.StartsWith("fastboot", StringComparison.Ordinal) => Adb,
        var file when file.StartsWith("efstools", StringComparison.Ordinal) => EfsTools,
        _ => null,
    };
}
