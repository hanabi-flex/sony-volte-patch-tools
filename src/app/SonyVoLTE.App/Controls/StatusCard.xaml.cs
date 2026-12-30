using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>기기 연결 확인, 변환, 권한 확인의 상태 카드(STYLE_GUIDE '상태 카드'). 높이는 쓰는 쪽이 정한다.</summary>
public sealed partial class StatusCard : LiveControl
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(StatusCardKind), typeof(StatusCard), new PropertyMetadata(StatusCardKind.Neutral, OnKindChanged));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(StatusCard), new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(string), typeof(StatusCard), new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty CautionProperty = DependencyProperty.Register(
        nameof(Caution), typeof(string), typeof(StatusCard), new PropertyMetadata(null, OnTextChanged));

    public static readonly DependencyProperty LinkProperty = DependencyProperty.Register(
        nameof(Link), typeof(StatusLink), typeof(StatusCard), new PropertyMetadata(null, OnLinkChanged));

    public StatusCard()
    {
        InitializeComponent();
        ShowKind();
    }

    /// <summary>제목 줄의 링크를 열지 못했다. 알릴 자리는 페이지가 정한다.</summary>
    public event EventHandler? LinkFailed;

    /// <summary>텍스트 크기 100%에서 설명이 차지할 가장 큰 높이. 넘치면 설명만 스크롤한다.</summary>
    public double BodyHeightLimit
    {
        set
        {
            BodyScroller.MaxHeight = value * Scrolling.TextScale;
            BodyScroller.VerticalAlignment = VerticalAlignment.Top;
        }
    }

    public StatusCardKind Kind
    {
        get => (StatusCardKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Body
    {
        get => (string)GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    /// <summary>설명 아래에 덧붙이는 주의. 카드의 종류는 바꾸지 않는다. 없으면 null.</summary>
    public string? Caution
    {
        get => (string?)GetValue(CautionProperty);
        set => SetValue(CautionProperty, value);
    }

    public StatusLink? Link
    {
        get => (StatusLink?)GetValue(LinkProperty);
        set => SetValue(LinkProperty, value);
    }

    private static void OnKindChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        ((StatusCard)sender).ShowKind();
        ((StatusCard)sender).Announce();
    }

    private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var card = (StatusCard)sender;
        card.BodyLabel.Visibility = string.IsNullOrEmpty(card.Body) ? Visibility.Collapsed : Visibility.Visible;
        card.CautionRow.Visibility = string.IsNullOrEmpty(card.Caution) ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(
            card, string.Join('\n', new[] { card.Title, card.Body, card.Caution }.Where(text => !string.IsNullOrEmpty(text))));
        // 넘칠 때는 설명이 따로 Tab 정지가 된다.
        AutomationProperties.SetName(
            card.BodyScroller, string.Join('\n', new[] { card.Body, card.Caution }.Where(text => !string.IsNullOrEmpty(text))));
        card.Announce();
    }

    private static void OnLinkChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((StatusCard)sender).ShowLink();

    private void ShowKind()
    {
        VisualStateManager.GoToState(this, Kind.ToString(), false);
        Icon.Kind = Kind switch
        {
            StatusCardKind.Running => StatusLineKind.Running,
            StatusCardKind.Done => StatusLineKind.Done,
            StatusCardKind.Failed => StatusLineKind.Failed,
            StatusCardKind.Warning => StatusLineKind.Warning,
            _ => StatusLineKind.Waiting,
        };
    }

    private void ShowLink()
    {
        TitleLink.TextKey = Link?.TextKey;
        TitleLink.UrlKey = Link?.UrlKey;
    }

    private void OnLinkFailed(object? sender, EventArgs e) => LinkFailed?.Invoke(this, EventArgs.Empty);

    /// <summary>넘칠 때만 Tab으로 들어가 화살표로 스크롤할 수 있게 한다.</summary>
    private void OnBodySizeChanged(object sender, SizeChangedEventArgs e) =>
        BodyScroller.IsTabStop = BodyScroller.ScrollableHeight > 0;
}
