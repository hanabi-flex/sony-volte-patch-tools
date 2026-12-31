using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Wizard;
using Windows.Foundation;
using Windows.System;

namespace SonyVoLTE.App.Dialogs;

/// <summary>기기에서 가져올 패치한 파일을 고른다(<c>V03-03-027</c>).</summary>
public sealed partial class PatchedFileDialog : ContentDialog
{
    private const double MinTimeWidth = 115;
    private const double MinSizeWidth = 68;

    // 표의 칸은 왼쪽에 8을 띄운다.
    private const double CellMargin = 8;

    private readonly IReadOnlyList<PatchedFileItem> _items;

    /// <param name="files">최근 것부터다.</param>
    /// <param name="hasExcluded">원본이 달라 목록에서 뺀 파일이 있다.</param>
    /// <param name="isTimeReliable">수정 시각을 믿을 수 있다. 아니면 미리 고르지 않고, 최근 파일이라는 안내도 숨긴다.</param>
    public PatchedFileDialog(IReadOnlyList<PatchedFile> files, bool hasExcluded, bool isTimeReliable)
    {
        InitializeComponent();
        _items = [.. files.Select(file => new PatchedFileItem(file, Strings))];

        // 줄마다 따로 배치하므로 가장 긴 값에 맞춘 폭을 함께 쓴다.
        var timeWidth = WidthOf(_items.Select(item => item.Time), MinTimeWidth);
        var sizeWidth = WidthOf(_items.Select(item => item.Size), MinSizeWidth);
        TimeColumn.Width = new GridLength(timeWidth);
        SizeColumn.Width = new GridLength(sizeWidth);
        foreach (var item in _items)
        {
            (item.TimeWidth, item.SizeWidth) = (TimeColumn.Width, SizeColumn.Width);
        }

        TimeHint.Visibility = When(isTimeReliable);
        ExcludedHint.Visibility = When(hasExcluded);
        Hints.Visibility = When(isTimeReliable || hasExcluded);
        FileList.ItemsSource = _items;
        FileList.SelectedIndex = isTimeReliable ? 0 : -1;
        Opened += OnOpened;
    }

    public Strings Strings { get; } = App.Current.Strings;

    /// <summary>가져오기로 한 파일의 이름. 취소했으면 null.</summary>
    public string? SelectedName { get; private set; }

    private static Visibility When(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;

    private static double WidthOf(IEnumerable<string> texts, double min)
    {
        var probe = new TextBlock { FontFamily = AppFont.Family, Style = (Style)Application.Current.Resources["BodyTextBlockStyle"] };
        return Math.Max(min, texts.Select(Measure).DefaultIfEmpty().Max() + CellMargin);

        double Measure(string text)
        {
            probe.Text = text;
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(probe.DesiredSize.Width);
        }
    }

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) =>
        (FileList.ContainerFromIndex(0) as Control)?.Focus(FocusState.Programmatic);

    private void OnPrimaryClick(ContentDialog sender, ContentDialogButtonClickEventArgs args) => Confirm();

    private void Confirm() => SelectedName = (FileList.SelectedItem as PatchedFileItem)?.Name;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Ctrl을 누르고 고르면 선택이 풀린다. 라디오처럼 한 번 고른 뒤에는 비우지 않는다.
        if (FileList.SelectedItem is null && e.RemovedItems is [var removed])
        {
            FileList.SelectedItem = removed;
            return;
        }

        foreach (var item in _items)
        {
            item.IsSelected = ReferenceEquals(item, FileList.SelectedItem);
        }

        IsPrimaryButtonEnabled = FileList.SelectedItem is not null;
    }

    private void OnListPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            // 목록이 Enter를 선택으로 쓰지 않게 하고 기본 버튼을 누른 것으로 처리한다.
            case VirtualKey.Enter:
                e.Handled = true;
                if (IsPrimaryButtonEnabled && !e.KeyStatus.WasKeyDown)
                {
                    Confirm();
                    Hide();
                }

                break;

            // 고른 것이 없으면 첫 화살표는 포커스가 있는 첫 줄을 고른다. 그대로 두면 둘째 줄로 넘어간다.
            case VirtualKey.Down or VirtualKey.Up when FileList.SelectedItem is null:
                e.Handled = true;
                FileList.SelectedIndex = 0;
                break;
        }
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue)
        {
            AutomationProperties.SetName(args.ItemContainer, ((PatchedFileItem)args.Item).AccessibleName);
        }
    }
}
