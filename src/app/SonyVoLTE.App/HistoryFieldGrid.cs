using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core.History;
using Windows.Foundation;

namespace SonyVoLTE.App;

/// <summary>이름과 값의 쌍을 한 줄에 두 개씩 놓는다(V06-01 'WinUI 구성'의 <c>FieldGrid</c>). 폭이 모자라면 한 줄에 하나씩 둔다.</summary>
public sealed partial class HistoryFieldGrid : Panel
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IReadOnlyList<HistoryField>), typeof(HistoryFieldGrid), new PropertyMetadata(null, OnItemsSourceChanged));

    private const double NameWidth = 72;
    private const double PairWidth = 284;
    private const double PairGap = 12;
    private const double RowGap = 4;
    private const double WideWidth = 480;

    // 이름은 값보다 글자와 줄이 작다. 첫 줄의 밑줄을 맞춘다.
    private const double NameTop = 3;

    private readonly List<Pair> _pairs = [];

    public IReadOnlyList<HistoryField>? ItemsSource
    {
        get => (IReadOnlyList<HistoryField>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width;
        double top = 0;
        double bottom = 0;
        for (var index = 0; index < _pairs.Count; index++)
        {
            var pair = _pairs[index];
            var isSecond = index > 0 && _pairs[index - 1].HasPartner;
            pair.HasPartner = width >= WideWidth && !isSecond && !pair.IsWide && index + 1 < _pairs.Count && !_pairs[index + 1].IsWide;
            if (!isSecond && index > 0)
            {
                top = bottom + RowGap;
            }

            var left = isSecond ? PairWidth : 0;
            var valueWidth = (pair.HasPartner ? PairWidth - PairGap : width - left) - NameWidth;
            pair.Name.Measure(new Size(NameWidth - 4, double.PositiveInfinity));
            pair.Value.Measure(new Size(Math.Max(0, valueWidth), double.PositiveInfinity));
            pair.Slot = new Rect(left, top, valueWidth, 0);
            bottom = Math.Max(bottom, top + Math.Max(NameTop + pair.Name.DesiredSize.Height, pair.Value.DesiredSize.Height));
        }

        return new Size(width, bottom);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var pair in _pairs)
        {
            pair.Name.Arrange(new Rect(pair.Slot.X, pair.Slot.Y + NameTop, NameWidth - 4, pair.Name.DesiredSize.Height));
            pair.Value.Arrange(new Rect(pair.Slot.X + NameWidth, pair.Slot.Y, Math.Max(0, pair.Slot.Width), pair.Value.DesiredSize.Height));
        }

        return finalSize;
    }

    private static void OnItemsSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((HistoryFieldGrid)sender).ShowItems();

    private void ShowItems()
    {
        Children.Clear();
        _pairs.Clear();
        foreach (var field in ItemsSource ?? [])
        {
            var pair = new Pair(field);
            _pairs.Add(pair);
            Children.Add(pair.Name);
            Children.Add(pair.Value);
        }

        InvalidateMeasure();
    }

    private sealed class Pair
    {
        public Pair(HistoryField field)
        {
            IsWide = field.IsWide;
            Name = new TextBlock { Style = (Style)Application.Current.Resources["FieldNameTextStyle"], Text = field.Name };
            var text = new TextBlock
            {
                IsTextSelectionEnabled = true,
                LineHeight = 20,
                Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
                Text = field.Value,
            };
            if (field.Mark == HistoryMark.None)
            {
                Value = text;
                return;
            }

            Value = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { new HistoryMarkIcon { Mark = field.Mark, VerticalAlignment = VerticalAlignment.Center }, text },
            };
        }

        public TextBlock Name { get; }

        public FrameworkElement Value { get; }

        public bool IsWide { get; }

        /// <summary>오른쪽에 다음 쌍이 있다.</summary>
        public bool HasPartner { get; set; }

        public Rect Slot { get; set; }
    }
}
