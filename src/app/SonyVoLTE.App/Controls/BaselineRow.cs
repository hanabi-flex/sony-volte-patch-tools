using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace SonyVoLTE.App.Controls;

/// <summary>
/// 크기가 다른 두 글과 오른쪽 끝의 내용을 같은 기준선에 놓는다. 한 줄에 들어가지 않으면 둘째 글을, 그래도 넘치면 오른쪽 내용을 다음 줄로 내린다.
/// 자식은 제목, 하위 제목, 오른쪽 내용 순서다. 오른쪽 내용은 위에서 바로 시작하는 한 줄 글이다.
/// </summary>
public sealed partial class BaselineRow : Panel
{
    private const double Gap = 12;
    private const double TrailingGap = 16;

    private bool _isWrapped;
    private bool _isTrailingWrapped;
    private double _subtitleTop;
    private double _trailingTop;

    private TextBlock Title => (TextBlock)Children[0];

    private TextBlock Subtitle => (TextBlock)Children[1];

    private UIElement Trailing => Children[2];

    protected override Size MeasureOverride(Size availableSize)
    {
        var unlimited = new Size(double.PositiveInfinity, double.PositiveInfinity);
        Title.Measure(unlimited);
        Subtitle.Measure(unlimited);
        Trailing.Measure(unlimited);

        var trailing = Trailing.DesiredSize.Width > 0 ? Trailing.DesiredSize.Width + TrailingGap : 0;
        var subtitle = Subtitle.Text.Length > 0 ? Gap + Subtitle.DesiredSize.Width : 0;
        var line = Title.DesiredSize.Width + subtitle + trailing;
        _isWrapped = Subtitle.Text.Length > 0 && line > availableSize.Width;

        // 둘째 글을 내려도 제목과 오른쪽 내용이 한 줄에 들어가지 않으면 오른쪽 내용도 다음 줄로 내린다.
        _isTrailingWrapped = trailing > 0 && Title.DesiredSize.Width + trailing > availableSize.Width;
        if (_isTrailingWrapped)
        {
            _isWrapped = Subtitle.Text.Length > 0 && Title.DesiredSize.Width + subtitle > availableSize.Width;
            trailing = 0;
        }

        Title.Measure(new Size(Math.Max(0, availableSize.Width - trailing), double.PositiveInfinity));
        _trailingTop = trailing > 0 && FindText(Trailing) is { } text ? Math.Max(0, Title.BaselineOffset - text.BaselineOffset) : 0;
        var trailingBottom = _isTrailingWrapped ? 0 : _trailingTop + Trailing.DesiredSize.Height;
        double height;
        if (_isWrapped)
        {
            Subtitle.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            _subtitleTop = Math.Max(Title.DesiredSize.Height, trailingBottom);
            height = _subtitleTop + Subtitle.DesiredSize.Height;
        }
        else
        {
            _subtitleTop = Math.Max(0, Title.BaselineOffset - Subtitle.BaselineOffset);
            height = Math.Max(
                Math.Max(Title.DesiredSize.Height, trailingBottom),
                _subtitleTop + Subtitle.DesiredSize.Height);
        }

        if (_isTrailingWrapped)
        {
            _trailingTop = height;
            Trailing.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            height += Trailing.DesiredSize.Height;
        }

        return new Size(_isWrapped || _isTrailingWrapped ? availableSize.Width : Math.Min(line, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Title.Arrange(new Rect(new Point(0, 0), Title.DesiredSize));
        Subtitle.Arrange(new Rect(new Point(_isWrapped ? 0 : Title.DesiredSize.Width + Gap, _subtitleTop), Subtitle.DesiredSize));

        var trailing = Trailing.DesiredSize;
        Trailing.Arrange(new Rect(new Point(_isTrailingWrapped ? 0 : finalSize.Width - trailing.Width, _trailingTop), trailing));
        return finalSize;
    }

    private static TextBlock? FindText(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if ((child as TextBlock ?? FindText(child)) is { } text)
            {
                return text;
            }
        }

        return null;
    }
}
