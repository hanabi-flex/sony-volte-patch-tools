using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Advanced;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Advanced;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App;

/// <summary>기능을 하나씩 실행하는 고급 모드(V04-01). 입력은 기능마다 다른 뷰, 실행과 결과는 같은 영역을 쓴다.</summary>
public sealed partial class AdvancedPage : Page, ITaskPage
{
    // 상세 패널의 콘텐츠 폭. 이보다 좁으면 필드 두 개를 한 열로 쌓는다.
    private const double FieldWidth = 440;

    private static readonly TimeSpan DialogCloseLimit = TimeSpan.FromSeconds(1);

    private readonly InputGuard _guard = new(TimeProvider.System);
    private readonly Dictionary<AdvancedFeature, FrameworkElement> _views = [];
    private AdvancedScreen? _screen;
    private AdvancedFeature? _feature;
    private string? _slot;

    public AdvancedPage()
    {
        ViewModel = new AdvancedPageViewModel(App.Current.WizardContext, App.Current.Startup.Folder);
        InitializeComponent();
        Scrolling.KeepBody(PageScroll, RootGrid, Grid.GetRow(BodyGrid));
        Scrolling.AllowKeyboard(ListScroll, InputScroll);
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.Monitor.PropertyChanged += OnMonitorChanged;
        ViewModel.RunDeclined += (_, _) => _ = FocusAsync(ViewModel.CurrentScreen, static page => page.Bottom.FocusPrimary());
        ViewModel.ResultReplaced += (_, _) => ShowScreen(ViewModel.CurrentScreen, isFirst: false);
        ViewModel.AutoSwitching += (_, _) => _guard.Block();
        Loaded += (_, _) => _ = FocusAsync(ViewModel.CurrentScreen, static page => page.FocusFeature());
    }

    public Strings Strings { get; } = App.Current.Strings;

    public AdvancedPageViewModel ViewModel { get; }

    public IPageTask PageTask => ViewModel;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
#if DEBUG
        Dev.DevOptions.Shrink(PageScroll);
#endif
        ViewModel.Enter(e.Parameter as string);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => ViewModel.Close();

    private static bool IsTask(AdvancedScreen screen) =>
        screen is AdvancedScreen.S009 or AdvancedScreen.S014 or AdvancedScreen.S015;

    private static Visibility When(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;

    private Visibility WhenInput(AdvancedScreen screen) => When(!IsTask(screen));

    private Visibility WhenTask(AdvancedScreen screen) => When(IsTask(screen));

    private Visibility WhenSet(string text) => When(text.Length > 0);

    private Visibility WhenDamaged(AdvancedFeature feature, string? text) =>
        When(text is not null && feature is EfsFeature { IsProfileDamaged: true });

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) =>
        ListColumn.Width = new GridLength(e.NewSize.Width < BottomBarLayout.NarrowWidth ? 240 : 332);

    private void OnFieldRowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var isNarrow = e.NewSize.Width < FieldWidth;
        Grid.SetColumnSpan(DeviceField, isNarrow ? 2 : 1);
        Grid.SetRow(ExtraField, isNarrow ? 1 : 0);
        Grid.SetColumn(ExtraField, isNarrow ? 0 : 1);
        Grid.SetColumnSpan(ExtraField, isNarrow ? 2 : 1);
        ExtraField.Margin = new Thickness(0, isNarrow ? 4 : 0, 0, 0);
    }

    private void OnFeatureContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue)
        {
            BindingOperations.SetBinding(args.ItemContainer, AutomationProperties.NameProperty, new Binding
            {
                Source = args.Item,
                Path = new PropertyPath(nameof(AdvancedFeature.Name)),
                Mode = BindingMode.OneWay,
            });
        }
    }

    private void OnMonitorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.Monitor.ConnectedText))
        {
            Announce(ConnectedDevice);
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ViewModel.NeedKeys) or null or "")
        {
            ShowNeeds();
        }

        if (e.PropertyName is nameof(ViewModel.ExtraText))
        {
            AnnounceSlot();
        }

        if (ViewModel.CurrentScreen != _screen || ViewModel.SelectedFeature != _feature)
        {
            var isFirst = _screen is null;
            _screen = ViewModel.CurrentScreen;
            _feature = ViewModel.SelectedFeature;
            ShowScreen(ViewModel.CurrentScreen, isFirst);
        }
    }

    private void ShowScreen(AdvancedScreen screen, bool isFirst)
    {
        if (IsTask(screen))
        {
            TaskPanel.ShowHeader();
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, TaskLog.ScrollToEnd);
            _ = FocusAsync(screen, static page => page.FocusTask());
            return;
        }

        FeatureHost.Content = ViewOf(ViewModel.SelectedFeature);
        InputScroll.ChangeView(null, 0, null, disableAnimation: true);
        if (!isFirst && ViewModel.EntersByAction)
        {
            _ = FocusAsync(screen, static page =>
            {
                page.ShowSelected();
                page.FocusFirstInput();
            });
        }
    }

    private FrameworkElement ViewOf(AdvancedFeature feature)
    {
        if (!_views.TryGetValue(feature, out var view))
        {
            view = feature switch
            {
                RebootFeature reboot => new RebootView(reboot),
                BootloaderFeature bootloader => new BootloaderView(bootloader),
                FlashFeature flash => new FlashView(flash),
                DiagFeature diag => new DiagView(diag),
                EfsFeature efs => new EfsView(efs),
                VolteFeature volte => new VolteView(volte),
                SinFeature sin => new SinView(sin),
                _ => new DevicesView(ViewModel.Devices),
            };
            _views.Add(feature, view);
        }

        return view;
    }

    /// <summary>필요한 연결이나 프로필이 아닐 때의 문구. 같은 문구면 그대로 두어 다시 읽지 않는다.</summary>
    private void ShowNeeds()
    {
        var keys = ViewModel.NeedKeys;
        if (NeedPanel.Children.Cast<FrameworkElement>().Select(row => (string)row.Tag).SequenceEqual(keys))
        {
            return;
        }

        NeedPanel.Children.Clear();
        foreach (var key in keys)
        {
            var row = new Grid { Tag = key, Margin = new Thickness(0, 12, 0, 0), ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new StatusIcon
            {
                Kind = StatusLineKind.Warning,
                Margin = new Thickness(0, 2, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
            });
            var text = new LinkedText { TextKey = key, TextStyle = (Style)Resources["CautionTextStyle"] };
            text.Links.Add(new LinkPart { Name = "reboot", TextKey = "adv.list.reboot", Command = ViewModel.GoRebootCommand });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            NeedPanel.Children.Add(row);
        }
    }

    /// <summary>재부팅을 연 뒤에 부팅 슬롯이 바뀌면 읽는다. 조회할 때마다 오는 같은 값은 읽지 않는다.</summary>
    private void AnnounceSlot()
    {
        var before = _slot;
        _slot = ViewModel.SelectedFeature is RebootFeature ? ViewModel.ExtraText : null;
        if (before is not null && _slot is { Length: > 0 } && _slot != before)
        {
            Announce(ExtraValue);
        }
    }

    /// <summary>안내가 보이고 나서 읽게 한다.</summary>
    private void Announce(TextBlock text) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (text.IsLoaded && text.ActualHeight > 0)
        {
            LiveRegion.Announce(text);
        }
    });

    private async Task FocusAsync(AdvancedScreen screen, Action<AdvancedPage> focus)
    {
        // 작업이 끝나 스스로 닫히는 대화상자가 포커스를 되돌린 뒤에 옮긴다. 사용자가 답할 대화상자는 그대로 둔다.
        for (var waited = TimeSpan.Zero; App.Current.Dialogs.IsOpen && waited < DialogCloseLimit; waited += TimeSpan.FromSeconds(0.05))
        {
            await Task.Delay(50);
        }

        // 낮은 우선순위로 미루면 PC가 바쁠 때 한참 뒤에 옮겨져 그사이의 키가 다른 곳으로 간다.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded && ViewModel.CurrentScreen == screen && !App.Current.Dialogs.IsOpen)
            {
                // 방금 보인 목록과 로그는 배치가 끝나야 포커스를 받는다.
                RootGrid.UpdateLayout();
                focus(this);
            }
        });
    }

    private void FocusFeature()
    {
        ShowSelected();
        SelectedRow?.Focus(FocusState.Programmatic);
    }

    /// <summary>낮은 창에서 목록 밖에 있는 선택한 기능을 보이게 한다.</summary>
    private void ShowSelected() => SelectedRow?.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });

    private Control? SelectedRow => FeatureItems.ContainerFromItem(ViewModel.SelectedFeature) as Control;

    private void FocusTask()
    {
        if (ViewModel.CurrentScreen == AdvancedScreen.S014)
        {
            FocusLog();
        }
        else if (ViewModel.Secondary is not null)
        {
            // 확인은 이전 자리에 있다. 다시 시도를 잇달아 누르지 않게 한다.
            (Bottom.FindName("SecondarySlot") as Control)?.Focus(FocusState.Programmatic);
        }
        else
        {
            Bottom.FocusPrimary();
        }

        if (ViewModel.ItemsText.Length > 0)
        {
            Announce(ItemsLine);
        }
    }

    private void FocusLog()
    {
        if (TaskLog.IsLoaded)
        {
            TaskLog.FocusByCode();
            return;
        }

        // 처음 보인 로그 상자는 화면에 올라온 뒤에야 포커스를 받는다.
        TaskLog.Loaded += OnLogLoaded;

        void OnLogLoaded(object sender, RoutedEventArgs e)
        {
            TaskLog.Loaded -= OnLogLoaded;
            _ = FocusAsync(AdvancedScreen.S014, static page => page.TaskLog.FocusByCode());
        }
    }

    private void FocusFirstInput()
    {
        var isFocused = FeatureHost.Content switch
        {
            DevicesView view => view.FocusFirst(),
            RebootView view => view.FocusFirst(),
            BootloaderView view => view.FocusFirst(),
            FlashView view => view.FocusFirst(),
            DiagView view => view.FocusFirst(),
            EfsView view => view.FocusFirst(),
            VolteView view => view.FocusFirst(),
            SinView view => view.FocusFirst(),
            _ => false,
        };
        if (!isFocused)
        {
            Bottom.FocusPrimary();
        }
    }
}
