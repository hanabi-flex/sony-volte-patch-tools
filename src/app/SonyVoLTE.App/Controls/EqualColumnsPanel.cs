using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace SonyVoLTE.App.Controls;

/// <summary>받은 폭을 항목 수로 똑같이 나눈다. 글자가 넘치면 항목이 말줄임한다.</summary>
public sealed partial class EqualColumnsPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var isUnbounded = double.IsInfinity(availableSize.Width);
        var column = new Size(isUnbounded ? double.PositiveInfinity : availableSize.Width / Math.Max(1, Children.Count), availableSize.Height);
        var (width, height) = (0d, 0d);
        foreach (var child in Children)
        {
            child.Measure(column);
            width = Math.Max(width, child.DesiredSize.Width);
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(isUnbounded ? width * Children.Count : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = finalSize.Width / Math.Max(1, Children.Count);
        for (var index = 0; index < Children.Count; index++)
        {
            Children[index].Arrange(new Rect(index * width, 0, width, finalSize.Height));
        }

        return finalSize;
    }
}
