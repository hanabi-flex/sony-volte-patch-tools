using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Advanced;

/// <summary>진단 포트 개방(<c>V04-01-012</c>).</summary>
public sealed partial class DiagFeature(AdvancedPageViewModel page) : AdvancedFeature(page, AdvancedScreen.S012, "diag", "efs")
{
    private string? _port;
    private bool _isAskingPort;
    private bool _hasCommandFailed;

    /// <summary>Xperia 1 IV·5 IV 전용 명령어를 쓴다. 고급 모드에 머무는 동안 기억한다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastNoteText))]
    public partial bool UseMark4 { get; set; }

    /// <summary>엔진이 돌려준 명령어. 받기 전이나 받지 못했으면 비어 있다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommandErrorText))]
    public partial string CommandText { get; private set; } = string.Empty;

    public override DeviceModes Modes => DeviceModes.Adb;

    public override string ConnectionNeedKey => "adv.efs.need.adb";

    public override IReadOnlyList<string> Tools => [AdvancedTools.Adb, AdvancedTools.Driver];

    public override bool IsReady => CommandText.Length > 0;

    public override string ExtraLabel => Strings.Get("adv.diag.state.label");

    public override string ExtraText => Strings.Get(_port switch
    {
        null => "common.status.checking",
        "open" => "adv.diag.state.open",
        "closed" => "adv.diag.state.closed",
        _ => "adv.diag.state.unknown",
    });

    public string CommandErrorText => _hasCommandFailed ? Strings.Get("adv.diag.command.failed") : string.Empty;

    public string LastNoteText => Strings.Get(UseMark4 ? "adv.diag.note.mark4" : "adv.diag.note.reboot");

    private string Variant => UseMark4 ? "mark4" : "standard";

    internal override void Enter()
    {
        _ = LoadCommandAsync();
        _ = LoadPortAsync();
    }

    internal override void OnDevicesUpdated()
    {
        if (Page.CurrentScreen == Screen)
        {
            _ = LoadPortAsync();
        }
    }

    internal override AdvancedJob CreateJob(DeviceInfo? device) => new Job(device!, UseMark4);

    partial void OnUseMark4Changed(bool value) => _ = LoadCommandAsync();

    private async Task LoadCommandAsync()
    {
        // 앞의 명령어를 그대로 두면 토글과 다른 명령어를 보인 채 실행할 수 있다.
        SetCommand(string.Empty, hasFailed: false);
        var variant = Variant;
        if (await Page.AskAsync(EngineCommand.Query("plan efs open-diag", $"--variant={variant}")) is { } plan && variant == Variant)
        {
            var commands = plan.IsDone ? plan.CommandsOf() : [];
            SetCommand(string.Join('\n', commands), commands.Count == 0);
        }
    }

    private void SetCommand(string text, bool hasFailed)
    {
        _hasCommandFailed = hasFailed;
        CommandText = text;
        OnPropertyChanged(nameof(CommandErrorText));
    }

    private async Task LoadPortAsync()
    {
        if (_isAskingPort)
        {
            return;
        }

        _isAskingPort = true;
        try
        {
            if (await Page.AskAsync(EngineCommand.Query("efs diag-status")) is { } result)
            {
                _port = result.IsDone ? result.DataText("port") ?? "unknown" : "unknown";
                OnPropertyChanged(nameof(ExtraText));
            }
        }
        finally
        {
            _isAskingPort = false;
        }
    }

    private sealed class Job(DeviceInfo device, bool usesMark4) : AdvancedJob(device)
    {
        public override EngineCommand Command => Run(
            "efs open-diag",
            "adv.diag",
            SerialArgument,
            "--wait",
            usesMark4 ? "--variant=mark4" : "--variant=standard",
            "--timeout=180",
            "--wait-root=60",
            "--yes");

        public override void Follow(EngineEvent message)
        {
            switch (message)
            {
                case StepEvent { IsStart: true, NameKey: "common.step.root" } or ActionEvent { Action: "root-consent" }:
                    RunText = new Message("adv.run.root");
                    break;
                case StepEvent { IsStart: true, NameKey: "common.step.diag.open" }:
                    RunText = new Message("adv.diag.run");
                    break;
                case ActionEvent { Action: "usb-mode" }:
                    RunText = new Message("common.efs.diagguide.body");
                    break;
            }
        }

        public override AdvancedOutcome Finish(AdvancedPageViewModel page, EngineResult result) => result.IsDone
            ? new AdvancedOutcome(AdvancedScreen.S009, StatusLineKind.Done, new Message("adv.diag.result.ok"))
            : Fail(page, result);

        public override AdvancedJob Retry(DeviceInfo? device) => new Job(device!, usesMark4);

        protected override Failure? Describe(AdvancedPageViewModel page, EngineResult result) => result.Reason == "diag-not-found"
            ? new Failure("adv.diag.error.port", ["adv.efs.cause.mtp", usesMark4 ? "adv.diag.cause.standard" : "adv.diag.cause.mark4"])
            {
                Link = page.ToolLink(AdvancedTools.Driver),
            }
            : null;
    }
}
