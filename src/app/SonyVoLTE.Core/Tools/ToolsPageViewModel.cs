using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Dependencies;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tools;

/// <summary>기타 도구(V05-01). 기능마다의 입력과 실행을 함께 갖고 페이지를 떠나면 버린다.</summary>
public sealed partial class ToolsPageViewModel : EngineTaskViewModel
{
    private const string UnrootScreen = "V03-05-001";
    private const string FlashScreen = "V04-01-007";
    private const int UnrootStep = 4;

    private readonly IXperiaCompanion _companion;
    private bool _isChecked;
    private bool _isChecking;
    private bool _isChoosing;

    // 물어보고 취소하는 중이라 취소된 작업의 화면을 열지 않는다.
    private bool _isSwitching;
    private ToolRun? _current;
    private string? _historyId;
    private Task _historyClosing = Task.CompletedTask;
    private Message? _announcement;
    private long _startedAt;

    public ToolsPageViewModel(WizardContext context, IXperiaCompanion companion)
        : base(context)
    {
        _companion = companion;
        ToolGroups =
        [
            Group("tools.list.group.maintenance",
                (ToolKind.Optimize, "tools.list.optimize"), (ToolKind.Apk, "tools.list.apk"),
                (ToolKind.Shizuku, "tools.list.shizuku"), (ToolKind.PixelIms, "tools.list.pixelims")),
            Group("tools.list.group.firmware",
                (ToolKind.PrepareUpdate, "tools.list.update"), (ToolKind.Restore, "tools.list.restore")),
        ];
        SelectedTool = ToolGroups[0][0];
        Monitor = new DeviceMonitor(context.Engine, Strings, DeviceModes.Adb, keepsTarget: false) { IsPaused = true };
        Monitor.Updated += OnDevicesUpdated;
        ApkItems.CollectionChanged += (_, _) => ShowApkList();
        PixelIms = new PixelImsPanelViewModel(this, context)
        {
            FindSerial = FindSerialAsync,
            History = () => new HistoryArguments("tools.pixelims", "tools"),
            CloseHistory = (outcome, message) =>
            {
                CloseHistory(outcome, message);
                return _historyClosing;
            },
            IsAllowed = () => CurrentScreen == ToolsScreen.S012 && HasDevice,
        };
        ShowBar();

        ToolGroup Group(string groupKey, params (ToolKind Kind, string NameKey)[] tools) =>
            new(tools.Select(tool => new ToolItem(tool.Kind, tool.NameKey, groupKey, Strings)));
    }

    /// <summary>실행하지 않고 누른 화면에 그대로 있다. 대화상자를 열기 전에 비활성이 된 버튼에 포커스를 되돌린다.</summary>
    public event EventHandler? RunDeclined;

    public IReadOnlyList<ToolGroup> ToolGroups { get; }

    /// <summary>이동이 허용된 뒤에만 바뀐다.</summary>
    [ObservableProperty]
    public partial ToolItem SelectedTool { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(StopKind), nameof(HasDeviceArea), nameof(RunStatusKind), nameof(RunAppendedText), nameof(HasProgress))]
    public partial ToolsScreen CurrentScreen { get; private set; }

    public DeviceMonitor Monitor { get; }

    /// <summary>연결된 기기 줄이나 ADB 누락 안내를 보인다.</summary>
    public bool HasDeviceArea => CurrentScreen is ToolsScreen.S004 or ToolsScreen.S006 or ToolsScreen.S007 or ToolsScreen.S012;

    /// <summary>점검을 마쳤고 ADB가 없다는 답이 아니다. 점검하지 못했으면 실행한 뒤의 오류로 알린다.</summary>
    [ObservableProperty]
    public partial bool IsAdbReady { get; private set; }

    [ObservableProperty]
    public partial bool IsAdbMissing { get; private set; }

    /// <summary>실행하는 동안과 <c>다시 시도</c>에서 쓰는 시리얼.</summary>
    public string? TargetSerial => _current?.Serial;

    public string OptimizeCommandLine =>
        "adb shell cmd package bg-dexopt-job\nadb shell cmd package compile -m everything -f -a";

    public override StopKind? StopKind =>
        CurrentScreen == ToolsScreen.S005 || PixelIms.IsRunning ? Controls.StopKind.Task : null;

    public bool IsListEnabled => RunningKind != EngineTaskKind.Write;

    public StatusLineKind RunStatusKind => IsRunFinished && Result is { } result ? result.Kind : StatusLineKind.Running;

    /// <summary>화면 읽기 프로그램에 알릴 상태 문구. 경과 시간이 바뀌는 것은 알리지 않는다.</summary>
    public string RunAnnouncement => _announcement is null ? string.Empty : Strings.Format(_announcement);

    /// <summary>끝난 항목의 비율. 진행률을 모르는 기능은 null이다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProgress))]
    public partial double? ProgressValue { get; private set; }

    public bool HasProgress => CurrentScreen == ToolsScreen.S005 && ProgressValue is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(RunStatusKind), nameof(ResultItemsText), nameof(Causes), nameof(HasCauseGuide), nameof(HasGuideCard),
        nameof(HasResetNote), nameof(HasOpenFolder), nameof(GuideLines), nameof(IsKeepOnlyResult))]
    public partial ToolResult? Result { get; private set; }

    public string ResultItemsText => string.Join(" · ", (Result?.Items ?? []).Select(item =>
    {
        var name = item.Name is Message message ? Strings.Format(message) : item.Name.ToString();
        return item.StatusKey is { } key ? $"{name} {Strings.Get(key)}" : name;
    }));

    public IReadOnlyList<string> Causes => [.. (Result?.Causes ?? []).Select(Strings.Format)];

    public bool HasCauseGuide => Result is { ShowsGuideLink: true };

    /// <summary>newflasher 입력 안내 카드를 보인다.</summary>
    public bool HasGuideCard => IsPrepared && Result!.HasNewflasher;

    /// <summary>카드 없이 다시 패치하라는 문장만 보인다.</summary>
    public bool HasResetNote => IsPrepared && !Result!.HasNewflasher && IsKeepOnlyResult;

    /// <summary>카드 없이 <c>폴더 열기</c>만 보인다.</summary>
    public bool HasOpenFolder => IsPrepared && !Result!.HasNewflasher;

    public bool IsKeepOnlyResult => _current?.Options is { KeepOnly: true };

    public IReadOnlyList<string> GuideLines =>
    [
        .. (IsKeepOnlyResult
            ? new[] { "tools.update.result.guide.keeponly", "tools.update.result.guide.reboot", "tools.update.result.guide.check", "tools.update.result.guide.done", "tools.update.result.reset" }
            : ["tools.update.result.guide.nyan", "tools.update.result.guide.nyfn", "tools.update.result.guide.nnan", "tools.update.result.guide.done"]).Select(Strings.Get),
    ];

    public bool IsCompanionInstalled => CompanionPath is not null;

    /// <summary>Xperia Companion을 시작하지 못했다.</summary>
    [ObservableProperty]
    public partial bool HasCompanionError { get; private set; }

    /// <summary>결과 화면의 폴더나 newflasher를 열지 못했다는 문구. 열었으면 비어 있다.</summary>
    public string OpenErrorText => OpenErrorKey is { } key ? Strings.Get(key) : string.Empty;

    protected override bool IsRunFinished => CurrentScreen is ToolsScreen.S010 or ToolsScreen.S011;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompanionInstalled))]
    private partial string? CompanionPath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenErrorText))]
    private partial string? OpenErrorKey { get; set; }

    /// <summary>수동 업데이트 준비를 완료한 결과다.</summary>
    private bool IsPrepared => Result is { Kind: StatusLineKind.Done } && _current?.Tool == ToolKind.PrepareUpdate;

    /// <summary>연결된 기기가 쓸 수 있는 한 대뿐이면 그 기기.</summary>
    private string? OnlySerial => Monitor.Target?.Serial;

    private bool IsIdle => !IsLeaving && RunningKind == EngineTaskKind.None;

    private bool HasDevice => IsAdbReady && Monitor.HasResult && Monitor.CanUse(DeviceModes.Adb);

    /// <summary>페이지를 열었다.</summary>
    /// <param name="screenId">먼저 열 기능의 화면 ID. 없으면 업데이트 후 최적화다.</param>
    /// <param name="startsKeepOnly">수동 업데이트 준비에서 모뎀 정리를 켠 상태로 시작한다.</param>
    public Task EnterAsync(string? screenId, bool startsKeepOnly = false)
    {
        Monitor.Open();
        Context.Desktop.Returned += OnReturned;
        if (startsKeepOnly)
        {
            _startsKeepOnly = true;
            ExcludeModem = ExcludeDsp = false;
        }

        ShowTool(screenId switch
        {
            "V05-01-006" => ToolKind.Apk,
            "V05-01-007" => ToolKind.Shizuku,
            "V05-01-008" => ToolKind.PrepareUpdate,
            "V05-01-009" => ToolKind.Restore,
            "V05-01-012" => ToolKind.PixelIms,
            _ => ToolKind.Optimize,
        });
        return CheckToolsAsync();
    }

    /// <summary>페이지를 떠났다.</summary>
    public void Close()
    {
        Detach();
        Context.Desktop.Returned -= OnReturned;
        Monitor.Updated -= OnDevicesUpdated;
        _ = Monitor.CloseAsync();
    }

    public override Task CloseHistoryAsync() => _historyClosing;

    protected override void ShowBar()
    {
        Primary = CurrentScreen switch
        {
            ToolsScreen.S004 => Main("common.button.run", RunOptimizeCommand),
            ToolsScreen.S005 => new BottomBarButton(Strings.Get("common.button.stop"), StopCommand),
            ToolsScreen.S006 => Main("tools.apk.button.install", InstallApkCommand),
            ToolsScreen.S007 => Main("tools.shizuku.button.activate", ActivateShizukuCommand),
            ToolsScreen.S008 => Main("tools.update.button.prepare", PrepareUpdateCommand),
            ToolsScreen.S010 => Main("common.button.ok", ConfirmCommand),
            ToolsScreen.S011 when Result?.Retry is not null => Main("common.button.retry", RetryCommand),
            ToolsScreen.S011 => Main("common.button.ok", ConfirmCommand),
            _ => null,
        };
        Secondary = CurrentScreen == ToolsScreen.S011 && Result?.Retry is not null
            ? new BottomBarButton(Strings.Get("common.button.ok"), ConfirmCommand)
            : null;

        BottomBarButton Main(string key, IRelayCommand command) => new(Strings.Get(key), command, IsAccent: true);
    }

    protected override void OnTaskChanged()
    {
        OnPropertyChanged(nameof(IsListEnabled));
        PauseMonitor();
        NotifyCommands();
    }

    protected override void OnHistoryOpened(string id) => _historyId = id;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        // 언어가 바뀌면 바탕이 모든 속성을 알린다. 목록의 항목은 스스로 알려야 한다.
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            foreach (var group in ToolGroups)
            {
                group.Refresh();
            }

            foreach (var item in ApkItems)
            {
                item.Refresh();
            }

            PixelIms.Refresh();
        }
    }

    private void PauseMonitor() => Monitor.IsPaused =
        IsLeaving || _isChoosing || !IsAdbReady || !HasDeviceArea || RunningKind != EngineTaskKind.None;

    private void NotifyCommands()
    {
        MainCommand.NotifyCanExecuteChanged();
        SelectToolCommand.NotifyCanExecuteChanged();
        OpenApkCommand.NotifyCanExecuteChanged();
        RunOptimizeCommand.NotifyCanExecuteChanged();
        InstallApkCommand.NotifyCanExecuteChanged();
        ActivateShizukuCommand.NotifyCanExecuteChanged();
        PrepareUpdateCommand.NotifyCanExecuteChanged();
        BrowseFolderCommand.NotifyCanExecuteChanged();
        DropFolderCommand.NotifyCanExecuteChanged();
        BrowseNewflasherCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        ConfirmCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        OpenDepsCommand.NotifyCanExecuteChanged();
        OpenUnrootCommand.NotifyCanExecuteChanged();
        OpenFlashCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
        RunNewflasherCommand.NotifyCanExecuteChanged();
        PixelIms.NotifyCommands();
    }

    /// <summary>들어올 때의 도구 점검. ADB가 있는지와 앱에 넣은 Magisk APK의 위치를 읽는다.</summary>
    private async Task CheckToolsAsync()
    {
        _isChecking = true;
        await RunInBackgroundAsync(async cancellation =>
        {
            var result = await Context.Engine.QueryAsync(EngineCommand.Query("dependencies check", "--for=tools"), cancellation);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            var items = result.Items.Select(DependencyInfo.FromItem).ToList();
            _isChecked = true;
            IsAdbMissing = items.Any(item => item is { Id: "adb", State: DependencyState.Missing });
            IsAdbReady = !IsAdbMissing;
            AddMagisk(items.FirstOrDefault(item => item.Id == "magisk")?.Path);
            PauseMonitor();
            NotifyCommands();
        });
        _isChecking = false;
    }

    private void OnDevicesUpdated(object? sender, EventArgs e)
    {
        NotifyCommands();
        switch (CurrentScreen)
        {
            case ToolsScreen.S006:
                _ = ShowApkFilesAsync();
                break;
            case ToolsScreen.S007:
                FollowDevices();
                break;
            case ToolsScreen.S012:
                FollowPixelIms();
                break;
        }
    }

    /// <summary>기능의 입력 화면을 연다.</summary>
    private void ShowTool(ToolKind tool)
    {
        CancelQueries();
        NewflasherErrorKey = null;
        SelectedTool = ToolGroups.SelectMany(group => group).First(item => item.Kind == tool);
        Show(tool switch
        {
            ToolKind.Apk => ToolsScreen.S006,
            ToolKind.Shizuku => ToolsScreen.S007,
            ToolKind.PrepareUpdate => ToolsScreen.S008,
            ToolKind.Restore => ToolsScreen.S009,
            ToolKind.PixelIms => ToolsScreen.S012,
            _ => ToolsScreen.S004,
        });
        switch (tool)
        {
            case ToolKind.Apk:
                _ = ShowApkFilesAsync();
                break;
            case ToolKind.Shizuku:
                _ = ReadShizukuAsync();
                break;
            case ToolKind.PixelIms:
                _ = ReadPixelImsAsync();
                break;
            case ToolKind.PrepareUpdate:
                _ = ReadNewflasherAsync();
                break;
            case ToolKind.Restore:
                HasCompanionError = false;
                CompanionPath = _companion.Find();
                break;
        }
    }

    private void Show(ToolsScreen screen)
    {
        CurrentScreen = screen;
        ShowBar();
        OnTaskChanged();
    }

    /// <summary>화면을 옮기면 쓸모없어지는 표시용 조회를 취소한다. 들어올 때의 점검은 다른 기능도 쓰므로 계속한다.</summary>
    private void CancelQueries()
    {
        _planning?.Cancel();
        _shizukuQuery?.Cancel();
        _newflasherQuery?.Cancel();
        PixelIms.CancelQuery();
    }

    private bool CanLeave() => !IsLeaving && RunningKind != EngineTaskKind.Write;

    [RelayCommand(CanExecute = nameof(CanLeave), AllowConcurrentExecutions = true)]
    private Task MainAsync() => LeaveAsync(LeaveTarget.Home, AppPage.Home);

    [RelayCommand(CanExecute = nameof(CanLeave), AllowConcurrentExecutions = true)]
    private Task OpenDepsAsync() => LeaveAsync(LeaveTarget.Page, AppPage.Dependencies);

    [RelayCommand(CanExecute = nameof(CanLeave), AllowConcurrentExecutions = true)]
    private Task OpenUnrootAsync() =>
        LeaveAsync(LeaveTarget.Page, AppPage.Wizard, new WizardReturnTarget(UnrootStep, UnrootScreen));

    [RelayCommand(CanExecute = nameof(CanLeave), AllowConcurrentExecutions = true)]
    private Task OpenFlashAsync() => LeaveAsync(LeaveTarget.Page, AppPage.Advanced, FlashScreen);

    [RelayCommand(CanExecute = nameof(CanLeave), AllowConcurrentExecutions = true)]
    private Task SelectToolAsync(ToolItem item) => OpenToolAsync(item.Kind);

    [RelayCommand(CanExecute = nameof(CanLeave), AllowConcurrentExecutions = true)]
    private Task OpenApkAsync() => OpenToolAsync(ToolKind.Apk);

    private async Task LeaveAsync(LeaveTarget target, AppPage page, object? parameter = null)
    {
        if (!await Context.Dialogs.ConfirmLeaveAsync(this, target) || IsLeaving)
        {
            return;
        }

        IsLeaving = true;
        await CancelRunningAsync();
        if (RunningKind == EngineTaskKind.Write)
        {
            // 취소하는 사이에 기록이 시작됐다. 실행 화면에 남아 결과를 보인다.
            IsLeaving = false;
            return;
        }

        Context.Navigator.Open(page, parameter);
    }

    private async Task OpenToolAsync(ToolKind tool)
    {
        if (!await Context.Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Page) || IsLeaving)
        {
            return;
        }

        if (IsBusy)
        {
            _isSwitching = true;
            await CancelRunningAsync();
            _isSwitching = false;
            if (RunningKind == EngineTaskKind.Write)
            {
                return;
            }
        }

        if (!_isChecked && !_isChecking)
        {
            // 들어올 때의 점검이 함께 취소됐다.
            _ = CheckToolsAsync();
        }

        ShowTool(tool);
        if (tool == ToolKind.PrepareUpdate && FirmwareFolder is not null && FolderCheck == FolderCheckState.None)
        {
            // 검사하다가 다른 기능으로 옮겼거나, 검사한 뒤 정리를 실행했다.
            await InspectAsync();
        }
    }

    /// <summary>실행할 기기. 다른 기기도 연결되어 있으면 고르게 하고, 취소하면 null이다.</summary>
    private async Task<string?> FindSerialAsync()
    {
        if (OnlySerial is { } serial)
        {
            return serial;
        }

        _isChoosing = true;
        PauseMonitor();
        try
        {
            return await Context.Dialogs.SelectDeviceAsync(DeviceModes.Adb, [.. Monitor.Devices.Select(item => item.Info)]);
        }
        finally
        {
            _isChoosing = false;
            PauseMonitor();
        }
    }

    private bool CanRunOptimize() => IsIdle && CurrentScreen == ToolsScreen.S004 && HasDevice;

    [RelayCommand(CanExecute = nameof(CanRunOptimize))]
    private async Task RunOptimizeAsync()
    {
        if (await FindSerialAsync() is { } serial)
        {
            await RunAsync(new ToolRun(ToolKind.Optimize) { Serial = serial });
        }
    }

    private bool CanStop() => !IsLeaving && CurrentScreen == ToolsScreen.S005 && !IsStopping;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Stop() => StopAsync();

    private bool CanConfirm() => !IsLeaving && IsRunFinished;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private Task ConfirmAsync()
    {
        ShowTool(SelectedTool.Kind);
        return CurrentScreen == ToolsScreen.S008 ? InspectAsync() : Task.CompletedTask;
    }

    private bool CanRetry() => IsIdle && CurrentScreen == ToolsScreen.S011 && Result?.Retry is not null && !IsPlanning;

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync()
    {
        var retry = Result!.Retry!;
        return retry.Options is { } options ? PlanAsync(options, asks: false) : RunAsync(retry);
    }

    private bool CanOpenResult() => !IsLeaving && IsPrepared;

    [RelayCommand(CanExecute = nameof(CanOpenResult))]
    private async Task OpenFolderAsync() =>
        OpenErrorKey = await Context.Desktop.OpenFolderAsync(_current!.Options!.Folder) ? null : "tools.update.result.open.error";

    [RelayCommand(CanExecute = nameof(CanOpenResult))]
    private void RunNewflasher() =>
        OpenErrorKey = Context.Desktop.Start(Path.Combine(_current!.Options!.Folder, "newflasher.exe")) ? null : "tools.update.result.run.error";

    [RelayCommand]
    private void RunCompanion() => HasCompanionError = CompanionPath is { } path && !Context.Desktop.Start(path);

    /// <summary>실행 화면으로 바꾸고 엔진 명령 하나를 실행한다.</summary>
    /// <param name="planHash">확인한 정리 목록. 정리할 때만 쓴다.</param>
    private async Task RunAsync(ToolRun run, string? planHash = null)
    {
        if (IsLeaving)
        {
            return;
        }

        _current = run;
        Result = null;
        OpenErrorKey = null;
        LogLines.Clear();
        SetHistoryUnsaved(false);
        ProgressValue = run.Tool is ToolKind.Apk or ToolKind.PrepareUpdate ? 0 : null;
        ShowRunText(StartText(run));
        Show(ToolsScreen.S005);
        if (run.Tool == ToolKind.PrepareUpdate)
        {
            // 실행하면 폴더의 내용이 바뀐다. 입력 화면에 돌아올 때 다시 검사한다.
            FolderCheck = FolderCheckState.None;
        }

        await RunWorkAsync(async cancellation =>
        {
            _startedAt = Stopwatch.GetTimestamp();
            using var clock = new CancellationTokenSource();
            var counting = run.Tool == ToolKind.Optimize ? CountTimeAsync(clock.Token) : Task.CompletedTask;
            var result = await RunCommandAsync(CommandOf(run, planHash), cancellation, received: message => Follow(run, message));
            clock.Cancel();
            await counting;
            Finish(run, result, FormatTime(Stopwatch.GetElapsedTime(_startedAt)));
        });
    }

    private static EngineCommand CommandOf(ToolRun run, string? planHash)
    {
        var serial = $"--serial={run.Serial}";
        return run.Tool switch
        {
            ToolKind.Optimize => Write("tools optimize-apps", "tools.optimize", TimeSpan.FromMinutes(60), serial),
            ToolKind.Apk => Write(
                "apk install",
                "tools.apk",
                TimeSpan.FromMinutes(2),
                [serial, .. run.Files.Select(file => $"--file={file}")]),
            ToolKind.PrepareUpdate => Write(
                "firmware prepare-update",
                "tools.prepare",
                TimeSpan.FromMinutes(2),
                [.. run.Options!.ToArguments(), $"--expect-plan={planHash}"]),
            _ => Write("tools shizuku-start", "tools.shizuku", TimeSpan.FromSeconds(30), serial, "--timeout=30") with { Kind = EngineTaskKind.Read },
        };

        static EngineCommand Write(string name, string task, TimeSpan limit, params string[] arguments) =>
            EngineCommand.Run(name, [.. arguments, "--yes"]) with
            {
                Kind = EngineTaskKind.Write,
                History = new HistoryArguments(task, "tools"),
                ToolLimit = limit,
            };
    }

    private static Message StartText(ToolRun run) => run switch
    {
        { Tool: ToolKind.Optimize } => TimeText(TimeSpan.Zero),
        { Tool: ToolKind.Apk } => InstallText(run, 0),
        { Tool: ToolKind.Shizuku } => new Message("tools.shizuku.run"),
        { Options: { IsNewflasherRetry: false } options } when options.KeepData || options.ExcludeModem || options.ExcludeDsp || options.KeepOnly =>
            new Message("tools.update.run.delete"),
        _ => new Message("tools.update.run.newflasher"),
    };

    private static Message InstallText(ToolRun run, int index) => new("tools.apk.run", new Dictionary<string, object>
    {
        ["file"] = Path.GetFileName(run.Files[index]),
        ["current"] = index + 1,
        ["total"] = run.Files.Count,
    });

    private static Message TimeText(TimeSpan time) =>
        new("tools.optimize.run", new Dictionary<string, object> { ["time"] = FormatTime(time) });

    private Message TimeText() => TimeText(Stopwatch.GetElapsedTime(_startedAt));

    /// <summary>한 시간이 넘을 때만 시간을 붙인다.</summary>
    public static string FormatTime(TimeSpan time) =>
        time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss", CultureInfo.InvariantCulture);

    /// <summary>실행 중 문구를 바꾸고 한 번 읽게 한다.</summary>
    private void ShowRunText(Message message)
    {
        SetRunMessage(message);
        _announcement = message;
        OnPropertyChanged(nameof(RunAnnouncement));
    }

    private async Task CountTimeAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            SetRunMessage(TimeText());
            await Task.Delay(TimeSpan.FromSeconds(1), cancellation)
                .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void Follow(ToolRun run, EngineEvent message)
    {
        AddLog(message);
        switch (message)
        {
            case ProgressEvent { Value: { } value } when ProgressValue is not null:
                ProgressValue = Math.Clamp(value, 0, 1);
                break;
            case StepEvent { IsStart: true } step when run.Tool == ToolKind.Optimize && step.NameKey == "common.step.optimize":
                ShowRunText(TimeText());
                break;
            case StepEvent { IsStart: true } step when run.Tool == ToolKind.Apk:
                var index = Enumerable.Range(0, run.Files.Count).FirstOrDefault(index => ToolRun.ApkId(index) == step.Id, -1);
                if (index >= 0)
                {
                    ShowRunText(InstallText(run, index));
                }

                break;
            case StepEvent { IsStart: true, Id: ToolResult.NewflasherId } when run.Tool == ToolKind.PrepareUpdate:
                ShowRunText(new Message("tools.update.run.newflasher"));
                break;
        }
    }

    private void Finish(ToolRun run, EngineResult result, string time)
    {
        if (run.Tool == ToolKind.Shizuku && result.Exit == EngineExit.Cancelled)
        {
            CloseHistory("cancelled", null);
            if (!_isSwitching && !IsLeaving)
            {
                ShowTool(ToolKind.Shizuku);
            }

            return;
        }

        AnnounceAutoSwitch();
        var shown = ToolResult.Create(run, result, time);
        Result = shown;
        ShowRunText(shown.Text);
        SetHistoryUnsaved(result.HasWarning("history-unsaved"));
        CloseHistory(
            result.Exit switch
            {
                EngineExit.Done => "done",
                EngineExit.Partial => "partial",
                EngineExit.Cancelled => "cancelled",
                _ => "failed",
            },
            shown.Text);
        Show(result.IsDone ? ToolsScreen.S010 : ToolsScreen.S011);
    }

    private void CloseHistory(string outcome, Message? message)
    {
        if (_historyId is { } id)
        {
            _historyId = null;
            _historyClosing = Context.Engine.FinishHistoryAsync(id, outcome, message);
        }
    }
}
