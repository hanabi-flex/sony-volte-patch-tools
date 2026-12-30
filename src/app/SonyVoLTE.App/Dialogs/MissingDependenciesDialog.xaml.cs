using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Dialogs;

/// <summary>단계를 시작하는 데 필요한 프로그램이 없음을 알린다(<c>V03-01-003</c>).</summary>
public sealed partial class MissingDependenciesDialog : ContentDialog
{
    private const int MaxVisibleRows = 4;

    private readonly string _stepKey;
    private readonly IReadOnlyList<DependencyItem> _items;
    private readonly bool _canInstall;

    public MissingDependenciesDialog(string stepKey, IReadOnlyList<DependencyItem> items)
    {
        _stepKey = stepKey;
        _items = items;
        _canInstall = items.Any(item => !item.IsBundled);
        InitializeComponent();

        // 앱에 들어 있어야 할 파일만 없으면 설치로 해결되지 않으므로 확인만 둔다.
        DefaultButton = _canInstall ? ContentDialogButton.Primary : ContentDialogButton.Close;
        ReturnNote.Visibility = _canInstall ? Visibility.Visible : Visibility.Collapsed;
        BundledNote.Visibility = items.Any(item => item.IsBundled) ? Visibility.Visible : Visibility.Collapsed;
        Opened += (_, _) => Strings.PropertyChanged += OnLanguageChanged;
        Closed += (_, _) => Strings.PropertyChanged -= OnLanguageChanged;
        ShowTexts();
    }

    public Strings Strings { get; } = App.Current.Strings;

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => ShowTexts();

    private void ShowTexts()
    {
        PrimaryButtonText = _canInstall ? Strings.Get("common.page.deps") : string.Empty;
        CloseButtonText = Strings.Get(_canInstall ? "common.button.cancel" : "common.button.ok");
        BodyText.Text = Strings.Format(
            _canInstall ? "wizard.deps.body" : "wizard.deps.body.bundled", "step", Strings.Get(_stepKey));
        MissingList.ItemsSource = _items
            .Select(item => new MissingRow(Strings.Get(item.NameKey), Strings.Get(item.StatusKey), IsError: item is { IsBundled: true, NeedsReboot: false }))
            .ToList();
    }

    /// <summary>
    /// 네 줄까지 보이고 넘으면 목록만 스크롤한다. 넘을 때는 다음 줄이 반쯤 보여 더 있음을 알 수 있게 한다.
    /// 글자 크기에 따라 줄 높이가 달라진다.
    /// </summary>
    private void OnListSizeChanged(object sender, SizeChangedEventArgs e) =>
        MissingScroll.MaxHeight = Math.Ceiling(MissingList.ActualHeight / _items.Count * (MaxVisibleRows + 0.5));
}

public sealed record MissingRow(string Name, string State, bool IsError)
{
    public string AccessibleName => $"{Name}, {State}";

    public StatusLineKind Kind => IsError ? StatusLineKind.Failed : StatusLineKind.Warning;

    public Visibility ErrorVisibility => IsError ? Visibility.Visible : Visibility.Collapsed;

    public Visibility WarningVisibility => IsError ? Visibility.Collapsed : Visibility.Visible;
}
