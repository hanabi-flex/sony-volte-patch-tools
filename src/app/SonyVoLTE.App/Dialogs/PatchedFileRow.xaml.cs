using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App.Dialogs;

/// <summary>패치한 파일 표의 한 줄. 선택과 입력은 감싼 목록이 맡고 라디오는 표시만 한다.</summary>
public sealed partial class PatchedFileRow : UserControl
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(PatchedFileItem), typeof(PatchedFileRow), new PropertyMetadata(null));

    public PatchedFileRow() => InitializeComponent();

    public PatchedFileItem? Item
    {
        get => (PatchedFileItem?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }
}

/// <summary>표에 보일 파일 하나.</summary>
public sealed partial class PatchedFileItem(PatchedFile file, Strings strings) : ObservableObject
{
    private bool _isSelected;

    public string Name => file.Name;

    public string Time { get; } = file.ModifiedAt is { } time ? strings.DateTime(time) : string.Empty;

    public string Size { get; } = Strings.Size(file.Bytes);

    public string AccessibleName => string.Join(", ", new[] { Name, Time, Size }.Where(text => text.Length > 0));

    public GridLength TimeWidth { get; set; }

    public GridLength SizeWidth { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
