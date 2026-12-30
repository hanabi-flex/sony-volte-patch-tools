using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Dialogs;

/// <summary>고른 필수 프로그램을 제거할지 묻는다(<c>V02-01-014</c>).</summary>
public sealed partial class RemoveDependenciesDialog : ContentDialog
{
    private const int MaxVisibleRows = 4;

    private readonly IReadOnlyList<string> _nameKeys;

    public RemoveDependenciesDialog(IReadOnlyList<string> nameKeys, bool hasUnrecorded)
    {
        _nameKeys = nameKeys;
        HasUnrecorded = hasUnrecorded;
        InitializeComponent();
        Opened += (_, _) => Strings.PropertyChanged += OnLanguageChanged;
        Closed += (_, _) => Strings.PropertyChanged -= OnLanguageChanged;
        ShowNames();
    }

    public Strings Strings { get; } = App.Current.Strings;

    /// <summary>이 앱 폴더에 설치 기록이 없는 드라이버도 지운다.</summary>
    public bool HasUnrecorded { get; }

    public string Count => _nameKeys.Count.ToString(CultureInfo.InvariantCulture);

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => ShowNames();

    private void ShowNames() => NameList.ItemsSource = _nameKeys.Select(Strings.Get).ToList();

    /// <summary>네 줄까지 보이고 넘으면 목록만 스크롤한다(<see cref="MissingDependenciesDialog"/>와 같다).</summary>
    private void OnListSizeChanged(object sender, SizeChangedEventArgs e) =>
        NameScroll.MaxHeight = Math.Ceiling(NameList.ActualHeight / _nameKeys.Count * (MaxVisibleRows + 0.5));
}
