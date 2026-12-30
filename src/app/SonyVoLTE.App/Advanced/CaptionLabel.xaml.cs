using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SonyVoLTE.App.Advanced;

/// <summary>감싼 컨트롤이 비활성이면 함께 흐려지는 작은 라벨. <see cref="TextBlock"/>에는 비활성 상태가 없다.</summary>
public sealed partial class CaptionLabel : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(CaptionLabel), new PropertyMetadata(string.Empty));

    public CaptionLabel()
    {
        InitializeComponent();
        Loaded += (_, _) => ShowLook();
        IsEnabledChanged += (_, _) => ShowLook();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool IsSecondary { get; set; }

    private void ShowLook() =>
        VisualStateManager.GoToState(this, !IsEnabled ? "Blocked" : IsSecondary ? "Secondary" : "Normal", false);
}
