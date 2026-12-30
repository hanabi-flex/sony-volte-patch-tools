using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace SonyVoLTE.App.Controls;

/// <summary>필드 이름과 값 한 줄. 폭이 모자라면 이름을 값 위에 둔다(V07-01 '작은 창'). 자식은 값 하나다.</summary>
public sealed partial class FieldRow : Panel
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(FieldRow), new PropertyMetadata(string.Empty, OnLabelChanged));

    private const double NameWidth = 160;
    private const double NameGap = 8;
    private const double StackedGap = 4;

    /// <summary>쌓았을 때 다음 줄의 이름이 이 값에 붙어 보이지 않게 한다.</summary>
    private const double StackedEnd = 4;

    /// <summary>경로와 버튼을 한 줄에 둘 수 있는 가장 좁은 폭.</summary>
    private const double WideWidth = 480;

    private readonly TextBlock _name = new()
    {
        Style = (Style)Application.Current.Resources["FieldNameTextStyle"],
    };

    private bool _isStacked;

    public FieldRow() => Children.Add(_name);

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>값의 첫 줄이 이름보다 높을 때 이름을 내려 가운데를 맞춘다.</summary>
    public double LabelTop { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width;
        _isStacked = width < WideWidth;
        _name.Measure(new Size(_isStacked ? width : NameWidth - NameGap, double.PositiveInfinity));
        var value = Children[1];
        value.Measure(new Size(_isStacked ? width : width - NameWidth, double.PositiveInfinity));
        var (name, field) = (_name.DesiredSize.Height, value.DesiredSize.Height);
        return new Size(width, _isStacked ? name + StackedGap + field + StackedEnd : Math.Max(LabelTop + name, field));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var name = _name.DesiredSize.Height;
        if (_isStacked)
        {
            _name.Arrange(new Rect(0, 0, finalSize.Width, name));
            Children[1].Arrange(new Rect(0, name + StackedGap, finalSize.Width, finalSize.Height - name - StackedGap - StackedEnd));
        }
        else
        {
            _name.Arrange(new Rect(0, LabelTop, NameWidth - NameGap, name));
            Children[1].Arrange(new Rect(NameWidth, 0, finalSize.Width - NameWidth, finalSize.Height));
        }

        return finalSize;
    }

    private static void OnLabelChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((FieldRow)sender)._name.Text = (string)e.NewValue;
}
