using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;

namespace SonyVoLTE.Core.Wizard;

/// <summary>EFS 패치의 화면. 이름 뒤의 숫자는 <c>V03-04</c>의 화면 번호다.</summary>
public enum EfsScreen
{
    S012,
    S013,
    S014,
    S015,
    S016,
    S017,
    S018,
    S019,
    S020,
    S021,
    S022,
    S023,
    S024,
    S025,
    S026,
    S027,
    S028,
    S029,
}

/// <summary>3단계 EFS 패치(V03-04).</summary>
public sealed partial class EfsStepPageViewModel : WizardStepViewModel
{
    private const string TaskName = "efs";

    private const string BackupStepKey = "common.step.efs.backup";
    private const string DiagOpenStepKey = "common.step.diag.open";
    private const string UploadStepKey = "common.step.efs.upload";
    private const string DiagCloseStepKey = "common.step.diag.close";
    private const string RebootStepKey = "common.step.reboot.system";
    private const string WaitStepKey = "common.step.wait";

    private const string BackupKey = "common.efs.backup.running";
    private const string DiagKey = "efs.diag.body";
    private const string DiagGuideKey = "common.efs.diagguide.body";
    private const string DiagFailedKey = "efs.upload.diagfailed.body";
    private const string DiagOpenFailedKey = "common.efs.diagopen.body";
    private const string UploadKey = "efs.upload.running.body";
    private const string UploadedKey = "efs.upload.done.body";
    private const string UploadFailedKey = "efs.upload.failed.body";
    private const string UploadStoppedKey = "efs.upload.stopped.body";
    private const string PartialKey = "efs.upload.partial.body";
    private const string PartialNextKey = "efs.upload.partial.next";
    private const string ApplyingKey = "efs.volte.applying.body";
    private const string RebootingKey = "efs.volte.rebooting.body";
    private const string VolteFailedKey = "efs.volte.failed.body";
    private const string VolteStoppedKey = "efs.volte.stopped.body";
    private const string DeviceChangedKey = "common.device.changed.body";

    private static readonly string[] CheckIds = ["Data", "Ims", "CallOut", "CallIn", "Sms", "Mms"];

    // 업로드 화면들이 쓰는 문구. 일부 적용에서 이어 붙는 줄까지 넣어야 로그 상자가 움직이지 않는다.
    private static readonly string[] UploadFailureKeys =
    [
        "common.efs.backup.failed.body", "common.efs.diagmultiple.body", "efs.upload.rootfailed.body",
        "common.run.timeout.body", "common.run.devicelost.body", "common.run.locked.body", "common.run.history.body",
        "common.run.toolmissing.body", "common.run.savefailed.body", "common.run.engine.body", UploadStoppedKey,
    ];

    private static readonly string[] VolteKeys =
    [
        ApplyingKey, RebootingKey, VolteFailedKey, "efs.volte.rootfailed.body", VolteStoppedKey,
        "common.run.timeout.body", "common.run.devicelost.body", "common.run.locked.body", "common.run.history.body",
        "common.run.toolmissing.body", "common.run.savefailed.body", "common.run.engine.body",
    ];

    // 카드는 메인과 함께 쓰므로 떠날 때 되돌린다.
    private readonly Func<HistoryArguments> _homeUpdateHistory;

    private PatchTag? _pinned;
    private int _verification;
    private bool _isRootOk;

    // 결과 화면의 문구. 021에서 022로 갔다가 돌아와도 처음 실패한 이유를 보인다.
    private string? _uploadFailureKey;
    private string _volteFailureKey = VolteFailedKey;
    private bool _hasFinishedSim;
    private bool _hasLeftBackup;
    private bool _needsRestart;

    // 재확인이나 조회를 취소하고 옮겨 가는 중이다. 그사이 누른 버튼은 무시한다.
    private bool _isMoving;
    private string? _backupPath;

    // 끝 화면 전에 떠날 때 작업 기록에 남길 상태 문장.
    private Message? _lastMessage;

    // VoLTE 설정의 로그를 보이는 동안 보관하는 업로드 로그.
    private List<LogLine>? _uploadLog;

    private ReconnectState _reconnect;
    private string _redetectStatus = "skipped";

    public EfsStepPageViewModel(WizardContext context)
        : base(3, context)
    {
        Connection = new DeviceConnection(
            context, TaskName, DeviceModes.Adb, (command, cancellation, received) => RunCommandAsync(command, cancellation, received: received));
        SetRunMessage(new Message(DiagKey));
        PixelIms = new PixelImsPanelViewModel(this, context)
        {
            FindSerial = () => Task.FromResult(Session.TargetSerial),

            // 단계의 작업 기록은 이미 닫았으므로 실행 한 번마다 따로 남긴다.
            History = () => new HistoryArguments("efs.pixelims", "wizard", "new", Session.GroupId),
            CloseHistory = Session.CloseHistoryAsync,
            OtherDeviceKey = DeviceChangedKey,
        };
        Sim1 = new SimSlotViewModel(1, () => HasTrait(ModelTraits.SoftbankModem));
        Sim2 = new SimSlotViewModel(2, () => HasTrait(ModelTraits.SoftbankModem));
        Sim1.PropertyChanged += OnSelectionChanged;
        Sim2.PropertyChanged += OnSelectionChanged;
        Profile.PropertyChanged += OnProfileChanged;
        _homeUpdateHistory = Profile.UpdateHistory;
        Profile.UpdateHistory = () => new HistoryArguments("patches.update", "wizard", Group: Session.GroupId);
        ShowIntro();
    }

    private enum ReconnectState
    {
        Waiting,
        Detached,
        OtherDevice,
    }

    /// <summary><c>run volte</c>가 끝난 뒤 할 일.</summary>
    private enum VolteEnd
    {
        /// <summary>갈 화면을 열었거나 시작한 화면에 머문다.</summary>
        Shown,

        /// <summary>대상 기기가 없거나 다른 기기만 보인다. 원래 기기를 기다린다.</summary>
        Reconnect,

        /// <summary>다른 모드로 바뀌었다. 연결 확인부터 다시 한다.</summary>
        Connect,
    }

    [ObservableProperty]
    public partial EfsScreen CurrentScreen { get; private set; }

    /// <summary>파일 검증의 제한 시간. 로컬 파일만 읽으므로 넘으면 엔진이 멈춘 것이다.</summary>
    public TimeSpan VerifyLimit { get; init; } = TimeSpan.FromSeconds(30);

    public override string ScreenId => "V03-04-" + CurrentScreen.ToString()[1..];

    public string Title => Strings.Get(WizardSession.StepNameKey(Number));

    public string Subtitle => Strings.Get(CurrentScreen switch
    {
        EfsScreen.S012 => "common.wizard.sub.intro",
        EfsScreen.S013 => "efs.substep.2",
        EfsScreen.S014 or EfsScreen.S026 or EfsScreen.S015 or EfsScreen.S016 or EfsScreen.S017 => "efs.substep.3",
        EfsScreen.S022 or EfsScreen.S023 or EfsScreen.S024 => "efs.substep.5",
        EfsScreen.S025 => "efs.substep.6",
        EfsScreen.S029 => "efs.substep.pixelims",
        EfsScreen.S027 => UsesPixelIms ? "efs.substep.8" : "efs.substep.7",
        _ => "efs.substep.4",
    });

    public override StopKind? StopKind => CurrentScreen switch
    {
        EfsScreen.S018 or EfsScreen.S019 when IsClosingDiag => null,
        EfsScreen.S018 or EfsScreen.S019 or EfsScreen.S022 or EfsScreen.S023 => Controls.StopKind.Task,
        EfsScreen.S029 when PixelIms.IsRunning => Controls.StopKind.Task,
        _ => null,
    };

    public override string? StatusText => IsStopping
        ? base.StatusText
        : CurrentScreen switch
        {
            EfsScreen.S012 when !Profile.HasValidCache && !Profile.IsReadingStatus => Strings.Get("efs.intro.needprofile"),
            EfsScreen.S013 when !HasSelection => Strings.Get("efs.carrier.hint"),
            EfsScreen.S014 when VerifyState == VerifyState.Unknown => Strings.Get("efs.confirm.verify.unknownhint"),
            EfsScreen.S014 when IsVerifyFailed => Strings.Get("efs.confirm.verify.failedhint"),
            _ => null,
        };

    public ProfileCardViewModel Profile => Context.Profile;

    public SimSlotViewModel Sim1 { get; }

    public SimSlotViewModel Sim2 { get; }

    [ObservableProperty]
    public partial bool UseGlobalBandset { get; set; }

    /// <summary>고른 프로필에 글로벌 밴드셋이 모두 들어 있으면 켤 필요가 없다.</summary>
    public bool CanUseBandset => !HasSelection || Selected.Any(sim => !Profile.BandsetSame.Contains((sim.Code!, sim.Slot)));

    public string BandsetDescription => Strings.Get(CanUseBandset ? "common.efs.bandset.desc" : "common.efs.bandset.same");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackupText))]
    public partial bool UseBackup { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VerifyText), nameof(VerifyKind), nameof(IsVerifyFailed), nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(RetryCommand))]
    public partial VerifyState VerifyState { get; private set; }

    public string ProfileText => _pinned is null ? string.Empty : ProfileValue("efs.confirm.profile.value", _pinned);

    public string Sim1Text => SimText(Sim1);

    public string Sim2Text => SimText(Sim2);

    public string BandsetText => Strings.Get(UseGlobalBandset ? "efs.confirm.use" : "efs.confirm.notuse");

    public string FixedText
    {
        get
        {
            var names = Selected.Where(sim => sim.IsFixed).Select(sim => Strings.Get($"common.efs.sim{sim.Slot}")).ToList();
            return names.Count == 0
                ? Strings.Get("efs.confirm.notuse")
                : Strings.Format("efs.confirm.fixed.value", "name", string.Join(", ", names));
        }
    }

    /// <summary>연결한 기기의 기종에 맞춰 고정 패치를 바꾸고 <c>V03-04-014</c>로 돌아왔다.</summary>
    public bool FixedAdjusted { get; private set; }

    public string BackupText => Strings.Get(UseBackup ? "efs.confirm.backup.on" : "efs.confirm.backup.off");

    public string VerifyText => Strings.Get(VerifyKey);

    public StatusLineKind VerifyKind => VerifyState switch
    {
        VerifyState.Checking => StatusLineKind.Running,
        VerifyState.Ok => StatusLineKind.Done,
        _ => StatusLineKind.Failed,
    };

    public bool IsVerifyFailed => VerifyState is VerifyState.Mismatch or VerifyState.Missing or VerifyState.Unknown;

    public DeviceConnection Connection { get; }

    public StatusCardKind RootKind => CurrentScreen switch
    {
        EfsScreen.S016 => StatusCardKind.Done,
        EfsScreen.S017 => StatusCardKind.Failed,
        _ => StatusCardKind.Running,
    };

    public string RootTitle => Strings.Get($"efs.root.{RootName}.title");

    public string RootBody => Strings.Get($"efs.root.{RootName}.body");

    public StatusLink? RootLink =>
        CurrentScreen == EfsScreen.S017 ? new StatusLink("common.link.magiskroot", "urls.magiskRootGuide") : null;

    public StatusLineKind RunStatusKind => CurrentScreen switch
    {
        EfsScreen.S020 => StatusLineKind.Done,
        EfsScreen.S021 when IsPartialUpload || _uploadFailureKey == UploadStoppedKey => StatusLineKind.Warning,
        EfsScreen.S024 when _volteFailureKey == VolteStoppedKey => StatusLineKind.Warning,
        EfsScreen.S021 or EfsScreen.S024 => StatusLineKind.Failed,
        _ => StatusLineKind.Running,
    };

    public override string RunText => CurrentScreen switch
    {
        EfsScreen.S028 => $"{base.RunText}\n{Strings.Get("efs.backup.next")}",
        EfsScreen.S020 when HasBackup => $"{base.RunText}\n{Strings.Get("common.efs.backup.keep")}",
        EfsScreen.S021 when IsPartialUpload => $"{base.RunText}\n{Strings.Get(PartialNextKey)}",
        _ => base.RunText,
    };

    /// <summary>같은 하위 단계의 실행 화면들이 쓰는 문구. 화면이 바뀌어도 로그 상자가 움직이지 않게 높이를 잡는다.</summary>
    public IReadOnlyList<string> RunTexts
    {
        get
        {
            if (CurrentScreen is EfsScreen.S022 or EfsScreen.S023 or EfsScreen.S024)
            {
                return [.. VolteKeys.Select(Strings.Get)];
            }

            var next = Strings.Get(PartialNextKey);
            return
            [
                Strings.Get(DiagKey),
                Strings.Get(DiagGuideKey),
                Strings.Get(UploadFailedKey),

                // 이어 붙는 줄까지 넣으면 다른 화면의 로그 상자도 내려가므로, 일부 적용일 때만 내려가게 둔다.
                Strings.Get(DiagFailedKey),
                Strings.Get(DiagOpenFailedKey),
                $"{Strings.Get(UploadedKey)}\n{Strings.Get("common.efs.backup.keep")} {Strings.Get("common.efs.backup.open")}",
                $"{Strings.Format(PartialMessage(1, 2))}\n{next}",
                .. UploadFailureKeys.Select(key => $"{Strings.Get(key)}\n{next}"),
            ];
        }
    }

    /// <summary>모뎀 데이터를 백업했거나 앞서 만든 백업을 다시 썼다.</summary>
    public bool HasBackup => _backupPath is not null;

    public string? BackupLinkText =>
        CurrentScreen == EfsScreen.S020 && HasBackup ? Strings.Get("common.efs.backup.open") : null;

    public ObservableCollection<SimUploadRowViewModel> UploadRows { get; } = [];

    public bool ShowsUploadRows => CurrentScreen is EfsScreen.S019 or EfsScreen.S020 or EfsScreen.S021;

    /// <summary>마친 SIM과 마치지 못한 SIM이 함께 있다.</summary>
    public bool IsPartialUpload => UploadRows.Any(row => row.IsDone) && UploadRows.Any(row => row.IsSelected && !row.IsDone);

    /// <summary>진단 포트 설정을 되돌리는 중이다. 이때는 멈출 수 없다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StopKind))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    public partial bool IsClosingDiag { get; private set; }

    public IReadOnlyList<ReconnectStep> ReconnectSteps =>
    [
        .. Enumerable.Range(1, 3).Select(number =>
        {
            var text = Strings.Get($"efs.volte.reconnect.step{number}");
            var isDone = number == 1 && _reconnect != ReconnectState.Waiting;
            return new ReconnectStep(
                number, text, $"{number}. {text}{(isDone ? " " + Strings.Get("common.status.done") : string.Empty)}", isDone, number == 3);
        }),
    ];

    public StatusCardKind ReconnectKind =>
        _reconnect == ReconnectState.OtherDevice ? StatusCardKind.Warning : StatusCardKind.Running;

    public string ReconnectBody => Strings.Get(_reconnect switch
    {
        ReconnectState.Detached => "efs.volte.reconnect.detached",
        ReconnectState.OtherDevice => "efs.volte.reconnect.otherdevice",
        _ => "efs.volte.reconnect.wait",
    });

    public string ResultText
    {
        get
        {
            var text = Strings.Get(ResultKey);
            return RunAppendedText is { } appended ? $"{text}\n{appended}" : text;
        }
    }

    public IReadOnlyList<EfsResultRow> ResultRows =>
    [
        new(
            Strings.Get("efs.result.profile"),
            _pinned is null ? string.Empty : ProfileValue("efs.result.profile.value", _pinned),
            StatusLineKind.Done),
        .. UploadRows.Select(SimResultRow),
        new(Strings.Get("efs.result.volte"), Strings.Get("common.status.done"), StatusLineKind.Done),
        _redetectStatus switch
        {
            "done" => new(Strings.Get("efs.result.redetect"), Strings.Get("common.status.done"), StatusLineKind.Done),
            "skipped" => new(Strings.Get("efs.result.redetect"), Strings.Get("common.status.skipped"), null),
            _ => new(Strings.Get("efs.result.redetect"), Strings.Get("common.status.failed"), StatusLineKind.Warning),
        },
        new(Strings.Get("efs.result.call"), Strings.Get("common.status.usercheck"), StatusLineKind.Warning),
    ];

    /// <summary>VoLTE 설정을 적용하기 전에도 진단 포트 설정을 되돌리지 못했다.</summary>
    public bool HasDiagResetFailed { get; private set; }

    /// <summary>재부팅한 기기가 다시 연결되지 않았다. 중지해 기다리지 않은 것은 아니다.</summary>
    public bool HasRedetectFailed => _redetectStatus is not ("done" or "skipped");

    /// <summary>U+에서 통화가 되지 않으면 로밍을 켰다가 꺼야 하는 기종에 U+를 패치했다.</summary>
    public bool ShowsRoamingNote => HasTrait(ModelTraits.RoamingToggle) && UploadRows.Any(row => row.IsDone && row.Carrier == "LGU");

    public string ResultGuideText => Strings.Get(UsesPixelIms ? "efs.result.guide.pixelims" : "efs.result.guide");

    /// <summary>VoLTE를 Pixel IMS 앱에서 켜는 기종의 설정(<c>V03-04-029</c>).</summary>
    public PixelImsPanelViewModel PixelIms { get; }

    public IReadOnlyList<EfsCheckItem> CheckItems =>
        [.. CheckIds.Select((id, index) => new EfsCheckItem(Strings, Session.EfsCheckedItems, id, index + 1, CheckIds.Length))];

    protected override bool IsRunFinished =>
        CurrentScreen is EfsScreen.S020 or EfsScreen.S021 or EfsScreen.S024 or EfsScreen.S025;

    // 업로드를 시작한 뒤에는 어느 화면에서 떠나도 같고, 그 전에는 실패 화면에서 떠날 때만 실패다('떠나는 화면별 결과').
    protected override string LeaveOutcome => HasWritten
        ? (_hasFinishedSim ? "partial" : "failed")
        : !_hasLeftBackup && IsFailureScreen ? "failed" : "cancelled";

    protected override Message? LeaveMessage => LeaveOutcome == "cancelled" ? null : _lastMessage;

    private IEnumerable<SimSlotViewModel> Selected => new[] { Sim1, Sim2 }.Where(sim => sim.IsSelected);

    private bool HasSelection => Sim1.IsSelected || Sim2.IsSelected;

    private bool UsesPixelIms => HasTrait(ModelTraits.PixelIms);

    /// <summary>소프트뱅크 모뎀을 준비했는지 이 기기에서 아직 묻지 않았다.</summary>
    private bool NeedsModemCheck =>
        HasTrait(ModelTraits.SoftbankModem) && !Session.ModemCheckedSerials.Contains(Session.LastDevice!.Serial);

    private bool HasAllDone => UploadRows.Any(row => row.IsDone) && !IsPartialUpload;

    private bool IsFailureScreen => CurrentScreen switch
    {
        EfsScreen.S014 => IsVerifyFailed,
        EfsScreen.S017 => true,
        EfsScreen.S026 => Connection.State == DeviceConnectState.Failed,
        EfsScreen.S021 => _uploadFailureKey != UploadStoppedKey,
        _ => false,
    };

    private string RootName => CurrentScreen switch
    {
        EfsScreen.S016 => "ok",
        EfsScreen.S017 => "failed",
        _ => "checking",
    };

    private string VerifyKey => VerifyState switch
    {
        VerifyState.Ok => "efs.confirm.verify.ok",
        VerifyState.Mismatch => "efs.confirm.verify.failed",
        VerifyState.Missing => "efs.confirm.verify.missing",
        VerifyState.Unknown => "efs.confirm.verify.unknown",
        _ => "common.status.checking",
    };

    private string ResultKey => IsPartialUpload ? "efs.result.partial.body" : "efs.result.body";

    public override void Resume() => ShowConfirm();

    public override Task CancelRunningAsync() =>
        CurrentScreen == EfsScreen.S012 ? Task.WhenAll(base.CancelRunningAsync(), Profile.CancelAsync()) : base.CancelRunningAsync();

    public override Task LeaveAsync()
    {
        Profile.PropertyChanged -= OnProfileChanged;
        Profile.UpdateHistory = _homeUpdateHistory;
        return base.LeaveAsync();
    }

    protected override void ShowBar()
    {
        var prev = new BottomBarButton(Strings.Get("common.button.prev"), PrevCommand);
        var next = new BottomBarButton(Strings.Get("common.button.next"), NextCommand, IsAccent: true);
        var retry = new BottomBarButton(Strings.Get("common.button.retry"), RetryCommand, IsAccent: true);
        var stop = new BottomBarButton(Strings.Get("common.button.stop"), StopCommand);
        (Secondary, Primary) = CurrentScreen switch
        {
            EfsScreen.S012 => (new BottomBarButton(Strings.Get("common.button.skip"), SkipCommand), next),
            EfsScreen.S026 => (prev, Connection.State switch
            {
                DeviceConnectState.Failed => retry,
                DeviceConnectState.OtherMode =>
                    new BottomBarButton(Strings.Get("common.device.reboot"), RebootToAndroidCommand, IsAccent: true),
                _ => new BottomBarButton(Strings.Get("common.device.cancel"), CancelCheckCommand),
            }),
            EfsScreen.S015 => (prev, new BottomBarButton(Strings.Get("efs.root.cancel"), CancelCheckCommand)),
            EfsScreen.S017 or EfsScreen.S021 or EfsScreen.S024 => (prev, retry),
            EfsScreen.S014 when VerifyState == VerifyState.Unknown => (prev, retry),
            EfsScreen.S028 => (null, new BottomBarButton(Strings.Get("efs.backup.cancel"), CancelBackupCommand)),
            EfsScreen.S018 or EfsScreen.S019 or EfsScreen.S022 or EfsScreen.S023 => (null, stop),
            EfsScreen.S020 => (new BottomBarButton(Strings.Get("efs.upload.done.reupload"), ReuploadCommand), next),
            EfsScreen.S025 => (null, next),
            EfsScreen.S027 => (prev, new BottomBarButton(Strings.Get("common.button.nextstep"), NextCommand, IsAccent: true)),
            _ => ((BottomBarButton?)prev, next),
        };
        Tertiary = CurrentScreen == EfsScreen.S021 && (IsPartialUpload || HasAllDone) ? next with { IsAccent = false } : null;
    }

    protected override void OnTaskChanged()
    {
        NotifyCommands();
        OnPropertyChanged(nameof(RunStatusKind));
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            foreach (var row in UploadRows)
            {
                row.Refresh();
            }

            PixelIms.Refresh();
        }
    }

    private bool HasTrait(ModelTraits trait) => Session.LastDevice?.Has(trait) == true;

    private static int? NumberOf(StepEvent step, string name) =>
        step.Args.TryGetValue(name, out var value) && int.TryParse(value.ToString(), out var number) ? number : null;

    private static Message PartialMessage(int doneSlot, int leftSlot) => new(
        PartialKey, new Dictionary<string, object> { ["doneSlot"] = doneSlot, ["leftSlot"] = leftSlot });

    private static string? BackupPathOf(EngineResult result) =>
        result.DataValue("backup") is { ValueKind: JsonValueKind.Object } backup && backup.Text("state") is "saved" or "reused"
            ? backup.Text("path")
            : null;

    private string SimText(SimSlotViewModel sim) => sim.Code is not { } code
        ? Strings.Get("common.carrier.none")
        : Strings.Format("efs.confirm.sim.value", new Dictionary<string, object>
        {
            ["carrier"] = Strings.Get(SimCarriers.NameKeyOf(code)),
            ["path"] = $"{code}/sim{sim.Slot}/",
        });

    private string ProfileValue(string key, PatchTag tag) => Strings.Format(key, new Dictionary<string, object>
    {
        ["version"] = tag.Version,
        ["channel"] = Strings.Get(tag.Channel == PatchChannel.Lab ? "common.profile.channel.lab" : "common.profile.channel.stable"),
        ["commit"] = tag.ShortCommit,
    });

    private EfsResultRow SimResultRow(SimUploadRowViewModel row)
    {
        if (!row.IsSelected)
        {
            return new(Strings.Format("efs.result.sim.none", "slot", $"{row.Slot}"), Strings.Get("common.carrier.none"), null);
        }

        var name = Strings.Format("efs.result.sim", new Dictionary<string, object>
        {
            ["slot"] = row.Slot,
            ["carrier"] = Strings.Get(SimCarriers.NameKeyOf(row.Carrier)),
        });
        return row.State switch
        {
            SimUploadState.Done => new(name, Strings.Get("common.status.done"), StatusLineKind.Done),
            SimUploadState.Error => new(name, Strings.Get("common.status.failed"), StatusLineKind.Failed),
            SimUploadState.Waiting => new(name, Strings.Get("common.status.skipped"), null),
            _ => new(name, row.StateText, StatusLineKind.Warning),
        };
    }

    partial void OnUseGlobalBandsetChanged(bool value) => OnPropertyChanged(nameof(BandsetText));

    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        FitBandset();
        OnPropertyChanged(nameof(StatusText));
        NextCommand.NotifyCanExecuteChanged();
    }

    private void OnProfileChanged(object? sender, PropertyChangedEventArgs e)
    {
        FitBandset();
        if (CurrentScreen == EfsScreen.S012)
        {
            RunningKind = Profile.RunningKind;
            OnPropertyChanged(nameof(StatusText));
            NextCommand.NotifyCanExecuteChanged();
        }
    }

    private void FitBandset()
    {
        if (!CanUseBandset)
        {
            UseGlobalBandset = false;
        }

        OnPropertyChanged(nameof(CanUseBandset));
        OnPropertyChanged(nameof(BandsetDescription));
    }

    private void Show(EfsScreen screen, Message? runMessage = null)
    {
        if (CurrentScreen == EfsScreen.S012 && screen != EfsScreen.S012)
        {
            RunningKind = IsBusy ? RunningKind : EngineTaskKind.None;
        }

        _hasLeftBackup = false;
        IsClosingDiag = false;
        FixedAdjusted &= screen is not (EfsScreen.S013 or EfsScreen.S026);
        var isSame = CurrentScreen == screen;
        CurrentScreen = screen;
        if (runMessage is not null)
        {
            SetRunMessage(runMessage);
        }

        if (IsFailureScreen || IsRunFinished)
        {
            _lastMessage = screen switch
            {
                EfsScreen.S014 => new Message(VerifyKey),
                EfsScreen.S017 => new Message("efs.root.failed.title"),
                EfsScreen.S026 => Connection.Title,
                _ => runMessage ?? _lastMessage,
            };
        }

        ShowBar();
        OnPropertyChanged(string.Empty);
        NotifyCommands();
        if (isSame)
        {
            // 같은 화면에서 다시 실패해도 페이지가 포커스를 새 상태로 옮기게 한다.
            OnPropertyChanged(nameof(CurrentScreen));
        }
    }

    private void NotifyCommands()
    {
        SkipCommand.NotifyCanExecuteChanged();
        PrevCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        ReuploadCommand.NotifyCanExecuteChanged();
        CancelCheckCommand.NotifyCanExecuteChanged();
        CancelBackupCommand.NotifyCanExecuteChanged();
        RebootToAndroidCommand.NotifyCanExecuteChanged();
        OpenBackupFolderCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        PixelIms.NotifyCommands();
    }

    private void ShowIntro()
    {
        Show(EfsScreen.S012);
        _ = Profile.EnterAsync();
        RunningKind = Profile.RunningKind;
    }

    /// <summary>적용 내용을 보이고 선택한 파일을 다시 확인한다.</summary>
    private void ShowConfirm()
    {
        ClearUploadRows();
        _pinned = Profile.Current ?? _pinned;
        VerifyState = VerifyState.Checking;
        Show(EfsScreen.S014);
        var verification = ++_verification;
        _ = RunInBackgroundAsync(async cancellation =>
        {
            var state = await VerifyAsync(cancellation);
            if (verification == _verification && !cancellation.IsCancellationRequested)
            {
                ShowVerified(state);
            }
        });
    }

    private void ShowVerified(VerifyState state)
    {
        AnnounceAutoSwitch();
        VerifyState = state;
        if (IsVerifyFailed)
        {
            _lastMessage = new Message(VerifyKey);
        }

        ShowBar();
    }

    private async Task<VerifyState> VerifyAsync(CancellationToken cancellation)
    {
        if (_pinned is not { } profile)
        {
            return VerifyState.Missing;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(VerifyLimit);
        foreach (var sim in Selected.ToList())
        {
            var result = await Context.Engine.QueryAsync(
                EngineCommand.Query("patches verify", $"--carrier={sim.Code}", $"--sim={sim.Slot}", $"--commit={profile.Commit}"),
                limit.Token);
            if (!result.IsDone)
            {
                return (result.DataText("state"), result.Reason) switch
                {
                    ("missing", _) or (_, "cache-missing") => VerifyState.Missing,
                    ("mismatch", _) or (_, "integrity") => VerifyState.Mismatch,
                    _ => VerifyState.Unknown,
                };
            }
        }

        return VerifyState.Ok;
    }

    private bool CanSkip() => !IsLeaving && CurrentScreen == EfsScreen.S012;

    [RelayCommand(CanExecute = nameof(CanSkip))]
    private async Task SkipAsync()
    {
        const int Next = 4;
        if (!await Context.Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Step, WizardSession.StepNameKey(Next)))
        {
            return;
        }

        IsLeaving = true;
        await CancelRunningAsync();

        SkipStep();
        await Host.OpenStepAsync(Next);
    }

    private bool CanGoBack() =>
        !IsLeaving
        && RunningKind != EngineTaskKind.Write
        && CurrentScreen is EfsScreen.S013 or EfsScreen.S014 or EfsScreen.S015 or EfsScreen.S016 or EfsScreen.S017
            or EfsScreen.S021 or EfsScreen.S024 or EfsScreen.S026 or EfsScreen.S027 or EfsScreen.S029;

    // 022부터 이어지는 실행이 '이전' 안에서 돌아가므로, 그 뒤에 나오는 화면의 '이전'을 막지 않게 겹쳐 실행한다.
    [RelayCommand(CanExecute = nameof(CanGoBack), AllowConcurrentExecutions = true)]
    private async Task PrevAsync()
    {
        switch (CurrentScreen)
        {
            case EfsScreen.S013:
                ShowIntro();
                break;
            case EfsScreen.S027 when UsesPixelIms:
                ShowPixelIms();
                break;
            case EfsScreen.S027:
                Show(EfsScreen.S025);
                break;
            case EfsScreen.S029:
                PixelIms.CancelQuery();
                Show(EfsScreen.S025);
                break;
            case var from:
                if (await Context.Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Previous))
                {
                    await CancelAndMoveAsync(() => GoBackAsync(from));
                }

                break;
        }
    }

    private Task GoBackAsync(EfsScreen from)
    {
        switch (from)
        {
            case EfsScreen.S014:
                if (CurrentScreen == from)
                {
                    Show(EfsScreen.S013);
                }

                break;
            case EfsScreen.S024:
                return CurrentScreen == from ? ReconnectAsync() : Task.CompletedTask;
            default:
                if (CurrentScreen != EfsScreen.S014)
                {
                    ShowConfirm();
                }

                break;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 실행 중인 조회나 재확인을 취소하고 옮겨 간다. 먼저 누른 이동만 실행하고, 그사이 기록이 시작됐거나 단계를 떠나면 옮기지 않는다.
    /// </summary>
    private async Task CancelAndMoveAsync(Func<Task> move)
    {
        if (_isMoving)
        {
            return;
        }

        _isMoving = true;
        try
        {
            await CancelRunningAsync();
        }
        finally
        {
            _isMoving = false;
            NotifyCommands();
        }

        if (RunningKind != EngineTaskKind.Write && !IsLeaving)
        {
            await move();
        }
    }

    private bool CanGoNext() => !IsLeaving && CurrentScreen switch
    {
        EfsScreen.S012 => Profile.HasValidCache && !Profile.IsUpdating,
        EfsScreen.S013 => HasSelection,
        EfsScreen.S014 => VerifyState == VerifyState.Ok,
        EfsScreen.S016 => !IsBusy,
        EfsScreen.S021 => IsPartialUpload || HasAllDone,
        EfsScreen.S020 or EfsScreen.S025 or EfsScreen.S027 => true,
        EfsScreen.S029 => RunningKind != EngineTaskKind.Write,
        _ => false,
    };

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        switch (CurrentScreen)
        {
            case EfsScreen.S012:
                // 버전 조회는 다음 화면에 필요하지 않으므로 묻지 않고 그만둔다.
                await Profile.CancelAsync();
                if (Profile.HasValidCache)
                {
                    Show(EfsScreen.S013);
                }

                break;
            case EfsScreen.S013:
                ShowConfirm();
                break;
            case EfsScreen.S014:
                await StartConnectAsync();
                break;
            case EfsScreen.S016:
                await UploadAsync([.. Selected]);
                break;
            case EfsScreen.S020 or EfsScreen.S021:
                await CancelAndMoveAsync(ReconnectAsync);
                break;
            case EfsScreen.S025 when UsesPixelIms:
                ShowPixelIms();
                break;
            case EfsScreen.S029:
                PixelIms.CancelQuery();
                Show(EfsScreen.S027);
                break;
            case EfsScreen.S025:
                Show(EfsScreen.S027);
                break;
            case EfsScreen.S027:
                await Host.OpenStepAsync(Number + 1);
                break;
        }
    }

    private bool CanCancelCheck() =>
        !IsLeaving && !IsStopping && CurrentScreen is EfsScreen.S026 or EfsScreen.S015 && RunningKind == EngineTaskKind.Read;

    [RelayCommand(CanExecute = nameof(CanCancelCheck))]
    private Task CancelCheckAsync() => CancelRunningAsync();

    private bool CanCancelBackup() => !IsLeaving && CurrentScreen == EfsScreen.S028 && !IsStopping;

    [RelayCommand(CanExecute = nameof(CanCancelBackup))]
    private Task CancelBackupAsync() => StopAsync();

    private bool CanStop() =>
        !IsLeaving && !IsStopping && !IsClosingDiag
        && CurrentScreen is EfsScreen.S018 or EfsScreen.S019 or EfsScreen.S022 or EfsScreen.S023;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Stop() => StopAsync();

    private bool CanRebootToAndroid() =>
        !IsLeaving && CurrentScreen == EfsScreen.S026 && Connection.State == DeviceConnectState.OtherMode && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRebootToAndroid))]
    private Task RebootToAndroidAsync() => ConnectAsync(Connection.RebootAndFindAsync);

    private bool CanRetry() => !IsLeaving && !IsBusy && !_isMoving && CurrentScreen switch
    {
        EfsScreen.S014 => VerifyState == VerifyState.Unknown,
        EfsScreen.S026 => Connection.State == DeviceConnectState.Failed,
        EfsScreen.S017 or EfsScreen.S021 or EfsScreen.S024 => true,
        _ => false,
    };

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync()
    {
        if (CurrentScreen == EfsScreen.S014)
        {
            ShowConfirm();
            return Task.CompletedTask;
        }

        return CurrentScreen switch
        {
            EfsScreen.S021 => UploadAsync(UnfinishedSims()),
            EfsScreen.S024 => RetryVolteAsync(),
            _ => ConnectAsync(Connection.FindAsync),
        };
    }

    private bool CanReupload() => !IsLeaving && !IsBusy && !_isMoving && CurrentScreen == EfsScreen.S020;

    [RelayCommand(CanExecute = nameof(CanReupload))]
    private Task ReuploadAsync() => UploadAsync([.. Selected]);

    private bool CanOpenBackupFolder() => CurrentScreen == EfsScreen.S020 && HasBackup;

    /// <summary>백업 폴더를 지웠으면 그 상위 폴더를 연다.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenBackupFolder))]
    private async Task OpenBackupFolderAsync()
    {
        if (!await Context.Desktop.OpenFolderAsync(_backupPath!) && Path.GetDirectoryName(_backupPath) is { } parent)
        {
            await Context.Desktop.OpenFolderAsync(parent);
        }
    }

    private async Task StartConnectAsync()
    {
        // 점검이 이미 끝났으면 연결 확인 화면을 거치지 않고 이 화면에서 바로 알린다.
        if (Session.DependencyCheck is { IsCompleted: true } && !await EnsureDependenciesAsync(CancellationToken.None))
        {
            await ShowMissingDependenciesAsync();
            return;
        }

        if (await CheckModemAsync())
        {
            await ConnectAsync(Connection.FindAsync);
        }
        else if (!IsLeaving)
        {
            OnStartDeclined();
        }
    }

    /// <summary>소프트뱅크 모뎀을 쓰는 기종이면 준비했는지 묻는다(<c>V03-04-030</c>).</summary>
    /// <returns>이어서 진행해도 되면 true.</returns>
    private async Task<bool> CheckModemAsync()
    {
        if (!NeedsModemCheck)
        {
            return true;
        }

        var choice = await Context.Dialogs.ShowSoftbankModemAsync();
        if (IsLeaving)
        {
            return false;
        }

        switch (choice)
        {
            case ModemChoice.Ready:
                Session.ModemCheckedSerials.Add(Session.LastDevice!.Serial);
                return true;
            case ModemChoice.OpenTools:
                await Host.OpenToolsAsync(new ToolsTarget("V05-01-008", StartsKeepOnly: true));
                return false;
            default:
                return false;
        }
    }

    /// <summary>기기를 찾고 이어서 루트 권한을 확인한다.</summary>
    private async Task ConnectAsync(Func<CancellationToken, Task<DeviceInfo?>> find)
    {
        _isRootOk = false;
        Connection.Start();
        Show(EfsScreen.S026);
        await ConnectAsync(Connection, find, CheckDeviceAsync, ShowConnectStart, ShowConnectResult);
        if (CurrentScreen != EfsScreen.S026 || Connection.State != DeviceConnectState.Ok || IsLeaving)
        {
            return;
        }

        // 기기를 확인하고 나서야 소프트뱅크 모뎀을 쓰는 기종인 것을 알았다.
        if (await CheckModemAsync())
        {
            await RunWorkAsync(async cancellation =>
            {
                Connection.Start();
                await CheckRootAsync(cancellation);
                if (cancellation.IsCancellationRequested)
                {
                    ShowConnectStart();
                    return;
                }

                AnnounceAutoSwitch();
                ShowConnectResult();
            });
        }
        else if (!IsLeaving)
        {
            ShowConfirm();
        }
    }

    private void ShowConnectStart()
    {
        if (MissingDependencies.Count > 0)
        {
            // 빠진 프로그램만 알리고 머문다. 검증 결과는 그대로다.
            Show(EfsScreen.S014);
        }
        else
        {
            ShowConfirm();
        }
    }

    private void ShowConnectResult()
    {
        if (FixedAdjusted)
        {
            ShowConfirm();
            return;
        }

        Show(
            Connection.State != DeviceConnectState.Checking ? EfsScreen.S026
            : _isRootOk ? EfsScreen.S016 : EfsScreen.S017);
    }

    /// <summary>확인한 기종에 고정 패치를 맞추고, 바뀐 것과 먼저 물을 것이 없으면 루트 권한을 확인한다.</summary>
    private Task CheckDeviceAsync(DeviceInfo device, CancellationToken cancellation)
    {
        FixedAdjusted = AdjustFixedToDevice();
        if (FixedAdjusted)
        {
            return Task.CompletedTask;
        }

        if (NeedsModemCheck)
        {
            Connection.Succeed();
            return Task.CompletedTask;
        }

        return CheckRootAsync(cancellation);
    }

    /// <returns>고른 SIM의 고정 패치가 하나라도 바뀌었으면 true.</returns>
    private bool AdjustFixedToDevice()
    {
        var before = Selected.Select(sim => sim.IsFixed).ToList();
        foreach (var sim in Selected)
        {
            sim.DecideFixed();
        }

        return !Selected.Select(sim => sim.IsFixed).SequenceEqual(before);
    }

    private async Task CheckRootAsync(CancellationToken cancellation)
    {
        AnnounceAutoSwitch();
        Show(EfsScreen.S015);
        var result = await RunCommandAsync(
            EngineCommand.Run("root check", $"--serial={Session.TargetSerial}", "--timeout=60"), cancellation);
        _isRootOk = result.IsDone;
        switch (result.Reason)
        {
            case "device-lost" or "device-not-found" or "unauthorized" or "device-other-mode":
                Connection.Fail(RunFailure.DeviceBodyKey(result.Reason));
                break;
            case "device-other-serial":
                Connection.Fail(DeviceChangedKey);
                break;
            case "tool-missing" or EngineResult.EngineExitReason:
                Connection.Fail(RunFailure.BodyKey(result.Reason)!);
                break;
        }
    }

    private void ShowPixelIms()
    {
        Show(EfsScreen.S029);
        _ = PixelIms.ReadAsync(Session.TargetSerial);
    }

    /// <summary>연결 확인을 스스로 다시 시작하지 않고 실패로 보인다.</summary>
    private void ShowDeviceFailure(string bodyKey)
    {
        ClearUploadRows();
        Connection.Fail(bodyKey);
        Show(EfsScreen.S026);
    }

    private IReadOnlyList<SimSlotViewModel> UnfinishedSims()
    {
        var left = Selected.Where(sim => UploadRows.All(row => row.Slot != sim.Slot || !row.IsDone)).ToList();
        return left.Count > 0 ? left : [.. Selected];
    }

    private void ClearUploadRows()
    {
        if (UploadRows.Any(row => row.State is not (SimUploadState.Waiting or SimUploadState.Skipped)))
        {
            _needsRestart = true;
        }

        UploadRows.Clear();
        _uploadFailureKey = null;
        RestoreUploadLog();
    }

    private void EnsureUploadRows()
    {
        if (UploadRows.Count == 0)
        {
            UploadRows.Add(new SimUploadRowViewModel(Strings, 1, Sim1.Code));
            UploadRows.Add(new SimUploadRowViewModel(Strings, 2, Sim2.Code));
        }
    }

    /// <summary>백업, 진단 포트 개방과 업로드를 한 번에 실행한다(<c>V03-04-018</c>의 엔진 표).</summary>
    private async Task UploadAsync(IReadOnlyList<SimSlotViewModel> sims)
    {
        if (Session.TargetSerial is not { } serial || _pinned is not { } profile)
        {
            ShowConfirm();
            return;
        }

        List<string> arguments = [$"--serial={serial}"];
        arguments.AddRange(sims.Select(sim => $"--sim{sim.Slot}={sim.Code}"));
        arguments.Add($"--commit={profile.Commit}");
        if (!UseBackup)
        {
            arguments.Add("--no-backup");
        }

        if (UseGlobalBandset)
        {
            arguments.Add("--bandset=global");
        }

        var fixedSlots = sims.Where(sim => sim.IsFixed).Select(sim => sim.Slot).ToList();
        if (fixedSlots.Count > 0)
        {
            arguments.Add($"--fixed={string.Join(',', fixedSlots)}");
        }

        arguments.AddRange(["--open-diag=auto", "--diag-timeout=180"]);
        if (_needsRestart)
        {
            arguments.Add("--restart");
        }

        arguments.Add("--yes");
        var run = new UploadRun(CurrentScreen, sims);
        var needsConnect = false;
        await RunWorkAsync(
            async cancellation =>
            {
                var result = await RunCommandAsync(
                    EngineCommand.Run("run efs", [.. arguments]) with { History = Session.History(TaskName) },
                    cancellation,
                    received: message => FollowUpload(message, run));
                needsConnect = ShowUploadEnd(result, run) && !cancellation.IsCancellationRequested;
            },
            endsQuiet: step => step.NameKey == BackupStepKey);
        if (needsConnect)
        {
            await ConnectAsync(Connection.FindAsync);
        }
    }

    private void FollowUpload(EngineEvent message, UploadRun run)
    {
        FollowWrite(message, UploadStepKey);
        switch (message)
        {
            case StepEvent { IsStart: true } step:
                if (step.Kind == EngineTaskKind.Write && !run.HasWritten)
                {
                    BeginUpload(run);
                }

                StartUploadStep(step, run);
                break;
            case StepEvent step when step.Id == run.UploadId:
                EndUpload(step, run);
                break;
            case ProgressEvent progress when progress.Id == run.BackupId:
                SetRunMessage(BackupMessage(progress.Current ?? 1, progress.Total ?? 4));
                break;
            case ActionEvent { Action: "usb-mode" } when CurrentScreen == EfsScreen.S018:
                SetRunMessage(new Message(DiagGuideKey));
                break;
        }
    }

    private void StartUploadStep(StepEvent step, UploadRun run)
    {
        switch (step.NameKey)
        {
            case BackupStepKey:
                run.BackupId = step.Id;
                AnnounceAutoSwitch();
                Show(EfsScreen.S028, BackupMessage(1, 4));
                break;
            case DiagOpenStepKey:
                AnnounceAutoSwitch();
                Show(EfsScreen.S018, new Message(DiagKey));
                break;
            case UploadStepKey:
                run.UploadId = step.Id;
                run.Row = UploadRows.FirstOrDefault(row => row.Slot == NumberOf(step, "slot"));
                run.Row?.Set(SimUploadState.Running);
                var uploading = new Message(UploadKey, new Dictionary<string, object>
                {
                    ["slot"] = run.Row?.Slot ?? 0,
                    ["carrier"] = new Message(SimCarriers.NameKeyOf(run.Row?.Carrier)),
                });
                if (CurrentScreen == EfsScreen.S019)
                {
                    SetRunMessage(uploading);
                }
                else
                {
                    AnnounceAutoSwitch();
                    Show(EfsScreen.S019, uploading);
                }

                break;
            case DiagCloseStepKey:
                IsClosingDiag = true;
                break;
        }
    }

    /// <summary>첫 기록 단계가 시작됐다. 이번에 넘긴 SIM만 처음으로 되돌린다.</summary>
    private void BeginUpload(UploadRun run)
    {
        run.HasWritten = true;
        _needsRestart = false;
        EnsureUploadRows();
        foreach (var row in UploadRows.Where(row => run.Sims.Any(sim => sim.Slot == row.Slot)))
        {
            row.Set(SimUploadState.Waiting);
        }
    }

    private void EndUpload(StepEvent step, UploadRun run)
    {
        if (step.Status is "done" or "failed" or "unknown")
        {
            run.Row?.Set(SimUploadRowViewModel.StateOf(step.Status));
            _hasFinishedSim |= step.Status == "done";
        }
    }

    /// <summary><c>run efs</c>의 결과로 갈 화면을 정한다.</summary>
    /// <returns>기기의 모드가 바뀌어 연결 확인부터 다시 해야 하면 true.</returns>
    private bool ShowUploadEnd(EngineResult result, UploadRun run)
    {
        if (!run.HasWritten && result.Exit == EngineExit.Cancelled)
        {
            // 재확인이나 백업을 취소했다. 앞의 결과를 바꾸지 않는다.
            if (CurrentScreen != run.StartScreen)
            {
                AnnounceAutoSwitch();
                ReturnFromBackup(run.StartScreen);
            }

            return false;
        }

        AnnounceAutoSwitch();
        if (!run.HasWritten)
        {
            switch (RecheckFailureOf(result))
            {
                case "serial":
                    ShowDeviceFailure(DeviceChangedKey);
                    return false;
                case "device":
                    ShowDeviceFailure(RunFailure.DeviceBodyKey(result.Reason));
                    return false;
                case "mode":
                    ClearUploadRows();
                    return true;
                case "file" or "commit":
                    ClearUploadRows();
                    VerifyState = result.DataText("mismatch") == "commit" ? VerifyState.Missing : VerifyState.Mismatch;
                    Show(EfsScreen.S014);
                    return false;
            }
        }

        EnsureUploadRows();
        if (run.HasWritten)
        {
            ApplySims(result);
        }

        // 백업에 이르기 전에 끝난 실행은 앞의 백업을 그대로 둔다.
        if (run.HasWritten || result.DataValue("backup") is { ValueKind: JsonValueKind.Object })
        {
            _backupPath = BackupPathOf(result);
        }

        SetHistoryUnsaved(result.HasWarning("history-unsaved"));
        _uploadFailureKey = result.IsDone ? null : UploadFailureKeyOf(result);
        ShowUploadResult();
        return false;
    }

    /// <summary>백업 취소. 떠나면서 취소했으면 떠난 화면은 시작한 화면이 아니라 백업 화면이다.</summary>
    private void ReturnFromBackup(EfsScreen start)
    {
        if (start is EfsScreen.S020 or EfsScreen.S021)
        {
            ShowUploadResult();
        }
        else
        {
            Show(start);
        }

        _hasLeftBackup = IsLeaving;
    }

    /// <summary>업로드 결과를 마지막 상태대로 보인다. VoLTE 설정에서 돌아왔으면 업로드 로그로 되돌린다.</summary>
    private void ShowUploadResult()
    {
        RestoreUploadLog();
        var isDone = _uploadFailureKey is null;
        Show(isDone ? EfsScreen.S020 : EfsScreen.S021, isDone ? new Message(UploadedKey) : UploadFailureMessage());
    }

    private void RestoreUploadLog()
    {
        if (_uploadLog is { } lines)
        {
            _uploadLog = null;
            ReplaceLog(lines);
        }
    }

    private void ReplaceLog(IEnumerable<LogLine> lines)
    {
        LogLines.Clear();
        foreach (var line in lines)
        {
            LogLines.Add(line);
        }
    }

    private Message UploadFailureMessage()
    {
        if (_uploadFailureKey != UploadFailedKey || !IsPartialUpload)
        {
            return new Message(_uploadFailureKey!);
        }

        return PartialMessage(
            UploadRows.First(row => row.IsDone).Slot, UploadRows.First(row => row.IsSelected && !row.IsDone).Slot);
    }

    private void ApplySims(EngineResult result)
    {
        if (result.DataValue("sims") is { ValueKind: JsonValueKind.Array } sims)
        {
            foreach (var sim in sims.EnumerateArray())
            {
                if (UploadRows.FirstOrDefault(row => row.Slot == sim.Number("slot")) is { } row
                    && SimUploadRowViewModel.StateOf(sim.Text("status")) is var state and not SimUploadState.Skipped)
                {
                    row.Set(state, sim.Text("carrier") ?? row.Carrier);
                }
            }
        }
        else
        {
            // 결과 없이 끝났다. 시작하고 끝을 알리지 못한 SIM은 적용됐는지 알 수 없다.
            foreach (var row in UploadRows.Where(row => row.State == SimUploadState.Running))
            {
                row.Set(SimUploadState.Unknown);
            }
        }

        _hasFinishedSim |= UploadRows.Any(row => row.IsDone);
    }

    /// <summary>기록하기 전에 기기나 파일이 달라져 끝난 이유. 그런 실패가 아니면 null.</summary>
    private static string? RecheckFailureOf(EngineResult result) => result.Reason switch
    {
        "recheck" => result.DataText("mismatch"),
        "device-other-serial" => "serial",
        "device-other-mode" => "mode",
        "device-not-found" or "unauthorized" => "device",
        _ => null,
    };

    private static string UploadFailureKeyOf(EngineResult result) => result switch
    {
        { Exit: EngineExit.Cancelled } => UploadStoppedKey,
        { Reason: "backup-failed" } => "common.efs.backup.failed.body",
        { Reason: "diag-not-found" } => DiagFailedKey,
        { Reason: "diag-open-failed" } => DiagOpenFailedKey,
        { Reason: "diag-multiple" } => "common.efs.diagmultiple.body",
        { Reason: "root-denied" } => "efs.upload.rootfailed.body",
        _ => CommonFailureKeyOf(result, UploadFailedKey),
    };

    /// <summary>명령이나 출력의 실패가 아닌 모르는 이유는 사용자가 고칠 수 없으므로 엔진의 문제로 알린다.</summary>
    private static string CommonFailureKeyOf(EngineResult result, string commandFailedKey) =>
        RunFailure.BodyKey(result.Reason)
        ?? (result.Reason is null or "command-failed" or "output-error" && result.Exit is EngineExit.Failed or EngineExit.Partial
            ? commandFailedKey
            : "common.run.engine.body");

    private static Message BackupMessage(int current, int total) =>
        new(BackupKey, new Dictionary<string, object> { ["current"] = current, ["total"] = total });

    /// <summary>케이블을 다시 연결하기를 기다렸다가 VoLTE 설정을 적용한다(<c>V03-04-022</c>).</summary>
    private async Task ReconnectAsync()
    {
        var needsConnect = false;
        ShowReconnect(ReconnectState.Waiting);
        Show(EfsScreen.S022);
        await RunWorkAsync(async cancellation =>
        {
            while (true)
            {
                var result = await RunCommandAsync(
                    EngineCommand.Run(
                        "devices wait", "--mode=adb", "--reconnect", $"--serial={Session.TargetSerial}", "--timeout=0"),
                    cancellation,
                    received: FollowReconnect);
                if (cancellation.IsCancellationRequested || result.Exit == EngineExit.Cancelled)
                {
                    ShowUploadResultAfterStop();
                    return;
                }

                if (!result.IsDone)
                {
                    // 기다리는 시간은 끝이 없으므로 도구나 엔진의 문제다.
                    AnnounceAutoSwitch();
                    BeginVolteLog([]);
                    ShowVolteFailure(result);
                    return;
                }

                switch (await ApplyVolteAsync(cancellation))
                {
                    case VolteEnd.Reconnect:
                        ShowReconnect(ReconnectState.Waiting);
                        continue;
                    case VolteEnd.Connect:
                        needsConnect = true;
                        return;
                    default:
                        return;
                }
            }
        });
        if (needsConnect)
        {
            await ConnectAsync(Connection.FindAsync);
        }
    }

    private async Task RetryVolteAsync()
    {
        var end = VolteEnd.Shown;
        await RunWorkAsync(
            async cancellation =>
            {
                end = await ApplyVolteAsync(cancellation);
                if (cancellation.IsCancellationRequested)
                {
                    end = VolteEnd.Shown;
                }
            },
            endsQuiet: _ => false);
        await (end switch
        {
            VolteEnd.Reconnect => ReconnectAsync(),
            VolteEnd.Connect => ConnectAsync(Connection.FindAsync),
            _ => Task.CompletedTask,
        });
    }

    private void ShowReconnect(ReconnectState state)
    {
        _reconnect = state;
        OnPropertyChanged(nameof(ReconnectSteps));
        OnPropertyChanged(nameof(ReconnectKind));
        OnPropertyChanged(nameof(ReconnectBody));
    }

    private void FollowReconnect(EngineEvent message)
    {
        if (message is ActionEvent { Action: "usb-reconnect" } action)
        {
            ShowReconnect(action.Args.GetValueOrDefault("state") switch
            {
                "detached" => ReconnectState.Detached,
                "other-device" => ReconnectState.OtherDevice,
                _ => ReconnectState.Waiting,
            });
        }
    }

    /// <summary>재연결 대기를 멈췄다. 선택한 SIM을 모두 마쳤으면 앞의 실패와 관계없이 완료 화면이다.</summary>
    private void ShowUploadResultAfterStop()
    {
        if (!IsPartialUpload)
        {
            _uploadFailureKey = null;
        }

        ShowUploadResult();
    }

    /// <summary>VoLTE 설정의 로그를 새로 시작한다. 업로드 로그는 돌아갈 때를 위해 따로 둔다.</summary>
    private void BeginVolteLog(List<LogLine> lines)
    {
        _uploadLog ??= [.. LogLines];
        ReplaceLog(lines);
    }

    /// <summary>VoLTE 설정을 적용하고 재부팅한다(<c>V03-04-023</c>의 엔진 표). <see cref="EngineTaskViewModel.RunWorkAsync"/> 안에서 부른다.</summary>
    private async Task<VolteEnd> ApplyVolteAsync(CancellationToken cancellation)
    {
        var hasWritten = false;
        List<LogLine> early = [];
        var result = await RunCommandAsync(
            EngineCommand.Run(
                "run volte", $"--serial={Session.TargetSerial}", "--close-diag", "--reboot-after", "--reconnect-timeout=180", "--yes") with
            {
                History = Session.History(TaskName),
            },
            cancellation,
            received: message =>
            {
                if (message is LogEvent log)
                {
                    (hasWritten ? (ICollection<LogLine>)LogLines : early).Add(log.Line);
                }

                if (message is StepEvent { IsStart: true, Kind: EngineTaskKind.Write } step)
                {
                    if (!hasWritten)
                    {
                        hasWritten = true;
                        AnnounceAutoSwitch();
                        BeginVolteLog(early);
                        Show(EfsScreen.S023, new Message(ApplyingKey));
                    }

                    if (step.NameKey == RebootStepKey)
                    {
                        SetRunMessage(new Message(RebootingKey));
                    }
                }
            });

        if (!hasWritten)
        {
            if (result.Exit == EngineExit.Cancelled)
            {
                if (CurrentScreen == EfsScreen.S022)
                {
                    ShowUploadResultAfterStop();
                }

                return VolteEnd.Shown;
            }

            switch (RecheckFailureOf(result))
            {
                case "serial" or "device":
                    return VolteEnd.Reconnect;
                case "mode":
                    ClearUploadRows();
                    return VolteEnd.Connect;
            }

            BeginVolteLog(early);
        }

        AnnounceAutoSwitch();
        SetHistoryUnsaved(result.HasWarning("history-unsaved"));
        HasDiagResetFailed = result.DataText("diagReset") == "failed";
        if (result.HasDone(RebootStepKey))
        {
            FinishStep(result);
        }
        else
        {
            ShowVolteFailure(result);
        }

        return VolteEnd.Shown;
    }

    private void ShowVolteFailure(EngineResult result)
    {
        _volteFailureKey = result switch
        {
            { Exit: EngineExit.Cancelled } => VolteStoppedKey,
            { Reason: "root-denied" } => "efs.volte.rootfailed.body",
            _ => CommonFailureKeyOf(result, VolteFailedKey),
        };
        Show(EfsScreen.S024, new Message(_volteFailureKey));
    }

    /// <summary>재부팅까지 마쳤다. 단계 결과를 정하고 작업 기록을 닫는다.</summary>
    private void FinishStep(EngineResult result)
    {
        _redetectStatus = result.Items.FirstOrDefault(item => item.NameKey == WaitStepKey)?.Status
            ?? (result.Exit == EngineExit.Cancelled ? "skipped" : "failed");

        HasWritten = false;
        Session.EfsCheckedItems.Clear();
        Session.SetResult(
            Number, IsPartialUpload ? WizardStepState.Partial : WizardStepState.Done, sims: MergeSims());

        // 저장하는 동안 결과 화면을 늦추지 않는다. 떠나거나 창을 닫을 때 세션이 끝나기를 기다린다.
        _ = Session.CloseHistoryAsync(IsPartialUpload ? "partial" : "done", new Message(ResultKey));
        Show(EfsScreen.S025);
    }

    /// <summary>이번에 패치하지 않은 SIM은 같은 기기의 앞선 실행에서 마친 결과를 이어 쓴다.</summary>
    private IReadOnlyList<SimResult> MergeSims()
    {
        var before = Session.Results[Number - 1];
        List<SimResult> sims = [];
        foreach (var row in UploadRows)
        {
            if (row.IsSelected)
            {
                sims.Add(new SimResult(row.Slot, row.Carrier!, row.Status));
            }
            else if (before.Serial == Session.TargetSerial
                && before.Sims.FirstOrDefault(sim => sim.Slot == row.Slot && sim.IsDone) is { } finished)
            {
                sims.Add(finished);
            }
        }

        return sims;
    }

    /// <summary><c>run efs</c> 한 번의 진행.</summary>
    private sealed class UploadRun(EfsScreen startScreen, IReadOnlyList<SimSlotViewModel> sims)
    {
        /// <summary>백업을 취소하면 돌아갈 화면.</summary>
        public EfsScreen StartScreen { get; } = startScreen;

        public IReadOnlyList<SimSlotViewModel> Sims { get; } = sims;

        public bool HasWritten { get; set; }

        public string? BackupId { get; set; }

        public string? UploadId { get; set; }

        /// <summary>지금 업로드하는 SIM.</summary>
        public SimUploadRowViewModel? Row { get; set; }
    }
}
