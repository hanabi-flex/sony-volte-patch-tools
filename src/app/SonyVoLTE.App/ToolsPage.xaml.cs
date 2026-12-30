using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Tools;
using Windows.ApplicationModel.DataTransfer;
using VirtualKey = Windows.System.VirtualKey;

namespace SonyVoLTE.App;

/// <summary>기타 도구(V05-01).</summary>
public sealed partial class ToolsPage : Page, ITaskPage
{
    private const double MinApkListHeight = 124;

    // 카드 두 장이 나란히 있으면 설명이 네댓 글자마다 줄을 바꾸는 폭이다.
    private const double MinCardsWidth = 480;

    private static readonly TimeSpan DialogCloseLimit = TimeSpan.FromSeconds(1);

    private readonly InputGuard _guard = new(TimeProvider.System);
    private ToolsScreen? _screen;
    private string? _deviceText;
    private string? _newflasherText;

    // 확인하는 동안 비활성이 되어 잃은 포커스를 다시 켜질 때 돌려준다.
    private bool _returnsToNewflasher;

    public ToolsPage()
    {
        ViewModel = new ToolsPageViewModel(App.Current.WizardContext, Companion());
        InitializeComponent();
        Scrolling.KeepBody(PageScroll, RootGrid, Grid.GetRow(Body));
        Scrolling.AllowKeyboard(ListScroll, DetailScroll);
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.Monitor.PropertyChanged += OnMonitorChanged;
        ViewModel.RunDeclined += (_, _) => _ = FocusAsync(ViewModel.CurrentScreen, isReturning: true);
        ViewModel.AutoSwitching += (_, _) => _guard.Block();
        Loaded += (_, _) => FocusTool();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public ToolsPageViewModel ViewModel { get; }

    public IPageTask PageTask => ViewModel;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
#if DEBUG
        Dev.DevOptions.Shrink(PageScroll);
#endif
        var target = e.Parameter as ToolsTarget;
        _ = ViewModel.EnterAsync(target?.ScreenId ?? e.Parameter as string, target?.StartsKeepOnly == true);

        // 첫 화면은 뷰 모델의 처음 값과 같아 바뀐 것으로 알리지 않는다.
        ShowScreen();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => ViewModel.Close();

    private static IXperiaCompanion Companion()
    {
#if DEBUG
        if (App.IsDevelopment)
        {
            return new Dev.DevCompanion();
        }
#endif
        return new XperiaCompanion();
    }

    private Visibility Unless(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    private Visibility IfText(string text) => Unless(text.Length == 0);

    private Visibility IfAny(IReadOnlyList<string> items) => Unless(items.Count == 0);

    private string Folder(string? path) => path ?? string.Empty;

    private double Progress(double? value) => value ?? 0;

    /// <summary>비활성이면 체크박스의 비활성 색을 물려받는다.</summary>
    private Style NoteStyleOf(bool isEnabled) => (Style)Resources[isEnabled ? "SecondaryNoteStyle" : "NoteStyle"];

    private Style NewflasherStyleOf(bool hasError) => (Style)Resources[hasError ? "ErrorNoteStyle" : "SecondaryNoteStyle"];

    /// <summary>파일이면 전체 경로를, 안내나 오류이면 줄어들었을 때 읽을 수 있게 문구를 보인다.</summary>
    private string NewflasherTip(bool hasError, string? path, string text) => hasError ? text : path ?? text;

    private string CompanionName(string locale) =>
        $"{Strings.Get("tools.restore.companion.title")}, {Strings.Get("common.button.run")}";

    private void OnGroupHeaderEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var header = (ContentControl)sender;
        ((TextBlock)header.Content).Style = (Style)Resources[header.IsEnabled ? "SecondaryNoteStyle" : "DisabledNoteStyle"];
    }

    /// <summary>기본 템플릿은 상자를 전체 높이의 가운데에 둔다. 설명이 있는 옵션은 첫 줄에 맞춘다.</summary>
    private void OnOptionLoaded(object sender, RoutedEventArgs e)
    {
        // 다른 기능을 먼저 열면 접혀 있어 템플릿이 아직 없다.
        var option = (Control)sender;
        option.ApplyTemplate();
        var box = (FrameworkElement)VisualTreeHelper.GetChild(VisualTreeHelper.GetChild(option, 0), 0);
        box.VerticalAlignment = VerticalAlignment.Top;
        box.Margin = new Thickness(0, 6, 0, 0);
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) =>
        ListColumn.Width = new GridLength(e.NewSize.Width < BottomBarLayout.NarrowWidth ? 240 : 332);

    private void OnCardsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var isStacked = e.NewSize.Width < MinCardsWidth;
        SecondCardColumn.Width = isStacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        RestoreCards.ColumnSpacing = isStacked ? 0 : 12;
        Grid.SetRow(NewflasherCard, isStacked ? 1 : 0);
        Grid.SetColumn(NewflasherCard, isStacked ? 0 : 1);
    }

    /// <summary>목록이 남은 높이를 쓰고 스스로 스크롤하게 높이를 정해 준다. 세 행이 들어가지 않으면 본문이 스크롤한다.</summary>
    private void OnApkPartSizeChanged(object sender, SizeChangedEventArgs e) => ApkPanel.Height = Math.Max(
        DetailScroll.ViewportHeight,
        ApkText.ActualHeight + ApkText.Margin.Bottom + MinApkListHeight);

    private void OnMonitorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.Monitor.ConnectedText) && _deviceText != ViewModel.Monitor.ConnectedText)
        {
            _deviceText = ViewModel.Monitor.ConnectedText;
            Announce(DeviceValue);
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewModel.CurrentScreen):
                ShowScreen();
                break;
            case nameof(ViewModel.IsAdbMissing) when ViewModel.IsAdbMissing:
                Announce(AdbMissingBar);
                break;
            case nameof(ViewModel.ShizukuAppText):
                Announce(ShizukuAppValue);
                break;
            case nameof(ViewModel.ShizukuServiceText):
                Announce(ShizukuServiceValue);
                break;
            case nameof(ViewModel.IsShizukuMissing) when ViewModel.IsShizukuMissing:
                Announce(ShizukuNeedApp);
                break;
            case nameof(ViewModel.FolderCheck) when ViewModel.KeepOnlyReason is not null:
                // 비활성 옵션은 포커스를 받지 않으므로 폴더 검사 결과에 이어서 이유를 읽는다.
                Announce(KeepOnlyNote);
                break;
            case nameof(ViewModel.NewflasherText) when _newflasherText != ViewModel.NewflasherText:
                _newflasherText = ViewModel.NewflasherText;
                Announce(NewflasherFile);
                break;
            case nameof(ViewModel.HasCompanionError) when ViewModel.HasCompanionError:
                Announce(CompanionError);
                break;
            case nameof(ViewModel.OpenErrorText) when ViewModel.OpenErrorText.Length > 0:
                // 카드가 있는지에 따라 하나만 보인다. 작은 창에서는 누른 링크와 떨어져 있어 보이게 스크롤한다.
                var openError = ViewModel.HasGuideCard ? GuideOpenError : AloneOpenError;
                Scrolling.Show(openError);
                Announce(openError);
                break;
        }
    }

    /// <summary>안내가 보이고 나서 읽게 한다. 숨은 화면의 값은 읽지 않는다.</summary>
    private void Announce(FrameworkElement element) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (element.IsLoaded && element.ActualHeight > 0)
        {
            LiveRegion.Announce(element);
        }
    });

    private void ShowScreen()
    {
        var from = _screen;
        _screen = ViewModel.CurrentScreen;
        VisualStateManager.GoToState(this, ViewModel.CurrentScreen.ToString(), false);
        if (!IsLoaded)
        {
            return;
        }

        if (IsRun(ViewModel.CurrentScreen))
        {
            RunPanel.ShowHeader();
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, RunLog.ScrollToEnd);
        }
        else
        {
            DetailScroll.ChangeView(null, 0, null, disableAnimation: true);
        }

        _ = FocusAsync(ViewModel.CurrentScreen, isReturning: from is { } old && IsRun(old));
    }

    private static bool IsRun(ToolsScreen screen) => screen is ToolsScreen.S005 or ToolsScreen.S010 or ToolsScreen.S011;

    private async Task FocusAsync(ToolsScreen screen, bool isReturning)
    {
        // 작업이 끝나 스스로 닫히는 대화상자가 포커스를 되돌린 뒤에 옮긴다. 사용자가 답할 대화상자는 그대로 둔다.
        for (var waited = TimeSpan.Zero; App.Current.Dialogs.IsOpen && waited < DialogCloseLimit; waited += TimeSpan.FromSeconds(0.05))
        {
            await Task.Delay(50);
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (IsLoaded && ViewModel.CurrentScreen == screen && !App.Current.Dialogs.IsOpen)
            {
                MoveFocus(screen, isReturning);
            }
        });
    }

    private void MoveFocus(ToolsScreen screen, bool isReturning)
    {
        // 방금 보인 목록과 로그는 배치가 끝나야 포커스를 받는다.
        RootGrid.UpdateLayout();
        if (screen == ToolsScreen.S005)
        {
            RunLog.FocusByCode();
        }
        else if (IsRun(screen) || (isReturning && ViewModel.Primary?.Command.CanExecute(null) == true))
        {
            Bottom.FocusPrimary();
        }
        else if (isReturning || !IsListFocused())
        {
            FocusTool();
        }
    }

    private bool IsListFocused()
    {
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (focused is not null && focused != ToolList)
        {
            focused = VisualTreeHelper.GetParent(focused);
        }

        return focused is not null;
    }

    private void FocusTool()
    {
        RootGrid.UpdateLayout();
        if (ToolList.ContainerFromItem(ViewModel.SelectedTool) is Control tool)
        {
            tool.Focus(FocusState.Programmatic);
            tool.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        }
    }

    // 명령보다 먼저 오므로 아직 포커스가 있다.
    private void OnNewflasherBrowseClick(object sender, RoutedEventArgs e) =>
        _returnsToNewflasher = NewflasherBrowse.FocusState != FocusState.Unfocused;

    private void OnNewflasherBrowseEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (NewflasherBrowse.IsEnabled && _returnsToNewflasher)
        {
            _returnsToNewflasher = false;
            if (!App.Current.Dialogs.IsOpen)
            {
                NewflasherBrowse.Focus(FocusState.Programmatic);
            }
        }
    }

    private void OnApkContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue)
        {
            BindingOperations.SetBinding(args.ItemContainer, AutomationProperties.NameProperty, new Binding
            {
                Source = args.Item,
                Path = new PropertyPath(nameof(ApkItem.AccessibleName)),
                Mode = BindingMode.OneWay,
            });
        }
    }

    private void OnApkKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Space or VirtualKey.Delete))
        {
            return;
        }

        e.Handled = true;
        if (e.KeyStatus.WasKeyDown || _guard.IsBlocked)
        {
            return;
        }

        if (e.Key == VirtualKey.Delete)
        {
            if (ViewModel.RemoveApkCommand.CanExecute(null))
            {
                ViewModel.RemoveApkCommand.Execute(null);
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                    (ApkList.ContainerFromItem(ViewModel.SelectedApk) as Control ?? ApkAdd).Focus(FocusState.Keyboard));
            }
        }
        else if (ViewModel.SelectedApk is { CanCheck: true } item)
        {
            item.IsChecked = !item.IsChecked;

            // 포커스는 행에 있어 안쪽 체크박스가 바뀐 것은 낭독되지 않는다.
            FrameworkElementAutomationPeer.CreatePeerForElement(ApkList)?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted,
                AutomationNotificationProcessing.ImportantMostRecent,
                item.CheckText,
                "apk-check");
        }
    }

    private void OnApkDragOver(object sender, DragEventArgs e) =>
        e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.StorageItems) ? DataPackageOperation.Copy : DataPackageOperation.None;

    private async void OnApkDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            ViewModel.AddApkFiles(items.Select(item => item.Path).Where(File.Exists));
        }
        catch (Exception)
        {
            // 압축 파일 안의 항목처럼 경로가 없는 것을 놓으면 읽지 못한다. 고르지 않은 것으로 둔다.
        }
        finally
        {
            deferral.Complete();
        }
    }
}
