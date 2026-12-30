using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Advanced;
using SonyVoLTE.Core.Devices;

namespace SonyVoLTE.App.Advanced;

/// <summary>기기 목록 확인(<c>V04-01-004</c>).</summary>
public sealed partial class DevicesView : UserControl
{
    public DevicesView(DevicesFeature viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        DevicesError.LinkCommand = viewModel.Page.OpenDependenciesCommand;
    }

    public Strings Strings { get; } = App.Current.Strings;

    public DevicesFeature ViewModel { get; }

    /// <summary>첫 입력 컨트롤에 포커스를 준다.</summary>
    public bool FocusFirst() => (DeviceTable.ContainerFromItem(DeviceTable.SelectedItem) as Control)?.Focus(FocusState.Programmatic) == true;

    private Visibility WhenSet(string text) => text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    private Visibility WhenEmpty(string text) => text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnTableSizeChanged(object sender, SizeChangedEventArgs e) => Table.Width = Math.Max(Table.MinWidth, e.NewSize.Width);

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
}
