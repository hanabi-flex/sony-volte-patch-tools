using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>상태의 종류를 나타내는 글리프나 진행 링. 뜻은 옆의 문구가 알리므로 화면 읽기에서 뺀다.</summary>
public sealed partial class StatusIcon : UserControl
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(StatusLineKind), typeof(StatusIcon), new PropertyMetadata(StatusLineKind.Waiting, OnKindChanged));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(StatusIcon), new PropertyMetadata(16d));

    public StatusIcon()
    {
        InitializeComponent();
        ShowKind();
    }

    public StatusLineKind Kind
    {
        get => (StatusLineKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    private static void OnKindChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((StatusIcon)sender).ShowKind();

    private void ShowKind() => VisualStateManager.GoToState(this, Kind.ToString(), false);
}
