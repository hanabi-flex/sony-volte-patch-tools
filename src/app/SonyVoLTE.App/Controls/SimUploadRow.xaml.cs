using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App.Controls;

/// <summary>SIM 하나의 업로드 진행과 결과(<c>V03-04-019</c>).</summary>
public sealed partial class SimUploadRow : LiveControl
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(SimUploadRowViewModel), typeof(SimUploadRow), new PropertyMetadata(null, OnRowChanged));

    public SimUploadRow() => InitializeComponent();

    public SimUploadRowViewModel? Row
    {
        get => (SimUploadRowViewModel?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    private static void OnRowChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var control = (SimUploadRow)sender;
        if (e.OldValue is SimUploadRowViewModel old)
        {
            old.PropertyChanged -= control.OnValueChanged;
        }

        if (e.NewValue is SimUploadRowViewModel row)
        {
            row.PropertyChanged += control.OnValueChanged;
            control.Show(row);
        }
    }

    private void OnValueChanged(object? sender, PropertyChangedEventArgs e) => Show((SimUploadRowViewModel)sender!);

    private void Show(SimUploadRowViewModel row)
    {
        NameLabel.Text = row.Name;
        (State.Kind, State.IsMuted) = (row.Kind, !row.IsSelected);
        Bar.Value = row.Value;
        Bar.ShowError = row.ShowError;

        // 같은 상태를 다시 받아도 읽지 않고 상태 문구가 바뀔 때만 읽는다.
        if (State.Text != row.StateText)
        {
            State.Text = row.StateText;
            AutomationProperties.SetName(this, $"{row.Name} {row.StateText}");
            Announce();
        }
    }
}
