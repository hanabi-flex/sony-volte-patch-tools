using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Dialogs;

/// <summary>실행 전 확인(<c>V04-01-008</c>과 같은 형식). 열려 있는 동안 대상 기기가 바뀌면 실행하지 못하게 한다.</summary>
public sealed partial class ConfirmRunDialog : ContentDialog
{
    private static readonly DependencyProperty IsTargetChangedProperty = DependencyProperty.Register(
        nameof(IsTargetChanged), typeof(bool), typeof(ConfirmRunDialog), new PropertyMetadata(false));

    public ConfirmRunDialog(ConfirmRequest request)
    {
        Request = request;
        InitializeComponent();
        Scrolling.AllowKeyboard(Scroller);
        RecheckText.Visibility = Show(request.RecheckKey is not null);
        AgreeCheck.Visibility = Show(request.AgreeKey is not null);
        DefaultButton = request.IsPrimaryDefault ? ContentDialogButton.Primary : ContentDialogButton.Close;
        FieldGrid.Visibility = Show(request.Fields.Count > 0);
        FillText();
        ShowPrimary();
        Opened += (_, _) =>
        {
            Strings.PropertyChanged += OnLanguageChanged;
            if (request.Target is { } target)
            {
                target.Changed += OnTargetChanged;
                OnTargetChanged(null, EventArgs.Empty);
            }
        };
        Closed += (_, _) =>
        {
            Strings.PropertyChanged -= OnLanguageChanged;
            if (request.Target is { } target)
            {
                target.Changed -= OnTargetChanged;
            }
        };
    }

    public Strings Strings { get; } = App.Current.Strings;

    public ConfirmRequest Request { get; }

    /// <summary>한 번 바뀌면 되돌아와도 다시 실행하게 하지 않는다. 취소하고 새로 확인해야 한다.</summary>
    public bool IsTargetChanged
    {
        get => (bool)GetValue(IsTargetChangedProperty);
        private set => SetValue(IsTargetChangedProperty, value);
    }

    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private string Recheck(string locale, bool isChanged) =>
        Request.RecheckKey is { } key ? Strings.Get(isChanged ? "adv.confirm.changed" : key) : string.Empty;

    private string Agree(string locale) => Request.AgreeKey is { } key ? Strings.Get(key) : string.Empty;

    private void OnLanguageChanged(object? sender, EventArgs e) => FillText();

    private void OnTargetChanged(object? sender, EventArgs e)
    {
        if (!IsTargetChanged && Request.Target is { IsUnchanged: false })
        {
            IsTargetChanged = true;
            ShowPrimary();
            AutomationProperties.SetLiveSetting(RecheckText, AutomationLiveSetting.Assertive);
            LiveRegion.Announce(RecheckText);
        }
    }

    private void OnAgreeChanged(object sender, RoutedEventArgs e) => ShowPrimary();

    private void ShowPrimary() =>
        IsPrimaryButtonEnabled = !IsTargetChanged && (Request.AgreeKey is null || AgreeCheck.IsChecked == true);

    private void FillText()
    {
        FieldGrid.Children.Clear();
        FieldGrid.RowDefinitions.Clear();
        for (var row = 0; row < Request.Fields.Count; row++)
        {
            var field = Request.Fields[row];
            FieldGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = Text(Strings.Get(field.NameKey), "ConfirmNameStyle");
            name.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetRow(name, row);
            var value = Text(
                field.IsList && field.Value is object[] values ? string.Join('\n', values.Select(Format)) : Format(field.Value),
                field.IsCommand ? "ConfirmCommandStyle" : "BodyTextBlockStyle");
            AutomationProperties.SetLabeledBy(value, name);
            ToolTipService.SetToolTip(value, field.ToolTip);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            FieldGrid.Children.Add(name);
            FieldGrid.Children.Add(value);
        }

        // 알리는 문장은 재확인 줄 위, 주의 문구부터는 재확인 줄 아래에 넘겨받은 순서대로 둔다.
        PlainNotePanel.Children.Clear();
        NotePanel.Children.Clear();
        var panel = PlainNotePanel;
        foreach (var note in Request.Notes)
        {
            panel = note.IsCaution ? NotePanel : panel;
            panel.Children.Add(Note(note));
        }

        PlainNotePanel.Visibility = Show(PlainNotePanel.Children.Count > 0);
        NotePanel.Visibility = Show(NotePanel.Children.Count > 0);
    }

    private string Format(object value) => value switch
    {
        Message message => Strings.Format(message),
        object[] values => string.Join(", ", values.Select(Format)),
        _ => value.ToString() ?? string.Empty,
    };

    private FrameworkElement Note(ConfirmNote note)
    {
        if (!note.IsCaution)
        {
            return Text(Strings.Format(note.Text), "BodyTextBlockStyle");
        }

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new StatusIcon
        {
            Kind = StatusLineKind.Warning,
            Size = 16,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
        });
        var text = Text(Strings.Format(note.Text), "ConfirmCautionStyle");
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    private static TextBlock Text(string text, string style) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources[style],
        LineHeight = 20,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.None,
    };
}
