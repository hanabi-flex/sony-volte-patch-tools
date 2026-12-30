using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Advanced;

namespace SonyVoLTE.App.Advanced;

/// <summary>재부팅의 입력(<c>V04-01-005</c>).</summary>
public sealed partial class RebootView : UserControl
{
    public RebootView(RebootFeature viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public RebootFeature ViewModel { get; }

    /// <summary>첫 입력 컨트롤에 포커스를 준다.</summary>
    public bool FocusFirst() => (TargetChoice.ContainerFromIndex(TargetChoice.SelectedIndex) as Control)?.Focus(FocusState.Programmatic) == true;

    /// <summary>글자 크기나 언어 때문에 라벨이 길면 입력란을 오른쪽으로 민다.</summary>
    private void OnCustomLabelSizeChanged(object sender, SizeChangedEventArgs e) =>
        CustomBox.Margin = new Thickness(Math.Max(112, e.NewSize.Width + 40), 0, 0, 0);

    private Visibility WhenSet(string text) => text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
}
