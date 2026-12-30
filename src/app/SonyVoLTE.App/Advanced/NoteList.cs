using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Advanced;

namespace SonyVoLTE.App.Advanced;

/// <summary>결과 화면의 추가 문구와 앱 안 링크. 한 줄에 하나씩 둔다.</summary>
public sealed partial class NoteList : StackPanel
{
    public static readonly DependencyProperty NotesProperty = DependencyProperty.Register(
        nameof(Notes), typeof(IReadOnlyList<AdvancedNote>), typeof(NoteList), new PropertyMetadata(null, (sender, _) => ((NoteList)sender).Show()));

    public static readonly DependencyProperty NormalStyleProperty = DependencyProperty.Register(
        nameof(NormalStyle), typeof(Style), typeof(NoteList), new PropertyMetadata(null));

    public static readonly DependencyProperty CautionStyleProperty = DependencyProperty.Register(
        nameof(CautionStyle), typeof(Style), typeof(NoteList), new PropertyMetadata(null));

    public NoteList()
    {
        Loaded += (_, _) =>
        {
            Strings.PropertyChanged += OnLanguageChanged;
            Show();
        };
        Unloaded += (_, _) => Strings.PropertyChanged -= OnLanguageChanged;
    }

    public IReadOnlyList<AdvancedNote>? Notes
    {
        get => (IReadOnlyList<AdvancedNote>?)GetValue(NotesProperty);
        set => SetValue(NotesProperty, value);
    }

    public Style? NormalStyle
    {
        get => (Style?)GetValue(NormalStyleProperty);
        set => SetValue(NormalStyleProperty, value);
    }

    public Style? CautionStyle
    {
        get => (Style?)GetValue(CautionStyleProperty);
        set => SetValue(CautionStyleProperty, value);
    }

    private static Strings Strings => App.Current.Strings;

    private void OnLanguageChanged(object? sender, EventArgs e) => Show();

    private void Show()
    {
        Children.Clear();
        if (!IsLoaded)
        {
            return;
        }

        foreach (var note in Notes ?? [])
        {
            if (note.Text is { } message)
            {
                Children.Add(CreateText(note, message));
            }

            foreach (var link in note.Links.Where(link => link.Placeholder is null))
            {
                Children.Add(CreateLink(Strings.Get(link.TextKey), link.Command));
            }
        }

        Visibility = Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement CreateText(AdvancedNote note, Message message)
    {
        var style = note.IsCaution ? CautionStyle : NormalStyle;
        var links = note.Links.Where(link => link.Placeholder is not null).ToList();
        if (links.Count == 0)
        {
            return new TextBlock { Style = style, Text = Strings.Format(message) };
        }

        var text = new LinkedText { TextKey = message.Key, TextStyle = style! };
        foreach (var link in links)
        {
            text.Links.Add(new LinkPart { Name = link.Placeholder!, TextKey = link.TextKey, Command = link.Command });
        }

        return text;
    }

    private TextBlock CreateLink(string text, ICommand command)
    {
        var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None };
        link.Inlines.Add(new Run { Text = text });
        link.Click += (_, _) =>
        {
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }
        };
        var line = new TextBlock { Style = NormalStyle };
        line.Inlines.Add(link);
        return line;
    }
}
