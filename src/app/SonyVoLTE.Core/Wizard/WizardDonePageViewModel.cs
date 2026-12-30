using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;

namespace SonyVoLTE.Core.Wizard;

/// <summary>결과 화면의 한 줄. <paramref name="State"/>로 색과 글리프를 정한다.</summary>
public sealed record StepResultRow(string Name, string Value, WizardStepState State)
{
    public string AccessibleName => $"{Name}, {Value}";
}

/// <summary>VoLTE 패치 완료와 단계별 결과(<c>V03-01-002</c>).</summary>
public sealed partial class WizardDonePageViewModel : WizardStepViewModel
{
    private const string DoneScreen = "V03-01-002";

    public WizardDonePageViewModel(WizardContext context)
        : base(0, context)
    {
        ShowsPixelIms = EfsState is WizardStepState.Done or WizardStepState.Partial
            && Session.Results[4].State == WizardStepState.Done
            && Session.LastDevice?.Has(ModelTraits.PixelIms) == true;
        ShowBar();
    }

    public override string ScreenId => ShowsPixelIms ? "V03-01-004" : DoneScreen;

    /// <summary>락으로 지워진 Pixel IMS를 다시 설정해야 한다(<c>V03-01-004</c>). 열 때 정한다.</summary>
    public bool ShowsPixelIms { get; }

    public string Title => Strings.Get(EfsState switch
    {
        WizardStepState.Done => "done.result.title",
        WizardStepState.Partial => "done.result.title.partial",
        _ => "done.result.title.other",
    });

    /// <summary>제목이 이미 결과라고 말하면 비어 있다.</summary>
    public string Subtitle =>
        EfsState is WizardStepState.Done or WizardStepState.Partial ? Strings.Get("done.result.subtitle") : string.Empty;

    public string Body => Strings.Get(EfsState == WizardStepState.Partial ? "done.result.body.partial" : "done.result.body");

    public IReadOnlyList<StepResultRow> Rows =>
        [.. Session.Results.Select((result, index) => new StepResultRow(Name(index + 1), Value(result), result.State))];

    private WizardStepState EfsState => Session.Results[2].State;

    protected override void ShowBar() =>
        Primary = new BottomBarButton(Strings.Get("common.button.exportlog"), ExportLogCommand, IsAccent: true);

    protected override void OnTaskChanged()
    {
        ExportLogCommand.NotifyCanExecuteChanged();
        OpenPixelImsCommand.NotifyCanExecuteChanged();
    }

    private bool CanOpenPixelIms() => !IsLeaving;

    [RelayCommand(CanExecute = nameof(CanOpenPixelIms))]
    private void OpenPixelIms() => Context.Navigator.Open(AppPage.Tools, "V05-01-012");

    private bool CanExportLog() => !IsLeaving && Session.HistoryIds.Count > 0;

    [RelayCommand(CanExecute = nameof(CanExportLog))]
    private void ExportLog() => Context.Navigator.Open(
        AppPage.History,
        new HistoryExportRequest([.. Session.HistoryIds], AppPage.Wizard, new WizardReturnTarget(Number, DoneScreen)));

    private string Name(int step) => Strings.Format(new Message("done.result.row", new Dictionary<string, object>
    {
        ["number"] = step,
        ["step"] = new Message(WizardSession.StepNameKey(step)),
    }));

    private string Value(StepResult result) => result.State switch
    {
        WizardStepState.Done when result.Partition is { } partition => Strings.Format("done.result.detail", "detail", partition),
        WizardStepState.Done when result.Sims.Count > 0 => Strings.Format(
            "done.result.detail", "detail", Join(result.Sims.Where(sim => sim.IsDone), SimName)),
        WizardStepState.Done => Strings.Get("common.status.done"),
        WizardStepState.Partial => Strings.Format(
            "done.result.partial", "detail", Join(result.Sims, sim => $"{SimName(sim)} {SimStatus(sim)}")),
        WizardStepState.Skipped => Strings.Get(result.DetailKey ?? "common.status.skipped"),
        WizardStepState.Failed => Strings.Get("common.status.failed"),
        _ => Strings.Get("done.result.todo"),
    };

    private static string Join(IEnumerable<SimResult> sims, Func<SimResult, string> text) => string.Join(", ", sims.Select(text));

    private string SimName(SimResult sim) =>
        $"SIM {sim.Slot} {Strings.Get("common.carrier." + sim.Carrier.ToLowerInvariant())}";

    /// <summary><c>V03-04-025</c>의 SIM 행과 같은 문구.</summary>
    private string SimStatus(SimResult sim) => sim.Status switch
    {
        "done" => Strings.Get("common.status.done"),
        "failed" => Strings.Get("common.status.failed"),
        "unknown" => Strings.Get("common.status.unknown"),
        _ => Strings.Get("common.status.skipped"),
    };
}
