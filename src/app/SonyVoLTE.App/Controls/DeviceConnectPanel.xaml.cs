using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>개발자 옵션 안내와 연결 상태 카드(STYLE_GUIDE '기기 연결 확인'). 버튼은 하단 버튼 줄에 있다.</summary>
public sealed partial class DeviceConnectPanel : UserControl
{
    public static readonly DependencyProperty IntroKeyProperty = DependencyProperty.Register(
        nameof(IntroKey), typeof(string), typeof(DeviceConnectPanel), new PropertyMetadata("common.devopt.intro"));

    public static readonly DependencyProperty ShowOemOptionProperty = DependencyProperty.Register(
        nameof(ShowOemOption), typeof(bool), typeof(DeviceConnectPanel), new PropertyMetadata(false));

    public static readonly DependencyProperty ShowGuideProperty = DependencyProperty.Register(
        nameof(ShowGuide), typeof(bool), typeof(DeviceConnectPanel), new PropertyMetadata(true));

    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(DeviceConnectState), typeof(DeviceConnectPanel), new PropertyMetadata(DeviceConnectState.None, OnStateChanged));

    public static readonly DependencyProperty StatusTitleProperty = DependencyProperty.Register(
        nameof(StatusTitle), typeof(string), typeof(DeviceConnectPanel), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty StatusBodyProperty = DependencyProperty.Register(
        nameof(StatusBody), typeof(string), typeof(DeviceConnectPanel), new PropertyMetadata(string.Empty, OnStatusBodyChanged));

    public static readonly DependencyProperty StatusCautionProperty = DependencyProperty.Register(
        nameof(StatusCaution), typeof(string), typeof(DeviceConnectPanel), new PropertyMetadata(null));

    public DeviceConnectPanel() => InitializeComponent();

    public Strings Strings { get; } = App.Current.Strings;

    /// <summary>안내 첫 문구의 문자열 키.</summary>
    public string IntroKey
    {
        get => (string)GetValue(IntroKeyProperty);
        set => SetValue(IntroKeyProperty, value);
    }

    /// <summary>켤 옵션에 'OEM 잠금 해제'를 넣는다. 언락에서만 쓴다.</summary>
    public bool ShowOemOption
    {
        get => (bool)GetValue(ShowOemOptionProperty);
        set => SetValue(ShowOemOptionProperty, value);
    }

    /// <summary>안내를 보인다. 끄면 상태 카드만 남는다.</summary>
    public bool ShowGuide
    {
        get => (bool)GetValue(ShowGuideProperty);
        set => SetValue(ShowGuideProperty, value);
    }

    public DeviceConnectState State
    {
        get => (DeviceConnectState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public string StatusTitle
    {
        get => (string)GetValue(StatusTitleProperty);
        set => SetValue(StatusTitleProperty, value);
    }

    public string StatusBody
    {
        get => (string)GetValue(StatusBodyProperty);
        set => SetValue(StatusBodyProperty, value);
    }

    public string? StatusCaution
    {
        get => (string?)GetValue(StatusCautionProperty);
        set => SetValue(StatusCautionProperty, value);
    }

    /// <summary>상태 카드에 포커스를 준다. 카드가 없으면 false.</summary>
    public bool FocusStatus() => State != DeviceConnectState.None && Card.FocusByCode();

    private static void OnStateChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var panel = (DeviceConnectPanel)sender;
        panel.ShowState();

        // 'Android로 재부팅'은 누른 뒤 꺼지므로, 포커스가 단계 목록으로 튀지 않게 상태 카드로 옮긴다.
        if (e is { OldValue: DeviceConnectState.OtherMode, NewValue: DeviceConnectState.Checking })
        {
            panel.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => panel.FocusStatus());
        }
    }

    /// <summary>상태는 그대로인데 설명이 길어져 카드가 넘칠 수 있다(관리자 권한 승인 대기).</summary>
    private static void OnStatusBodyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var panel = (DeviceConnectPanel)sender;
        if (panel.State != DeviceConnectState.None)
        {
            Scrolling.Show(panel.Card);
        }
    }

    private string Numbered(string locale, int number, string key) => $"{number}. {Strings.Get(key)}";

    private void ShowState()
    {
        Card.Visibility = State == DeviceConnectState.None ? Visibility.Collapsed : Visibility.Visible;
        if (State == DeviceConnectState.None)
        {
            return;
        }

        Card.Kind = State switch
        {
            DeviceConnectState.Checking => StatusCardKind.Running,
            DeviceConnectState.Ok => StatusCardKind.Done,
            DeviceConnectState.OtherMode => StatusCardKind.Warning,
            _ => StatusCardKind.Failed,
        };

        Scrolling.Show(Card);
    }
}
