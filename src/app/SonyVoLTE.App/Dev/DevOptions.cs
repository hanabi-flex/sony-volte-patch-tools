using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Settings;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App.Dev;

/// <summary>확인용 화면의 실행 인수. <c>dev [화면 이름|page=이름] [width=639] [height=296] [lang=en-US] [theme=light|dark] [dialog=이름]</c>.</summary>
internal static class DevOptions
{
    private static readonly string[] Arguments = Environment.GetCommandLineArgs();

    public static string? Scene { get; } = Arguments.FirstOrDefault(ScenePage.Names.Contains);

    /// <summary>시험용 엔진으로 여는 실제 페이지(<c>page=home</c>). 상황은 페이지마다 다른 인수로 고른다.</summary>
    public static AppPage? Page { get; } = Enum.TryParse<AppPage>(Read("page"), ignoreCase: true, out var page) ? page : null;

    public static string? Dialog { get; } = Read("dialog");

    /// <summary>페이지를 열 때 넘길 값. 마법사는 <c>step=2</c>(0은 결과), 고급 모드와 기타 도구는 <c>open=V04-01-007</c>이고 <c>keeponly=1</c>을 더하면 모뎀 정리를 켠다. 설정은 <c>open=about</c>처럼 분류 이름이고 <c>start=1</c>을 더하면 업데이트를 바로 시작한다.</summary>
    public static object? Parameter { get; } = Read("step") is { } step
        ? new WizardReturnTarget(int.Parse(step, CultureInfo.InvariantCulture), string.Empty)
        : Page == AppPage.Settings && Enum.TryParse<SettingsCategory>(Read("open"), ignoreCase: true, out var category)
            ? new SettingsTarget(category, Read("start") is not null)
        : Read("keeponly") is not null ? new ToolsTarget(Read("open")!, StartsKeepOnly: true) : Read("open");

    /// <summary>배율이 높아 줄어든 창을 흉내 낼 내용 폭.</summary>
    public static double? Width { get; } = Number("width");

    public static string? Language { get; } = Read("lang");

    /// <summary>없으면 시스템을 따른다.</summary>
    public static ElementTheme Theme { get; } = Read("theme") switch
    {
        "dark" => ElementTheme.Dark,
        "light" => ElementTheme.Light,
        _ => ElementTheme.Default,
    };

    /// <summary>배율이 높아 줄어든 창을 흉내 낸다. <c>width</c>는 내용의 폭, <c>height</c>는 제목 표시줄을 뺀 창의 높이다.</summary>
    public static void Shrink(ScrollViewer page)
    {
        if (Width is { } width)
        {
            page.Width = width + BottomBarLayout.WindowMargin;
            page.HorizontalAlignment = HorizontalAlignment.Left;
        }

        if (Number("height") is { } height)
        {
            page.Height = height;
            page.VerticalAlignment = VerticalAlignment.Top;
        }
    }

    /// <summary><c>이름=값</c>의 값.</summary>
    public static string? Read(string name) =>
        Arguments.FirstOrDefault(argument => argument.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];

    private static double? Number(string name) => Read(name) is { } text ? double.Parse(text, CultureInfo.InvariantCulture) : null;
}
