using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Advanced;

namespace SonyVoLTE.App.Advanced;

/// <summary>부트로더 언락과 락의 입력(<c>V04-01-006</c>).</summary>
public sealed partial class BootloaderView : UserControl
{
    private bool _isShowing;

    public BootloaderView(BootloaderFeature viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += (_, _) => ShowChoices();
        ViewModel.PropertyChanged += (_, _) => ShowChoices();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public BootloaderFeature ViewModel { get; }

    /// <summary>첫 입력 컨트롤에 포커스를 준다.</summary>
    public bool FocusFirst() => (ModeChoice.ContainerFromIndex(ModeChoice.SelectedIndex) as Control)?.Focus(FocusState.Programmatic) == true;

    /// <summary>선택 막대는 묶으면 다시 그릴 때 값을 비우므로 직접 맞춘다.</summary>
    private void ShowChoices()
    {
        _isShowing = true;
        ModeChoice.SelectedIndex = ViewModel.ModeIndex;
        _isShowing = false;
    }

    private void OnChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isShowing && IsLoaded)
        {
            ViewModel.ModeIndex = ModeChoice.SelectedIndex;
        }
    }

    /// <summary>입력란에 16자리를 적을 폭이 남지 않으면 발급 버튼을 아래로 내린다.</summary>
    private void OnCodeRowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var isNarrow = e.NewSize.Width < 360;
        Grid.SetRow(IssueCode, isNarrow ? 1 : 0);
        Grid.SetColumn(IssueCode, isNarrow ? 0 : 1);
        IssueCode.HorizontalAlignment = isNarrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        IssueCode.Margin = new Thickness(0, isNarrow ? 8 : 0, 0, 0);
    }
}
