using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Devices;
using Windows.System;

namespace SonyVoLTE.App.Dialogs;

/// <summary>연결된 기기가 여러 대일 때 작업할 기기를 고른다(<c>V08-01-009</c>).</summary>
public sealed partial class DeviceSelectDialog : ContentDialog
{
    public DeviceSelectDialog(DeviceSelectDialogViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Opened += OnOpened;
        Closed += OnClosed;
    }

    public Strings Strings { get; } = App.Current.Strings;

    public DeviceSelectDialogViewModel ViewModel { get; }

    /// <summary>확인한 기기의 시리얼. 취소했으면 null.</summary>
    public string? Serial { get; private set; }

    private static Visibility When(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;

    private Visibility Unless(bool isHidden) => When(!isHidden);

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.SelectedDeviceLost += OnSelectedDeviceLost;
        ViewModel.Open();

        // 새로고침하는 동안 버튼이 비활성이 되어도 포커스가 취소로 넘어가지 않게 한다.
        var refresh = (Button)GetTemplateChild("SecondaryButton");
        refresh.AllowFocusWhenDisabled = true;
        refresh.KeyDown += OnRefreshKeyDown;

        // 고를 수 있는 첫 줄에 포커스만 둔다. 스스로 고르지는 않는다.
        var first = ViewModel.Devices.FirstOrDefault(item => item.IsSelectable);
        var target = first is null ? refresh : DeviceList.ContainerFromItem(first);
        (target as Control)?.Focus(FocusState.Programmatic);
    }

    /// <summary>비활성인 새로고침에서 누른 <c>Enter</c>가 기본 버튼인 확인을 누르지 않게 한다.</summary>
    private static void OnRefreshKeyDown(object sender, KeyRoutedEventArgs e) =>
        e.Handled |= e.Key == VirtualKey.Enter && !((Button)sender).IsEnabled;

    private async void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.SelectedDeviceLost -= OnSelectedDeviceLost;
        await ViewModel.CloseAsync();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceSelectDialogViewModel.HasError) && ViewModel.HasError)
        {
            LiveRegion.Announce(ErrorText);
        }
    }

    /// <summary>화면에는 줄이 사라진 것으로 보이므로 낭독만 한다.</summary>
    private void OnSelectedDeviceLost(object? sender, EventArgs e) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(DeviceList)?.RaiseNotificationEvent(
            AutomationNotificationKind.Other,
            AutomationNotificationProcessing.ImportantMostRecent,
            Strings.Get("common.dialog.device.lost"),
            "device-lost");

    private void OnPrimaryClick(ContentDialog sender, ContentDialogButtonClickEventArgs args) => Confirm();

    private void OnRefreshClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        ViewModel.RefreshCommand.Execute(null);
    }

    private void Confirm() => Serial = ViewModel.CanConfirm ? ViewModel.SelectedDevice?.Serial : null;

    /// <summary>목록이 <c>Enter</c>를 선택으로 쓰지 않게 하고 활성인 확인을 누른 것으로 처리한다.</summary>
    private void OnListPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;
        if (ViewModel.CanConfirm && !e.KeyStatus.WasKeyDown)
        {
            Confirm();
            Hide();
        }
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            return;
        }

        Bind(IsEnabledProperty, nameof(DeviceItem.IsSelectable));
        Bind(AutomationProperties.NameProperty, nameof(DeviceItem.AccessibleName));
        Bind(AutomationProperties.HelpTextProperty, nameof(DeviceItem.HelpText));

        void Bind(DependencyProperty property, string path) => BindingOperations.SetBinding(
            args.ItemContainer,
            property,
            new Binding { Source = args.Item, Path = new PropertyPath(path), Mode = BindingMode.OneWay });
    }

    private void OnTableSizeChanged(object sender, SizeChangedEventArgs e) => Table.Width = Math.Max(Table.MinWidth, e.NewSize.Width);
}
