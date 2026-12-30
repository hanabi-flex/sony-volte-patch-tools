using System.Numerics;
using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace SonyVoLTE.App.Controls;

/// <summary>닫을 수 없는 안내 막대와 앱 안 링크. 빠진 도구와 엔진 잠금을 알린다.</summary>
public sealed partial class NoticeBar : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(NoticeBar), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity), typeof(InfoBarSeverity), typeof(NoticeBar), new PropertyMetadata(InfoBarSeverity.Error));

    public static readonly DependencyProperty LinkTextProperty = DependencyProperty.Register(
        nameof(LinkText), typeof(string), typeof(NoticeBar), new PropertyMetadata(null, OnLinkTextChanged));

    public static readonly DependencyProperty LinkCommandProperty = DependencyProperty.Register(
        nameof(LinkCommand), typeof(ICommand), typeof(NoticeBar), new PropertyMetadata(null));

    public NoticeBar()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (Find(Bar) is { } message)
            {
                message.SizeChanged += (_, _) => CenterText();
            }

            CenterText();
        };
        Bar.SizeChanged += (_, _) => CenterText();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public InfoBarSeverity Severity
    {
        get => (InfoBarSeverity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    /// <summary>없으면 링크를 접는다.</summary>
    public string? LinkText
    {
        get => (string?)GetValue(LinkTextProperty);
        set => SetValue(LinkTextProperty, value);
    }

    public ICommand? LinkCommand
    {
        get => (ICommand?)GetValue(LinkCommandProperty);
        set => SetValue(LinkCommandProperty, value);
    }

    // InfoBar는 높이 48 안에 두 줄을 넣을 때 아래 여백을 남기지 않는다. 글과 링크가 옆으로 놓였으면 글을 가운데로 올린다.
    private void CenterText()
    {
        if (Find(Bar) is { } message)
        {
            var isTwoLines = message.ActualHeight > message.FontSize * 2;
            message.Translation = new Vector3(0, isTwoLines && Bar.ActualHeight <= 52 ? -6 : 0, 0);
        }
    }

    private static TextBlock? Find(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            var found = child is TextBlock { Name: "Message" } text ? text : Find(child);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static void OnLinkTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((NoticeBar)sender).Link.Visibility = string.IsNullOrEmpty((string?)e.NewValue) ? Visibility.Collapsed : Visibility.Visible;
}
