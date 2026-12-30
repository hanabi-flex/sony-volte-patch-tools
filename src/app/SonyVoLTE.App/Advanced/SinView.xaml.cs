using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Advanced;

namespace SonyVoLTE.App.Advanced;

/// <summary>sin → img 변환의 입력(<c>V04-01-011</c>).</summary>
public sealed partial class SinView : UserControl
{
    public SinView(SinFeature viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public SinFeature ViewModel { get; }

    /// <summary>첫 입력 컨트롤에 포커스를 준다.</summary>
    public bool FocusFirst() => SinPicker.FocusBrowse();
}
