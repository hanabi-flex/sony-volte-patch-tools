using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SonyVoLTE.Core.Settings;

namespace SonyVoLTE.App;

/// <summary>설정에서 조회한 값. 조회 중에는 작은 진행 링과 함께 보인다.</summary>
public sealed partial class SettingsValueView : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(SettingsValue), typeof(SettingsValueView), new PropertyMetadata(null, OnValueChanged));

    public SettingsValueView() => InitializeComponent();

    public SettingsValue? Value
    {
        get => (SettingsValue?)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>12pt 고정폭 경로로 보인다. 오류 문구는 보통 글꼴이다.</summary>
    public bool IsCode { get; set; }

    private static void OnValueChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((SettingsValueView)sender).ShowValue();

    private void ShowValue()
    {
        if (Value is not { } value)
        {
            return;
        }

        Label.Text = value.Text;
        VisualStateManager.GoToState(this, value.Kind.ToString(), false);
        if (IsCode)
        {
            Label.Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
            Label.FontFamily = value.Kind == SettingsValueKind.Normal ? new FontFamily("Cascadia Mono, Consolas") : AppFont.Family;
        }
    }
}
