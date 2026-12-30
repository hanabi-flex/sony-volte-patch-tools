using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Advanced;

namespace SonyVoLTE.App.Advanced;

/// <summary>진단 포트 개방의 입력(<c>V04-01-012</c>).</summary>
public sealed partial class DiagView : UserControl
{
    public DiagView(DiagFeature viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public DiagFeature ViewModel { get; }

    /// <summary>첫 입력 컨트롤에 포커스를 준다.</summary>
    public bool FocusFirst() => Mark4Toggle.FocusToggle();

    private Visibility WhenSet(string text) => text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    private Visibility WhenEmpty(string text) => text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
}
