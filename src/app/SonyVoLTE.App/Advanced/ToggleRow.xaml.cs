using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SonyVoLTE.App.Advanced;

/// <summary>왼쪽에 제목과 설명, 오른쪽 끝에 켜짐·꺼짐 글자가 없는 토글을 둔 줄(STYLE_GUIDE '토글').</summary>
public sealed partial class ToggleRow : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ToggleRow), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(ToggleRow), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
        nameof(IsOn), typeof(bool), typeof(ToggleRow), new PropertyMetadata(false));

    public static readonly DependencyProperty CanToggleProperty = DependencyProperty.Register(
        nameof(CanToggle), typeof(bool), typeof(ToggleRow), new PropertyMetadata(true, OnCanToggleChanged));

    public ToggleRow() => InitializeComponent();

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public bool IsOn
    {
        get => (bool)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
    }

    /// <summary>끌 수 없는 줄도 제목과 설명은 그대로 보인다.</summary>
    public bool CanToggle
    {
        get => (bool)GetValue(CanToggleProperty);
        set => SetValue(CanToggleProperty, value);
    }

    private static void OnCanToggleChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        VisualStateManager.GoToState((ToggleRow)sender, (bool)e.NewValue ? "Normal" : "Blocked", false);

    public bool FocusToggle() => Toggle.Focus(FocusState.Programmatic);
}
