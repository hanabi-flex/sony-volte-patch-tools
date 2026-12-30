using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core.Devices;

namespace SonyVoLTE.App.Advanced;

/// <summary>기기 목록 확인 표의 한 줄. 선택과 입력은 감싼 목록이 맡고 라디오는 표시만 한다.</summary>
public sealed partial class AdvancedDeviceRow : UserControl
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(DeviceItem), typeof(AdvancedDeviceRow), new PropertyMetadata(null, OnItemChanged));

    public AdvancedDeviceRow()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach(Item);
        Unloaded += (_, _) => Detach(Item);
    }

    public DeviceItem? Item
    {
        get => (DeviceItem?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    private static void OnItemChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var row = (AdvancedDeviceRow)sender;
        row.Detach((DeviceItem?)e.OldValue);
        if (row.IsLoaded)
        {
            row.Attach((DeviceItem?)e.NewValue);
        }
    }

    private void Attach(DeviceItem? item)
    {
        Detach(item);
        if (item is not null)
        {
            item.PropertyChanged += OnItemPropertyChanged;
            Show(item);
        }
    }

    private void Detach(DeviceItem? item)
    {
        if (item is not null)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e) => Show((DeviceItem)sender!);

    private void Show(DeviceItem item)
    {
        ModeText.Text = item.Mode;
        SerialText.Text = item.MaskedSerial;
        ModelText.Text = item.Model;
        StateText.Text = item.State;
        Radio.IsChecked = item.IsSelected;
        Radio.IsEnabled = item.IsSelectable;
        VisualStateManager.GoToState(this, item.IsSelectable ? "Selectable" : "Blocked", false);
    }
}
