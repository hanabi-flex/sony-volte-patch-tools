using System.Text.RegularExpressions;
using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Markup;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Controls;

/// <summary>문장 안의 앱 안 링크 하나. 문장의 <c>{Name}</c> 자리에 <see cref="TextKey"/>의 문구로 들어간다.</summary>
public sealed partial class LinkPart : DependencyObject
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
        nameof(Command), typeof(ICommand), typeof(LinkPart), new PropertyMetadata(null));

    public string Name { get; set; } = string.Empty;

    public string TextKey { get; set; } = string.Empty;

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }
}

/// <summary>앱 안 링크를 끼운 문장. 번역마다 링크의 자리가 달라도 된다.</summary>
[ContentProperty(Name = nameof(Links))]
public sealed partial class LinkedText : UserControl
{
    public static readonly DependencyProperty TextKeyProperty = DependencyProperty.Register(
        nameof(TextKey), typeof(string), typeof(LinkedText), new PropertyMetadata(null, OnTextKeyChanged));

    public static readonly DependencyProperty TextStyleProperty = DependencyProperty.Register(
        nameof(TextStyle), typeof(Style), typeof(LinkedText), new PropertyMetadata(null, OnTextStyleChanged));

    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };

    public LinkedText()
    {
        IsTabStop = false;
        TextStyle = (Style)Application.Current.Resources["BodyTextBlockStyle"];
        Content = _text;
        Loaded += (_, _) =>
        {
            Strings.PropertyChanged += OnLanguageChanged;
            Show();
        };
        Unloaded += (_, _) => Strings.PropertyChanged -= OnLanguageChanged;
    }

    /// <summary>문장의 문자열 키.</summary>
    public string? TextKey
    {
        get => (string?)GetValue(TextKeyProperty);
        set => SetValue(TextKeyProperty, value);
    }

    public Style TextStyle
    {
        get => (Style)GetValue(TextStyleProperty);
        set => SetValue(TextStyleProperty, value);
    }

    public IList<LinkPart> Links { get; } = [];

    private static Strings Strings => App.Current.Strings;

    [GeneratedRegex(@"\{([^{}]*)\}")]
    private static partial Regex Placeholder();

    private static void OnTextKeyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((LinkedText)sender).Show();

    private static void OnTextStyleChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((LinkedText)sender)._text.Style = (Style)e.NewValue;

    private void OnLanguageChanged(object? sender, EventArgs e) => Show();

    private void Show()
    {
        if (TextKey is null || !IsLoaded)
        {
            return;
        }

        var text = Strings.Get(TextKey);
        var end = 0;
        _text.Inlines.Clear();
        foreach (var match in Placeholder().EnumerateMatches(text))
        {
            var name = text.Substring(match.Index + 1, match.Length - 2);
            if (Links.FirstOrDefault(link => link.Name == name) is not { } part)
            {
                continue;
            }

            Add(text[end..match.Index]);
            var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None };
            link.Inlines.Add(new Run { Text = Strings.Get(part.TextKey) });
            link.Click += (_, _) =>
            {
                if (part.Command?.CanExecute(null) == true)
                {
                    part.Command.Execute(null);
                }
            };
            _text.Inlines.Add(link);
            end = match.Index + match.Length;
        }

        Add(text[end..]);
    }

    private void Add(string text)
    {
        if (text.Length > 0)
        {
            _text.Inlines.Add(new Run { Text = text });
        }
    }
}
