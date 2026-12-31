using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App;

/// <summary>2단계 루팅(V03-03 'WinUI 구성').</summary>
public sealed partial class RootStepPage : Page, IWizardStepPage
{
    private BottomBar _bar = null!;
    private string? _subtitle;
    private bool _wasInspecting;

    public RootStepPage()
    {
        InitializeComponent();
        Scrolling.AllowKeyboard(BodyScroll);
        Scrolling.IgnoreHidden(BodyScroll);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public Strings Strings { get; } = App.Current.Strings;

    public RootStepPageViewModel ViewModel { get; private set; } = null!;

    public void Attach(BottomBar bar) => _bar = bar;

    protected override void OnNavigatedTo(NavigationEventArgs e) => ViewModel = (RootStepPageViewModel)e.Parameter;

    private Visibility ShowIf(string text) => text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private bool? IsChosen(BootPartition? selected, int partition) => (int?)selected == partition;

    private static int ModelCount(string partition) => partition == "boot" ? 4 : 3;

    private IReadOnlyList<string> Models(string locale, string partition) =>
        [.. Enumerable.Range(1, ModelCount(partition)).Select(number => Strings.Get($"root.partition.{partition}.model{number}"))];

    private string CardName(string locale, string name, string partition) =>
        string.Join(", ", [name, Strings.Get($"root.partition.{partition}.desc"), .. Models(locale, partition)]);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.StartDeclined += OnStartDeclined;
        ShowScreen();
        ShowCard();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.StartDeclined -= OnStartDeclined;
    }

    /// <summary>가져오기를 시작하지 못하고 파일이 없는 채로 돌아왔으면 하단에 줄 버튼이 없다. 처음 들어온 때의 자리에 둔다.</summary>
    private void OnStartDeclined() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, EnterScreen);

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewModel.CurrentScreen):
                ShowScreen();
                break;
            case nameof(ViewModel.Card) or "":
                ShowCard();
                break;
            case nameof(ViewModel.IsFileEditable):
                FollowInspection();
                break;
        }
    }

    private void ShowScreen()
    {
        VisualStateManager.GoToState(this, ViewModel.CurrentScreen.ToString(), false);

        // 버튼의 활성 여부와 배치까지 바뀐 뒤에 포커스를 준다.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, EnterScreen);
    }

    private void EnterScreen()
    {
        if (!IsLoaded)
        {
            return;
        }

        if (_subtitle != ViewModel.Subtitle)
        {
            _subtitle = ViewModel.Subtitle;
            Header.Announce();
            BodyScroll.ChangeView(null, 0, null, disableAnimation: true);
        }

        if (ViewModel.CurrentScreen is RootScreen.S015 or RootScreen.S022 or RootScreen.S023 or RootScreen.S025)
        {
            Log.ScrollToEnd();
        }

        // 이동 확인이 떠 있는 동안 화면이 바뀌면 포커스를 대화상자에 둔다.
        if (!App.Current.Dialogs.IsOpen)
        {
            FocusEntry();
        }
    }

    private void FocusEntry()
    {
        switch (ViewModel.CurrentScreen)
        {
            case RootScreen.S005:
                ChosenCard.Focus(FocusState.Programmatic);
                break;
            case RootScreen.S006 when !ViewModel.NextCommand.CanExecute(null):
                SinPicker.FocusBrowse();
                break;
            case RootScreen.S016 when ViewModel.PatchedPath is null && ViewModel.PatchedCheck == FileCheckState.None:
            case RootScreen.S029:
                PatchedPicker.FocusAction();
                break;
            case RootScreen.S016 when !ViewModel.NextCommand.CanExecute(null) && ViewModel.IsFileEditable:
                PatchedPicker.FocusBrowse();
                break;
            case RootScreen.S007 or RootScreen.S017 or RootScreen.S026:
                Card.FocusByCode();
                break;
            case RootScreen.S010:
                ConnectPanel.FocusStatus();
                break;
            case RootScreen.S013 or RootScreen.S021:
            case RootScreen.S020 when ViewModel.RunningKind != EngineTaskKind.None:
                Log.FocusByCode();
                break;
            default:
                _bar.FocusPrimary();
                break;
        }
    }

    private RadioButton ChosenCard => ViewModel.SelectedPartition == BootPartition.Boot ? BootCard : InitBootCard;

    private void ShowCard()
    {
        var isShown = ViewModel.Card is not null;
        Card.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        if (isShown)
        {
            Scrolling.Show(Card);
        }
    }

    /// <summary>검사하는 동안 '찾아보기'가 비활성이라 잃은 포커스를, 검사가 끝나면 주 동작이나 '찾아보기'에 돌려준다.</summary>
    private void FollowInspection()
    {
        var isInspecting = ViewModel.CurrentScreen == RootScreen.S016 && !ViewModel.IsFileEditable;
        if (_wasInspecting && !isInspecting && ViewModel.CurrentScreen == RootScreen.S016)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, EnterScreen);
        }

        _wasInspecting = isInspecting;
    }

    private void OnPartitionChecked(object sender, RoutedEventArgs e) =>
        ViewModel.SelectedPartition = ReferenceEquals(sender, BootCard) ? BootPartition.Boot : BootPartition.InitBoot;

    /// <summary>Tab으로 들어오면 고른 카드에, 고른 것이 없으면 첫 카드에 둔다.</summary>
    private void OnPartitionGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (args.Direction is FocusNavigationDirection.Next or FocusNavigationDirection.Previous
            && args.OldFocusedElement != InitBootCard && args.OldFocusedElement != BootCard)
        {
            args.TrySetNewFocusedElement(ChosenCard);
        }
    }

    /// <summary>화살표로 카드를 고른다. 나란히 놓인 두 카드라 왼쪽과 위, 오른쪽과 아래를 같게 다룬다.</summary>
    private void OnPartitionKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var card = e.Key switch
        {
            Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Up => InitBootCard,
            Windows.System.VirtualKey.Right or Windows.System.VirtualKey.Down => BootCard,
            _ => null,
        };
        if (card is not null)
        {
            card.IsChecked = true;
            card.Focus(FocusState.Keyboard);
            e.Handled = true;
        }
    }
}
