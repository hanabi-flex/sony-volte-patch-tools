using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>
/// 번호 목록과 줄머리 목록(STYLE_GUIDE '안내 목록'). 번호와 줄머리는 보이는 글자로만 그리고 낭독에는 본문에 이어 붙인다.
/// </summary>
public sealed partial class GuideList : UserControl
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items), typeof(IReadOnlyList<string>), typeof(GuideList), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty IsNumberedProperty = DependencyProperty.Register(
        nameof(IsNumbered), typeof(bool), typeof(GuideList), new PropertyMetadata(false, OnChanged));

    public static readonly DependencyProperty FirstNumberProperty = DependencyProperty.Register(
        nameof(FirstNumber), typeof(int), typeof(GuideList), new PropertyMetadata(1, OnChanged));

    public static readonly DependencyProperty RowSpacingProperty = DependencyProperty.Register(
        nameof(RowSpacing), typeof(double), typeof(GuideList), new PropertyMetadata(4d, OnChanged));

    private readonly Grid _rows = new();

    public GuideList()
    {
        IsTabStop = false;
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Content = _rows;
    }

    /// <summary>이미 번역한 문구.</summary>
    public IReadOnlyList<string>? Items
    {
        get => (IReadOnlyList<string>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    /// <summary><see cref="FirstNumber"/>부터 번호를 붙인다. 아니면 <c>-</c>를 붙인다.</summary>
    public bool IsNumbered
    {
        get => (bool)GetValue(IsNumberedProperty);
        set => SetValue(IsNumberedProperty, value);
    }

    /// <summary>첫 번호. 항목 사이에 링크를 두어 목록을 나눌 때 바꾼다.</summary>
    public int FirstNumber
    {
        get => (int)GetValue(FirstNumberProperty);
        set => SetValue(FirstNumberProperty, value);
    }

    public double RowSpacing
    {
        get => (double)GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) => ((GuideList)sender).Show();

    private void Show()
    {
        var style = (Style)Application.Current.Resources["BodyTextBlockStyle"];
        _rows.Children.Clear();
        _rows.RowDefinitions.Clear();
        _rows.RowSpacing = RowSpacing;
        _rows.ColumnDefinitions[0].MinWidth = IsNumbered ? 22 : 20;
        var items = Items ?? [];
        for (var row = 0; row < items.Count; row++)
        {
            _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var marker = new TextBlock
            {
                Style = style,
                LineHeight = 20,
                Text = IsNumbered ? $"{FirstNumber + row}." : "-",
                HorizontalAlignment = IsNumbered ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = IsNumbered ? new Thickness(0, 0, 4, 0) : new Thickness(6, 0, 8, 0),
            };
            AutomationProperties.SetAccessibilityView(marker, AccessibilityView.Raw);
            Grid.SetRow(marker, row);
            var text = new TextBlock { Style = style, LineHeight = 20, Text = items[row], TextTrimming = TextTrimming.None };
            if (IsNumbered)
            {
                AutomationProperties.SetName(text, $"{FirstNumber + row}. {items[row]}");
            }

            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            _rows.Children.Add(marker);
            _rows.Children.Add(text);
        }
    }
}
