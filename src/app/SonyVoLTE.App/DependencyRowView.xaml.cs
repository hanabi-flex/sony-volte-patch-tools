using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Dependencies;

namespace SonyVoLTE.App;

/// <summary>필수 프로그램 목록의 한 줄. 행 선택과 키 입력은 감싼 목록이 맡는다.</summary>
public sealed partial class DependencyRowView : UserControl
{
    /// <summary>항목 이름을 두 줄에 넣을 수 있는 가장 좁은 폭. 이보다 좁으면 상태를 이름 아래로 내린다.</summary>
    private const double NameWidth = 90;

    // 체크 상자와 이름 사이까지의 폭.
    private const double CheckWidth = 28;

    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(DependencyRow), typeof(DependencyRowView), new PropertyMetadata(null, OnItemChanged));

    public DependencyRowView()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach(Item);
        Unloaded += (_, _) => Detach(Item);
    }

    /// <summary>체크박스를 눌렀다. 목록은 체크박스가 받은 입력을 알지 못한다.</summary>
    public event EventHandler? Pressed;

    public DependencyRow? Item
    {
        get => (DependencyRow?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    private static void OnItemChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var view = (DependencyRowView)sender;
        view.Detach((DependencyRow?)e.OldValue);
        if (view.IsLoaded)
        {
            view.Attach((DependencyRow?)e.NewValue);
        }
    }

    private void Attach(DependencyRow? item)
    {
        Detach(item);
        if (item is not null)
        {
            item.PropertyChanged += OnItemPropertyChanged;
            Show(item);
        }
    }

    private void Detach(DependencyRow? item)
    {
        if (item is not null)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e) => Show((DependencyRow)sender!);

    private void Show(DependencyRow item)
    {
        NameText.Text = item.Name;
        StateText.Text = item.StatusText;
        Check.IsChecked = item.IsChecked;
        Check.IsEnabled = item.CanCheck;
        Icon.Visibility = item.Status is DependencyStatus.Installed or DependencyStatus.Required ? Visibility.Collapsed : Visibility.Visible;
        Icon.Kind = item.Status switch
        {
            DependencyStatus.Checking => StatusLineKind.Running,
            DependencyStatus.Reboot => StatusLineKind.Warning,
            _ => StatusLineKind.Failed,
        };
        VisualStateManager.GoToState(this, item.Status.ToString(), false);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var room = RootGrid.ActualWidth - CheckWidth - RootGrid.ColumnSpacing - StatePanel.ActualWidth;
        var isBelow = room < NameWidth * Scrolling.TextScale;
        Grid.SetRow(StatePanel, isBelow ? 1 : 0);
        Grid.SetColumn(StatePanel, isBelow ? 0 : 1);
        Grid.SetColumnSpan(StatePanel, isBelow ? 2 : 1);
        StatePanel.Margin = isBelow ? new Thickness(CheckWidth, 0, 0, 4) : default;
    }

    private void OnCheckClick(object sender, RoutedEventArgs e)
    {
        if (Item is { } item)
        {
            item.IsChecked = Check.IsChecked == true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }
    }
}
