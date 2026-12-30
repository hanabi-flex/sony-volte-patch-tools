using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App;

/// <summary><c>StepFrame</c>에 여는 페이지. 뷰 모델은 이동 인자로 받는다.</summary>
public interface IWizardStepPage
{
    /// <summary>마법사의 하단 버튼 줄. 페이지를 연 직후에 받는다.</summary>
    void Attach(BottomBar bar);
}

/// <summary>VoLTE 패치의 틀(V03-01 'WinUI 구성').</summary>
public sealed partial class WizardPage : Page, ITaskPage
{
    private WizardStepViewModel? _step;

    public WizardPage()
    {
        ViewModel = new WizardPageViewModel(App.Current.WizardContext, CreateStep);
        InitializeComponent();
        Scrolling.KeepBody(PageScroll, RootGrid, Grid.GetRow(BodyGrid));
        ViewModel.PropertyChanged += OnViewModelChanged;
    }

    public Strings Strings { get; } = App.Current.Strings;

    public WizardPageViewModel ViewModel { get; }

    public IPageTask PageTask => ViewModel;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
#if DEBUG
        if (App.IsDevelopment)
        {
            Dev.DevEngine.PrepareWizard(App.Current.Settings);
            Dev.DevOptions.Shrink(PageScroll);
        }
#endif
        ViewModel.Enter(e.Parameter as WizardReturnTarget);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        FollowStep(null);
        ViewModel.Close();
    }

    private static WizardStepViewModel CreateStep(int number) => number switch
    {
        0 => new WizardDonePageViewModel(App.Current.WizardContext),
        1 => new UnlockStepPageViewModel(App.Current.WizardContext),
        2 => new RootStepPageViewModel(App.Current.WizardContext),
        3 => new EfsStepPageViewModel(App.Current.WizardContext),
        4 => new UnrootStepPageViewModel(App.Current.WizardContext),
        5 => new LockStepPageViewModel(App.Current.WizardContext),
        _ => throw new ArgumentOutOfRangeException(nameof(number)),
    };

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ViewModel.Current) || ViewModel.Current is not { } step)
        {
            return;
        }

        FollowStep(step);
        var type = step switch
        {
            WizardDonePageViewModel => typeof(WizardDonePage),
            UnlockStepPageViewModel => typeof(UnlockStepPage),
            RootStepPageViewModel => typeof(RootStepPage),
            EfsStepPageViewModel => typeof(EfsStepPage),
            UnrootStepPageViewModel => typeof(UnrootStepPage),
            LockStepPageViewModel => typeof(LockStepPage),
            _ => throw new InvalidOperationException("페이지가 없는 단계입니다."),
        };
        StepFrame.Navigate(type, step, new SuppressNavigationTransitionInfo());
        StepFrame.BackStack.Clear();
        (StepFrame.Content as IWizardStepPage)?.Attach(Bottom);
    }

    private void FollowStep(WizardStepViewModel? step)
    {
        _step?.StartDeclined -= OnStartDeclined;
        _step = step;
        _step?.StartDeclined += OnStartDeclined;
    }

    // 안내를 띄우기 직전에 화면을 되돌려 단계가 포커스를 주지 못했다. 명령이 끝나 버튼이 다시 켜진 뒤에 준다.
    private void OnStartDeclined() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Bottom.FocusPrimary);
}
