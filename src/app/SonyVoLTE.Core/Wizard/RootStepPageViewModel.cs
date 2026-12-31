using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>루팅의 화면. 이름 뒤의 숫자는 <c>V03-03</c>의 화면 번호다. <c>V03-03-014</c>와 <c>V03-03-027</c>은 대화상자라 없다.</summary>
public enum RootScreen
{
    S004,
    S005,
    S006,
    S007,
    S008,
    S009,
    S010,
    S011,
    S012,
    S013,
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
    S028,
    S029,
}

/// <summary>루팅에 쓰는 파티션.</summary>
public enum BootPartition
{
    InitBoot,
    Boot,
}

/// <summary><c>V03-03-023</c>에서 다시 시도할 작업.</summary>
public enum RootFailure
{
    Reboot,
    Flash,
}

/// <summary>2단계 루팅(V03-03).</summary>
public sealed partial class RootStepPageViewModel : WizardStepViewModel
{
    private readonly string _task = WizardSession.StepName(2);

    // 5단계 화면으로 돌아오면 앞서 보인 로그를 다시 보이므로 7단계와 나눠 둔다.
    private readonly ObservableCollection<LogLine> _transferLog = [];
    private readonly ObservableCollection<LogLine> _flashLog = [];

    // 실패 화면에서 앞 화면으로 돌아간 뒤 떠나도 실패한 이유를 작업 기록에 남긴다.
    private Message? _failure;

    public RootStepPageViewModel(WizardContext context)
        : base(2, context)
    {
        Connection = new DeviceConnection(
            context, _task, DeviceModes.Adb, (command, cancellation, received) => RunCommandAsync(command, cancellation, received: received));
        Connection.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Card));
        ShowBar();
    }

    [ObservableProperty]
    public partial RootScreen CurrentScreen { get; private set; }

    public override string ScreenId => "V03-03-" + CurrentScreen.ToString()[1..];

    public string Title => Strings.Get(WizardSession.StepNameKey(2));

    public string Subtitle => Strings.Get(CurrentScreen switch
    {
        RootScreen.S004 => "common.wizard.sub.intro",
        RootScreen.S005 => "root.partition.subtitle",
        RootScreen.S006 or RootScreen.S007 or RootScreen.S008 or RootScreen.S024 => "root.convert.subtitle",
        RootScreen.S009 or RootScreen.S010 or RootScreen.S011 or RootScreen.S012 => "common.wizard.sub.connect",
        RootScreen.S013 or RootScreen.S015 or RootScreen.S025 => "root.transfer.subtitle",
        RootScreen.S016 or RootScreen.S017 or RootScreen.S018 or RootScreen.S019
            or RootScreen.S026 or RootScreen.S028 or RootScreen.S029 => "root.patched.subtitle",
        _ => "root.flash.subtitle",
    });

    public override StopKind? StopKind =>
        CurrentScreen is RootScreen.S013 or RootScreen.S021 && RunningKind != EngineTaskKind.None ? Controls.StopKind.Task : null;

    /// <summary>고른 파티션. 바꾸면 이 파티션으로 고른 파일을 모두 버린다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial BootPartition? SelectedPartition { get; set; }

    /// <summary>엔진과 파일 이름에 쓰는 파티션 이름.</summary>
    public string Partition => SelectedPartition == BootPartition.Boot ? "boot" : "init_boot";

    public DeviceConnection Connection { get; }

    /// <summary>이번 단계 실행에서 확인한 기기.</summary>
    public DeviceInfo? Device { get; private set; }

    /// <summary>3단계를 건너뛰고 패치한 파일을 바로 골랐다.</summary>
    public bool SkippedConvert { get; private set; }

    public RootFailure LastFailure { get; private set; }

    /// <summary>고른 파일을 바꿀 수 있다. 가져올 기기나 파일을 묻는 동안은 실행 중인 명령이 없어도 바꾸지 못한다.</summary>
    public bool IsFileEditable => RunningKind == EngineTaskKind.None && !IsLeaving && CurrentScreen != RootScreen.S026;

    /// <summary>3단계와 6단계의 상태 카드. 없으면 null.</summary>
    public StatusCardState? Card => CurrentScreen switch
    {
        RootScreen.S007 => new StatusCardState(
            StatusCardKind.Running,
            Strings.Get("root.convert.running.title"),
            Strings.Format("root.convert.running.body", "file", FileName(SinPath))),
        RootScreen.S008 => new StatusCardState(
            StatusCardKind.Done,
            Strings.Get("root.convert.done.title"),
            Strings.Format("root.convert.done.body", "path", ConvertedImage?.Path ?? string.Empty)),
        RootScreen.S024 => new StatusCardState(
            StatusCardKind.Failed, Strings.Get("root.convert.failed.title"), Strings.Format(_convertFailure!)),
        RootScreen.S017 => ConnectionCard(StatusCardKind.Running),
        RootScreen.S018 => ConnectionCard(StatusCardKind.Done) with { Body = $"{Connection.StatusBody}\n{TargetText}" },
        RootScreen.S019 => ConnectionCard(
            Connection.State == DeviceConnectState.OtherMode ? StatusCardKind.Warning : StatusCardKind.Failed),
        RootScreen.S026 => FetchingCard,
        RootScreen.S028 => FetchedCard,
        RootScreen.S029 => FetchFailedCard,
        _ => null,
    };

    public StatusLineKind RunStatusKind => CurrentScreen switch
    {
        // 5단계는 Magisk를 설치할지 묻는 동안, 7단계는 기기 화면을 확인하는 동안 기다린다.
        RootScreen.S013 or RootScreen.S020 when RunningKind == EngineTaskKind.None => StatusLineKind.Waiting,
        RootScreen.S015 or RootScreen.S022 => StatusLineKind.Done,
        RootScreen.S023 when _isPartlyFlashed => StatusLineKind.Warning,
        RootScreen.S023 or RootScreen.S025 => StatusLineKind.Failed,
        _ => StatusLineKind.Running,
    };

    /// <summary>같은 하위 단계의 실행 화면이 쓰는 문구. 화면이 바뀌어도 로그 상자가 움직이지 않게 높이를 잡는다.</summary>
    public IReadOnlyList<string> RunTexts =>
        [.. (CurrentScreen is RootScreen.S013 or RootScreen.S015 or RootScreen.S025 ? TransferTexts : FlashTexts).Select(Strings.Format)];

    public override string? RunAppendedText
    {
        get
        {
            string?[] lines =
            [
                CurrentScreen == RootScreen.S020 ? Strings.Get("common.reboot.driver.note") : null,
                _isFlashIncomplete && CurrentScreen == RootScreen.S023 ? Strings.Get("common.flash.incomplete.body") : null,
                base.RunAppendedText,
            ];
            var shown = lines.OfType<string>().ToList();
            return shown.Count > 0 ? string.Join('\n', shown) : null;
        }
    }

    protected override bool IsRunFinished =>
        CurrentScreen is RootScreen.S015 or RootScreen.S022 or RootScreen.S023 or RootScreen.S025;

    protected override bool HasChangedDevice => HasWritten && _hasChangedSlot;

    protected override string LeaveOutcome => CurrentScreen switch
    {
        _ when HasWritten && _hasWrittenSlot => "partial",
        RootScreen.S012 or RootScreen.S019 or RootScreen.S023 or RootScreen.S024 or RootScreen.S025 or RootScreen.S029 => "failed",
        _ => base.LeaveOutcome,
    };

    protected override Message? LeaveMessage => LeaveOutcome == "cancelled" ? null : _failure;

    protected override void ShowBar()
    {
        Tertiary = CurrentScreen is RootScreen.S006 or RootScreen.S007
            ? new BottomBarButton(Strings.Get("common.button.skip"), SkipCommand)
            : null;
        Secondary = CurrentScreen switch
        {
            RootScreen.S004 => new BottomBarButton(Strings.Get("common.button.skip"), SkipCommand),
            RootScreen.S013 or RootScreen.S015 or RootScreen.S021 or RootScreen.S022 => null,
            _ => new BottomBarButton(Strings.Get("common.button.prev"), PreviousCommand),
        };
        Primary = CurrentScreen switch
        {
            RootScreen.S010 or RootScreen.S017 => new BottomBarButton(Strings.Get("common.device.cancel"), CancelConnectCommand),
            RootScreen.S026 => new BottomBarButton(Strings.Get("root.fetch.cancel"), CancelFetchCommand),
            RootScreen.S012 or RootScreen.S019 when Connection.State == DeviceConnectState.OtherMode =>
                new BottomBarButton(Strings.Get("common.device.reboot"), RebootToAndroidCommand, IsAccent: true),
            RootScreen.S012 or RootScreen.S019 or RootScreen.S023 or RootScreen.S024 or RootScreen.S025 =>
                new BottomBarButton(Strings.Get("common.button.retry"), RetryCommand, IsAccent: true),
            RootScreen.S013 or RootScreen.S021 => new BottomBarButton(Strings.Get("common.button.stop"), StopCommand),
            RootScreen.S022 => new BottomBarButton(Strings.Get("common.button.nextstep"), NextCommand, IsAccent: true),
            _ => new BottomBarButton(Strings.Get("common.button.next"), NextCommand, IsAccent: true),
        };
    }

    protected override void OnTaskChanged()
    {
        NotifyCommands();
        OnPropertyChanged(nameof(IsFileEditable));
        OnPropertyChanged(nameof(RunStatusKind));
        OnPropertyChanged(nameof(StopKind));
    }

    partial void OnSelectedPartitionChanged(BootPartition? value)
    {
        SinPath = null;
        _sinCheck = null;
        ConvertedImage = null;
        ClearPatched();
        OnPropertyChanged(string.Empty);
    }

    private static string FileName(string? path) => Path.GetFileName(path) ?? string.Empty;

    private static Message Text(string key, params (string Name, object Value)[] args) =>
        new(key, args.ToDictionary(arg => arg.Name, arg => arg.Value));

    private void Show(RootScreen screen, Message? runMessage = null)
    {
        if (runMessage is not null)
        {
            SetRunMessage(runMessage);
        }

        LogLines = screen is RootScreen.S013 or RootScreen.S015 or RootScreen.S025 ? _transferLog : _flashLog;
        AnnouncesCard = true;
        CurrentScreen = screen;
        ShowBar();
        NotifyCommands();
        OnPropertyChanged(string.Empty);
    }

    private void NotifyCommands()
    {
        SkipCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        RebootToAndroidCommand.NotifyCanExecuteChanged();
        CancelConnectCommand.NotifyCanExecuteChanged();
        CancelFetchCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        BrowseSinCommand.NotifyCanExecuteChanged();
        SetSinFileCommand.NotifyCanExecuteChanged();
        BrowsePatchedCommand.NotifyCanExecuteChanged();
        SetPatchedFileCommand.NotifyCanExecuteChanged();
        FetchPatchedCommand.NotifyCanExecuteChanged();
    }

    private bool CanSkip() =>
        !IsLeaving && RunningKind == EngineTaskKind.None && CurrentScreen is RootScreen.S004 or RootScreen.S006;

    [RelayCommand(CanExecute = nameof(CanSkip))]
    private Task SkipAsync()
    {
        if (CurrentScreen == RootScreen.S006)
        {
            SkippedConvert = true;
            ShowPatchedStart();
            return Task.CompletedTask;
        }

        SkipStep();
        return Host.OpenStepAsync(Number + 1);
    }

    private bool CanGoBack() =>
        !IsLeaving
        && RunningKind != EngineTaskKind.Write
        && CurrentScreen is not (RootScreen.S004 or RootScreen.S013 or RootScreen.S015 or RootScreen.S021 or RootScreen.S022);

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private async Task PreviousAsync()
    {
        // 묻는 동안 작업이 끝나 화면이 바뀌어도 처음 누른 화면의 앞으로 간다.
        var from = CurrentScreen;
        if (!await Context.Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Previous))
        {
            return;
        }

        await CancelRunningAsync();
        if (RunningKind == EngineTaskKind.Write)
        {
            // 취소가 닿기 전에 재부팅을 시작했다.
            return;
        }

        switch (from)
        {
            case RootScreen.S005:
                Show(RootScreen.S004);
                break;
            case RootScreen.S006 or RootScreen.S007 or RootScreen.S008 or RootScreen.S024:
                Show(RootScreen.S005);
                break;
            case RootScreen.S009 or RootScreen.S010 or RootScreen.S011 or RootScreen.S012:
                Connection.Clear();
                Show(RootScreen.S008);
                break;
            case RootScreen.S025:
                ShowConnectStart();
                break;
            case RootScreen.S020 or RootScreen.S023:
                ShowPatchedStart();
                break;
            case var _ when SkippedConvert:
                Connection.Clear();
                Show(RootScreen.S006);
                break;
            default:
                Connection.Clear();
                ShowTransferDone();
                break;
        }
    }

    private bool CanGoNext() => !IsLeaving && RunningKind == EngineTaskKind.None && CurrentScreen switch
    {
        RootScreen.S005 => SelectedPartition is not null,
        RootScreen.S006 => IsSinReady,
        RootScreen.S016 or RootScreen.S029 => IsPatchedReady,
        RootScreen.S004 or RootScreen.S008 or RootScreen.S009 or RootScreen.S011 or RootScreen.S015
            or RootScreen.S018 or RootScreen.S020 or RootScreen.S022 or RootScreen.S028 => true,
        _ => false,
    };

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        switch (CurrentScreen)
        {
            case RootScreen.S004:
                Show(RootScreen.S005);
                break;
            case RootScreen.S005:
                Session.LastPartition = Partition;
                ConvertedImage = null;
                Show(RootScreen.S006);
                break;
            case RootScreen.S006:
                await ConvertAsync();
                break;
            case RootScreen.S008 when !Context.Desktop.CanRead(ConvertedImage!.Path):
                ShowMissingSin();
                break;
            case RootScreen.S008:
                ShowConnectStart();
                break;
            case RootScreen.S009 or RootScreen.S016 or RootScreen.S028 or RootScreen.S029:
                await ConnectAsync(Connection.FindAsync);
                break;
            case RootScreen.S011:
                await TransferAsync();
                break;
            case RootScreen.S015:
                ShowPatchedStart();
                break;
            case RootScreen.S018:
                await RebootToFastbootAsync();
                break;
            case RootScreen.S020:
                await FlashAsync();
                break;
            case RootScreen.S022:
                await Host.OpenStepAsync(Number + 1);
                break;
        }
    }

    private bool CanRetry() => !IsLeaving && RunningKind == EngineTaskKind.None && CurrentScreen switch
    {
        RootScreen.S012 => Connection.State == DeviceConnectState.Failed,
        RootScreen.S019 => Connection.State == DeviceConnectState.Failed && IsPatchedReady,
        RootScreen.S024 => IsSinReady,
        RootScreen.S023 or RootScreen.S025 => true,
        _ => false,
    };

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private async Task RetryAsync()
    {
        switch (CurrentScreen)
        {
            case RootScreen.S024:
                await ConvertAsync();
                break;
            case RootScreen.S023 when LastFailure == RootFailure.Reboot:
                await RebootToFastbootAsync();
                break;
            case RootScreen.S023:
                _flashLog.Clear();
                await FlashAsync();
                break;
            default:
                await ConnectAsync(Connection.FindAsync);
                break;
        }
    }

    private bool CanStop() =>
        !IsLeaving && !IsStopping && RunningKind != EngineTaskKind.None && CurrentScreen is RootScreen.S013 or RootScreen.S021;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Stop() => StopAsync();
}
