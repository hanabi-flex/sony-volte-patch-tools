using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Profile;

namespace SonyVoLTE.App.Dialogs;

/// <summary>실험 채널의 태그를 고른다(<c>V01-01-008</c>).</summary>
public sealed partial class LabTagDialog : ContentDialog
{
    public LabTagDialog(LabTagDialogViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        ShowState();
        ViewModel.PropertyChanged += OnViewModelChanged;
        Opened += async (_, _) => await ViewModel.LoadAsync();
        Closed += (_, _) => ViewModel.Close();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public LabTagDialogViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LabTagDialogViewModel.State))
        {
            ShowState();
        }
    }

    private void ShowState()
    {
        var state = ViewModel.State;
        LoadingRow.Visibility = Show(LabTagState.Loading);
        TagScroller.Visibility = Show(LabTagState.Ready);
        EmptyText.Visibility = Show(LabTagState.Empty);
        ErrorRow.Visibility = Show(LabTagState.Error);
        switch (state)
        {
            case LabTagState.Ready:
                var selected = ViewModel.Tags.ToList().IndexOf(ViewModel.SelectedTag!);
                TagList.ItemsSource = ViewModel.Tags.Select(tag => tag.Tag).ToList();
                TagList.SelectedIndex = selected;
                TagList.Loaded += (_, _) => TagList.Focus(FocusState.Programmatic);
                break;
            case LabTagState.Empty:
                LiveRegion.Announce(EmptyText);
                break;
            case LabTagState.Error:
                LiveRegion.Announce(ErrorText);
                break;
        }

        Visibility Show(LabTagState shown) => state == shown ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTagSelected(object sender, SelectionChangedEventArgs e)
    {
        if (TagList.SelectedIndex >= 0)
        {
            ViewModel.SelectedTag = ViewModel.Tags[TagList.SelectedIndex];
        }
    }
}
