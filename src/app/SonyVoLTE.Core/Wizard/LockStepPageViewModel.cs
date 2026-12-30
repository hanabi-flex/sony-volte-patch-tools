using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>부트로더 락의 화면. 이름 뒤의 숫자는 <c>V03-06</c>의 화면 번호다.</summary>
public enum LockScreen
{
    S001,
    S002,
    S003,
    S004,
    S005,
    S006,
}

/// <summary>5단계 부트로더 락(V03-06).</summary>
public sealed partial class LockStepPageViewModel : WizardStepViewModel
{
    private const string LockKey = "common.step.lock";
    private const string RebootKey = "common.reboot.bootloader.body";
    private const string RunKey = "lock.run.body";
    private const string DoneKey = "lock.done.body";
    private const string FailedKey = "lock.failed.body";
    private const string NoDeviceKey = "lock.failed.nodevice";

    private readonly string _task = WizardSession.StepName(5);
    private Message? _failure;
    private bool _isRebootUnsaved;

    // 마쳤지만 재부팅하지 못한 까닭. 상태 줄과 로그에 같은 문구를 보인다.
    private string? _rebootNoteKey;

    public LockStepPageViewModel(WizardContext context)
        : base(5, context)
    {
        Connection = new DeviceConnection(
            context, _task, DeviceModes.Adb, (command, cancellation, received) => RunCommandAsync(command, cancellation, received: received));
        SetRunMessage(new Message(RebootKey));
        ShowBar();
    }

    /// <summary>
    /// 락 차단이나 순정 상태 미확인을 닫고 연결 확인에 머문다. 조회하는 동안 <c>다음</c>이 꺼져 포커스가 옮겨졌다.
    /// </summary>
    public event Action? NextDeclined;

    [ObservableProperty]
    public partial LockScreen CurrentScreen { get; private set; }

    public override string ScreenId => "V03-06-" + CurrentScreen.ToString()[1..];

    public string Title => Strings.Get(WizardSession.StepNameKey(5));

    public string Subtitle => Strings.Get(CurrentScreen switch
    {
        LockScreen.S001 => "common.wizard.sub.intro",
        LockScreen.S002 => "lock.connect.subtitle",
        _ => "lock.run.subtitle",
    });

    public override bool MovesConsentToBody => ConsentText is not null;

    public override StopKind? StopKind => CurrentScreen == LockScreen.S004 ? Controls.StopKind.Task : null;

    /// <summary>이번 실행에서 루팅을 완료했는데 언루팅은 완료하지 않았다.</summary>
    public bool ShowUnrootPending =>
        Session.Results[1].State == WizardStepState.Done && Session.Results[3].State != WizardStepState.Done;

    public DeviceConnection Connection { get; }

    public StatusLineKind RunStatusKind => CurrentScreen switch
    {
        LockScreen.S003 when RunningKind == EngineTaskKind.None => StatusLineKind.Waiting,
        LockScreen.S005 => _rebootNoteKey is null ? StatusLineKind.Done : StatusLineKind.Warning,
        LockScreen.S006 => StatusLineKind.Failed,
        _ => StatusLineKind.Running,
    };

    public override string? RunAppendedText
    {
        get
        {
            var key = CurrentScreen switch
            {
                LockScreen.S003 => "common.reboot.driver.note",
                LockScreen.S005 => _rebootNoteKey,
                _ => null,
            };
            var note = key is null ? null : Strings.Get(key);
            return note is not null && base.RunAppendedText is { } unsaved ? $"{note}\n{unsaved}" : note ?? base.RunAppendedText;
        }
    }

    /// <summary>실행 화면 넷이 쓰는 문구. 화면이 바뀌어도 로그 상자가 움직이지 않게 높이를 잡는다.</summary>
    public IReadOnlyList<string> RunTexts =>
        [.. new[] { RebootKey, RunKey, DoneKey, FailedKey, NoDeviceKey }.Concat(DriverConsent.RunTextKeys).Select(Strings.Get)];

    protected override bool IsRunFinished => CurrentScreen is LockScreen.S005 or LockScreen.S006;

    protected override string LeaveOutcome =>
        CurrentScreen == LockScreen.S006 || (CurrentScreen == LockScreen.S002 && Connection.State == DeviceConnectState.Failed)
            ? "failed"
            : base.LeaveOutcome;

    protected override Message? LeaveMessage => LeaveOutcome == "failed" ? _failure : null;

    /// <summary>설치를 마치고 돌아온 것도 연결 확인 화면에 들어온 것이다.</summary>
    public override void Resume() => _ = ConnectAsync(Connection.FindAsync);

    protected override void ShowBar()
    {
        ConsentText = CurrentScreen == LockScreen.S001 ? Strings.Get("lock.agree") : null;
        Secondary = CurrentScreen switch
        {
            LockScreen.S001 => new BottomBarButton(Strings.Get("common.button.skip"), SkipCommand),
            LockScreen.S004 or LockScreen.S005 => null,
            _ => new BottomBarButton(Strings.Get("common.button.prev"), PrevCommand),
        };
        Primary = CurrentScreen switch
        {
            LockScreen.S002 => Connection.State switch
            {
                DeviceConnectState.Checking => new BottomBarButton(Strings.Get("common.device.cancel"), CancelCheckCommand),
                DeviceConnectState.Ok => new BottomBarButton(Strings.Get("common.button.next"), NextCommand, IsAccent: true),
                DeviceConnectState.OtherMode =>
                    new BottomBarButton(Strings.Get("common.device.reboot"), RebootToAndroidCommand, IsAccent: true),
                _ => new BottomBarButton(Strings.Get("common.button.retry"), RetryCommand, IsAccent: true),
            },
            LockScreen.S004 => new BottomBarButton(Strings.Get("common.button.stop"), StopCommand),
            LockScreen.S005 => new BottomBarButton(Strings.Get("common.button.result"), NextCommand, IsAccent: true),
            LockScreen.S006 => new BottomBarButton(Strings.Get("common.button.retry"), RetryCommand, IsAccent: true),
            _ => new BottomBarButton(Strings.Get("common.button.next"), NextCommand, IsAccent: true),
        };
    }

    protected override void OnTaskChanged()
    {
        NotifyCommands();
        OnPropertyChanged(nameof(RunStatusKind));
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsConsentChecked))
        {
            NextCommand.NotifyCanExecuteChanged();
        }
    }

    private void Show(LockScreen screen, string? runTextKey = null)
    {
        if (runTextKey is not null)
        {
            SetRunMessage(new Message(runTextKey));
        }

        IsConsentChecked = false;
        CurrentScreen = screen;
        ShowBar();
        NotifyCommands();
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(StopKind));
        OnPropertyChanged(nameof(MovesConsentToBody));
        OnPropertyChanged(nameof(ShowUnrootPending));
        OnPropertyChanged(nameof(RunStatusKind));
        OnPropertyChanged(nameof(RunAppendedText));
    }

    private void NotifyCommands()
    {
        SkipCommand.NotifyCanExecuteChanged();
        PrevCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        CancelCheckCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        RebootToAndroidCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    private bool CanSkip() => !IsLeaving && CurrentScreen == LockScreen.S001;

    [RelayCommand(CanExecute = nameof(CanSkip))]
    private Task SkipAsync()
    {
        SkipStep("done.result.skipped.keepunlock");
        return Host.OpenResultAsync();
    }

    private bool CanGoBack() =>
        !IsLeaving
        && CurrentScreen is LockScreen.S002 or LockScreen.S003 or LockScreen.S006
        && RunningKind != EngineTaskKind.Write
        // 재부팅 명령을 보내기 전에 드라이버를 연결하는 동안은 Read다.
        && !(IsBusy && CurrentScreen == LockScreen.S003);

    // 돌아가면 바로 시작하는 연결 확인 중에도 다시 누를 수 있어야 한다.
    [RelayCommand(CanExecute = nameof(CanGoBack), AllowConcurrentExecutions = true)]
    private async Task PrevAsync()
    {
        if (CurrentScreen != LockScreen.S002)
        {
            await ConnectAsync(Connection.FindAsync);
        }
        else if (await Context.Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Previous))
        {
            await CancelRunningAsync();
            if (RunningKind == EngineTaskKind.Write)
            {
                // 취소가 닿기 전에 재부팅을 시작했다.
                return;
            }

            Connection.Clear();
            Show(LockScreen.S001);
        }
    }

    // 부팅 이미지를 확인하는 동안에는 RunningKind가 None이므로 IsBusy로 막는다.
    private bool CanGoNext() => !IsLeaving && !IsBusy && CurrentScreen switch
    {
        LockScreen.S001 => IsConsentChecked,
        LockScreen.S002 => Connection.State == DeviceConnectState.Ok,
        LockScreen.S003 or LockScreen.S005 => true,
        _ => false,
    };

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private Task NextAsync() => CurrentScreen switch
    {
        LockScreen.S001 => ConnectAsync(Connection.FindAsync),
        LockScreen.S002 => CheckBootAsync(),
        LockScreen.S003 => LockAsync(),
        _ => Host.OpenResultAsync(),
    };

    private bool CanCancelCheck() =>
        !IsLeaving
        && !IsStopping
        && CurrentScreen == LockScreen.S002
        && Connection.State == DeviceConnectState.Checking
        && RunningKind == EngineTaskKind.Read;

    [RelayCommand(CanExecute = nameof(CanCancelCheck))]
    private Task CancelCheckAsync() => CancelRunningAsync();

    private bool CanRetry() =>
        !IsLeaving
        && RunningKind == EngineTaskKind.None
        && (CurrentScreen == LockScreen.S006
            || (CurrentScreen == LockScreen.S002 && Connection.State is DeviceConnectState.Failed or DeviceConnectState.None));

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync() => CurrentScreen == LockScreen.S006 ? LockAsync() : ConnectAsync(Connection.FindAsync);

    private bool CanRebootToAndroid() =>
        !IsLeaving
        && CurrentScreen == LockScreen.S002
        && Connection.State == DeviceConnectState.OtherMode
        && RunningKind == EngineTaskKind.None;

    [RelayCommand(CanExecute = nameof(CanRebootToAndroid))]
    private Task RebootToAndroidAsync() => ConnectAsync(Connection.RebootAndFindAsync);

    private bool CanStop() => !IsLeaving && CurrentScreen == LockScreen.S004 && !IsStopping;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Stop() => StopAsync();

    /// <summary>필수 프로그램을 확인한 뒤 기기를 찾는다. 취소하면 상태 카드를 숨긴 채 머문다.</summary>
    private async Task ConnectAsync(Func<CancellationToken, Task<DeviceInfo?>> find)
    {
        Connection.Start();
        Show(LockScreen.S002);
        await ConnectAsync(
            Connection,
            find,
            (_, _) =>
            {
                Connection.Succeed("lock.connect.ok.body");
                return Task.CompletedTask;
            },
            () =>
            {
                Connection.Clear();
                Show(LockScreen.S002);
            },
            ShowConnectResult);
    }

    private void ShowConnectResult()
    {
        _failure = Connection.Title;
        Show(LockScreen.S002);
    }

    /// <summary>
    /// 순정 이미지로 부팅했는지 본다. 아니면 막고, 알 수 없으면 체크를 받는다. 누를 때마다 새로 하고 묻지 않고 취소할 수 있는 짧은 조회다.
    /// </summary>
    private async Task CheckBootAsync()
    {
        var serial = Session.TargetSerial!;
        BootCheck? check = null;
        await RunWorkAsync(
            async cancellation =>
            {
                var result = await RunCommandAsync(
                    EngineCommand.Query("boot check", $"--serial={serial}"), cancellation);
                check = cancellation.IsCancellationRequested ? null : BootCheck.FromResult(result);
            },
            endsQuiet: _ => false);
        if (check is null || IsLeaving)
        {
            return;
        }

        switch (check.State)
        {
            case BootState.Stock:
                await RebootToBootloaderAsync(serial, BootCheck.StockNote);
                break;
            case BootState.Modified when await Context.Dialogs.ShowLockBlockedAsync(check, offersUnroot: true):
                await Host.OpenStepAsync(4);
                break;
            case BootState.Unknown when await Context.Dialogs.ConfirmLockUnverifiedAsync(check):
                await RebootToBootloaderAsync(serial, BootCheck.AcceptedNote);
                break;
            default:
                NextDeclined?.Invoke();
                break;
        }
    }

    /// <param name="note">로그와 작업 기록의 첫 줄에 남길 문구.</param>
    private Task RebootToBootloaderAsync(string serial, string note)
    {
        Show(LockScreen.S003, RebootKey);
        return RunWorkAsync(async cancellation =>
        {
            var command = EngineCommand.Run("device reboot", $"--serial={serial}", "--to=bootloader", "--yes") with
            {
                Kind = EngineTaskKind.Write,
                History = Session.History(_task) with { Notes = [note] },
            };
            var result = await RunCommandAsync(command, cancellation, received: AddLog);
            _isRebootUnsaved = result.HasWarning("history-unsaved");
            AnnounceAutoSwitch();
            if (!result.IsDone)
            {
                ShowConnectFailure(RunFailure.BodyKey(result.Reason) ?? RunFailure.DeviceBodyKey(result.Reason));
            }
        });
    }

    private void ShowConnectFailure(string bodyKey)
    {
        Connection.Fail(bodyKey);
        ShowConnectResult();
    }

    private async Task LockAsync()
    {
        if (Session.TargetSerial is not { } serial)
        {
            await ConnectAsync(Connection.FindAsync);
            return;
        }

        var needsReconnect = false;
        Show(LockScreen.S004, RunKey);
        await RunWorkAsync(async cancellation =>
        {
            // 재부팅하기 전에 순정으로 확인했거나 체크를 받았다.
            var command = EngineCommand.Run(
                "run lock", $"--serial={serial}", "--reboot-after", "--allow-unverified", "--yes") with
            {
                History = Session.History(_task),
            };
            var result = await RunCommandAsync(command, cancellation, received: message => FollowWrite(message, LockKey));
            SetHistoryUnsaved(_isRebootUnsaved || result.HasWarning("history-unsaved"));
            AnnounceAutoSwitch();
            needsReconnect = ShowLockResult(result);
        });

        if (needsReconnect && !IsLeaving)
        {
            await ConnectAsync(Connection.FindAsync);
        }
    }

    /// <summary><c>run lock</c>의 결과로 갈 화면을 정한다(<c>V03-06-004</c>의 표).</summary>
    /// <returns>기기의 모드가 바뀌어 연결 확인부터 다시 해야 하면 true.</returns>
    private bool ShowLockResult(EngineResult result)
    {
        if (result.IsDone || result.HasDone(LockKey))
        {
            ShowLocked(result);
            return false;
        }

        switch (result)
        {
            case { Exit: EngineExit.Cancelled }:
                Show(LockScreen.S003, RebootKey);
                break;
            case { Reason: "device-other-serial" }:
            case { Reason: "recheck" } when result.DataText("mismatch") == "serial":
                ShowConnectFailure("common.device.changed.body");
                break;
            case { Reason: "recheck" } when result.DataText("mismatch") == "mode":
                Connection.Start();
                Show(LockScreen.S002);
                return true;
            default:
                var failureKey = result.Reason == "device-not-found" ? NoDeviceKey : RunFailure.BodyKey(result.Reason) ?? FailedKey;
                _failure = new Message(failureKey);
                Show(LockScreen.S006, failureKey);
                break;
        }

        return false;
    }

    private void ShowLocked(EngineResult result)
    {
        _rebootNoteKey = result.Exit == EngineExit.Cancelled ? "lock.done.stopped"
            : !result.IsDone && !result.HasDone("common.step.reboot.system") ? "lock.done.rebootfailed"
            : null;
        if (_rebootNoteKey is not null)
        {
            AddVerdict(_rebootNoteKey);
        }

        HasWritten = false;
        Session.SetResult(Number, WizardStepState.Done);

        // 저장하는 동안 완료 화면을 늦추지 않는다. 떠나거나 창을 닫을 때 세션이 끝나기를 기다린다.
        _ = Session.CloseHistoryAsync("done", new Message(DoneKey));
        Show(LockScreen.S005, DoneKey);
    }
}
