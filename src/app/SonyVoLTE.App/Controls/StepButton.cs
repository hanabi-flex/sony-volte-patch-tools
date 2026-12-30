using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>단계 목록의 항목 하나.</summary>
public sealed partial class StepButton : Button
{
    public static readonly DependencyProperty NumberProperty = DependencyProperty.Register(
        nameof(Number), typeof(string), typeof(StepButton), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty StepNameProperty = DependencyProperty.Register(
        nameof(StepName), typeof(string), typeof(StepButton), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IsCheckedProperty = DependencyProperty.Register(
        nameof(IsChecked), typeof(bool), typeof(StepButton), new PropertyMetadata(false, OnLookChanged));

    public static readonly DependencyProperty IsCurrentProperty = DependencyProperty.Register(
        nameof(IsCurrent), typeof(bool), typeof(StepButton), new PropertyMetadata(false, OnLookChanged));

    public StepButton()
    {
        Style = (Style)Application.Current.Resources["StepButtonStyle"];
        IsEnabledChanged += (_, _) => ShowLook();
    }

    public string Number
    {
        get => (string)GetValue(NumberProperty);
        set => SetValue(NumberProperty, value);
    }

    public string StepName
    {
        get => (string)GetValue(StepNameProperty);
        set => SetValue(StepNameProperty, value);
    }

    public bool IsChecked
    {
        get => (bool)GetValue(IsCheckedProperty);
        set => SetValue(IsCheckedProperty, value);
    }

    public bool IsCurrent
    {
        get => (bool)GetValue(IsCurrentProperty);
        set => SetValue(IsCurrentProperty, value);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        ShowLook();
    }

    private static void OnLookChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((StepButton)sender).ShowLook();

    /// <summary>기록 중에는 누를 수 없지만 현재 단계의 모양은 그대로 두어 어느 단계인지 보이게 한다.</summary>
    private void ShowLook()
    {
        var look = (IsCurrent, IsEnabled) switch
        {
            (true, _) => "Current",
            (_, true) => string.Empty,
            _ => "Disabled",
        };
        VisualStateManager.GoToState(this, look + (IsChecked ? "Done" : IsCurrent ? string.Empty : "Todo"), false);
    }
}
