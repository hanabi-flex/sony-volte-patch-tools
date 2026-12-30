using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App;

/// <summary>1단계 부트로더 언락(V03-02 'WinUI 구성').</summary>
public sealed partial class UnlockStepPage : Page, IWizardStepPage
{
    private BottomBar _bar = null!;
    private long _consentToken;
    private string? _subtitle;

    public UnlockStepPage()
    {
        InitializeComponent();
        Scrolling.AllowKeyboard(IntroScroll, IssueScroll, CodeScroll, ConnectScroll);
        AutomationProperties.GetDescribedBy(IntroConsent).Add(IntroBackup);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public Strings Strings { get; } = App.Current.Strings;

    public UnlockStepPageViewModel ViewModel { get; private set; } = null!;

    public void Attach(BottomBar bar) => _bar = bar;

    protected override void OnNavigatedTo(NavigationEventArgs e) => ViewModel = (UnlockStepPageViewModel)e.Parameter;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelChanged;
        CodeBox.PasswordChanged += OnCodeChanged;
        _consentToken = _bar.RegisterPropertyChangedCallback(BottomBar.IsConsentInBodyProperty, (_, _) => ShowConsentPlace());
        ShowScreen();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        _bar.UnregisterPropertyChangedCallback(BottomBar.IsConsentInBodyProperty, _consentToken);
        if (_bar.ConsentDescription == IntroBackup)
        {
            _bar.ConsentDescription = null;
        }

        // 필수 프로그램 설치에 다녀오면 뷰 모델의 코드는 남아야 하므로 입력란만 비운다.
        CodeBox.PasswordChanged -= OnCodeChanged;
        CodeBox.Password = string.Empty;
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
            case nameof(ViewModel.ShowCodeError) when ViewModel.ShowCodeError:
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => LiveRegion.Announce(CodeErrorText));
                break;
        }
    }

    private void ShowScreen()
    {
        VisualStateManager.GoToState(this, ViewModel.CurrentScreen.ToString(), false);
        if (CodeBox.Password != ViewModel.CodeInput)
        {
            CodeBox.Password = ViewModel.CodeInput;
        }

        _bar.ConsentDescription = ViewModel.CurrentScreen == UnlockScreen.S004 ? IntroBackup : null;
        ShowConsentPlace();

        // 버튼의 활성 여부와 배치까지 바뀐 뒤에 포커스를 준다.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, EnterScreen);
    }

    private void EnterScreen()
    {
        if (!IsLoaded)
        {
            return;
        }

        // 처음 보이는 화면은 아직 배치되지 않아 넘치는지 알 수 없고 포커스도 받지 못한다.
        UpdateLayout();
        var hasNewSubtitle = _subtitle != ViewModel.Subtitle;
        _subtitle = ViewModel.Subtitle;
        if (hasNewSubtitle && ViewModel.CurrentScreen != UnlockScreen.S008)
        {
            Header.Announce();
        }

        if (ViewModel.CurrentScreen is UnlockScreen.S004 or UnlockScreen.S005 or UnlockScreen.S007)
        {
            var scroll = ViewModel.CurrentScreen switch
            {
                UnlockScreen.S004 => IntroScroll,
                UnlockScreen.S005 => IssueScroll,
                _ => ConnectScroll,
            };
            scroll.ChangeView(null, 0, null, disableAnimation: true);
        }
        else if (ViewModel.CurrentScreen is UnlockScreen.S013 or UnlockScreen.S014)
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
            case UnlockScreen.S004 or UnlockScreen.S009 when ViewModel.ConsentText is not null:
                if (!_bar.FocusConsent())
                {
                    ShowConsentPlace();
                    var scroll = ViewModel.CurrentScreen == UnlockScreen.S004 ? IntroScroll : ConnectScroll;
                    scroll.Focus(FocusState.Programmatic);
                }

                break;
            // 버튼이 본문 끝으로 밀렸으면 안내부터 보인다.
            case UnlockScreen.S005 when Scrolling.IsNeeded(IssueScroll):
                IssueScroll.Focus(FocusState.Programmatic);
                break;
            case UnlockScreen.S005 when FocusManager.FindFirstFocusableElement(IssueButton) is Control button:
                button.Focus(FocusState.Programmatic);
                break;
            case UnlockScreen.S006:
                CodeBox.Focus(FocusState.Programmatic);
                break;
            case UnlockScreen.S008:
                ConnectPanel.FocusStatus();
                break;
            case UnlockScreen.S011 or UnlockScreen.S012:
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
        IntroConsent.Visibility = ConnectConsent.Visibility = isInBody ? Visibility.Visible : Visibility.Collapsed;
        foreach (var scroll in new[] { IntroScroll, ConnectScroll })
        {
            scroll.IsTabStop = isInBody || Scrolling.IsNeeded(scroll);
        }
    }

    private void OnCodeChanged(object sender, RoutedEventArgs e) => ViewModel.CodeInput = CodeBox.Password;

    private void OnCodeLostFocus(object sender, RoutedEventArgs e) => ViewModel.CheckCode();
}
