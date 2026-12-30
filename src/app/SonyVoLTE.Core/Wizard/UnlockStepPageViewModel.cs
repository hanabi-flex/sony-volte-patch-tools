using System.ComponentModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>부트로더 언락의 화면. 이름 뒤의 숫자는 <c>V03-02</c>의 화면 번호다.</summary>
public enum UnlockScreen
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
    S014,
}

/// <summary>언락 코드 발급 절차의 한 줄.</summary>
/// <param name="Note">본문 아래에 흐리게 두는 보조 줄. 없으면 null.</param>
public sealed record IssueStep(int Number, string Text, string? Note)
{
    public string Marker => $"{Number}.";

    public string AccessibleName => $"{Number}. {Text}";

    public bool HasNote => Note is not null;
}

/// <summary>1단계 부트로더 언락(V03-02).</summary>
public sealed partial class UnlockStepPageViewModel : WizardStepViewModel
{
    private const string UnlockKey = "common.step.unlock";
    private const string RebootKey = "common.reboot.bootloader.body";
    private const string RunKey = "unlock.run.body";
    private const string DoneKey = "unlock.done.body";
    private const string AlreadyKey = "unlock.connect.unlocked.body";
    private const string SkippedKey = "done.result.skipped.unlocked";
    private const string FailedKey = "unlock.failed.body";
    private const string NoDeviceKey = "unlock.failed.nodevice";

    private readonly string _task = WizardSession.StepName(1);

    // 실패 화면에서 앞 화면으로 돌아간 뒤 떠나도 실패한 이유를 작업 기록에 남긴다.
    private Message? _failure;
    private bool _isRebootUnsaved;

    // 마쳤지만 재부팅하지 못한 까닭. 상태 줄과 로그에 같은 문구를 보인다.
    private string? _rebootNoteKey;

    public UnlockStepPageViewModel(WizardContext context)
        : base(1, context)
    {
        Connection = new DeviceConnection(
            context, _task, DeviceModes.Adb, (command, cancellation, received) => RunCommandAsync(command, cancellation, received: received));
        SetRunMessage(new Message(RebootKey));
        ShowBar();
    }

    [ObservableProperty]
    public partial UnlockScreen CurrentScreen { get; private set; }

    public override string ScreenId => "V03-02-" + CurrentScreen.ToString()[1..];

    public string Title => Strings.Get(WizardSession.StepNameKey(1));

    public string Subtitle => Strings.Get(CurrentScreen switch
    {
        UnlockScreen.S004 => "common.wizard.sub.intro",
        UnlockScreen.S005 => "unlock.issue.subtitle",
        UnlockScreen.S006 => "unlock.code.subtitle",
        UnlockScreen.S007 or UnlockScreen.S008 or UnlockScreen.S009 or UnlockScreen.S010 => "common.wizard.sub.connect",
        _ => "unlock.run.subtitle",
    });

    public override bool MovesConsentToBody => ConsentText is not null;

    public override StopKind? StopKind => CurrentScreen == UnlockScreen.S012 ? Controls.StopKind.Task : null;

    public IReadOnlyList<IssueStep> IssueSteps =>
    [
        .. Enumerable.Range(1, 6).Select(number => new IssueStep(
            number,
            Strings.Get($"unlock.issue.step{number}"),
            number is 2 or 3 ? Strings.Get($"unlock.issue.step{number}.note") : null)),
    ];

    /// <summary>입력한 언락 코드. 단계를 떠나거나 언락을 마치면 지우고, 로그와 예외에 넣지 않는다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial string CodeInput { get; set; } = string.Empty;

    public bool IsCodeValid => CodeFormat.IsMatch(CodeInput.Trim());

    [ObservableProperty]
    public partial bool ShowCodeError { get; private set; }

    public DeviceConnection Connection { get; }

    /// <summary>기기가 이미 언락되어 있다. 값을 읽지 못하면 false다.</summary>
    public bool IsAlreadyUnlocked { get; private set; }

    public StatusLineKind RunStatusKind => CurrentScreen switch
    {
        UnlockScreen.S011 when RunningKind == EngineTaskKind.None => StatusLineKind.Waiting,
        UnlockScreen.S013 => _rebootNoteKey is null ? StatusLineKind.Done : StatusLineKind.Warning,
        UnlockScreen.S014 => StatusLineKind.Failed,
        _ => StatusLineKind.Running,
    };

    public override string? RunAppendedText
    {
        get
        {
            var key = CurrentScreen switch
            {
                UnlockScreen.S011 => "common.reboot.driver.note",
                UnlockScreen.S013 => _rebootNoteKey,
                _ => null,
            };
            var note = key is null ? null : Strings.Get(key);
            return note is not null && base.RunAppendedText is { } unsaved ? $"{note}\n{unsaved}" : note ?? base.RunAppendedText;
        }
    }

    /// <summary>실행 화면 넷이 쓰는 문구. 화면이 바뀌어도 로그 상자가 움직이지 않게 높이를 잡는다.</summary>
    public IReadOnlyList<string> RunTexts =>
        [.. new[] { RebootKey, RunKey, DoneKey, AlreadyKey, FailedKey, NoDeviceKey }.Concat(DriverConsent.RunTextKeys).Select(Strings.Get)];

    protected override bool IsRunFinished => CurrentScreen is UnlockScreen.S013 or UnlockScreen.S014;

    protected override string LeaveOutcome =>
        CurrentScreen is UnlockScreen.S010 or UnlockScreen.S014 ? "failed" : base.LeaveOutcome;

    protected override Message? LeaveMessage => LeaveOutcome == "failed" ? _failure : null;

    [GeneratedRegex("^(0x)?[0-9A-Fa-f]{16}$")]
    private static partial Regex CodeFormat { get; }

    /// <summary>입력란을 떠났다. 형식이 틀렸으면 알린다.</summary>
    public void CheckCode()
    {
        if (!string.IsNullOrWhiteSpace(CodeInput) && !IsCodeValid)
        {
            ShowCodeError = true;
        }
    }

    public override async Task LeaveAsync()
    {
        CodeInput = string.Empty;
        await base.LeaveAsync();
    }

    protected override void ShowBar()
    {
        var needsConsent = CurrentScreen == UnlockScreen.S004 || (CurrentScreen == UnlockScreen.S009 && !IsAlreadyUnlocked);
        ConsentText = needsConsent ? Strings.Get("unlock.agree") : null;
        Secondary = CurrentScreen switch
        {
            UnlockScreen.S004 => new BottomBarButton(Strings.Get("common.button.skip"), SkipCommand),
            UnlockScreen.S012 or UnlockScreen.S013 => null,
            _ => new BottomBarButton(Strings.Get("common.button.prev"), PrevCommand),
        };
        Primary = CurrentScreen switch
        {
            UnlockScreen.S007 => new BottomBarButton(Strings.Get("unlock.connect.check"), CheckConnectionCommand, IsAccent: true),
            UnlockScreen.S008 => new BottomBarButton(Strings.Get("common.device.cancel"), CancelCheckCommand),
            UnlockScreen.S010 when Connection.State == DeviceConnectState.OtherMode =>
                new BottomBarButton(Strings.Get("common.device.reboot"), RebootToAndroidCommand, IsAccent: true),
            UnlockScreen.S010 or UnlockScreen.S014 =>
                new BottomBarButton(Strings.Get("common.button.retry"), RetryCommand, IsAccent: true),
            UnlockScreen.S012 => new BottomBarButton(Strings.Get("common.button.stop"), StopCommand),
            UnlockScreen.S013 => new BottomBarButton(Strings.Get("common.button.nextstep"), NextCommand, IsAccent: true),
            UnlockScreen.S009 when IsAlreadyUnlocked =>
                new BottomBarButton(Strings.Get("common.button.nextstep"), NextCommand, IsAccent: true),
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

    partial void OnCodeInputChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || IsCodeValid)
        {
            ShowCodeError = false;
        }
    }

    private void Show(UnlockScreen screen, string? runTextKey = null)
    {
        if (runTextKey is not null)
        {
            SetRunMessage(new Message(runTextKey));
        }

        IsConsentChecked = false;
        ShowCodeError = false;
        CurrentScreen = screen;
        ShowBar();
        NotifyCommands();
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(StopKind));
        OnPropertyChanged(nameof(MovesConsentToBody));
        OnPropertyChanged(nameof(RunStatusKind));
        OnPropertyChanged(nameof(RunAppendedText));
    }

    private void NotifyCommands()
    {
        SkipCommand.NotifyCanExecuteChanged();
        PrevCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        CheckConnectionCommand.NotifyCanExecuteChanged();
        CancelCheckCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        RebootToAndroidCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    private bool CanSkip() => !IsLeaving && CurrentScreen == UnlockScreen.S004;

    [RelayCommand(CanExecute = nameof(CanSkip))]
    private Task SkipAsync()
    {
        SkipStep();
        return Host.OpenStepAsync(Number + 1);
    }

    private bool CanGoBack() =>
        !IsLeaving
        && CurrentScreen is not (UnlockScreen.S004 or UnlockScreen.S012 or UnlockScreen.S013)
        && RunningKind != EngineTaskKind.Write
        // 재부팅 명령을 보내기 전에 드라이버를 연결하는 동안은 Read다.
        && !(IsBusy && CurrentScreen == UnlockScreen.S011);

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private async Task PrevAsync()
    {
        switch (CurrentScreen)
        {
            case UnlockScreen.S005:
                Show(UnlockScreen.S004);
                break;
            case UnlockScreen.S006:
                Show(UnlockScreen.S005);
                break;
            case UnlockScreen.S011 or UnlockScreen.S014:
                ShowConnectStart();
                break;
            default:
                if (await Context.Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Previous))
                {
                    await CancelRunningAsync();
                    if (RunningKind == EngineTaskKind.Write)
                    {
                        // 취소가 닿기 전에 재부팅을 시작했다.
                        return;
                    }

                    Connection.Clear();
                    Show(UnlockScreen.S006);
                }

                break;
        }
    }

    private bool CanGoNext() => !IsLeaving && RunningKind == EngineTaskKind.None && CurrentScreen switch
    {
        UnlockScreen.S004 => IsConsentChecked,
        UnlockScreen.S006 => IsCodeValid,
        UnlockScreen.S009 => IsConsentChecked || IsAlreadyUnlocked,
        UnlockScreen.S005 or UnlockScreen.S011 or UnlockScreen.S013 => true,
        _ => false,
    };

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        switch (CurrentScreen)
        {
            case UnlockScreen.S004:
                Show(UnlockScreen.S005);
                break;
            case UnlockScreen.S005:
                Show(UnlockScreen.S006);
                break;
            case UnlockScreen.S006:
                CodeInput = CleanCode();
                ShowConnectStart();
                break;
            case UnlockScreen.S009 when IsAlreadyUnlocked:
                await FinishUnlockedAsync();
                break;
            case UnlockScreen.S009:
                await RebootToBootloaderAsync();
                break;
            case UnlockScreen.S011:
                await UnlockAsync();
                break;
            case UnlockScreen.S013:
                await Host.OpenStepAsync(Number + 1);
                break;
        }
    }

    private bool CanCheckConnection() => !IsLeaving && CurrentScreen == UnlockScreen.S007 && RunningKind == EngineTaskKind.None;

    [RelayCommand(CanExecute = nameof(CanCheckConnection))]
    private Task CheckConnectionAsync() => ConnectAsync(Connection.FindAsync);

    private bool CanCancelCheck() =>
        !IsLeaving && !IsStopping && CurrentScreen == UnlockScreen.S008 && RunningKind == EngineTaskKind.Read;

    [RelayCommand(CanExecute = nameof(CanCancelCheck))]
    private Task CancelCheckAsync() => CancelRunningAsync();

    private bool CanRetry() =>
        !IsLeaving
        && (CurrentScreen == UnlockScreen.S014
            || (CurrentScreen == UnlockScreen.S010 && Connection.State == DeviceConnectState.Failed));

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync() => CurrentScreen == UnlockScreen.S014 ? UnlockAsync() : ConnectAsync(Connection.FindAsync);

    private bool CanRebootToAndroid() =>
        !IsLeaving
        && CurrentScreen == UnlockScreen.S010
        && Connection.State == DeviceConnectState.OtherMode
        && RunningKind == EngineTaskKind.None;

    [RelayCommand(CanExecute = nameof(CanRebootToAndroid))]
    private Task RebootToAndroidAsync() => ConnectAsync(Connection.RebootAndFindAsync);

    private bool CanStop() => !IsLeaving && CurrentScreen == UnlockScreen.S012 && !IsStopping;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Stop() => StopAsync();

    private void ShowConnectStart()
    {
        Connection.Clear();
        Show(UnlockScreen.S007);
    }

    private string CleanCode()
    {
        var code = CodeInput.Trim();
        return code[^16..].ToUpperInvariant();
    }

    /// <summary>필수 프로그램을 확인한 뒤 기기를 찾는다(<c>V03-02-008</c>).</summary>
    private Task ConnectAsync(Func<CancellationToken, Task<DeviceInfo?>> find)
    {
        IsAlreadyUnlocked = false;
        Show(UnlockScreen.S008);
        return ConnectAsync(Connection, find, CheckLockAsync, ShowConnectStart, ShowConnectResult);
    }

    private void ShowConnectResult()
    {
        if (Connection.State == DeviceConnectState.Ok)
        {
            Show(UnlockScreen.S009);
        }
        else
        {
            ShowConnectFailure();
        }
    }

    /// <summary>이미 언락되었는지, OEM 잠금 해제를 허용했는지 본다. 읽지 못한 값으로는 막지 않는다.</summary>
    private async Task CheckLockAsync(DeviceInfo device, CancellationToken cancellation)
    {
        var result = await RunCommandAsync(EngineCommand.Query("devices info", $"--serial={device.Serial}"), cancellation);
        IsAlreadyUnlocked = result.IsDone && result.DataFlag("bootloaderLocked") == false;
        if (IsAlreadyUnlocked)
        {
            Connection.Succeed(AlreadyKey);
        }
        else if (result.IsDone && result.DataFlag("oemUnlockAllowed") == false)
        {
            Connection.Fail("unlock.connect.oem.body");
        }
        else
        {
            Connection.Succeed("unlock.connect.ok.body");
        }
    }

    private void ShowConnectFailure()
    {
        _failure = Connection.Title;
        Show(UnlockScreen.S010);
    }

    /// <summary>이미 언락된 기기라 언락하지 않고 단계를 마친다.</summary>
    private Task FinishUnlockedAsync()
    {
        // 앞서 언락하다 실패했으면 작업 기록만 실패로 닫는다. 기기가 언락된 것을 확인했으므로 단계 결과는 실패로 남기지 않는다.
        _ = CloseHistoryAsync();
        HasWritten = false;
        Session.SetResult(Number, WizardStepState.Skipped, SkippedKey);
        return Host.OpenStepAsync(Number + 1);
    }

    private Task RebootToBootloaderAsync()
    {
        if (Session.TargetSerial is not { } serial)
        {
            ShowConnectStart();
            return Task.CompletedTask;
        }

        Show(UnlockScreen.S011, RebootKey);
        return RunWorkAsync(async cancellation =>
        {
            var command = EngineCommand.Run("device reboot", $"--serial={serial}", "--to=bootloader", "--yes") with
            {
                Kind = EngineTaskKind.Write,
                History = Session.History(_task),
            };
            var result = await RunCommandAsync(command, cancellation, received: AddLog);
            _isRebootUnsaved = result.HasWarning("history-unsaved");
            AnnounceAutoSwitch();
            if (!result.IsDone)
            {
                Connection.Fail(RunFailure.BodyKey(result.Reason) ?? RunFailure.DeviceBodyKey(result.Reason));
                ShowConnectFailure();
            }
        });
    }

    private async Task UnlockAsync()
    {
        if (!IsCodeValid)
        {
            Show(UnlockScreen.S006);
            return;
        }

        if (Session.TargetSerial is not { } serial)
        {
            ShowConnectStart();
            return;
        }

        var needsReconnect = false;
        Show(UnlockScreen.S012, RunKey);
        await RunWorkAsync(async cancellation =>
        {
            var command = EngineCommand.Run("run unlock", $"--serial={serial}", "--code-stdin", "--reboot-after", "--yes") with
            {
                History = Session.History(_task),
            };
            var result = await RunCommandAsync(
                command, cancellation, run => _ = run.SendUnlockCodeAsync(CleanCode()), message => FollowWrite(message, UnlockKey));
            SetHistoryUnsaved(_isRebootUnsaved || result.HasWarning("history-unsaved"));
            AnnounceAutoSwitch();
            needsReconnect = ShowUnlockResult(result) && !cancellation.IsCancellationRequested;
        });

        if (needsReconnect)
        {
            await ConnectAsync(Connection.FindAsync);
        }
    }

    /// <summary><c>run unlock</c>의 결과로 갈 화면을 정한다(<c>V03-02-012</c>의 표).</summary>
    /// <returns>기기의 모드가 바뀌어 연결 확인부터 다시 해야 하면 true.</returns>
    private bool ShowUnlockResult(EngineResult result)
    {
        // 이미 언락된 기기는 언락 명령을 보내지 않아 항목이 건너뜀이다. 재부팅하지 못했어도 언락은 되어 있다.
        var wasUnlocked = result.DataFlag("alreadyUnlocked") == true;
        if (result.IsDone || wasUnlocked || result.HasDone(UnlockKey))
        {
            ShowUnlocked(result, wasUnlocked);
            return false;
        }

        switch (result)
        {
            case { Exit: EngineExit.Cancelled }:
                Show(UnlockScreen.S011, RebootKey);
                break;
            case { Exit: EngineExit.InputError }:
                Show(UnlockScreen.S006);
                ShowCodeError = true;
                break;
            case { Reason: "device-other-serial" }:
            case { Reason: "recheck" } when result.DataText("mismatch") == "serial":
                Connection.Fail("common.device.changed.body");
                ShowConnectFailure();
                break;
            case { Reason: "recheck" } when result.DataText("mismatch") == "mode":
                ShowConnectStart();
                return true;
            default:
                var failureKey = result.Reason == "device-not-found" ? NoDeviceKey : RunFailure.BodyKey(result.Reason) ?? FailedKey;
                _failure = new Message(failureKey);
                Show(UnlockScreen.S014, failureKey);
                break;
        }

        return false;
    }

    /// <param name="wasUnlocked">언락하기 전에 이미 언락된 기기였다.</param>
    private void ShowUnlocked(EngineResult result, bool wasUnlocked)
    {
        _rebootNoteKey = result.Exit == EngineExit.Cancelled ? "unlock.done.stopped"
            : !result.IsDone && !result.HasDone("common.step.reboot.system") ? "unlock.done.rebootfailed"
            : null;
        if (_rebootNoteKey is not null)
        {
            AddVerdict(_rebootNoteKey);
        }

        HasWritten = false;
        CodeInput = string.Empty;
        if (wasUnlocked)
        {
            Session.SetResult(Number, WizardStepState.Skipped, SkippedKey);
        }
        else
        {
            Session.SetResult(Number, WizardStepState.Done);
        }

        var bodyKey = wasUnlocked ? AlreadyKey : DoneKey;

        // 저장하는 동안 완료 화면을 늦추지 않는다. 떠나거나 창을 닫을 때 세션이 끝나기를 기다린다.
        _ = Session.CloseHistoryAsync("done", new Message(bodyKey));
        Show(UnlockScreen.S013, bodyKey);
    }
}
