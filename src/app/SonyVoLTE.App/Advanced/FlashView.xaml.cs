using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Advanced;

namespace SonyVoLTE.App.Advanced;

/// <summary>img 파일 플래싱의 입력(<c>V04-01-007</c>).</summary>
public sealed partial class FlashView : UserControl
{
    public FlashView(FlashFeature viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public FlashFeature ViewModel { get; }

    /// <summary>첫 입력 컨트롤에 포커스를 준다.</summary>
    public bool FocusFirst() => FirstPartition.Focus(FocusState.Programmatic);

    private Visibility WhenSet(string text) => text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>세 열을 둘 폭이 모자라면 직접 입력을 아래로 내린다.</summary>
    private void OnPartitionGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var isNarrow = e.NewSize.Width < 440;
        Grid.SetRow(CustomPanel, isNarrow ? 2 : 0);
        Grid.SetRowSpan(CustomPanel, isNarrow ? 1 : 2);
        Grid.SetColumn(CustomPanel, isNarrow ? 0 : 2);
        Grid.SetColumnSpan(CustomPanel, isNarrow ? 3 : 1);
        CustomPanel.Margin = new Thickness(0, isNarrow ? 4 : 0, 0, 0);
        PartitionGrid.ColumnDefinitions[0].Width = PartitionGrid.ColumnDefinitions[1].Width =
            isNarrow ? new GridLength(1, GridUnitType.Star) : new GridLength(168);
        PartitionGrid.ColumnDefinitions[2].Width = isNarrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
    }
}
