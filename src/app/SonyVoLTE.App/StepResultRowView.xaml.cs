using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App;

/// <summary>결과 화면의 한 줄. 색과 글리프는 단계 결과의 이름과 같은 상태로 정한다.</summary>
public sealed partial class StepResultRowView : UserControl
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(StepResultRow), typeof(StepResultRowView), new PropertyMetadata(null, OnRowChanged));

    public StepResultRowView() => InitializeComponent();

    public StepResultRow? Row
    {
        get => (StepResultRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    private static void OnRowChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is StepResultRow row)
        {
            var view = (StepResultRowView)sender;
            view.NameText.Text = row.Name;
            view.ValueText.Text = row.Value;
            AutomationProperties.SetName(view, row.AccessibleName);
            VisualStateManager.GoToState(view, row.State.ToString(), false);
        }
    }
}
