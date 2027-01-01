using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;

namespace SonyVoLTE.App;

/// <summary>메인과 사용 동의(V01-01).</summary>
public sealed partial class HomePage : Page, ITaskPage
{
    /// <summary>열을 가장 좁게 줄인 폭. 창이 이보다 좁으면 가로로 스크롤한다.</summary>
    private const double MinHubWidth = 264 + 284 + 16 + 300;

    // 이 페이지를 열기 전에 있던 페이지. 앱을 막 열었으면 null이다.
    private AppPage? _from;

    public HomePage()
    {
        var app = App.Current;
#if DEBUG
        if (App.IsDevelopment)
        {
            Dev.DevEngine.Prepare(app.Startup);
        }
#endif
        ViewModel = new HomePageViewModel(Strings, app.Settings, App.Version)
        {
            Profile = app.Profile,
            Startup = app.Startup,
            Update = app.Update,
            Dialogs = app.Dialogs,
            Navigator = app.Navigator,
            Desktop = app.Desktop,
#if DEBUG
            Exists = App.IsDevelopment ? Dev.DevEngine.HasFile : File.Exists,
#endif
        };
        InitializeComponent();
#if DEBUG
        Dev.DevOptions.Shrink(HomeScroller);
#endif
        Loaded += (_, _) => QueueShown();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public HomePageViewModel ViewModel { get; }

    public IPageTask PageTask => ViewModel;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _from = e.Parameter as AppPage?;
        ViewModel.Open();
        ViewModel.PropertyChanged += OnViewModelChanged;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.Close();
    }

    private bool Not(bool value) => !value;

    private double HubWidth(double viewport) => Math.Max(viewport - BottomBarLayout.WindowMargin, MinHubWidth);

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.HasLicenseError) && ViewModel.HasLicenseError)
        {
            LiveRegion.Announce(LicenseError);
        }

        if (e.PropertyName == nameof(ViewModel.IsAgreed))
        {
            QueueShown();
        }
    }

    /// <summary>화면에 나온 카드와 체크박스가 배치된 뒤 포커스를 주고, 그다음에 대화상자를 띄운다.</summary>
    private void QueueShown() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
    {
        if (IsLoaded)
        {
            var first = FirstFocus();

            // 경고 본문은 넘치지 않아도 창보다 커서 처음 포커스를 받을 수 있다.
            first.IsTabStop = true;
            first.Focus(FocusState.Programmatic);
            await ViewModel.OnShownAsync();
        }
    });

    private void OnAgreeScrollerLoaded(object sender, RoutedEventArgs e) => Scrolling.AllowKeyboard(AgreeScroller);

    private Control FirstFocus()
    {
        if (!ViewModel.IsAgreed)
        {
            // 체크박스가 보이게 스크롤하면 경고가 가려지는 창에서는 경고부터 읽게 한다.
            return AgreeScroller.ScrollableHeight > 0
                || AgreementPane.ActualHeight > HomeScroller.ViewportHeight
                || AgreementPane.ActualWidth > HomeScroller.ViewportWidth
                    ? AgreeScroller
                    : AgreeCheck;
        }

        return _from switch
        {
            AppPage.Dependencies => DepsCard,
            AppPage.Advanced => AdvancedCard,
            AppPage.Tools => ToolsCard,
            AppPage.History => HistoryButton,
            AppPage.Settings => SettingsButton,
            _ => WizardCard,
        };
    }

    /// <summary>경고 패널은 줄어든 창보다 높을 수 있다. 포커스를 받으면 가운데가 아니라 제목부터 보이게 한다.</summary>
    private void OnAgreeBringIntoView(UIElement sender, BringIntoViewRequestedEventArgs e)
    {
        if (e.TargetElement == AgreeScroller)
        {
            e.TargetRect = new Rect(0, -AgreePanel.ActualOffset.Y, AgreeScroller.ActualWidth, 1);
        }
    }

    /// <summary>포커스가 있는 컨트롤이 쓰지 않은 키를 잇는다. 대화상자에서 올라온 입력은 제외한다.</summary>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || App.Current.Dialogs.IsOpen)
        {
            return;
        }

        var command = e.Key switch
        {
            VirtualKey.Enter when !ViewModel.IsAgreed => ViewModel.AgreeCommand,
            VirtualKey.Escape => ViewModel.Profile.CancelUpdateCommand,
            _ => null,
        };
        if (command is not null && command.CanExecute(null))
        {
            e.Handled = true;
            command.Execute(null);
        }
    }
}
