using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>언루팅의 화면. 이름 뒤의 숫자는 <c>V03-05</c>의 화면 번호다. 파티션 선택(S007)은 안내 다음에 온다.</summary>
public enum UnrootScreen
{
    S001,
    S002,
    S003,
    S004,
    S005,
    S006,
    S007,
}

/// <summary>순정 이미지의 검사 결과(<c>V03-05-002</c>의 '검사 결과 문구').</summary>
public enum ImageCheckState
{
    None,
    Converting,
    Checking,
    Converted,
    Ok,

    /// <summary>비교할 값이 없어 형식만 확인했다.</summary>
    Unverified,
    NameWarning,

    /// <summary>기기와 펌웨어 버전이 다르다. 동의를 받아야 쓸 수 있다.</summary>
    FirmwareWarning,
    Magisk,

    /// <summary>적힌 해시나 서명이 내용과 맞지 않는다.</summary>
    Modified,
    NotImage,

    /// <summary>고른 파티션에 맞지 않는 이미지다. 파티션을 바꾸면 풀릴 수 있다.</summary>
    WrongPartition,
    ConvertFailed,

    /// <summary>검사를 끝내지 못했다.</summary>
    CheckFailed,
    Changed,
    OtherDevice,
}

/// <summary>4단계 언루팅(V03-05).</summary>
public sealed partial class UnrootStepPageViewModel : WizardStepViewModel
{
    public const string InitBoot = "init_boot";
    public const string Boot = "boot";

    private const string WorkFolder = @"data\work";
    private const string RebootFastbootStep = "common.step.reboot.fastboot";
    private const string RebootSystemStep = "common.step.reboot.system";
    private const string RebootingKey = "unroot.flash.status.reboot";
    private const string WaitingKey = "common.flash.status.wait";
    private const string FlashingKey = "unroot.flash.status.flashing";
    private const string RestartingKey = "common.flash.status.rebooting";
    private const string DoneKey = "unroot.done.body";
    private const string StoppedKey = "unroot.flash.stopped.body";
    private const string NotStockKey = "unroot.verify.modified";
    private const string PartitionsUnknownKey = "unroot.precheck.log.unknown";

    // 작업 기록 확인은 기기를 쓰지 않으므로 늦으면 기다리지 않고 넘어간다.
    private static readonly TimeSpan HistoryLimit = TimeSpan.FromSeconds(3);

    private readonly string _task = WizardSession.StepName(4);
    private DeviceInfo? _device;
    private ImageInspection? _inspection;
    private string? _imageFailureKey;
    private string? _sourceName;
    private string? _sourceBuild;
    private string? _agreedSha256;
    private string? _deviceBuild;
    private string? _devicePatch;
    private string _phaseKey = RebootingKey;
    private bool _isPartlyFlashed;
    private bool _isIncomplete;
    private bool _hasWrittenSlot;
    private bool _hasFinishedSlot;
    private bool _isNotStock;

    // 마지막 파티션 확인의 값. 루트를 승인받지 못해 실패했어도 펌웨어 버전은 있다.
    private BootInspection? _lastInspection;

    // 이미지를 다시 고르러 가기 전에 '언루팅 계속'을 누른 경고. 돌아와서 같은 것을 다시 묻지 않는다.
    private EfsWarning? _acceptedWarning;

    // 순정이 아닌 다른 파티션이 있어도 계속하기로 한 때 고른 파티션.
    private string? _othersAcceptedPartition;
    private (StatusLineKind Kind, Message Text)? _notice;
    private Message? _failure;

    public UnrootStepPageViewModel(WizardContext context)
        : base(4, context)
    {
        Connection = new DeviceConnection(
            context,
            _task,
            DeviceModes.Adb | DeviceModes.Fastboot,
            (command, cancellation, received) => RunCommandAsync(command, cancellation, received: received));
        SelectedPartition = Session.LastPartition;
        IsPartitionPreselected = SelectedPartition is not null;
        SetRunMessage(new Message(RebootingKey));
        ShowBar();
    }

    /// <summary><c>다음</c>을 눌렀지만 이 화면에 머문다. 확인하는 동안 <c>다음</c>이 꺼져 포커스가 옮겨졌다.</summary>
    public event Action? NextDeclined;

    [ObservableProperty]
    public partial UnrootScreen CurrentScreen { get; private set; }

    public override string ScreenId => "V03-05-" + CurrentScreen.ToString()[1..];

    public string Title => Strings.Get(WizardSession.StepNameKey(4));

    public string Subtitle => Strings.Get(CurrentScreen switch
    {
        UnrootScreen.S001 => "common.wizard.sub.intro",
        UnrootScreen.S007 => "unroot.partition.subtitle",
        UnrootScreen.S002 => "unroot.image.subtitle",
        UnrootScreen.S003 => "common.wizard.sub.connect",
        _ => "unroot.flash.subtitle",
    });

    /// <summary><see cref="InitBoot"/>나 <see cref="Boot"/>. 고르기 전에는 null.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial string? SelectedPartition { get; set; }

    /// <summary>루팅에서 쓴 파티션을 골라 두었고 사용자가 바꾸지 않았다.</summary>
    [ObservableProperty]
    public partial bool IsPartitionPreselected { get; private set; }

    public string PartitionSlotsText => Strings.Format(PartitionMessage("unroot.image.value.partition"));

    /// <summary>고른 파일의 전체 경로. 변환했으면 만든 파일이다.</summary>
    [ObservableProperty]
    public partial string? ImagePath { get; private set; }

    /// <summary>검사할 때의 SHA-256. 기록하기 직전에 엔진이 다시 비교한다.</summary>
    public string? ImageSha256 => _inspection?.Sha256;

    /// <summary>루팅 단계에서 변환한 이미지를 자동으로 골랐다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImageBodyText))]
    public partial bool IsImageAutoSelected { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImageCheckLevel))]
    [NotifyPropertyChangedFor(nameof(ImageCheckText))]
    public partial ImageCheckState ImageCheck { get; private set; }

    /// <summary><c>다음</c>을 누른 뒤 필수 프로그램 점검이 끝나기를 기다린다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImageCheckLevel))]
    [NotifyPropertyChangedFor(nameof(ImageCheckText))]
    public partial bool IsWaitingDependencies { get; private set; }

    public string ImageBodyText =>
        IsImageAutoSelected ? Strings.Get("unroot.image.body.auto") : Strings.Format(PartitionMessage("unroot.image.body.manual"));

    public string ImageHelpText => Strings.Format(PartitionMessage("unroot.image.help"));

    public FileCheckState ImageCheckLevel => IsWaitingDependencies ? FileCheckState.Checking : ImageCheck switch
    {
        ImageCheckState.None => FileCheckState.None,
        ImageCheckState.Converting or ImageCheckState.Checking => FileCheckState.Checking,
        ImageCheckState.Converted or ImageCheckState.Ok => FileCheckState.Ok,
        ImageCheckState.Unverified => FileCheckState.Info,
        ImageCheckState.NameWarning or ImageCheckState.FirmwareWarning or ImageCheckState.OtherDevice => FileCheckState.Warning,
        _ => FileCheckState.Error,
    };

    public string? ImageCheckText => IsWaitingDependencies ? Strings.Get("common.status.checking") : ImageCheck switch
    {
        ImageCheckState.Converting => Strings.Get("unroot.image.check.converting"),
        ImageCheckState.Checking => Strings.Get("common.status.checking"),
        ImageCheckState.Converted => Strings.Format("unroot.image.check.converted", "file", _sourceName!),
        ImageCheckState.Ok => Strings.Format("unroot.image.check.ok", new Dictionary<string, object>
        {
            ["file"] = Path.GetFileName(ImagePath)!,
            ["partition"] = SelectedPartition!,
        }),
        ImageCheckState.Unverified => Strings.Get("unroot.image.check.unverified"),
        ImageCheckState.NameWarning => Strings.Format(PartitionMessage("unroot.image.check.name")),
        ImageCheckState.FirmwareWarning => Strings.Get("unroot.image.check.otherfirmware"),
        ImageCheckState.Magisk => Strings.Get("unroot.image.check.magisk"),
        ImageCheckState.Modified => Strings.Format(PartitionMessage("unroot.image.check.modified")),
        ImageCheckState.NotImage => Strings.Format(PartitionMessage("unroot.image.check.notimage")),
        ImageCheckState.WrongPartition => Strings.Format(PartitionMessage("common.partition.mismatch.file")),
        ImageCheckState.ConvertFailed or ImageCheckState.CheckFailed => Strings.Get(_imageFailureKey!),
        ImageCheckState.Changed => Strings.Get("unroot.image.check.changed"),
        ImageCheckState.OtherDevice => Strings.Get("unroot.image.check.otherdevice"),
        _ => null,
    };

    /// <summary>현재 펌웨어의 값을 안다. 모르면 흐리게 보인다.</summary>
    public bool IsFirmwareKnown => FirmwareMessage.Args is not null;

    public string FirmwareText => Strings.Format(FirmwareMessage);

    public DeviceConnection Connection { get; }

    /// <summary>끝난 <c>boot inspect</c>의 결과. 단계가 끝날 때까지 다시 부르지 않는다.</summary>
    public BootInspection? BootInspection { get; private set; }

    /// <summary>루트로 파티션을 확인하는 중이다. <see cref="Connection"/>은 확인됨 그대로이고 상태 카드만 바꿔 보인다.</summary>
    [ObservableProperty]
    public partial bool IsPrechecking { get; private set; }

    public override StopKind? StopKind =>
        CurrentScreen == UnrootScreen.S004 && _phaseKey != RestartingKey ? Controls.StopKind.Task : null;

    public StatusLineKind RunStatusKind => CurrentScreen switch
    {
        UnrootScreen.S005 => _isNotStock ? StatusLineKind.Warning : StatusLineKind.Done,
        UnrootScreen.S006 => _isPartlyFlashed ? StatusLineKind.Warning : StatusLineKind.Failed,
        _ => StatusLineKind.Running,
    };

    /// <summary>상태 줄 끝에 더하는 줄: 재부팅하지 말라는 경고와 작업 기록을 저장하지 못했다는 안내.</summary>
    public string? RunAddedText
    {
        get
        {
            var incomplete = _isIncomplete && CurrentScreen == UnrootScreen.S006 ? Strings.Get("common.flash.incomplete.body") : null;
            return incomplete is not null && RunAppendedText is not null ? $"{incomplete}\n{RunAppendedText}" : incomplete ?? RunAppendedText;
        }
    }

    /// <summary>완료 화면이다. 둘째 줄이 비어도 자리를 남겨 로그 상자가 움직이지 않게 한다.</summary>
    public bool ShowsRunNotice => CurrentScreen == UnrootScreen.S005;

    /// <summary>순정 이미지로 부팅했는지의 결과나 재부팅하지 않았을 때의 안내. 없으면 null.</summary>
    public string? RunNoticeText => HasRunNotice ? Strings.Format(_notice!.Value.Text) : null;

    public StatusLineKind RunNoticeKind => _notice?.Kind ?? StatusLineKind.Waiting;

    public bool HasRunNotice => ShowsRunNotice && _notice is not null;

    /// <summary>둘째 줄에 오는 문구. 확인이 끝나 바뀌어도 로그 상자가 움직이지 않게 높이를 잡는다.</summary>
    public IReadOnlyList<string> RunNoticeTexts =>
    [
        .. new[]
        {
            "unroot.verify.wait", "unroot.verify.stock", "unroot.verify.unknown",
            "unroot.done.rebootfailed", "unroot.done.stopped",
        }.Select(Strings.Get),
    ];

    /// <summary>실행 화면 셋이 쓰는 문구. 화면이 바뀌어도 로그 상자가 움직이지 않게 높이를 잡는다.</summary>
    public IReadOnlyList<string> RunTexts =>
    [
        .. new[]
        {
            RebootingKey, WaitingKey, FlashingKey, RestartingKey, DoneKey, NotStockKey, StoppedKey,
            "common.flash.partial.body", "common.flash.failed.body",
            "unroot.flash.rebootfailed.body", "unroot.flash.nofastboot.body",
        }.Concat(DriverConsent.RunTextKeys).Select(key => Strings.Format(PartitionMessage(key))),
    ];

    protected override bool IsRunFinished => CurrentScreen is UnrootScreen.S005 or UnrootScreen.S006;

    protected override bool HasChangedDevice => HasWritten && _hasWrittenSlot;

    protected override string LeaveOutcome
    {
        get
        {
            if (HasWritten)
            {
                return _hasFinishedSlot ? "partial" : "failed";
            }

            var isFailure = CurrentScreen switch
            {
                UnrootScreen.S002 => ImageCheck == ImageCheckState.ConvertFailed,
                UnrootScreen.S003 => Connection.State == DeviceConnectState.Failed,
                UnrootScreen.S006 => true,
                _ => false,
            };
            return isFailure ? "failed" : base.LeaveOutcome;
        }
    }

    protected override Message? LeaveMessage => LeaveOutcome is "failed" or "partial" ? _failure : null;

    private bool IsImageUsable => ImageCheck is ImageCheckState.Converted or ImageCheckState.Ok
        or ImageCheckState.Unverified or ImageCheckState.NameWarning or ImageCheckState.FirmwareWarning;

    private bool IsFirmwareAgreed => _agreedSha256 is not null && _agreedSha256 == ImageSha256;

    private bool NeedsFirmwareConsent => ImageCheck == ImageCheckState.FirmwareWarning && !IsFirmwareAgreed;

    private Message FirmwareMessage =>
        _deviceBuild is not null ? BuildMessage("device", _deviceBuild)
        : Session.RootedBuild is { } rooted && (Session.TargetSerial ?? rooted.Serial) == rooted.Serial
            ? BuildMessage("history", rooted.Build)
        : new Message("unroot.image.value.firmware.unknown");

    /// <summary>설치하러 간 동안 취소한 표시용 조회를 다시 한다.</summary>
    public override void Resume() => ShowImage();

    protected override void ShowBar()
    {
        ShowConsent();
        Secondary = CurrentScreen switch
        {
            UnrootScreen.S001 => new BottomBarButton(Strings.Get("common.button.skip"), SkipCommand),
            UnrootScreen.S004 or UnrootScreen.S005 => null,
            _ => new BottomBarButton(Strings.Get("common.button.prev"), PrevCommand),
        };
        Primary = CurrentScreen switch
        {
            UnrootScreen.S003 => Connection.State switch
            {
                DeviceConnectState.Checking => new BottomBarButton(Strings.Get("common.device.cancel"), CancelCheckCommand),
                DeviceConnectState.Ok when IsPrechecking =>
                    new BottomBarButton(Strings.Get("efs.root.cancel"), CancelPrecheckCommand),
                DeviceConnectState.Ok => new BottomBarButton(Strings.Get("common.button.next"), NextCommand, IsAccent: true),
                DeviceConnectState.OtherMode =>
                    new BottomBarButton(Strings.Get("common.device.reboot"), RebootToAndroidCommand, IsAccent: true),
                _ => new BottomBarButton(Strings.Get("common.button.retry"), RetryCommand, IsAccent: true),
            },
            UnrootScreen.S004 => new BottomBarButton(Strings.Get("common.button.stop"), StopCommand),
            UnrootScreen.S005 => new BottomBarButton(Strings.Get("common.button.nextstep"), NextCommand, IsAccent: true),
            UnrootScreen.S006 => new BottomBarButton(Strings.Get("common.button.retry"), RetryCommand, IsAccent: true),
            _ => new BottomBarButton(Strings.Get("common.button.next"), NextCommand, IsAccent: true),
        };
    }

    protected override void OnTaskChanged() => NotifyCommands();

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(RunAppendedText))
        {
            OnPropertyChanged(nameof(RunAddedText));
        }
        else if (e.PropertyName == nameof(IsConsentChecked) && ConsentText is not null)
        {
            _agreedSha256 = IsConsentChecked ? ImageSha256 : null;
            NextCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnSelectedPartitionChanged(string? value)
    {
        IsPartitionPreselected = false;
        _agreedSha256 = null;

        // 다른 파티션의 이미지를 그대로 쓰지 않게 한다.
        if (ImagePath is not null && !HasPartitionName(ImagePath))
        {
            ClearImage();
        }

        JudgeAgain();
        OnPropertyChanged(nameof(PartitionSlotsText));
        OnPropertyChanged(nameof(ImageBodyText));
        OnPropertyChanged(nameof(ImageHelpText));
        OnPropertyChanged(nameof(ImageCheckText));
        OnPropertyChanged(nameof(RunTexts));
    }

    partial void OnImageCheckChanged(ImageCheckState value)
    {
        ShowConsent();
        NotifyCommands();
    }

    partial void OnIsPrecheckingChanged(bool value)
    {
        ShowBar();
        NotifyCommands();
    }

    /// <summary>다른 펌웨어의 이미지이면 동의를 받는다. 동의는 파일에 묶어 두어 다른 화면에서 돌아와도 남는다.</summary>
    private void ShowConsent()
    {
        var isAsked = CurrentScreen == UnrootScreen.S002 && ImageCheck == ImageCheckState.FirmwareWarning;
        if (!isAsked)
        {
            // 먼저 숨겨야 체크를 지울 때 받아 둔 동의가 지워지지 않는다.
            ConsentText = null;
        }

        IsConsentChecked = isAsked && IsFirmwareAgreed;
        if (isAsked)
        {
            ConsentText = Strings.Get("unroot.image.otherfirmware.agree");
        }
    }

    private void Show(UnrootScreen screen)
    {
        CurrentScreen = screen;
        ShowBar();
        NotifyCommands();
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(StopKind));
        OnPropertyChanged(nameof(RunStatusKind));
        OnPropertyChanged(nameof(RunAppendedText));
        OnPropertyChanged(nameof(ShowsRunNotice));
        NotifyRunNotice();
    }

    private void NotifyRunNotice()
    {
        OnPropertyChanged(nameof(RunNoticeKind));
        OnPropertyChanged(nameof(RunNoticeText));
        OnPropertyChanged(nameof(HasRunNotice));
    }

    private void NotifyCommands()
    {
        SkipCommand.NotifyCanExecuteChanged();
        PrevCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        BrowseCommand.NotifyCanExecuteChanged();
        SelectFileCommand.NotifyCanExecuteChanged();
        CancelCheckCommand.NotifyCanExecuteChanged();
        CancelPrecheckCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        RebootToAndroidCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    private bool CanSkip() => !IsLeaving && CurrentScreen == UnrootScreen.S001;

    [RelayCommand(CanExecute = nameof(CanSkip))]
    private Task SkipAsync()
    {
        SkipStep("done.result.skipped.keeproot");
        Session.Skip(Number + 1, "done.result.skipped.keepunlock");
        return Host.OpenResultAsync();
    }

    private bool CanGoBack() =>
        !IsLeaving
        && CurrentScreen is UnrootScreen.S007 or UnrootScreen.S002 or UnrootScreen.S003 or UnrootScreen.S006
        && RunningKind != EngineTaskKind.Write;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private async Task PrevAsync()
    {
        switch (CurrentScreen)
        {
            case UnrootScreen.S007:
                Show(UnrootScreen.S001);
                break;
            case UnrootScreen.S006:
                ShowImage();
                break;
            case var screen when await Context.Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Previous):
                await CancelRunningAsync();
                if (RunningKind == EngineTaskKind.Write)
                {
                    // 취소가 닿기 전에 재부팅을 시작했다.
                    return;
                }

                if (screen == UnrootScreen.S002)
                {
                    Show(UnrootScreen.S007);
                }
                else
                {
                    Connection.Clear();
                    ShowImage();
                }

                break;
        }
    }

    // 묻지 않고 취소하는 조회 중에는 RunningKind가 None이므로 IsBusy로 막는다.
    private bool CanGoNext() => !IsLeaving && !IsBusy && CurrentScreen switch
    {
        UnrootScreen.S007 => SelectedPartition is not null,
        UnrootScreen.S002 => IsImageUsable && !NeedsFirmwareConsent,
        UnrootScreen.S003 => Connection.State == DeviceConnectState.Ok,
        UnrootScreen.S001 or UnrootScreen.S005 => true,
        _ => false,
    };

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        switch (CurrentScreen)
        {
            case UnrootScreen.S001:
                Show(UnrootScreen.S007);
                break;
            case UnrootScreen.S007:
                ShowImage();
                break;
            case UnrootScreen.S002:
                await AcceptImageAsync();
                break;
            case UnrootScreen.S003:
                await PrepareFlashAsync();
                break;
            case UnrootScreen.S005:
                // 부팅 이미지를 아직 확인하고 있으면 묻지 않고 멈춘다.
                await CancelRunningAsync();
                await Host.OpenStepAsync(Number + 1);
                break;
        }
    }

    private bool CanSelectFile() =>
        !IsLeaving
        && !IsBusy
        && CurrentScreen == UnrootScreen.S002
        && ImageCheck is not (ImageCheckState.Converting or ImageCheckState.Checking);

    [RelayCommand(CanExecute = nameof(CanSelectFile))]
    private async Task BrowseAsync()
    {
        if (await Context.Desktop.PickFileAsync(".img", ".sin") is { } path && CanSelectFile())
        {
            await SelectFileAsync(path);
        }
    }

    [RelayCommand(CanExecute = nameof(CanSelectFile))]
    private Task SelectFileAsync(string path)
    {
        var extension = Path.GetExtension(path);
        var isSin = extension.Equals(".sin", StringComparison.OrdinalIgnoreCase);
        if (!isSin && !extension.Equals(".img", StringComparison.OrdinalIgnoreCase))
        {
            return Task.CompletedTask;
        }

        ClearImage();
        ImagePath = path;
        ImageCheck = isSin ? ImageCheckState.Converting : ImageCheckState.Checking;
        return RunWorkAsync(async cancellation =>
        {
            if (!isSin)
            {
                await InspectAsync(cancellation);
            }
            else
            {
                await ConvertAsync(cancellation);
            }

            if (cancellation.IsCancellationRequested)
            {
                ClearImage();
            }
        });
    }

    private bool CanCancelCheck() =>
        !IsLeaving
        && !IsStopping
        && CurrentScreen == UnrootScreen.S003
        && Connection.State == DeviceConnectState.Checking
        && RunningKind == EngineTaskKind.Read;

    [RelayCommand(CanExecute = nameof(CanCancelCheck))]
    private Task CancelCheckAsync() => CancelRunningAsync();

    private bool CanCancelPrecheck() => !IsLeaving && !IsStopping && IsPrechecking;

    [RelayCommand(CanExecute = nameof(CanCancelPrecheck))]
    private async Task CancelPrecheckAsync()
    {
        await CancelRunningAsync();
        NextDeclined?.Invoke();
    }

    private bool CanRetry() =>
        !IsLeaving
        && RunningKind == EngineTaskKind.None
        && (CurrentScreen == UnrootScreen.S006
            || (CurrentScreen == UnrootScreen.S003 && Connection.State is DeviceConnectState.Failed or DeviceConnectState.None));

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync() => CurrentScreen == UnrootScreen.S006 ? FlashAsync([]) : ConnectAsync(Connection.FindAsync);

    private bool CanRebootToAndroid() =>
        !IsLeaving
        && CurrentScreen == UnrootScreen.S003
        && Connection.State == DeviceConnectState.OtherMode
        && RunningKind == EngineTaskKind.None;

    [RelayCommand(CanExecute = nameof(CanRebootToAndroid))]
    private Task RebootToAndroidAsync() => ConnectAsync(Connection.RebootAndFindAsync);

    private bool CanStop() => !IsLeaving && StopKind is not null && !IsStopping;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Stop() => StopAsync();

    private Message PartitionMessage(string key) => new(key, new Dictionary<string, object> { ["partition"] = SelectedPartition ?? InitBoot });

    private static Message BuildMessage(string source, string build) =>
        new("unroot.image.value.firmware." + source, new Dictionary<string, object> { ["build"] = build });

    private bool HasPartitionName(string path) =>
        SelectedPartition is not null && Path.GetFileName(path).StartsWith(SelectedPartition, StringComparison.OrdinalIgnoreCase);

    private void ClearImage()
    {
        _inspection = null;
        _sourceName = null;
        _sourceBuild = null;
        _agreedSha256 = null;
        ImagePath = null;
        IsImageAutoSelected = false;
        ImageCheck = ImageCheckState.None;
    }

    /// <summary>이미지 선택 화면을 열고, 스스로 하는 조회를 시작한다. 이 조회는 이동할 때 묻지 않고 취소한다.</summary>
    private void ShowImage()
    {
        Show(UnrootScreen.S002);
        OnPropertyChanged(nameof(FirmwareText));
        OnPropertyChanged(nameof(IsFirmwareKnown));
        _ = RunInBackgroundAsync(ReadDeviceAsync);
        if (ImagePath is null
            && Session.ConvertedImage is { } image
            && image.Partition == SelectedPartition
            && image.Serial.Length > 0
            && (Session.TargetSerial ?? image.Serial) == image.Serial)
        {
            ImagePath = image.Path;
            IsImageAutoSelected = true;
            ImageCheck = ImageCheckState.Checking;
            _ = RunInBackgroundAsync(cancellation => InspectAutoAsync(image, cancellation));
        }
    }

    private async Task ReadDeviceAsync(CancellationToken cancellation)
    {
        var command = Session.TargetSerial is { } serial
            ? EngineCommand.Query("devices info", $"--serial={serial}")
            : EngineCommand.Query("devices info");
        var result = await Context.Engine.QueryAsync(command, cancellation);
        if (cancellation.IsCancellationRequested)
        {
            return;
        }

        // Fastboot 모드에서는 읽지 못한다. 앞에서 같은 기기의 파티션을 확인하며 읽은 것이 있으면 그것을 쓴다.
        ShowFirmware(
            (result.IsDone ? result.DataText("build") : null) ?? _lastInspection?.Build,
            (result.IsDone ? result.DataText("securityPatch") : null) ?? _lastInspection?.SecurityPatch);
    }

    /// <summary>기기의 펌웨어를 보이고, 이미지의 검사가 먼저 끝났으면 비교만 다시 한다.</summary>
    private void ShowFirmware(string? build, string? securityPatch)
    {
        (_deviceBuild, _devicePatch) = (build, securityPatch);
        OnPropertyChanged(nameof(FirmwareText));
        OnPropertyChanged(nameof(IsFirmwareKnown));
        JudgeAgain();
    }

    /// <summary>비교할 값이 바뀌었으면 통과한 이미지와 파티션이 맞지 않던 이미지를 다시 판정한다. 다른 오류는 파일을 다시 골라야 풀린다.</summary>
    private void JudgeAgain()
    {
        if (_inspection is not null && (IsImageUsable || ImageCheck == ImageCheckState.WrongPartition))
        {
            ImageCheck = Judge(_inspection);
        }
    }

    /// <summary>루팅 단계가 만든 파일이 그대로인지 본다. 아니면 알리지 않고 고르지 않은 것으로 둔다.</summary>
    private async Task InspectAutoAsync(ConvertedImage image, CancellationToken cancellation)
    {
        var result = await Context.Engine.QueryAsync(EngineCommand.Query("image inspect", $"--file={image.Path}"), cancellation);
        if (cancellation.IsCancellationRequested
            || !result.IsDone
            || ImageInspection.Read(result) is not { } inspection
            || !string.Equals(inspection.Sha256, image.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            ClearImage();
            return;
        }

        SetInspection(inspection with { PathBuild = image.PathBuild });
    }

    /// <summary><see cref="ImagePath"/>를 검사한다.</summary>
    private async Task InspectAsync(CancellationToken cancellation)
    {
        ImageCheck = ImageCheckState.Checking;
        var result = await RunCommandAsync(EngineCommand.Query("image inspect", $"--file={ImagePath}"), cancellation);
        if (cancellation.IsCancellationRequested)
        {
            return;
        }

        if (!result.IsDone || ImageInspection.Read(result) is not { } inspection)
        {
            _imageFailureKey = RunFailure.BodyKey(result.Reason) ?? "unroot.image.check.changed";
            ImageCheck = ImageCheckState.CheckFailed;
            return;
        }

        // 변환한 파일이 있는 작업 폴더의 경로는 펌웨어 폴더가 아니다.
        SetInspection(_sourceName is null ? inspection : inspection with { PathBuild = _sourceBuild });
    }

    private void SetInspection(ImageInspection inspection)
    {
        _inspection = inspection;
        ImageCheck = Judge(inspection);
    }

    /// <summary><c>V03-05-002</c>의 '검사 규칙'. 처음 맞는 것 하나를 고른다.</summary>
    private ImageCheckState Judge(ImageInspection image)
    {
        if (!image.IsBootImage)
        {
            return ImageCheckState.NotImage;
        }

        if (BootImage.IsOtherPartition(SelectedPartition!, image.HasKernel))
        {
            return ImageCheckState.WrongPartition;
        }

        if (image.HasMagisk == true || Path.GetFileName(ImagePath)!.Contains("magisk", StringComparison.OrdinalIgnoreCase))
        {
            return ImageCheckState.Magisk;
        }

        if (image.MatchesAvbHash == false || image.IsAvbSigned == false)
        {
            return ImageCheckState.Modified;
        }

        var hasSameFirmware = IsSameFirmware(image);
        if (hasSameFirmware == false)
        {
            return ImageCheckState.FirmwareWarning;
        }

        if (!HasPartitionName(ImagePath!))
        {
            return ImageCheckState.NameWarning;
        }

        if (hasSameFirmware is null || image.MatchesAvbHash is null || image.IsAvbSigned is null)
        {
            return ImageCheckState.Unverified;
        }

        return _sourceName is not null ? ImageCheckState.Converted : ImageCheckState.Ok;
    }

    /// <summary>
    /// 이미지와 기기의 펌웨어를 비교한다. 기기에서 고른 파티션의 순정 해시를 읽었으면 그것으로 보고, 아니면 빌드 번호와
    /// 보안 패치 날짜로 본다. 비교할 값이 없으면 null이다.
    /// </summary>
    private bool? IsSameFirmware(ImageInspection image)
    {
        var expected = BootInspection?.Partitions.FirstOrDefault(item => item.Partition == SelectedPartition)?.Expected;
        if (expected is not null && image.AvbDigest is not null)
        {
            return string.Equals(expected, image.AvbDigest, StringComparison.OrdinalIgnoreCase);
        }

        var hasSamePatch = IsSamePatch(image.SecurityPatch, _devicePatch);
        bool? hasSameBuild = image.PathBuild is null || _deviceBuild is null
            ? null
            : string.Equals(image.PathBuild, _deviceBuild, StringComparison.OrdinalIgnoreCase);
        return hasSamePatch == false || hasSameBuild == false ? false : hasSamePatch ?? hasSameBuild;
    }

    /// <summary>보안 패치 날짜를 비교한다. 이미지에서 연월까지만 읽었으면 연월만 본다.</summary>
    private static bool? IsSamePatch(string? image, string? device) =>
        image is null || device is null ? null : device.StartsWith(image, StringComparison.Ordinal);

    /// <summary><see cref="ImagePath"/>의 <c>.sin</c>을 변환하고 만든 파일을 검사한다.</summary>
    private async Task ConvertAsync(CancellationToken cancellation)
    {
        ImageCheck = ImageCheckState.Converting;
        var command = EngineCommand.Run(
            "firmware convert-sin", $"--input={ImagePath}", $"--output={WorkFolder}", "--overwrite") with
        {
            History = Session.History(_task),
        };
        var result = await RunCommandAsync(command, cancellation);
        if (cancellation.IsCancellationRequested)
        {
            return;
        }

        if (!result.IsDone || result.DataText("path") is not { } path)
        {
            _imageFailureKey = result.Reason switch
            {
                "save-failed" => "root.convert.failed.copy",
                var reason => RunFailure.BodyKey(reason) ?? "unroot.image.check.convertfailed",
            };
            _failure = new Message(_imageFailureKey);
            ImageCheck = ImageCheckState.ConvertFailed;
            return;
        }

        _sourceName = Path.GetFileName(ImagePath);
        _sourceBuild = result.DataText("pathBuild");
        ImagePath = path;
        await InspectAsync(cancellation);
    }

    /// <summary>필수 프로그램을 확인하고 연결 확인으로 간다.</summary>
    private async Task AcceptImageAsync()
    {
        var isReady = false;
        IsWaitingDependencies = Session.DependencyCheck is { IsCompleted: false };
        await RunWorkAsync(
            async cancellation =>
            {
                isReady = await EnsureDependenciesAsync(cancellation);
                IsWaitingDependencies = false;
            },
            endsQuiet: _ => false);
        if (!isReady)
        {
            if (MissingDependencies.Count > 0)
            {
                await ShowMissingDependenciesAsync();
                NextDeclined?.Invoke();
            }

            return;
        }

        if (!IsLeaving)
        {
            await ConnectAsync(Connection.FindAsync);
        }
    }

    /// <summary>기기를 찾는다. 취소하면 상태 카드를 숨긴 채 머문다.</summary>
    private async Task ConnectAsync(Func<CancellationToken, Task<DeviceInfo?>> find)
    {
        Connection.Start();
        Show(UnrootScreen.S003);
        await ConnectAsync(
            Connection,
            find,
            (device, _) =>
            {
                AcceptDevice(device);
                return Task.CompletedTask;
            },
            () =>
            {
                Connection.Clear();
                Show(UnrootScreen.S003);
            },
            ShowConnectResult);
    }

    private void AcceptDevice(DeviceInfo device)
    {
        _device = device;
        var isFastboot = DeviceModeNames.Parse(device.Mode) == DeviceModes.Fastboot;
        _phaseKey = isFastboot ? WaitingKey : RebootingKey;
        Connection.Succeed(
            isFastboot ? "unroot.connect.ok.body.fastboot" : "unroot.connect.ok.body",
            device.ExpectedPartition is { } expected && expected != SelectedPartition
                ? new Message("common.partition.mismatch.body", new Dictionary<string, object> { ["partition"] = expected })
                : null);
    }

    private void ShowConnectResult()
    {
        _failure = Connection.Title;
        Show(UnrootScreen.S003);
    }

    /// <summary>
    /// 플래싱하기 전에 EFS 업로드가 끝났는지, 되돌릴 파티션이 더 있는지 본다(<c>V03-05-003</c>의 '다음을 누른 뒤의 순서').
    /// 확인하지 못해도 막지 않고 로그에 남긴다.
    /// </summary>
    private async Task PrepareFlashAsync()
    {
        var serial = Session.TargetSerial!;
        if (IsImageAutoSelected && Session.ConvertedImage?.Serial != serial)
        {
            ClearImage();
            ImageCheck = ImageCheckState.OtherDevice;
            Connection.Clear();
            ShowImage();
            return;
        }

        if (_hasWrittenSlot)
        {
            // 이미 언루팅을 마쳐야 하는 기기다.
            await FlashAsync([]);
            return;
        }

        List<string> notes = [];
        EfsWarning? warning = null;
        var isCancelled = false;
        await RunWorkAsync(
            async cancellation =>
            {
                // 묻지 않고 취소할 수 있는 짧은 조회다.
                warning = await FindEfsWarningAsync(serial, notes, cancellation);
                isCancelled = cancellation.IsCancellationRequested;
            },
            endsQuiet: _ => false);
        if (isCancelled || IsLeaving)
        {
            return;
        }

        switch (warning is null || warning == _acceptedWarning
            ? EfsWarningChoice.Continue
            : await Context.Dialogs.ShowEfsWarningAsync(warning))
        {
            case EfsWarningChoice.Continue:
                break;
            case EfsWarningChoice.GoToEfs:
                await Host.OpenStepAsync(3);
                return;
            default:
                NextDeclined?.Invoke();
                return;
        }

        if (!await InspectBootAsync(serial, notes))
        {
            return;
        }

        if (NeedsFirmwareConsent)
        {
            _acceptedWarning = warning;
            Connection.Clear();
            ShowImage();
            return;
        }

        if (_othersAcceptedPartition != SelectedPartition
            && OtherPartitions(BootState.Modified) is { Count: > 0 } others)
        {
            if (!await Context.Dialogs.ConfirmUnrootOthersAsync(SelectedPartition!, others))
            {
                NextDeclined?.Invoke();
                return;
            }

            _othersAcceptedPartition = SelectedPartition;
        }

        await FlashAsync(notes);
    }

    /// <summary>
    /// 기기가 ADB로 연결되어 있고 앞서 끝난 결과가 없으면 루트로 파티션을 읽고, 읽은 펌웨어와 이미지를 다시 비교한다.
    /// </summary>
    /// <returns>취소했거나 단계를 떠나면 false. 읽지 못한 것은 <paramref name="notes"/>에 남기고 true다.</returns>
    private async Task<bool> InspectBootAsync(string serial, List<string> notes)
    {
        if (BootInspection is null && DeviceModeNames.Parse(_device!.Mode) == DeviceModes.Adb)
        {
            EngineResult? result = null;
            await RunWorkAsync(async cancellation =>
            {
                AnnounceAutoSwitch();
                IsPrechecking = true;
                var answer = await RunCommandAsync(
                    EngineCommand.Run("boot inspect", $"--serial={serial}"), cancellation);

                // 이동할지 묻는 동안 끝났으면 답을 기다린다. 이어서 띄우는 대화상자가 그 물음을 닫지 않게 한다.
                await WaitForAnswerAsync(cancellation);
                AnnounceAutoSwitch();
                IsPrechecking = false;
                result = cancellation.IsCancellationRequested ? null : answer;
            });
            if (result is null || IsLeaving)
            {
                return false;
            }

            _lastInspection = BootInspection.FromResult(result);
            BootInspection = result.IsDone ? _lastInspection : null;
            ShowFirmware(_lastInspection.Build ?? _deviceBuild, _lastInspection.SecurityPatch ?? _devicePatch);
        }

        if (BootInspection is null || OtherPartitions(BootState.Unknown).Count > 0)
        {
            notes.Add(PartitionsUnknownKey);
        }

        return true;
    }

    /// <summary>고른 파티션을 뺀, 그 상태로 확인한 파티션.</summary>
    private IReadOnlyList<string> OtherPartitions(BootState state) =>
    [
        .. (BootInspection?.Partitions ?? [])
            .Where(item => item.State == state && item.Partition != SelectedPartition)
            .Select(item => item.Partition),
    ];

    /// <param name="notes">확인하지 못한 것을 로그와 작업 기록에 남길 문자열 키.</param>
    private async Task<EfsWarning?> FindEfsWarningAsync(string serial, List<string> notes, CancellationToken cancellation)
    {
        EngineResult? history;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
        {
            var query = Context.Engine.QueryAsync(EngineCommand.Query("history efs-status", $"--serial={serial}"), limit.Token);
            var isLate = await Task.WhenAny(query, Task.Delay(HistoryLimit, cancellation)) != query
                && !cancellation.IsCancellationRequested;
            limit.Cancel();

            // 취소에 답하지 않는 엔진은 몇 초 뒤에야 끝나므로 제한 시간을 넘겼으면 끝나기를 기다리지 않는다.
            history = isLate ? null : await query;
        }

        if (history is not { IsDone: true })
        {
            notes.Add("unroot.efscheck.log.unavailable");
        }
        else if (history.DataValue("record") is { ValueKind: JsonValueKind.Object } record)
        {
            var reason = Text(record, "reason") == "interrupted" ? EfsWarningReason.Interrupted : EfsWarningReason.Disconnected;
            var startedAt = DateTimeOffset.TryParse(
                Text(record, "startedAt"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : (DateTimeOffset?)null;
            return new EfsWarning(reason, Text(record, "model"), Text(record, "maskedSerial") ?? string.Empty, startedAt);
        }

        var diag = await RunCommandAsync(EngineCommand.Query("efs diag-setting", $"--serial={serial}"), cancellation);
        switch (diag.IsDone ? diag.DataText("setting") : null)
        {
            case "on":
                return new EfsWarning(
                    EfsWarningReason.DiagSetting, _device?.ModelName ?? _device?.ModelCode, _device?.MaskedSerial ?? string.Empty, null);
            case "off":
                return null;
            default:
                notes.Add("unroot.efscheck.log.diagunknown");
                return null;
        }

        static string? Text(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private void ShowPhase(string key)
    {
        _phaseKey = key;
        SetRunMessage(PartitionMessage(key));
        OnPropertyChanged(nameof(StopKind));
        StopCommand.NotifyCanExecuteChanged();
    }

    private void FollowFlash(EngineEvent message)
    {
        FollowWrite(message, FlashSlots.StepKey);
        var phase = message is StepEvent { IsStart: true } step
            ? step.NameKey switch
            {
                RebootFastbootStep => RebootingKey,
                "common.step.wait" or "common.step.recheck" => WaitingKey,
                FlashSlots.StepKey => FlashingKey,
                RebootSystemStep => RestartingKey,
                _ => null,
            }
            : null;
        if (phase is not null && phase != _phaseKey)
        {
            ShowPhase(phase);
        }
    }

    private async Task FlashAsync(IReadOnlyList<string> notes)
    {
        var serial = Session.TargetSerial!;
        Func<CancellationToken, Task<DeviceInfo?>>? reconnect = null;
        _acceptedWarning = null;
        if (_othersAcceptedPartition == SelectedPartition)
        {
            notes = [.. notes, "unroot.others.log.accepted"];
        }

        LogLines.Clear();
        ShowPhase(_phaseKey == RebootingKey ? RebootingKey : WaitingKey);
        Show(UnrootScreen.S004);
        await RunWorkAsync(async cancellation =>
        {
            var command = EngineCommand.Run(
                "run flash",
                $"--serial={serial}",
                $"--partition={SelectedPartition}",
                "--slots=a,b",
                $"--file={ImagePath}",
                $"--expect-sha256={ImageSha256}",
                "--reboot-first",
                "--reboot-after",
                "--yes") with
            {
                History = Session.History(_task) with { Notes = notes },
            };
            var result = await RunCommandAsync(command, cancellation, received: FollowFlash);
            SetHistoryUnsaved(result.HasWarning("history-unsaved"));
            AnnounceAutoSwitch();
            reconnect = ShowFlashResult(serial, result);
        });

        if (reconnect is not null && !IsLeaving)
        {
            await ConnectAsync(reconnect);
        }
    }

    /// <summary><c>run flash</c>의 결과로 갈 화면을 정한다(<c>V03-05-004</c>의 표).</summary>
    /// <returns>연결 확인부터 다시 해야 하면 기기를 찾는 방법. 아니면 null.</returns>
    private Func<CancellationToken, Task<DeviceInfo?>>? ShowFlashResult(string serial, EngineResult result)
    {
        var slots = FlashSlots.Read(result);
        Session.TrackFlash(serial, slots);
        _hasWrittenSlot |= slots.HasWritten;
        _hasFinishedSlot |= slots.Written is not null;
        if (slots.IsComplete)
        {
            ShowFlashed(serial, result);
            return null;
        }

        switch (result)
        {
            case { Exit: EngineExit.Cancelled } when !slots.HasWritten:
                Connection.Start();
                Show(UnrootScreen.S003);
                return result.HasDone(RebootFastbootStep) ? Connection.FindReconnectedAsync : Connection.FindAsync;
            case { Exit: EngineExit.Cancelled }:
                ShowFailure(PartitionMessage(StoppedKey), slots.IsPartial);
                break;
            case { Reason: "device-other-serial" }:
            case { Reason: "recheck" } when result.DataText("mismatch") == "serial":
                Connection.Fail("common.device.changed.body");
                ShowConnectResult();
                break;
            case { Reason: "recheck" } when result.DataText("mismatch") == "mode":
                Connection.Start();
                Show(UnrootScreen.S003);
                return Connection.FindAsync;
            case { Reason: "recheck" } when result.DataText("mismatch") == "file":
                ImageCheck = ImageCheckState.Changed;
                ShowImage();
                break;
            default:
                ShowFailure(
                    PartitionMessage(FailureKey(result, slots)), slots.IsPartial, IsUnsure(result.Reason) && slots.HasWritten);
                break;
        }

        return null;
    }

    private static bool IsUnsure(string? reason) => reason is "timeout" or "device-lost" or EngineResult.EngineExitReason;

    private static string FailureKey(EngineResult result, FlashSlots slots)
    {
        if (RunFailure.BodyKey(result.Reason) is { } key)
        {
            return key;
        }

        return result.Reason switch
        {
            "device-not-found" => "unroot.flash.nofastboot.body",
            "partition-check" => "common.flash.error.partition",
            _ when result.Items.Any(item => item is { NameKey: RebootFastbootStep, Status: "failed" }) => "unroot.flash.rebootfailed.body",
            _ when slots.Written is not null => "common.flash.partial.body",
            _ => "common.flash.failed.body",
        };
    }

    private void ShowFailure(Message message, bool isPartial, bool isIncomplete = false)
    {
        (_isPartlyFlashed, _isIncomplete, _failure) = (isPartial, isIncomplete, message);
        SetRunMessage(message);
        Show(UnrootScreen.S006);
    }

    private void ShowFlashed(string serial, EngineResult result)
    {
        _isNotStock = false;
        _notice = result.IsDone ? (StatusLineKind.Running, new Message("unroot.verify.wait"))
            : result.Exit == EngineExit.Cancelled ? (StatusLineKind.Warning, new Message("unroot.done.stopped"))
            : !result.HasDone(RebootSystemStep) ? (StatusLineKind.Warning, new Message("unroot.done.rebootfailed"))
            : null;
        HasWritten = false;
        Session.SetResult(Number, WizardStepState.Done);

        // 저장하는 동안 완료 화면을 늦추지 않는다. 떠나거나 창을 닫을 때 세션이 끝나기를 기다린다.
        _ = Session.CloseHistoryAsync("done", new Message(DoneKey));
        SetRunMessage(new Message(DoneKey));
        Show(UnrootScreen.S005);
        if (result.IsDone)
        {
            _ = RunInBackgroundAsync(cancellation => VerifyBootAsync(serial, cancellation));
        }
    }

    /// <summary>재부팅한 기기가 순정 이미지로 부팅했는지 본다. 결과를 기다리지 않고 떠날 수 있다.</summary>
    private async Task VerifyBootAsync(string serial, CancellationToken cancellation)
    {
        var result = await Context.Engine.QueryAsync(
            EngineCommand.Query("boot check", $"--serial={serial}", "--wait=180"), cancellation);
        if (cancellation.IsCancellationRequested)
        {
            return;
        }

        switch (BootCheck.FromResult(result).State)
        {
            case BootState.Stock:
                _notice = (StatusLineKind.Done, new Message("unroot.verify.stock"));
                break;
            case BootState.Modified:
                (_isNotStock, _notice) = (true, null);
                Session.FailFinished(Number);
                SetRunMessage(new Message(NotStockKey));
                OnPropertyChanged(nameof(RunStatusKind));
                break;
            default:
                _notice = (StatusLineKind.Waiting, new Message("unroot.verify.unknown"));
                break;
        }

        NotifyRunNotice();
    }

    /// <summary><c>image inspect</c>의 결과. 읽지 못한 값은 null이다.</summary>
    /// <param name="MatchesAvbHash">이미지에 적힌 해시와 내용이 같다.</param>
    /// <param name="IsAvbSigned">서명이 이미지 안의 공개 키로 맞는다.</param>
    /// <param name="AvbDigest">이미지에 적힌 순정 내용의 SHA-256.</param>
    private sealed record ImageInspection(
        bool IsBootImage,
        bool? HasKernel,
        bool? HasMagisk,
        bool? MatchesAvbHash,
        bool? IsAvbSigned,
        string? AvbDigest,
        string? SecurityPatch,
        string? PathBuild,
        string Sha256)
    {
        public static ImageInspection? Read(EngineResult result) => result.DataText("sha256") is { } hash
            ? new ImageInspection(
                result.DataFlag("isBootImage") == true,
                result.DataFlag("hasKernel"),
                result.DataFlag("magisk"),
                result.DataFlag("avbHashMatch"),
                result.DataFlag("avbSigned"),
                result.DataText("avbDigest"),
                result.DataText("securityPatch"),
                result.DataText("pathBuild"),
                hash)
            : null;
    }
}
