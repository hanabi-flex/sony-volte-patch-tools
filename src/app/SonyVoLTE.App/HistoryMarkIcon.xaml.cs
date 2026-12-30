using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core.History;

namespace SonyVoLTE.App;

/// <summary>기록의 결과와 단계 상태 앞의 글리프. 뜻은 옆의 문구가 알리므로 화면 읽기에서 뺀다.</summary>
public sealed partial class HistoryMarkIcon : UserControl
{
    public static readonly DependencyProperty MarkProperty = DependencyProperty.Register(
        nameof(Mark), typeof(HistoryMark), typeof(HistoryMarkIcon), new PropertyMetadata(HistoryMark.None, OnMarkChanged));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(HistoryMarkIcon), new PropertyMetadata(14d));

    public HistoryMarkIcon()
    {
        InitializeComponent();
        IsEnabledChanged += (_, _) => ShowColor();
        ShowMark();
    }

    public HistoryMark Mark
    {
        get => (HistoryMark)GetValue(MarkProperty);
        set => SetValue(MarkProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    private static void OnMarkChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((HistoryMarkIcon)sender).ShowMark();

    private void ShowMark()
    {
        Visibility = Mark == HistoryMark.None ? Visibility.Collapsed : Visibility.Visible;
        VisualStateManager.GoToState(this, Mark.ToString(), false);
        ShowColor();
    }

    private void ShowColor() => VisualStateManager.GoToState(
        this,
        Mark switch
        {
            _ when !IsEnabled => "Plain",
            HistoryMark.Done or HistoryMark.Checked => "Success",
            HistoryMark.Warning => "Caution",
            HistoryMark.Failed => "Critical",
            HistoryMark.Info => "Attention",
            _ => "Plain",
        },
        false);

    private double Half(double size) => size / 2;
}
