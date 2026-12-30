using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App;

/// <summary>4단계 언루팅(V03-05 'WinUI 구성').</summary>
public sealed partial class UnrootStepPage : Page, IWizardStepPage
{
    private BottomBar _bar = null!;
    private string? _subtitle;
    private bool _isWaitingForCheck;

    public UnrootStepPage()
    {
        InitializeComponent();
        Scrolling.AllowKeyboard(IntroScroll, PartitionScroll, ImageScroll, ConnectScroll);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public Strings Strings { get; } = App.Current.Strings;

    public UnrootStepPageViewModel ViewModel { get; private set; } = null!;

    private RadioButton? ChosenCard => ViewModel.SelectedPartition switch
    {
        UnrootStepPageViewModel.InitBoot => InitBootCard,
        UnrootStepPageViewModel.Boot => BootCard,
        _ => null,
    };

    public void Attach(BottomBar bar) => _bar = bar;

    protected override void OnNavigatedTo(NavigationEventArgs e) => ViewModel = (UnrootStepPageViewModel)e.Parameter;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (ChosenCard is { } card)
        {
            card.IsChecked = true;
        }

        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.NextDeclined += OnNextDeclined;
        ShowFirmware();
        DescribeConsent();
        ShowScreen();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.NextDeclined -= OnNextDeclined;
        if (_bar.ConsentDescription == ImagePicker.CheckLine)
        {
            _bar.ConsentDescription = null;
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewModel.CurrentScreen):
                ShowScreen();
                break;
            case nameof(ViewModel.IsFirmwareKnown):
                ShowFirmware();
                break;
            case nameof(ViewModel.ConsentText):
                DescribeConsent();
                if (ViewModel.ConsentText is not null)
                {
                    DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, FocusLateConsent);
                }

                break;
            case nameof(ViewModel.IsPrechecking) when ViewModel.IsPrechecking:
                // 누른 '다음'이 '권한 확인 취소'로 바뀐다. 이어 누른 Enter가 확인을 취소하지 않게 상태 카드로 옮긴다.
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => ConnectPanel.FocusStatus());
                break;
            case nameof(ViewModel.ImageCheck) when _isWaitingForCheck && ViewModel.ImageCheck != ImageCheckState.Checking:
                _isWaitingForCheck = false;
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, FocusAfterCheck);
                break;
        }
    }

    // 명령이 끝나 버튼이 다시 켜진 뒤에 포커스를 준다.
    private void OnNextDeclined() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (ViewModel.NextCommand.CanExecute(null) || !ImagePicker.FocusBrowse())
        {
            _bar.FocusPrimary();
        }
    });

    /// <summary>동의 체크박스에 검사 결과를 이어 읽는다.</summary>
    private void DescribeConsent() =>
        _bar.ConsentDescription = ViewModel.ConsentText is null ? null : ImagePicker.CheckLine;

    private void ShowFirmware() =>
        VisualStateManager.GoToState(this, ViewModel.IsFirmwareKnown ? "FirmwareKnown" : "FirmwareUnknown", false);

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

        var hasNewSubtitle = _subtitle != ViewModel.Subtitle;
        _subtitle = ViewModel.Subtitle;

        // 연결 확인은 포커스를 받는 상태 카드가 스스로 읽는다.
        if (hasNewSubtitle && ViewModel.CurrentScreen != UnrootScreen.S003)
        {
            Header.Announce();
        }

        var scroll = ViewModel.CurrentScreen switch
        {
            UnrootScreen.S001 => IntroScroll,
            UnrootScreen.S007 => PartitionScroll,
            UnrootScreen.S002 => ImageScroll,
            _ => null,
        };
        scroll?.ChangeView(null, 0, null, disableAnimation: true);
        if (ViewModel.CurrentScreen is UnrootScreen.S005 or UnrootScreen.S006)
        {
            Log.ScrollToEnd();
        }

        // 이동 확인이 떠 있는 동안 화면이 바뀌면 포커스를 대화상자에 둔다.
        if (!App.Current.Dialogs.IsOpen)
        {
            FocusEntry();
        }
    }

    /// <summary>자동으로 고른 파일의 검사가 끝났다. 사용자가 포커스를 옮기지 않았으면 들어올 때 두었어야 할 버튼으로 옮긴다.</summary>
    private void FocusAfterCheck()
    {
        if (IsLoaded && ViewModel.CurrentScreen == UnrootScreen.S002 && ImagePicker.IsPathFocused && !App.Current.Dialogs.IsOpen)
        {
            FocusEntry();
        }
    }

    /// <summary>기기의 펌웨어를 이미지 검사보다 늦게 읽어, 포커스를 둔 '다음'이 꺼지고 동의 체크박스가 나타났다.</summary>
    private void FocusLateConsent()
    {
        if (IsLoaded
            && ViewModel is { CurrentScreen: UnrootScreen.S002, ConsentText: not null, IsConsentChecked: false }
            && _bar.IsPrimaryFocused
            && !App.Current.Dialogs.IsOpen)
        {
            _bar.FocusConsent();
        }
    }

    private void FocusEntry()
    {
        // 처음 보이는 카드와 버튼은 배치가 끝나야 포커스를 받는다.
        UpdateLayout();
        switch (ViewModel.CurrentScreen)
        {
            case UnrootScreen.S007:
                (ChosenCard ?? InitBootCard).Focus(FocusState.Programmatic);
                break;
            case UnrootScreen.S002
                when ViewModel is { ConsentText: not null, IsConsentChecked: false } && _bar.FocusConsent():
            case UnrootScreen.S002 when !ViewModel.NextCommand.CanExecute(null) && ImagePicker.FocusBrowse():
            case UnrootScreen.S003 when ConnectPanel.FocusStatus():
                break;
            case UnrootScreen.S002 when ViewModel.ImageCheck == ImageCheckState.Checking:
                // 두 버튼이 모두 꺼져 있다. 그대로 두면 포커스가 '메인'으로 넘어간다.
                _isWaitingForCheck = ImagePicker.FocusPath();
                break;
            case UnrootScreen.S004:
                Log.FocusByCode();
                break;
            default:
                _bar.FocusPrimary();
                break;
        }
    }

    // 파티션을 확인하는 동안에는 연결 상태를 그대로 두고 카드만 바꿔 보인다.
    private DeviceConnectState CardState(bool isPrechecking, DeviceConnectState state) =>
        isPrechecking ? DeviceConnectState.Checking : state;

    private string? CardText(string locale, bool isPrechecking, string part, string? text) =>
        !isPrechecking ? text : part.Length == 0 ? null : Strings.Get("unroot.precheck." + part);

    private double NoticeOpacity(bool isShown) => isShown ? 1 : 0;

    private AccessibilityView NoticeView(bool isShown) => isShown ? AccessibilityView.Content : AccessibilityView.Raw;

    private string CardName(string locale, string partition) =>
        string.Join(
            ", ",
            new[] { Strings.Get($"unroot.partition.{partition}.title"), Strings.Get($"unroot.partition.{partition}.desc") }
                .Concat(Models(locale, partition, partition == "boot" ? 4 : 3)));

    private IReadOnlyList<string> Models(string locale, string partition, int count) =>
        [.. Enumerable.Range(1, count).Select(number => Strings.Get($"unroot.partition.{partition}.model{number}"))];

    private void OnPartitionChecked(object sender, RoutedEventArgs e) =>
        ViewModel.SelectedPartition = ReferenceEquals(sender, InitBootCard) ? UnrootStepPageViewModel.InitBoot : UnrootStepPageViewModel.Boot;

    /// <summary>카드 밖에서 <c>Tab</c>으로 들어오면 고른 카드로 간다.</summary>
    private void OnCardsGettingFocus(UIElement sender, GettingFocusEventArgs e)
    {
        if (e.OldFocusedElement != InitBootCard
            && e.OldFocusedElement != BootCard
            && e.Direction is FocusNavigationDirection.Next or FocusNavigationDirection.Previous
            && (ChosenCard ?? InitBootCard) is var card
            && e.NewFocusedElement != card)
        {
            e.TrySetNewFocusedElement(card);
        }
    }
}
