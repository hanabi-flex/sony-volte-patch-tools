using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>행 안의 상태 문구. 색은 앞의 아이콘으로만 나타낸다.</summary>
public sealed partial class StatusLabel : UserControl
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(StatusLineKind?), typeof(StatusLabel), new PropertyMetadata(null, OnKindChanged));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StatusLabel), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register(
        nameof(IsMuted), typeof(bool), typeof(StatusLabel), new PropertyMetadata(false, OnIsMutedChanged));

    public StatusLabel() => InitializeComponent();

    /// <summary>문구 앞의 아이콘. 없으면 null.</summary>
    public StatusLineKind? Kind
    {
        get => (StatusLineKind?)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>하지 않은 항목이라 보조 색으로 보인다.</summary>
    public bool IsMuted
    {
        get => (bool)GetValue(IsMutedProperty);
        set => SetValue(IsMutedProperty, value);
    }

    private static void OnKindChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var label = (StatusLabel)sender;
        label.Icon.Visibility = label.Kind is null ? Visibility.Collapsed : Visibility.Visible;
        label.Icon.Kind = label.Kind ?? StatusLineKind.Waiting;
    }

    private static void OnIsMutedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        VisualStateManager.GoToState((StatusLabel)sender, (bool)e.NewValue ? "Muted" : "Normal", false);
}
