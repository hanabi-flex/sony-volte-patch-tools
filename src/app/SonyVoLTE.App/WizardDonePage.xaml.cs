using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App;

/// <summary>VoLTE 패치 완료와 단계별 결과(<c>V03-01-002</c>, <c>V03-01-004</c>).</summary>
public sealed partial class WizardDonePage : Page, IWizardStepPage
{
    private BottomBar _bar = null!;

    public WizardDonePage()
    {
        InitializeComponent();
        Scrolling.AllowKeyboard(DoneScroll);

        // 버튼의 활성 여부와 배치까지 바뀐 뒤에 포커스를 준다.
        Loaded += (_, _) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, EnterScreen);
    }

    public Strings Strings { get; } = App.Current.Strings;

    public WizardDonePageViewModel ViewModel { get; private set; } = null!;

    public void Attach(BottomBar bar) => _bar = bar;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = (WizardDonePageViewModel)e.Parameter;
        if (ViewModel.ShowsPixelIms)
        {
            // OMD 등록을 확인하라는 글 바로 아래로 옮긴다.
            Grid.SetRow(OmdLink, 1);
            Grid.SetRow(UpdateNote, 2);
            OmdLink.Margin = new Thickness(0, 2, 0, 0);
            UpdateNote.Margin = new Thickness(0, 8, 0, 0);
        }
    }

    /// <summary>Pixel IMS 안내와 링크가 늘어난 만큼 행을 낮춘다.</summary>
    private void OnRowPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (ViewModel.ShowsPixelIms)
        {
            ((StepResultRowView)args.Element).MinHeight = 24;
        }
    }

    private void EnterScreen()
    {
        if (!IsLoaded)
        {
            return;
        }

        Header.Announce();
        if (!App.Current.Dialogs.IsOpen)
        {
            _bar.FocusPrimary();
        }
    }
}
