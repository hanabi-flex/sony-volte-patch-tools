using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App.Controls;

/// <summary>SIM 슬롯 하나의 통신사 선택(<c>V03-04-013</c>).</summary>
public sealed partial class SimCarrierCard : UserControl
{
    public static readonly DependencyProperty SlotProperty = DependencyProperty.Register(
        nameof(Slot), typeof(SimSlotViewModel), typeof(SimCarrierCard), new PropertyMetadata(null, OnSlotChanged));

    public static readonly DependencyProperty NameKeyProperty = DependencyProperty.Register(
        nameof(NameKey), typeof(string), typeof(SimCarrierCard), new PropertyMetadata("common.efs.sim1"));

    public static readonly DependencyProperty DescriptionKeyProperty = DependencyProperty.Register(
        nameof(DescriptionKey), typeof(string), typeof(SimCarrierCard), new PropertyMetadata("efs.carrier.sim1.desc"));

    public SimCarrierCard()
    {
        InitializeComponent();
        Carriers.Loaded += (_, _) => ShowCarrier();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public SimSlotViewModel? Slot
    {
        get => (SimSlotViewModel?)GetValue(SlotProperty);
        set => SetValue(SlotProperty, value);
    }

    public string NameKey
    {
        get => (string)GetValue(NameKeyProperty);
        set => SetValue(NameKeyProperty, value);
    }

    public string DescriptionKey
    {
        get => (string)GetValue(DescriptionKeyProperty);
        set => SetValue(DescriptionKeyProperty, value);
    }

    public void FocusCarriers()
    {
        if (Carriers.ContainerFromIndex(Carriers.SelectedIndex) is Control item)
        {
            item.Focus(FocusState.Programmatic);
        }
    }

    private static void OnSlotChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((SimCarrierCard)sender).ShowCarrier();

    private string AccessibleName(string locale, string nameKey) => $"{Strings.Get(nameKey)} {Strings.Get("efs.carrier.label")}";

    private void ShowCarrier()
    {
        if (Slot is { } slot && Carriers.Items.Count > 0)
        {
            Carriers.SelectedIndex = (int)slot.Carrier;
        }
    }

    private void OnCarrierSelected(object sender, SelectionChangedEventArgs e)
    {
        // 템플릿을 적용하는 동안에는 선택이 잠시 비거나 첫 항목이 된다.
        if (Slot is { } slot && Carriers.IsLoaded && Carriers.SelectedIndex >= 0)
        {
            slot.Carrier = (SimCarrier)Carriers.SelectedIndex;
        }
    }
}
