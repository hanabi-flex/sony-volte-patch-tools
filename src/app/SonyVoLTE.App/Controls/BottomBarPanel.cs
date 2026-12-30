using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core.Controls;
using Windows.Foundation;

namespace SonyVoLTE.App.Controls;

/// <summary>
/// 하단 버튼 줄의 배치. 보이는 버튼을 같은 폭과 높이로 맞추고, 자리가 모자라면 상태 자리를 버튼 위로 올린다.
/// 자식은 Tab 순서대로 메인, 상태 자리, 보조 2, 보조 1, 주 동작이다.
/// </summary>
public sealed partial class BottomBarPanel : Panel
{
    private const double RowHeight = 36;
    private const double RaisedGap = 8;

    // 두 줄까지는 버튼 옆에 둔다. 줄 높이의 소수점 차이를 넘기려고 여유를 둔다.
    private const double MaxLines = 2.5;

    private double _buttonWidth;
    private double _rowHeight;
    private double _raisedHeight;
    private bool _isRaised;

    /// <summary>상태 자리를 버튼 위로 올렸는지가 바뀌었다. 배치하는 중에 올리므로 받는 쪽은 나중에 처리한다.</summary>
    public event Action<bool>? RaisedChanged;

    /// <summary>줄 수를 셀 문구. 상태 자리가 비었으면 null.</summary>
    public TextBlock? StatusLabel { get; set; }

    /// <summary>올릴 때 자리를 차지하지 않는다. 페이지가 본문에 대신 보인다.</summary>
    public bool HidesRaisedStatus { get; set; }

    /// <summary>상태 자리를 왼쪽부터 채운다. 아니면 버튼 쪽에 붙인다.</summary>
    public bool FillsStatus { get; set; }

    private UIElement Main => Children[0];

    private UIElement Status => Children[1];

    private IEnumerable<UIElement> Actions => Children.Skip(2).Where(IsShown);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width;
        var unlimited = new Size(double.PositiveInfinity, double.PositiveInfinity);
        List<UIElement> buttons = [.. Actions];
        if (IsShown(Main))
        {
            buttons.Add(Main);
        }

        double widest = 0;
        foreach (var button in buttons)
        {
            button.Measure(unlimited);
            widest = Math.Max(widest, button.DesiredSize.Width);
        }

        _buttonWidth = BottomBarLayout.ButtonWidth(width, buttons.Count, widest);
        _rowHeight = RowHeight;
        foreach (var button in buttons)
        {
            button.Measure(new Size(_buttonWidth, double.PositiveInfinity));
            _rowHeight = Math.Max(_rowHeight, button.DesiredSize.Height);
        }

        var isRaised = MeasureStatus(width, buttons.Count);
        if (isRaised != _isRaised)
        {
            _isRaised = isRaised;
            RaisedChanged?.Invoke(isRaised);
        }

        return new Size(width, _rowHeight + _raisedHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var top = finalSize.Height - _rowHeight;
        var right = finalSize.Width;
        foreach (var button in Actions.Reverse())
        {
            button.Arrange(new Rect(right - _buttonWidth, top, _buttonWidth, _rowHeight));
            right -= _buttonWidth + BottomBarLayout.Gap;
        }

        double left = 0;
        if (IsShown(Main))
        {
            Main.Arrange(new Rect(0, top, _buttonWidth, _rowHeight));
            left = _buttonWidth + BottomBarLayout.Gap;
        }

        if (!IsShown(Status))
        {
            return finalSize;
        }

        var desired = Status.DesiredSize;
        if (_isRaised)
        {
            Status.Arrange(new Rect(0, 0, finalSize.Width, HidesRaisedStatus ? 0 : desired.Height));
        }
        else
        {
            var room = Math.Max(0, right - left);
            var used = FillsStatus ? room : Math.Min(desired.Width, room);
            Status.Arrange(new Rect(right - used, top + ((_rowHeight - desired.Height) / 2), used, desired.Height));
        }

        return finalSize;
    }

    private static bool IsShown(UIElement element) => element.Visibility == Visibility.Visible;

    private bool MeasureStatus(double width, int buttonCount)
    {
        _raisedHeight = 0;
        if (!IsShown(Status))
        {
            return false;
        }

        Status.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var line = StatusLabel?.DesiredSize.Height ?? 0;
        Status.Measure(new Size(BottomBarLayout.StatusWidth(width, buttonCount, _buttonWidth), double.PositiveInfinity));
        var isTooLong = line > 0 && StatusLabel!.DesiredSize.Height > line * MaxLines;
        if (!BottomBarLayout.IsNarrow(width) && !isTooLong)
        {
            _rowHeight = Math.Max(_rowHeight, Status.DesiredSize.Height);
            return false;
        }

        Status.Measure(new Size(width, double.PositiveInfinity));
        _raisedHeight = HidesRaisedStatus ? 0 : Status.DesiredSize.Height + RaisedGap;
        return true;
    }
}
