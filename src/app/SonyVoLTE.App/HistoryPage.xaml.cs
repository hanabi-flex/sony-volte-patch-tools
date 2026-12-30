using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.History;
using VirtualKey = Windows.System.VirtualKey;

namespace SonyVoLTE.App;

/// <summary>작업 기록(V06-01).</summary>
public sealed partial class HistoryPage : Page, ITaskPage
{
    private const double MaxOutputLines = 10;

    private IReadOnlyList<HistoryGroup>? _shownRecords;
    private HistoryDetail? _shownDetail;
    private Place _place;
    private ExportSaveState _shownSave;
    private bool _wasCopied;
    private bool _wasRetrying;
    private bool _hadDetailError;
    private bool _hadPreviewError;

    public HistoryPage()
    {
        var app = App.Current;
#if DEBUG
        if (App.IsDevelopment)
        {
            Dev.DevEngine.Prepare(app.Startup);
        }
#endif
        ViewModel = new HistoryPageViewModel(app.WizardContext, app.Startup.Folder, CopyFile(), TimeProvider.System);
        InitializeComponent();
        Scrolling.KeepBody(PageScroll, RootGrid, Grid.GetRow(BodyGrid));
        Scrolling.AllowKeyboard(DetailScroll, EmptyScroll, ReadErrorScroll, ExportScroll);
        OutputLog.MaxHeight = ((MaxOutputLines * 18) + 14) * Scrolling.TextScale;
        ViewModel.PropertyChanged += OnViewModelChanged;
    }

    /// <summary>포커스를 새로 줄 때를 가르는 화면.</summary>
    private enum Place
    {
        Loading,
        List,
        Empty,
        ReadError,
        Export,
    }

    public Strings Strings { get; } = App.Current.Strings;

    public HistoryPageViewModel ViewModel { get; }

    public IPageTask PageTask => ViewModel;

    public static Visibility HasMark(HistoryMark mark) => Show(mark != HistoryMark.None);

    public static Visibility HasNoMark(HistoryMark mark) => Show(mark == HistoryMark.None);

    public static Thickness HeaderMargin(bool isFirst) => new(16, isFirst ? 4 : 10, 16, 4);

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var request = e.Parameter as HistoryExportRequest;
#if DEBUG
        Dev.DevOptions.Shrink(PageScroll);
        if (App.IsDevelopment)
        {
            request ??= Dev.DevEngine.ExportRequest;
        }
#endif
        _ = ViewModel.EnterAsync(request);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => ViewModel.Close();

    private static double DisabledOpacity => (double)Application.Current.Resources["ListViewItemDisabledThemeOpacity"];

    private static Action<string, string> CopyFile()
    {
#if DEBUG
        if (App.IsDevelopment)
        {
            return Dev.DevEngine.CopyFile;
        }
#endif
        return (source, target) => File.Copy(source, target, overwrite: true);
    }

    private static Visibility Show(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;

    private Visibility HasError(HistoryDetail? detail) => Show(detail?.ErrorKind is not null);

    private Visibility HasNoError(HistoryDetail? detail) => Show(detail is { ErrorKind: null });

    private Visibility HasSteps(HistoryDetail? detail) => Show(detail is { Steps.Count: > 0 });

    private Visibility HasExitCode(HistoryDetail? detail) => Show(detail?.ExitCodeText is not null);

    private Visibility HasCommand(HistoryDetail? detail) => Show(!string.IsNullOrEmpty(detail?.Command));

    private Visibility HasOutput(HistoryDetail? detail) => Show(detail is { OutputLines.Count: > 0 });

    private StatusCardKind CardKind(HistoryDetail? detail) => detail?.ErrorKind ?? StatusCardKind.Neutral;

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) =>
        ListColumn.Width = new GridLength(e.NewSize.Width < BottomBarLayout.NarrowWidth ? 240 : 332);

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        ShowRecords();
        if (_shownDetail != ViewModel.Detail)
        {
            _shownDetail = ViewModel.Detail;
            DetailScroll.ChangeView(null, 0, null, disableAnimation: true);
        }

        var place = FindPlace();
        if (place != _place)
        {
            _place = place;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, FocusPlace);
        }
        else if (_wasRetrying && !ViewModel.IsRetrying && place == Place.Export)
        {
            // 만드는 동안 주 동작이 비활성이라 포커스를 잃었다.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Bottom.FocusPrimary);
        }

        _wasRetrying = ViewModel.IsRetrying;
        AnnounceChanges();
    }

    /// <summary>목록을 바꾼 바로 뒤에 선택을 되돌린다. 묶음으로는 순서를 정할 수 없다.</summary>
    private void ShowRecords()
    {
        if (!ReferenceEquals(_shownRecords, ViewModel.GroupedRecords))
        {
            var hadFocus = HasFocus(RecordList);
            _shownRecords = ViewModel.GroupedRecords;
            RecordSource.Source = _shownRecords;
            RecordList.SelectedItem = ViewModel.SelectedRecord;

            // 목록을 바꾸면 맨 위로 돌아가고 행에 있던 포커스도 잃는다.
            ShowSelectedRecord(hadFocus);
        }

        if (!Equals(RecordList.SelectedItem, ViewModel.SelectedRecord))
        {
            RecordList.SelectedItem = ViewModel.SelectedRecord;
        }
    }

    private void ShowSelectedRecord(bool takesFocus)
    {
        if (ViewModel.SelectedRecord is not { } record)
        {
            return;
        }

        RecordList.ScrollIntoView(record);
        if (takesFocus)
        {
            RecordList.UpdateLayout();
            (RecordList.ContainerFromItem(record) as Control)?.Focus(FocusState.Programmatic);
        }
    }

    private bool HasFocus(DependencyObject parent)
    {
        var element = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (element is not null && element != parent)
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element is not null;
    }

    private void AnnounceChanges()
    {
        if (ViewModel.IsCopied && !_wasCopied)
        {
            Notify(CopyButton, ViewModel.CopyText);
        }

        if (ViewModel.SaveState != _shownSave && ViewModel.StatusContent is HistorySaveStatus status)
        {
            Notify(Bottom, status.Text);
        }

        if (ViewModel.IsDetailErrorShown && !_hadDetailError)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => LiveRegion.Announce(DetailErrorText));
        }

        if (ViewModel.HasPreviewError && !_hadPreviewError)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => LiveRegion.Announce(PreviewErrorText));
        }

        _wasCopied = ViewModel.IsCopied;
        _shownSave = ViewModel.SaveState;
        _hadDetailError = ViewModel.IsDetailErrorShown;
        _hadPreviewError = ViewModel.HasPreviewError;
    }

    private static void Notify(UIElement element, string text) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(element)?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, text, nameof(HistoryPage));

    private Place FindPlace() => ViewModel switch
    {
        { IsExport: true } => Place.Export,
        { IsListLoading: true } => Place.Loading,
        { IsReadErrorShown: true } => Place.ReadError,
        { IsEmptyShown: true } => Place.Empty,
        { HasRecords: true } => Place.List,
        _ => Place.Loading,
    };

    private void FocusPlace()
    {
        if (!IsLoaded || App.Current.Dialogs.IsOpen)
        {
            return;
        }

        switch (_place)
        {
            case Place.List:
                ShowSelectedRecord(takesFocus: true);
                break;
            case Place.Export:
                EnvCheck.Focus(FocusState.Programmatic);
                break;
            case Place.Empty or Place.ReadError:
                // 빈 상태에서는 주 동작을 누를 수 없어 메인으로 간다.
                Bottom.FocusPrimary();
                if (_place == Place.ReadError)
                {
                    LiveRegion.Announce(ReadErrorCard);
                }

                break;
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecordList.SelectedItem is HistoryRecordItem item)
        {
            _ = ViewModel.SelectAsync(item);
        }
    }

    /// <summary>행의 <c>Enter</c>를 목록이 쓰지 않게 하고 주 동작에 잇는다.</summary>
    private void OnListPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;
        if (!e.KeyStatus.WasKeyDown && ViewModel.OpenExportCommand.CanExecute(null))
        {
            ViewModel.OpenExportCommand.Execute(null);
        }
    }

    /// <summary>패치 전체를 내보낼 때는 처음부터 비활성인 목록에 행이 생긴다. 이런 행은 비활성 모양을 스스로 입지 않는다.</summary>
    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && ViewModel.ExportRequest is not null)
        {
            args.ItemContainer.Opacity = DisabledOpacity;
        }
    }

    private void OnHeaderLoaded(object sender, RoutedEventArgs e) => ShowHeaderEnabled((ContentControl)sender);

    private void OnHeaderEnabledChanged(object sender, DependencyPropertyChangedEventArgs e) => ShowHeaderEnabled((ContentControl)sender);

    /// <summary>묶음 머리에는 비활성 모양이 없어 행과 같은 정도로 흐리게 한다.</summary>
    private static void ShowHeaderEnabled(ContentControl header) =>
        header.Opacity = header.IsEnabled ? 1 : DisabledOpacity;
}
