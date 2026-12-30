using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App;

/// <summary>3단계 EFS 패치(V03-04 'WinUI 구성').</summary>
public sealed partial class EfsStepPage : Page, IWizardStepPage
{
    /// <summary>안내와 SIM 카드를 나란히 둘 수 있는 패널 안쪽 폭. 기본 창의 폭이다.</summary>
    private const double WideWidth = 726;

    private BottomBar _bar = null!;
    private bool _isWide;
    private string? _subtitle;

    // 파일을 검증하는 동안 주 동작에 줄 포커스를 백업 토글에 맡겨 둔 상태.
    private bool _waitsForVerify;

    // 나란히 두면 세로로 넘쳤던 크기와 언어. 쌓으면 폭이 넓어져 다시 들어가므로 높이로 되돌리지 않는다.
    private (double, double, string, double)? _overflow;

    public EfsStepPage()
    {
        InitializeComponent();
        Scrolling.AllowKeyboard(BodyScroll);
        Scrolling.IgnoreHidden(BodyScroll);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => FitCarriers();
        Header.SizeChanged += (_, _) => FitRunHeight();
        BodyScroll.RegisterPropertyChangedCallback(ScrollViewer.ViewportHeightProperty, (_, _) => FitRunHeight());
        BodyScroll.RegisterPropertyChangedCallback(
            ScrollViewer.ScrollableHeightProperty,
            (_, _) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CheckCarrierHeight));
    }

    public Strings Strings { get; } = App.Current.Strings;

    public EfsStepPageViewModel ViewModel { get; private set; } = null!;

    private (double, double, string, double) LayoutKey => (ActualWidth, ActualHeight, Strings.Locale, Scrolling.TextScale);

    public void Attach(BottomBar bar) => _bar = bar;

    protected override void OnNavigatedTo(NavigationEventArgs e) => ViewModel = (EfsStepPageViewModel)e.Parameter;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelChanged;
        ShowScreen();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => ViewModel.PropertyChanged -= OnViewModelChanged;

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.CurrentScreen))
        {
            ShowScreen();
        }
        else if (e.PropertyName == nameof(ViewModel.UseBackup))
        {
            _waitsForVerify = false;
        }
        else if (e.PropertyName == nameof(ViewModel.VerifyState) && _waitsForVerify)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, FocusAfterVerify);
        }
    }

    private void FocusAfterVerify()
    {
        if (_waitsForVerify && ViewModel.Primary?.Command.CanExecute(null) == true && !App.Current.Dialogs.IsOpen
            && BackupToggle.FocusState != FocusState.Unfocused)
        {
            _bar.FocusPrimary();
        }

        _waitsForVerify = false;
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
        }

        switch (ViewModel.CurrentScreen)
        {
            case EfsScreen.S026 or EfsScreen.S015 or EfsScreen.S016 or EfsScreen.S017:
                Scrolling.Show(CheckSlot);
                break;
            case EfsScreen.S028 or EfsScreen.S018 or EfsScreen.S019 or EfsScreen.S023:
                RunPanel.ShowHeader();
                break;
            case EfsScreen.S020 or EfsScreen.S021 or EfsScreen.S024:
                RunPanel.ShowHeader();
                Log.ScrollToEnd();
                break;
            default:
                BodyScroll.ChangeView(null, 0, null, disableAnimation: true);
                break;
        }

        // 이동 확인이 떠 있는 동안 화면이 바뀌면 포커스를 대화상자에 둔다.
        if (!App.Current.Dialogs.IsOpen)
        {
            // 방금 보인 컨트롤은 놓일 자리가 정해져야 포커스를 받는다.
            UpdateLayout();
            FocusEntry();
        }

        CheckCarrierHeight();
    }

    private void FocusEntry()
    {
        _waitsForVerify = false;
        switch (ViewModel.CurrentScreen)
        {
            case EfsScreen.S012 when !ViewModel.NextCommand.CanExecute(null):
                ProfilePanel.FocusUpdate();
                break;
            case EfsScreen.S013:
                Sim1Card.FocusCarriers();
                break;
            case EfsScreen.S014 when ViewModel.FixedAdjusted:
                // 바뀐 이유부터 읽게 한다. 검증이 끝나도 옮기지 않는다.
                ConnectInfo.IsTabStop = true;
                ConnectInfo.Focus(FocusState.Programmatic);
                break;
            case EfsScreen.S014 when ViewModel.Primary?.Command.CanExecute(null) != true:
                _waitsForVerify = true;
                BackupToggle.Focus(FocusState.Programmatic);
                break;
            case EfsScreen.S026:
                ConnectPanel.FocusStatus();
                break;
            case EfsScreen.S015 or EfsScreen.S016 or EfsScreen.S017:
                RootCard.FocusByCode();
                break;
            case EfsScreen.S028 or EfsScreen.S018 or EfsScreen.S019 or EfsScreen.S023:
                Log.FocusByCode();
                break;
            case EfsScreen.S020 or EfsScreen.S021 or EfsScreen.S024:
                RunStatus.FocusByCode();
                break;
            case EfsScreen.S022:
                ReconnectCard.FocusByCode();
                break;
            case EfsScreen.S025:
                ResultMessage.Focus(FocusState.Programmatic);
                break;
            case EfsScreen.S027:
                (FocusManager.FindFirstFocusableElement(CheckList) as Control)?.Focus(FocusState.Programmatic);
                break;
            default:
                _bar.FocusPrimary();
                break;
        }
    }

    // 코드가 포커스를 준 동안에만 Tab으로 멈춘다.
    private void OnConnectInfoLostFocus(object sender, RoutedEventArgs e) => ConnectInfo.IsTabStop = false;

    /// <summary>폭이 모자라거나 글자가 커서 한 화면에 들어가지 않으면 한 열로 쌓는다. 나란히 두면 SIM 카드가 제목 옆까지 올라간다.</summary>
    private void FitCarriers()
    {
        _isWide = ActualWidth >= WideWidth - 1 && _overflow != LayoutKey;
        VisualStateManager.GoToState(this, _isWide ? "Wide" : "Stacked", false);
    }

    // 배치를 바꾸는 동안에도 스크롤할 높이가 바뀌므로 자리가 정해진 뒤에 부른다.
    private void CheckCarrierHeight()
    {
        if (_isWide && ViewModel.CurrentScreen == EfsScreen.S013 && Scrolling.IsNeeded(BodyScroll))
        {
            _overflow = LayoutKey;
            FitCarriers();
        }
    }

    // 로그 상자는 단계 제목을 뺀 자리를 채운다.
    private void FitRunHeight() =>
        RunPanel.ViewportHeight = Math.Max(0, BodyScroll.ViewportHeight - Header.ActualHeight - Header.Margin.Bottom);

    /// <summary>네모 칸을 첫 줄에 맞춘다. 기본 템플릿은 항목의 세로 가운데에 고정한다.</summary>
    private void OnCheckLoaded(object sender, RoutedEventArgs e)
    {
        var root = (Grid)VisualTreeHelper.GetChild((CheckBox)sender, 0);
        var box = root.Children.OfType<Grid>().First();
        box.VerticalAlignment = VerticalAlignment.Top;
        box.Margin = new Thickness(0, ((CheckBox)sender).Padding.Top + ((Scrolling.TextScale - 1) * 10), 0, 0);
    }

    /// <summary>같은 하위 단계의 화면끼리 로그 상자의 자리를 맞춘다. 업로드는 세 줄, VoLTE 설정은 두 줄이다.</summary>
    private double RunLineHeight(EfsScreen screen) => screen is EfsScreen.S023 or EfsScreen.S024 ? 40 : 60;

    /// <summary>순서 카드의 줄 사이 구분선. 마지막 줄에는 없다.</summary>
    internal static Thickness Divider(bool isLast) => new(0, 0, 0, isLast ? 0 : 1);

    private string ConnectText(string locale, bool isAdjusted) =>
        Strings.Get(isAdjusted ? "efs.fixed.adjusted" : "efs.confirm.connect");

    private InfoBarSeverity ConnectSeverity(bool isAdjusted) =>
        isAdjusted ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;

    private string FixedName(string locale, string simKey) =>
        Strings.Format("efs.carrier.fixed.a11y", "name", Strings.Get(simKey));
}
