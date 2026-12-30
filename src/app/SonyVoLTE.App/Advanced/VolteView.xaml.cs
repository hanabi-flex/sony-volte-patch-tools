using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Advanced;

namespace SonyVoLTE.App.Advanced;

/// <summary>VoLTE 활성화 설정의 입력(<c>V04-01-013</c>).</summary>
public sealed partial class VolteView : UserControl
{
    public VolteView(VolteFeature viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public VolteFeature ViewModel { get; }

    /// <summary>첫 입력 컨트롤에 포커스를 준다.</summary>
    public bool FocusFirst() => RebootAfterToggle.FocusToggle();
}
