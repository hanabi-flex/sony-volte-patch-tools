using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>글리프만 있는 36 × 36 버튼. <see cref="Label"/>을 도구 설명과 접근성 이름으로 쓴다.</summary>
public sealed partial class IconButton : Button
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(IconButton), new PropertyMetadata(string.Empty, OnGlyphChanged));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(IconButton), new PropertyMetadata(string.Empty, OnLabelChanged));

    private readonly FontIcon _icon = new() { FontSize = 16, IsTextScaleFactorEnabled = false };

    public IconButton()
    {
        // 파생 클래스에는 기본 스타일이 붙지 않으므로 직접 지정한다.
        Style = (Style)Application.Current.Resources["IconButtonStyle"];
        Content = _icon;
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    private static void OnGlyphChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((IconButton)sender)._icon.Glyph = (string)e.NewValue;

    private static void OnLabelChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        ToolTipService.SetToolTip(sender, e.NewValue);
        AutomationProperties.SetName(sender, (string)e.NewValue);
    }
}
