using System.Windows.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace SonyVoLTE.App.Controls;

public enum FilePickerMode
{
    File,
    Folder,
}

/// <summary>고른 경로와 <c>찾아보기</c>, 검사 결과 줄(STYLE_GUIDE '파일 선택 줄'). 끌어 놓은 파일도 받는다.</summary>
public sealed partial class FilePickerRow : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(FilePickerRow), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(
        nameof(Path), typeof(string), typeof(FilePickerRow), new PropertyMetadata(null));

    public static readonly DependencyProperty PathToolTipProperty = DependencyProperty.Register(
        nameof(PathToolTip), typeof(string), typeof(FilePickerRow), new PropertyMetadata(null, OnToolTipChanged));

    public static readonly DependencyProperty BrowseCommandProperty = DependencyProperty.Register(
        nameof(BrowseCommand), typeof(ICommand), typeof(FilePickerRow), new PropertyMetadata(null));

    public static readonly DependencyProperty ActionTextProperty = DependencyProperty.Register(
        nameof(ActionText), typeof(string), typeof(FilePickerRow), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ActionCommandProperty = DependencyProperty.Register(
        nameof(ActionCommand), typeof(ICommand), typeof(FilePickerRow), new PropertyMetadata(null));

    public static readonly DependencyProperty DropCommandProperty = DependencyProperty.Register(
        nameof(DropCommand), typeof(ICommand), typeof(FilePickerRow), new PropertyMetadata(null, OnDropCommandChanged));

    public static readonly DependencyProperty CheckStateProperty = DependencyProperty.Register(
        nameof(CheckState), typeof(FileCheckState), typeof(FilePickerRow), new PropertyMetadata(FileCheckState.None, OnCheckChanged));

    public static readonly DependencyProperty CheckTextProperty = DependencyProperty.Register(
        nameof(CheckText), typeof(string), typeof(FilePickerRow), new PropertyMetadata(null, OnCheckChanged));

    public static readonly DependencyProperty CheckActionProperty = DependencyProperty.Register(
        nameof(CheckAction), typeof(object), typeof(FilePickerRow), new PropertyMetadata(null, OnCheckChanged));

    public static readonly DependencyProperty AnnouncesCheckProperty = DependencyProperty.Register(
        nameof(AnnouncesCheck), typeof(bool), typeof(FilePickerRow), new PropertyMetadata(true));

    public FilePickerRow()
    {
        InitializeComponent();
        ShowCheck(false);
    }

    public Strings Strings { get; } = App.Current.Strings;

    /// <summary>경로 상자의 접근성 이름.</summary>
    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string? Path
    {
        get => (string?)GetValue(PathProperty);
        set => SetValue(PathProperty, value);
    }

    /// <summary>전체 경로. 없으면 <see cref="Path"/>를 도구 설명으로 보인다.</summary>
    public string? PathToolTip
    {
        get => (string?)GetValue(PathToolTipProperty);
        set => SetValue(PathToolTipProperty, value);
    }

    public ICommand? BrowseCommand
    {
        get => (ICommand?)GetValue(BrowseCommandProperty);
        set => SetValue(BrowseCommandProperty, value);
    }

    /// <summary>경로 상자와 <c>찾아보기</c> 사이에 두는 보조 버튼의 문구.</summary>
    public string ActionText
    {
        get => (string)GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    /// <summary>보조 버튼의 명령. 없으면 버튼과 자리를 접는다.</summary>
    public ICommand? ActionCommand
    {
        get => (ICommand?)GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    /// <summary>끌어 놓은 파일이나 폴더의 전체 경로를 인수로 부른다. 실행할 수 없으면 놓을 수 없다.</summary>
    public ICommand? DropCommand
    {
        get => (ICommand?)GetValue(DropCommandProperty);
        set => SetValue(DropCommandProperty, value);
    }

    public FileCheckState CheckState
    {
        get => (FileCheckState)GetValue(CheckStateProperty);
        set => SetValue(CheckStateProperty, value);
    }

    /// <summary>검사 결과 줄의 문구. 없으면 줄을 접는다.</summary>
    public string? CheckText
    {
        get => (string?)GetValue(CheckTextProperty);
        set => SetValue(CheckTextProperty, value);
    }

    /// <summary>검사 결과가 바뀌면 낭독한다. 화면이 스스로 조회한 결과이면 끈다.</summary>
    public bool AnnouncesCheck
    {
        get => (bool)GetValue(AnnouncesCheckProperty);
        set => SetValue(AnnouncesCheckProperty, value);
    }

    /// <summary>검사 결과 줄 오른쪽 끝의 링크.</summary>
    public object? CheckAction
    {
        get => GetValue(CheckActionProperty);
        set => SetValue(CheckActionProperty, value);
    }

    /// <summary>받을 확장자(<c>.img;.sin</c>). 다른 파일은 놓을 수 없다. 파일 하나를 고를 때만 쓴다.</summary>
    public string Filter { get; set; } = string.Empty;

    public FilePickerMode Mode { get; set; }

    /// <summary>통과한 파일의 문구가 판정이 아니라 이름과 크기다. 아이콘 없이 보조 색으로 보인다.</summary>
    public bool ShowsFileInfo { get; set; }

    /// <summary>안내(<see cref="FileCheckState.Info"/>)의 문구를 보조 색으로 보인다.</summary>
    public bool SubduesInfo { get; set; }

    /// <summary>검사 결과 줄. 이 결과에 동의를 받는 체크박스가 이어 읽는다.</summary>
    public UIElement CheckLine => CheckLabel;

    public bool IsPathFocused => PathBox.FocusState != FocusState.Unfocused;

    public bool FocusAction() => ActionButton.Focus(FocusState.Programmatic);

    public bool FocusBrowse() => BrowseButton.Focus(FocusState.Programmatic);

    /// <summary>경로 상자에 포커스를 준다. 검사하는 동안 버튼이 모두 꺼져 있을 때 쓴다.</summary>
    public bool FocusPath() => PathBox.Focus(FocusState.Programmatic);

    private static void OnToolTipChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((FilePickerRow)sender).ShowToolTip();

    private static void OnDropCommandChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((FilePickerRow)sender).PathRow.AllowDrop = e.NewValue is not null;

    private static void OnCheckChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((FilePickerRow)sender).ShowCheck(e.Property == CheckTextProperty);

    private string BrowseName(string locale, string label) => ButtonName(Strings.Get("common.button.browse"), label);

    private string ButtonName(string text, string label) => label.Length == 0 ? text : $"{label}, {text}";

    private Visibility ShowIf(ICommand? command) => command is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>파일 이름이 보이게 경로의 끝을 보인다.</summary>
    private void OnPathChanged(object sender, TextChangedEventArgs e)
    {
        PathBox.Select(PathBox.Text.Length, 0);
        ShowToolTip();
    }

    private void ShowToolTip() =>
        ToolTipService.SetToolTip(PathBox, (PathToolTip ?? Path) is { Length: > 0 } full ? full : null);

    private void ShowCheck(bool isTextChanged)
    {
        var isShown = !string.IsNullOrEmpty(CheckText);
        CheckRow.Visibility = isShown || CheckAction is not null ? Visibility.Visible : Visibility.Collapsed;
        var isFileInfo = ShowsFileInfo && CheckState == FileCheckState.Ok;
        CheckIconBox.Visibility = isShown && CheckState != FileCheckState.None && !isFileInfo ? Visibility.Visible : Visibility.Collapsed;
        CheckIcon.Kind = CheckState switch
        {
            FileCheckState.Checking => StatusLineKind.Running,
            FileCheckState.Ok => StatusLineKind.Done,
            FileCheckState.Warning => StatusLineKind.Warning,
            FileCheckState.Error => StatusLineKind.Failed,
            _ => StatusLineKind.Waiting,
        };

        // 글은 오류와 주의만 색을 입힌다.
        CheckLabel.Style = (Style)Resources[CheckState switch
        {
            FileCheckState.Error => "ErrorCheckStyle",
            FileCheckState.Warning => "WarningCheckStyle",
            _ when isFileInfo => "SecondaryCheckStyle",
            FileCheckState.Info when SubduesInfo => "SecondaryCheckStyle",
            _ => "NormalCheckStyle",
        }];
        if (isTextChanged && isShown && IsLoaded)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (AnnouncesCheck)
                {
                    LiveRegion.Announce(CheckLabel);
                }
            });
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        // 파일 종류는 놓은 뒤에야 알 수 있다.
        e.AcceptedOperation = CanAccept() && e.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy
            : DataPackageOperation.None;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            if (items is [var item] && IsWanted(item) && CanAccept(item.Path))
            {
                DropCommand!.Execute(item.Path);
            }
        }
        catch (Exception)
        {
            // 압축 파일 안의 항목처럼 경로가 없는 것을 놓으면 읽지 못한다. 고르지 않은 것으로 둔다.
        }
        finally
        {
            deferral.Complete();
        }
    }

    private bool CanAccept(string? path = null) => IsEnabled && DropCommand?.CanExecute(path) == true;

    private bool IsWanted(IStorageItem item) => item.Path.Length > 0 && (Mode == FilePickerMode.Folder
        ? item.IsOfType(StorageItemTypes.Folder)
        : item.IsOfType(StorageItemTypes.File)
            && Filter.Split(';').Contains(System.IO.Path.GetExtension(item.Path), StringComparer.OrdinalIgnoreCase));
}
