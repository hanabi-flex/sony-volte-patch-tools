using System.ComponentModel;
using Microsoft.UI.Xaml;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App.Dialogs;

/// <summary>EFS 업로드가 끝나지 않은 기기를 언루팅하기 전에 알린다(<c>V03-05-008</c>).</summary>
public sealed partial class EfsDisconnectWarningDialog : WrappingButtonDialog
{
    private readonly EfsWarning _warning;

    public EfsDisconnectWarningDialog(EfsWarning warning)
    {
        _warning = warning;
        InitializeComponent();
        Opened += (_, _) => Strings.PropertyChanged += OnLanguageChanged;
        Closed += (_, _) => Strings.PropertyChanged -= OnLanguageChanged;
        ShowTexts();
    }

    public Strings Strings { get; } = App.Current.Strings;

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => ShowTexts();

    private void ShowTexts()
    {
        var isDiag = _warning.Reason == EfsWarningReason.DiagSetting;
        Title = Strings.Get(isDiag ? "unroot.efscheck.title.diag" : "unroot.efscheck.title");
        BodyText.Text = Strings.Get(_warning.Reason switch
        {
            EfsWarningReason.DiagSetting => "unroot.efscheck.body.diag",
            EfsWarningReason.Interrupted => "unroot.efscheck.body.interrupted",
            _ => "unroot.efscheck.body",
        });
        GuideText.Text = Strings.Get(isDiag ? "unroot.efscheck.guide.diag" : "unroot.efscheck.guide");

        var model = _warning.Model ?? Strings.Get("common.device.model.unknown");
        List<EfsWarningRow> rows = [Row("unroot.efscheck.device", $"{model} · {_warning.MaskedSerial}")];
        if (isDiag)
        {
            rows.Add(Row("unroot.efscheck.diag", Strings.Get("unroot.efscheck.diag.on"), isWarning: true));
        }
        else
        {
            if (_warning.StartedAt is { } startedAt)
            {
                rows.Add(Row("unroot.efscheck.time", Strings.DateTime(startedAt)));
            }

            var isInterrupted = _warning.Reason == EfsWarningReason.Interrupted;
            rows.Add(Row(
                "unroot.efscheck.result",
                Strings.Get(isInterrupted ? "common.status.interrupted" : "unroot.efscheck.disconnected"),
                isWarning: true));
        }

        RowList.ItemsSource = rows;
    }

    private EfsWarningRow Row(string nameKey, string value, bool isWarning = false) => new(Strings.Get(nameKey), value, isWarning);
}

public sealed record EfsWarningRow(string Name, string Value, bool IsWarning)
{
    public string AccessibleName => $"{Name}, {Value}";

    public Visibility ValueVisibility => IsWarning ? Visibility.Collapsed : Visibility.Visible;

    public Visibility WarningVisibility => IsWarning ? Visibility.Visible : Visibility.Collapsed;
}
