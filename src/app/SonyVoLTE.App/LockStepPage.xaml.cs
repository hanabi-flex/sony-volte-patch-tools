using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App;

/// <summary>5단계 부트로더 락(V03-06 'WinUI 구성').</summary>
public sealed partial class LockStepPage : Page, IWizardStepPage
{
    private BottomBar _bar = null!;
    private long _consentToken;
    private string? _subtitle;

    public LockStepPage()
    {
        InitializeComponent();
        Scrolling.AllowKeyboard(IntroScroll, ConnectScroll);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public Strings Strings { get; } = App.Current.Strings;

    public LockStepPageViewModel ViewModel { get; private set; } = null!;

    public void Attach(BottomBar bar) => _bar = bar;

    protected override void OnNavigatedTo(NavigationEventArgs e) => ViewModel = (LockStepPageViewModel)e.Parameter;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.NextDeclined += OnNextDeclined;
        _consentToken = _bar.RegisterPropertyChangedCallback(BottomBar.IsConsentInBodyProperty, (_, _) => ShowConsentPlace());
        ShowScreen();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.NextDeclined -= OnNextDeclined;
        _bar.UnregisterPropertyChangedCallback(BottomBar.IsConsentInBodyProperty, _consentToken);
        if (_bar.ConsentDescription == IntroBody)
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
            case nameof(ViewModel.ConsentText):
                ShowConsentPlace();
                break;
        }
    }

    // 명령이 끝나 버튼이 다시 켜진 뒤에 포커스를 준다.
    private void OnNextDeclined() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, _bar.FocusPrimary);

    private void ShowScreen()
    {
        VisualStateManager.GoToState(this, ViewModel.CurrentScreen.ToString(), false);
        DescribeConsent();
        ShowConsentPlace();

        // 버튼의 활성 여부와 배치까지 바뀐 뒤에 포커스를 준다.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, EnterScreen);
    }

    /// <summary>동의 체크박스에 초기화 안내와 언루팅 미완료 주의를 이어 읽는다.</summary>
    private void DescribeConsent()
    {
        var isIntro = ViewModel.CurrentScreen == LockScreen.S001;
        _bar.ConsentDescription = isIntro ? IntroBody : null;
        var described = AutomationProperties.GetDescribedBy(IntroConsent);
        described.Clear();
        described.Add(IntroBody);
        if (isIntro && ViewModel.ShowUnrootPending)
        {
            _bar.AddConsentDescription(UnrootPendingBar);
            described.Add(UnrootPendingBar);
        }
    }

    private void EnterScreen()
    {
        if (!IsLoaded)
        {
            return;
        }

        // 처음 보이는 화면은 아직 배치되지 않아 포커스를 받지 못한다.
        UpdateLayout();
        var hasNewSubtitle = _subtitle != ViewModel.Subtitle;
        _subtitle = ViewModel.Subtitle;

        // 연결 확인은 포커스를 받는 상태 카드가 스스로 읽는다.
        if (hasNewSubtitle && ViewModel.CurrentScreen != LockScreen.S002)
        {
            Header.Announce();
        }

        if (ViewModel.CurrentScreen == LockScreen.S001)
        {
            IntroScroll.ChangeView(null, 0, null, disableAnimation: true);
        }
        else if (ViewModel.CurrentScreen is LockScreen.S005 or LockScreen.S006)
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
            case LockScreen.S001:
                if (!_bar.FocusConsent())
                {
                    ShowConsentPlace();
                    IntroScroll.Focus(FocusState.Programmatic);
                }

                break;
            case LockScreen.S002 when ConnectPanel.FocusStatus():
                break;
            case LockScreen.S003 or LockScreen.S004:
                Log.FocusByCode();
                break;
            default:
                _bar.FocusPrimary();
                break;
        }
    }

    private void ShowConsentPlace()
    {
        var isInBody = _bar.IsConsentInBody && ViewModel.ConsentText is not null;
        IntroConsent.Visibility = isInBody ? Visibility.Visible : Visibility.Collapsed;
        IntroScroll.IsTabStop = isInBody || Scrolling.IsNeeded(IntroScroll);
    }
}
