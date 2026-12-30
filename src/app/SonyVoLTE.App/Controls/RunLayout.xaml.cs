using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>상태 줄, 로그 상자와 아래 카드의 배치(STYLE_GUIDE '실행 영역'). 바깥 ScrollViewer 안에 둔다.</summary>
public sealed partial class RunLayout : UserControl
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(object), typeof(RunLayout), new PropertyMetadata(null));

    public static readonly DependencyProperty LogProperty = DependencyProperty.Register(
        nameof(Log), typeof(object), typeof(RunLayout), new PropertyMetadata(null));

    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
        nameof(Footer), typeof(object), typeof(RunLayout), new PropertyMetadata(null));

    public static readonly DependencyProperty HeaderSpacingProperty = DependencyProperty.Register(
        nameof(HeaderSpacing), typeof(double), typeof(RunLayout), new PropertyMetadata(12d, OnSizeSourceChanged));

    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(
        nameof(ViewportHeight), typeof(double), typeof(RunLayout), new PropertyMetadata(0d, OnSizeSourceChanged));

    public static readonly DependencyProperty StatusKindProperty = DependencyProperty.Register(
        nameof(StatusKind), typeof(StatusLineKind?), typeof(RunLayout), new PropertyMetadata(null, OnStatusKindChanged));

    private const double FooterSpacing = 12;
    private const double MinLogHeight = 96;

    // 상태 줄은 포커스 테두리를 6 바깥에 그린다.
    private const double FocusSpace = 6;

    public RunLayout()
    {
        InitializeComponent();
        Loaded += (_, _) => ShowHeader();
    }

    public object? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public object? Log
    {
        get => GetValue(LogProperty);
        set => SetValue(LogProperty, value);
    }

    public object? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }

    /// <summary>머리와 로그 상자 사이.</summary>
    public double HeaderSpacing
    {
        get => (double)GetValue(HeaderSpacingProperty);
        set => SetValue(HeaderSpacingProperty, value);
    }

    /// <summary>감싼 ScrollViewer의 보이는 높이. 로그 상자가 이 높이를 채우고, 모자라면 바깥이 스크롤한다.</summary>
    public double ViewportHeight
    {
        get => (double)GetValue(ViewportHeightProperty);
        set => SetValue(ViewportHeightProperty, value);
    }

    /// <summary>상태 줄의 종류. 바뀌면 상태 줄이 보이게 본문 맨 위로 맞춘다.</summary>
    public StatusLineKind? StatusKind
    {
        get => (StatusLineKind?)GetValue(StatusKindProperty);
        set => SetValue(StatusKindProperty, value);
    }

    /// <summary>머리의 위쪽을 본문 맨 위에 맞춘다. 종류는 같은데 화면이 바뀌는 때 페이지가 부른다.</summary>
    public void ShowHeader() => Scrolling.Show(
        HeaderBox, new BringIntoViewOptions { VerticalAlignmentRatio = 0, VerticalOffset = FocusSpace, AnimationDesired = false });

    private static void OnSizeSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((RunLayout)sender).FitHeight();

    private static void OnStatusKindChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not null)
        {
            ((RunLayout)sender).ShowHeader();
        }
    }

    private void OnPartSizeChanged(object sender, SizeChangedEventArgs e) => FitHeight();

    private void FitHeight()
    {
        var headerSpacing = HeaderBox.ActualHeight > 0 ? HeaderSpacing : 0;
        var footerSpacing = FooterBox.ActualHeight > 0 ? FooterSpacing : 0;
        LogBox.Margin = new Thickness(0, headerSpacing, 0, footerSpacing);
        Root.Height = Math.Max(
            ViewportHeight, HeaderBox.ActualHeight + headerSpacing + MinLogHeight + footerSpacing + FooterBox.ActualHeight);
    }
}
