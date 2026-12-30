using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Dependencies;
using SonyVoLTE.Core.Wizard;
using VirtualKey = Windows.System.VirtualKey;

namespace SonyVoLTE.App;

/// <summary>필수 프로그램의 점검, 설치와 제거(V02-01).</summary>
public sealed partial class DependenciesPage : Page, ITaskPage
{
    private static readonly TimeSpan DialogCloseLimit = TimeSpan.FromSeconds(1);

    private readonly InputGuard _guard = new(TimeProvider.System);
    private DependenciesScreen _screen = DependenciesScreen.S008;
    private bool _wasVerifying;
    private bool _hadRemoveHint;

    public DependenciesPage()
    {
        ViewModel = new DependenciesPageViewModel(App.Current.WizardContext, RestartAction());
        InitializeComponent();
        Scrolling.KeepBody(PageScroll, RootGrid, Grid.GetRow(ListArea));
        Scrolling.AllowKeyboard(ListScroll, DetailScroll);
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.AutoSwitching += (_, _) => _guard.Block();

        // 처음 들어오면 점검이 항목을 알릴 때까지 포커스를 줄 행이 없다.
        ViewModel.Items.CollectionChanged += (_, _) =>
        {
            if (ViewModel is { CurrentScreen: DependenciesScreen.S008, Items.Count: 1 })
            {
                _ = FocusAsync(DependenciesScreen.S008);
            }
        };
    }

    public Strings Strings { get; } = App.Current.Strings;

    public DependenciesPageViewModel ViewModel { get; }

    public IPageTask PageTask => ViewModel;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var target = e.Parameter as WizardReturnTarget;
#if DEBUG
        Dev.DevOptions.Shrink(PageScroll);
        if (App.IsDevelopment && Dev.DevOptions.Read("from") == "unlock")
        {
            target ??= new WizardReturnTarget(1, "V03-02-001");
        }
#endif
        _ = ViewModel.EnterAsync(target);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => ViewModel.Close();

    /// <summary>확인용 실행에서는 PC를 다시 시작하지 않는다.</summary>
    private static Func<bool> RestartAction()
    {
#if DEBUG
        if (App.IsDevelopment)
        {
            return () => Dev.DevOptions.Read("reboot") != "fail";
        }
#endif
        return NativeMethods.RestartWindows;
    }

    /// <summary>점검하는 동안의 값은 필드 이름과 같은 보조 색이다.</summary>
    private Style ValueStyle(DependencyStatus status) =>
        (Style)DetailFields.Resources[status == DependencyStatus.Checking ? "FieldNameStyle" : "FieldValueStyle"];

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) =>
        ListColumn.Width = new GridLength(e.NewSize.Width < BottomBarLayout.NarrowWidth ? 240 : 332);

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        var old = _screen;
        _screen = ViewModel.CurrentScreen;
        if (_screen != old)
        {
            ShowScreen(_screen);
        }
        else if (_wasVerifying && !ViewModel.IsVerifying && _screen == DependenciesScreen.S009)
        {
            // 재확인하는 동안 누른 버튼이 비활성이 되어 포커스를 잃었다.
            _ = FocusAsync(_screen);
            Announce(CheckErrorText);
        }

        _wasVerifying = ViewModel.IsVerifying;
        if (ViewModel.ShowRemoveHint && !_hadRemoveHint)
        {
            Announce(RemoveHint);
        }

        _hadRemoveHint = ViewModel.ShowRemoveHint;
    }

    private void ShowScreen(DependenciesScreen screen)
    {
        if (screen == DependenciesScreen.S009)
        {
            Announce(ViewModel.HasCheckError ? CheckErrorText : ListHint);
            return;
        }

        _ = FocusAsync(screen);
        if (ViewModel.IsRunArea)
        {
            Run.ShowHeader();
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, RunLog.ScrollToEnd);
        }
    }

    /// <summary>안내가 보이고 나서 읽게 한다.</summary>
    private void Announce(TextBlock text) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (text.Visibility == Visibility.Visible)
        {
            LiveRegion.Announce(text);
        }
    });

    private async Task FocusAsync(DependenciesScreen screen)
    {
        // 작업이 끝나 스스로 닫히는 대화상자가 포커스를 되돌린 뒤에 옮긴다. 사용자가 답할 대화상자는 그대로 둔다.
        for (var waited = TimeSpan.Zero; App.Current.Dialogs.IsOpen && waited < DialogCloseLimit; waited += TimeSpan.FromSeconds(0.05))
        {
            await Task.Delay(50);
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (ViewModel.CurrentScreen == screen && !App.Current.Dialogs.IsOpen)
            {
                MoveFocus(screen);
            }
        });
    }

    private void MoveFocus(DependenciesScreen screen)
    {
        // 방금 보인 목록과 로그는 배치가 끝나야 포커스를 받는다.
        RootGrid.UpdateLayout();
        switch (screen)
        {
            case DependenciesScreen.S008:
                FocusRow(ViewModel.SelectedItem, FocusState.Programmatic);
                break;
            case DependenciesScreen.S010 or DependenciesScreen.S011:
                RunLog.FocusByCode();
                break;
            case DependenciesScreen.S005:
                // 주 동작이 PC를 다시 시작하는 버튼이라 포커스는 확인에 둔다.
                (Bottom.FindName("SecondarySlot") as Control)?.Focus(FocusState.Programmatic);
                break;
            default:
                Bottom.FocusPrimary();
                break;
        }
    }

    private void FocusRow(DependencyRow? row, FocusState state)
    {
        if (row is not null)
        {
            (ItemList.ContainerFromItem(row) as Control)?.Focus(state);
        }
    }

    /// <summary>누르면 일부 상태로 가지 않게 뷰 모델이 정한 값으로 되돌린다.</summary>
    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleAllCommand.Execute(null);
        SelectAllCheck.IsChecked = ViewModel.AllChecked;
    }

    /// <summary>체크박스를 눌러도 그 행의 상세를 보인다.</summary>
    private void OnRowPressed(object? sender, EventArgs e)
    {
        ViewModel.SelectedItem = ((DependencyRowView)sender!).Item;
        FocusRow(ViewModel.SelectedItem, FocusState.Pointer);
    }

    /// <summary>목록이 <c>Space</c>와 <c>Enter</c>를 행 선택에 쓰지 않게 한다.</summary>
    private void OnListPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Space or VirtualKey.Enter))
        {
            return;
        }

        e.Handled = true;
        if (e.KeyStatus.WasKeyDown || _guard.IsBlocked)
        {
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            if (ViewModel.InstallCommand.CanExecute(null))
            {
                ViewModel.InstallCommand.Execute(null);
            }
        }
        else if (ViewModel.SelectedItem is { CanCheck: true } row)
        {
            row.IsChecked = !row.IsChecked;

            // 포커스는 행에 있어 안쪽 체크박스가 바뀐 것은 낭독되지 않는다.
            FrameworkElementAutomationPeer.CreatePeerForElement(ItemList)?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted,
                AutomationNotificationProcessing.ImportantMostRecent,
                row.CheckText,
                "dependency-check");
        }
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue)
        {
            BindingOperations.SetBinding(args.ItemContainer, AutomationProperties.NameProperty, new Binding
            {
                Source = args.Item,
                Path = new PropertyPath(nameof(DependencyRow.AccessibleName)),
                Mode = BindingMode.OneWay,
            });
        }
    }
}
