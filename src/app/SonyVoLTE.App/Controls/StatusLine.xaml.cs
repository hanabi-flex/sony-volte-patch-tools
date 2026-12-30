using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Documents;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>실행 화면의 상태 줄(STYLE_GUIDE '상태 줄').</summary>
public sealed partial class StatusLine : LiveControl
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(StatusLineKind), typeof(StatusLine), new PropertyMetadata(StatusLineKind.Running));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StatusLine), new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty LinkTextProperty = DependencyProperty.Register(
        nameof(LinkText), typeof(string), typeof(StatusLine), new PropertyMetadata(null, OnTextChanged));

    public static readonly DependencyProperty AppendedTextProperty = DependencyProperty.Register(
        nameof(AppendedText), typeof(string), typeof(StatusLine), new PropertyMetadata(null, OnTextChanged));

    public static readonly DependencyProperty AnnouncementTextProperty = DependencyProperty.Register(
        nameof(AnnouncementText), typeof(string), typeof(StatusLine), new PropertyMetadata(null, OnAnnouncementTextChanged));

    public static readonly DependencyProperty ReservedTextsProperty = DependencyProperty.Register(
        nameof(ReservedTexts), typeof(IReadOnlyList<string>), typeof(StatusLine), new PropertyMetadata(null, OnReservedTextsChanged));

    public StatusLine()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            XamlRoot.Changed += OnRootChanged;
            ShowReserve();
        };
        Unloaded += (_, _) =>
        {
            if (XamlRoot is { } root)
            {
                root.Changed -= OnRootChanged;
            }
        };
    }

    public StatusLineKind Kind
    {
        get => (StatusLineKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary><see cref="Text"/>의 끝에 이어 붙이는 앱 안 링크. 없으면 null.</summary>
    public string? LinkText
    {
        get => (string?)GetValue(LinkTextProperty);
        set => SetValue(LinkTextProperty, value);
    }

    public ICommand? LinkCommand { get; set; }

    /// <summary>끝에 줄을 바꿔 덧붙이는 문구. 자리를 미리 잡지 않으므로 이 문구가 있는 화면만 높아진다.</summary>
    public string? AppendedText
    {
        get => (string?)GetValue(AppendedTextProperty);
        set => SetValue(AppendedTextProperty, value);
    }

    /// <summary>주면 이 값이 바뀔 때만 읽는다. 1초마다 바뀌는 시간을 매번 읽지 않게 할 때 쓴다.</summary>
    public string? AnnouncementText
    {
        get => (string?)GetValue(AnnouncementTextProperty);
        set => SetValue(AnnouncementTextProperty, value);
    }

    /// <summary>같은 하위 단계의 화면이 쓰는 문구 전부. 가장 긴 것에 맞춰 높이를 잡아 아래 로그가 움직이지 않게 한다.</summary>
    public IReadOnlyList<string>? ReservedTexts
    {
        get => (IReadOnlyList<string>?)GetValue(ReservedTextsProperty);
        set => SetValue(ReservedTextsProperty, value);
    }

    private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var line = (StatusLine)sender;
        line.ShowText();
        if (line.AnnouncementText is null)
        {
            line.Announce();
        }
    }

    private static void OnAnnouncementTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((StatusLine)sender).Announce();

    private static void OnReservedTextsChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((StatusLine)sender).ShowReserve();

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => ShowReserve();

    private void ShowText()
    {
        Label.Inlines.Clear();
        Label.Inlines.Add(new Run { Text = Text });
        if (LinkText is { Length: > 0 } linkText)
        {
            var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None };
            link.Inlines.Add(new Run { Text = linkText });
            link.Click += (_, _) => LinkCommand?.Execute(null);
            Label.Inlines.Add(new Run { Text = " " });
            Label.Inlines.Add(link);
        }

        if (AppendedText is { Length: > 0 } appended)
        {
            Label.Inlines.Add(new LineBreak());
            Label.Inlines.Add(new Run { Text = appended });
        }

        AutomationProperties.SetName(this, AppendedText is { Length: > 0 } ? $"{Text}\n{AppendedText}" : Text);
        AutomationProperties.SetAccessibilityView(
            Label, LinkText is { Length: > 0 } ? Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content : Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
    }

    private void ShowReserve()
    {
        // 줄어든 창에서는 문구가 여러 줄로 나뉘어, 가장 긴 문구만큼 비우면 로그가 화면 밖으로 밀린다.
        var texts = XamlRoot is { } root && BottomBarLayout.IsNarrow(root.Size.Width - BottomBarLayout.WindowMargin) ? [] : ReservedTexts ?? [];
        if (Reserve.Children.Cast<TextBlock>().Select(child => child.Text).SequenceEqual(texts))
        {
            return;
        }

        Reserve.Children.Clear();
        foreach (var text in texts)
        {
            var block = new TextBlock { Text = text, Style = Label.Style, LineHeight = Label.LineHeight };
            AutomationProperties.SetAccessibilityView(block, AccessibilityView.Raw);
            Reserve.Children.Add(block);
        }
    }
}
