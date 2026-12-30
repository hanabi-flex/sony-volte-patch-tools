using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Advanced;

namespace SonyVoLTE.App.Advanced;

/// <summary>EFS 업로드의 입력(<c>V04-01-010</c>).</summary>
public sealed partial class EfsView : UserControl
{
    private const double NarrowWidth = 440;

    private bool _isShowing;

    public EfsView(EfsFeature viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += (_, _) => ShowChoices();
        ViewModel.PropertyChanged += (_, _) => ShowChoices();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public EfsFeature ViewModel { get; }

    /// <summary>첫 입력 컨트롤에 포커스를 준다.</summary>
    public bool FocusFirst() => (Sim1Choice.ContainerFromIndex(Sim1Choice.SelectedIndex) as Control)?.Focus(FocusState.Programmatic) == true;

    /// <summary>선택 막대는 묶으면 다시 그릴 때 값을 비우므로 직접 맞춘다.</summary>
    private void ShowChoices()
    {
        _isShowing = true;
        Sim1Choice.SelectedIndex = ViewModel.Sim1Index;
        Sim2Choice.SelectedIndex = ViewModel.Sim2Index;
        _isShowing = false;
    }

    private void OnChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isShowing && IsLoaded)
        {
            ViewModel.Sim1Index = Sim1Choice.SelectedIndex;
            ViewModel.Sim2Index = Sim2Choice.SelectedIndex;
        }
    }

    private string FixedName(string locale, string key) => $"{Strings.Get("common.efs.fixed.title")}, {Strings.Get(key)}";

    /// <summary>나란히 둘 폭이 모자라면 한 열로 쌓는다.</summary>
    private void OnBodySizeChanged(object sender, SizeChangedEventArgs e)
    {
        var isNarrow = e.NewSize.Width < NarrowWidth;
        foreach (var (choice, row) in new[] { (Sim1Choice, Sim1Row), (Sim2Choice, Sim2Row) })
        {
            Grid.SetRow(choice, isNarrow ? 1 : 0);
            Grid.SetColumn(choice, isNarrow ? 0 : 1);
            Grid.SetColumnSpan(choice, isNarrow ? 2 : 1);
            row.RowSpacing = isNarrow ? 4 : 0;
        }

        Grid.SetRow(BackupToggle, isNarrow ? 1 : 0);
        Grid.SetColumn(BackupToggle, isNarrow ? 0 : 1);
        Grid.SetColumnSpan(BackupToggle, isNarrow ? 2 : 1);
        Grid.SetColumnSpan(OpenDiagToggle, isNarrow ? 2 : 1);
        BackupToggle.Margin = new Thickness(0, isNarrow ? 12 : 0, 0, 0);
        Grid.SetRow(FixedToggles, isNarrow ? 1 : 0);
        FixedToggles.Margin = new Thickness(0, isNarrow ? 8 : 0, 0, 0);
    }
}
