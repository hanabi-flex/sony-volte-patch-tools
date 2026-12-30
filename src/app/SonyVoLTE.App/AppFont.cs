using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace SonyVoLTE.App;

/// <summary>앱에 넣은 글꼴 Pretendard JP(STYLE_GUIDE '글꼴과 크기').</summary>
internal static class AppFont
{
    /// <summary>Pretendard JP에 없는 글자는 뒤의 Windows 글꼴로 그린다.</summary>
    public static FontFamily Family { get; } = new(
        "ms-appx:///Assets/Fonts/PretendardJPVariable.ttf#Pretendard JP Variable, Segoe UI Variable, Segoe UI, Malgun Gothic, Yu Gothic UI");

    /// <summary>앱 리소스에 글꼴을 넣는다. 창을 만들기 전에 부른다.</summary>
    public static void Apply(ResourceDictionary resources)
    {
        resources["ContentControlThemeFontFamily"] = Family;

        // WinUI의 글 스타일은 글꼴을 값으로 정하고 잠겨 있으므로 필요한 값만 바꾼 스타일로 같은 이름을 덮는다.
        // 줄 높이는 정하지 않으면 글꼴을 따라 설계 값보다 낮아지고, 기본 방식으로 늘리면 글자가 줄의 위쪽에 붙는다.
        Override("CaptionTextBlockStyle", 16);
        Override("BodyTextBlockStyle", 20);
        Override("BodyStrongTextBlockStyle", 20);
        Override("BodyLargeTextBlockStyle", 24);
        Override("SubtitleTextBlockStyle", 28);
        Override("TitleTextBlockStyle", 36);
        Override("TitleLargeTextBlockStyle", 52);

        // 버튼은 글자가 낮아진 만큼 위아래 여백을 더해 기본 높이 32를 지킨다(WinUI 기본값 11,5,11,6).
        // 기본 스타일은 이 리소스를 StaticResource로 읽어 스타일도 덮는다.
        var padding = new Thickness(11, 6, 11, 7);
        resources["ButtonPadding"] = padding;
        resources["DefaultButtonStyle"] = new Style(typeof(Button))
        {
            BasedOn = (Style)resources["DefaultButtonStyle"],
            Setters = { new Setter(Control.PaddingProperty, padding) },
        };

        void Override(string key, double lineHeight) => resources[key] = new Style(typeof(TextBlock))
        {
            BasedOn = (Style)resources[key],
            Setters =
            {
                new Setter(TextBlock.FontFamilyProperty, Family),
                new Setter(TextBlock.LineHeightProperty, lineHeight),
                new Setter(TextBlock.LineStackingStrategyProperty, LineStackingStrategy.BlockLineHeight),
                // 글꼴이 숫자 옆의 x를 곱셈 기호로 바꿔 'x64'가 '×64'로 보인다. 같은 치환이 두 기능(calt, clig)에 있다.
                new Setter(Typography.ContextualAlternatesProperty, false),
                new Setter(Typography.ContextualLigaturesProperty, false),
            },
        };
    }
}
