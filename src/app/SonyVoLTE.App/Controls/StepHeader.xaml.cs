using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>단계 이름과 하위 단계(STYLE_GUIDE '단계 제목').</summary>
public sealed partial class StepHeader : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(StepHeader), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(StepHeader), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty TrailingContentProperty = DependencyProperty.Register(
        nameof(TrailingContent), typeof(object), typeof(StepHeader), new PropertyMetadata(null));

    public StepHeader() => InitializeComponent();

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    /// <summary>같은 줄 오른쪽 끝에 두는 링크.</summary>
    public object? TrailingContent
    {
        get => GetValue(TrailingContentProperty);
        set => SetValue(TrailingContentProperty, value);
    }

    private Visibility WhenSet(string text) => text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>하위 단계가 바뀐 화면을 한 번 읽게 한다. 포커스가 상태 카드로 가는 화면에서는 부르지 않는다.</summary>
    public void Announce() =>
        FrameworkElementAutomationPeer.CreatePeerForElement(TitleLabel)?.RaiseNotificationEvent(
            AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent,
            Subtitle.Length > 0 ? $"{Title}, {Subtitle}" : Title,
            "StepHeader");
}
