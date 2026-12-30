using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Dependencies;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Advanced;

/// <summary>
/// 고급 모드(V04-01). 기능의 입력은 <see cref="AdvancedFeature"/>, 실행 한 번은 <see cref="AdvancedJob"/>이 맡고
/// 여기서는 대상 기기, 필수 프로그램, 화면 이동과 실행 순서를 맡는다. 페이지를 열 때마다 새로 만든다.
/// </summary>
public sealed partial class AdvancedPageViewModel : EngineTaskViewModel
{
    // 점검이나 조회가 늦어도 기능을 막지 않는다.
    private static readonly TimeSpan DependencyLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProfileLimit = TimeSpan.FromSeconds(10);

    // 기능을 바꾸면 그 기능의 표시용 조회만 취소하고, 페이지가 하는 점검과 프로필 조회는 이어 간다.
    private CancellationTokenSource _featureCancel = new();
    private IReadOnlyList<DependencyInfo>? _dependencies;
    private AdvancedJob? _job;
    private AdvancedOutcome? _outcome;
    private string? _historyId;
    private Task _historyClosing = Task.CompletedTask;
    private bool _isLoadingPage;
    private bool _isMoving;

    /// <param name="appFolder">실행 파일이 있는 폴더. 변환한 파일의 기본 저장 위치를 정한다.</param>
    public AdvancedPageViewModel(WizardContext context, string appFolder, TimeSpan? deviceInterval = null)
        : base(context)
    {
        Monitor = new DeviceMonitor(
            context.Engine, context.Strings, DeviceModes.Adb | DeviceModes.Bootloader | DeviceModes.Fastboot, keepsTarget: true)
        {
            Interval = deviceInterval ?? TimeSpan.FromSeconds(3),
        };
        Devices = new DevicesFeature(this);
        Reboot = new RebootFeature(this);
        Bootloader = new BootloaderFeature(this);
        Flash = new FlashFeature(this);
        Diag = new DiagFeature(this);
        Efs = new EfsFeature(this);
        Volte = new VolteFeature(this);
        Sin = new SinFeature(this, appFolder);
        Groups =
        [
            new AdvancedFeatureGroup(Strings, "adv.list.group.connect", [Devices, Reboot]),
            new AdvancedFeatureGroup(Strings, "adv.list.group.image", [Bootloader, Flash]),
            new AdvancedFeatureGroup(Strings, "adv.list.group.efs", [Diag, Efs, Volte]),
            new AdvancedFeatureGroup(Strings, "adv.list.group.file", [Sin]),
        ];
        SelectedFeature = Devices;
        foreach (var feature in Groups.SelectMany(group => group.Items))
        {
            feature.PropertyChanged += (_, _) => UpdateState();
        }

        Monitor.Updated += (_, _) => OnDevicesUpdated();
        Monitor.PropertyChanged += OnMonitorChanged;
        Strings.PropertyChanged += OnLanguageChanged;
        ShowBar();
    }

    /// <summary>확인을 취소해 누른 화면에 그대로 있다. 확인할 내용을 받는 동안 비활성이던 버튼에 포커스를 되돌린다.</summary>
    public event EventHandler? RunDeclined;

    /// <summary>실패 화면에서 다시 시도했지만 확인할 내용을 받지 못했다. 화면은 같고 결과만 새로 바뀌었다.</summary>
    public event EventHandler? ResultReplaced;

    public IReadOnlyList<AdvancedFeatureGroup> Groups { get; }

    public DeviceMonitor Monitor { get; }

    public DevicesFeature Devices { get; }

    public RebootFeature Reboot { get; }

    public BootloaderFeature Bootloader { get; }

    public FlashFeature Flash { get; }

    public DiagFeature Diag { get; }

    public EfsFeature Efs { get; }

    public VolteFeature Volte { get; }

    public SinFeature Sin { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExtraLabel), nameof(ExtraText), nameof(ShowsDevice))]
    public partial AdvancedFeature SelectedFeature { get; private set; }

    [ObservableProperty]
    public partial AdvancedScreen CurrentScreen { get; private set; }

    /// <summary>실행 전 확인에 쓸 계획이나 부팅 이미지의 확인 결과를 받는 중이다. 표시용 조회라 이동을 막지 않는다.</summary>
    [ObservableProperty]
    public partial bool IsPreparing { get; private set; }

    /// <summary>목록이 아닌 결과의 확인이나 앱 안 링크로 들어온 입력 화면이다. 첫 입력 컨트롤에 포커스를 준다.</summary>
    public bool EntersByAction { get; private set; }

    /// <summary>기록 중에는 다른 기능으로 갈 수 없다.</summary>
    public bool IsListEnabled => RunningKind != EngineTaskKind.Write && !IsLeaving;

    public bool ShowsDevice => SelectedFeature.Modes != DeviceModes.None;

    public string ExtraLabel => SelectedFeature.ExtraLabel;

    public string ExtraText => SelectedFeature.ExtraText;

    /// <summary>필요한 연결이나 프로필이 아닐 때의 문구. 없으면 비어 있다.</summary>
    public IReadOnlyList<string> NeedKeys
    {
        get
        {
            var needsConnection = ShowsDevice && Monitor.HasResult && !Monitor.CanUse(SelectedFeature.Modes)
                && (Monitor.Target is not null || Monitor.Devices.Any(item => item.IsSelectable));
            return [.. new[] { needsConnection ? SelectedFeature.ConnectionNeedKey : null, SelectedFeature.InputNeedKey }.OfType<string>()];
        }
    }

    /// <summary>고른 기능에 필요한 프로그램이 없거나 PC를 다시 시작해야 쓸 수 있을 때의 문구. 여러 개면 먼저 정한 하나만 알린다.</summary>
    public string MissingToolText => MissingTool switch
    {
        null => string.Empty,
        var id when DependencyOf(id) is { IsRebootPending: true } item =>
            Strings.Format("adv.error.restart", "name", Strings.Get(item.NameKey)),
        var id => Strings.Get(AdvancedTools.MissingKey(id)),
    };

    public string? MissingToolLinkText => MissingTool is { } id ? Strings.Get(ToolLink(id).TextKey) : null;

    public bool HasMissingTool => MissingTool is not null;

    public StatusLineKind RunStatusKind => _outcome?.Kind ?? StatusLineKind.Running;

    /// <summary>실행 중이고 끝난 항목 수를 안다. 아니면 진행 막대를 접는다.</summary>
    public bool HasProgress => CurrentScreen == AdvancedScreen.S014 && _job?.Progress is not null;

    /// <summary>끝난 항목 수 ÷ 전체 항목 수.</summary>
    public double ProgressValue => _job?.Progress ?? 0;

    /// <summary>항목별 결과. 항목 사이에서만 줄이 바뀌게 항목 안의 공백은 줄을 나누지 않는 공백으로 바꾼다.</summary>
    public string ItemsText => _outcome is null
        ? string.Empty
        : string.Join("\u00A0· ", _outcome.Items.Select(item => item(Strings).Replace(' ', '\u00A0')));

    public IReadOnlyList<string> Causes => [.. (_outcome?.Causes ?? []).Select(Strings.Get)];

    public bool HasCauses => _outcome is { Causes.Count: > 0 };

    public bool ShowsRootGuide => _outcome?.Causes.Contains("common.cause.root") == true;

    public IReadOnlyList<AdvancedNote> Notes => _outcome?.Notes ?? [];

    /// <summary>상태 문구 끝의 앱 안 링크.</summary>
    public string? ResultLinkText => _outcome?.Link is { } link ? Strings.Get(link.TextKey) : null;

    public override StopKind? StopKind =>
        CurrentScreen == AdvancedScreen.S014 && _job is { IsClosingDiag: false } ? Controls.StopKind.Task : null;

    protected override bool IsRunFinished => _outcome is not null;

    /// <summary>파일이나 폴더를 바꿀 수 있다. 실행을 준비하는 동안 바꾸면 확인한 것과 다른 파일이 화면에 남는다.</summary>
    internal bool CanChangeFile => RunningKind == EngineTaskKind.None && !IsPreparing;

    internal Strings Texts => Strings;

    internal IDesktop Desktop => Context.Desktop;

    private string? MissingTool => SelectedFeature.Tools.FirstOrDefault(id => DependencyOf(id) is { Blocks: true });

    /// <summary>페이지에 들어왔다.</summary>
    /// <param name="screenId">먼저 열 기능의 화면 ID. 없으면 기기 목록 확인이다.</param>
    public void Enter(string? screenId)
    {
        Monitor.Open();
        Open(Groups.SelectMany(group => group.Items).FirstOrDefault(feature => feature.ScreenId == screenId) ?? Devices, byAction: false);
    }

    /// <summary>페이지를 떠났다. 다시 들어오면 대상 기기와 입력은 처음 값에서 시작한다.</summary>
    public void Close()
    {
        IsLeaving = true;
        SelectedFeature.Leave();
        _featureCancel.Cancel();
        _ = CancelRunningAsync();
        _ = Monitor.CloseAsync();
        Strings.PropertyChanged -= OnLanguageChanged;
        Detach();
    }

    public override Task CloseHistoryAsync() => _historyClosing;

    /// <summary>프로그램이 없을 때 확인하러 갈 곳.</summary>
    internal AdvancedPageLink ToolLink(string id) => AdvancedTools.Link(id, DependencyOf(id));

    internal string FileText(string path, long size) => Strings.Format("adv.flash.file.ok", new Dictionary<string, object>
    {
        ["name"] = Path.GetFileName(path),
        ["size"] = Strings.Size(size),
    });

    /// <summary>입력 화면에서 사용자가 시작한 조회. 이동할 때 묻는다.</summary>
    internal Task RunReadAsync(Func<CancellationToken, Task> work) => RunWorkAsync(work);

    internal Task<EngineResult> QueryAsync(EngineCommand command, CancellationToken cancellation) =>
        RunCommandAsync(command, cancellation);

    /// <summary>고른 기능의 표시용 조회. 다른 기능이나 페이지로 갔으면 null이다.</summary>
    internal async Task<EngineResult?> AskAsync(EngineCommand command)
    {
        EngineResult? result = null;
        var feature = _featureCancel.Token;
        await RunInBackgroundAsync(async cancellation =>
        {
            using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellation, feature);
            var answer = await Context.Engine.QueryAsync(command, both.Token);
            result = both.IsCancellationRequested ? null : answer;
        });
        return result;
    }

    /// <summary>실행 전 확인에 쓸 계획을 받는다. 받지 못하면 실패 화면으로 가고 null을 돌려준다.</summary>
    internal async Task<EngineResult?> PlanAsync(AdvancedJob job)
    {
        var command = job.Command;
        var result = await AskAsync(EngineCommand.Query(
            $"plan {command.Name}", [.. command.Arguments.Where(argument => argument != "--yes")]));
        if (result is null or { IsDone: true })
        {
            return result;
        }

        LogLines.Clear();
        SetHistoryUnsaved(false);
        AnnounceAutoSwitch();
        ShowOutcome(job, job.Fail(this, result));
        return null;
    }

    /// <summary>실행 전 확인 대화상자를 띄운다. 기기를 쓰면 열려 있는 동안 연결을 지켜본다.</summary>
    internal async Task<bool> ConfirmAsync(AdvancedJob job, ConfirmRequest request)
    {
        IsPreparing = false;
        return await Context.Dialogs.ConfirmRunAsync(job.Device is { } device
            ? request with { RecheckKey = "adv.confirm.recheck", Target = Monitor.Watch(device) }
            : request);
    }

    /// <summary>순정이 아닌 기기의 락을 막는다. 닫으면 누른 화면에 머문다.</summary>
    internal async Task ShowLockBlockedAsync(BootCheck check)
    {
        IsPreparing = false;
        await Context.Dialogs.ShowLockBlockedAsync(check, offersUnroot: false);
    }

    /// <summary>순정인지 확인하지 못한 기기를 락해도 되는지 묻는다.</summary>
    internal async Task<bool> ConfirmLockUnverifiedAsync(BootCheck check, bool isOtherMode)
    {
        IsPreparing = false;
        var isAccepted = await Context.Dialogs.ConfirmLockUnverifiedAsync(check, isOtherMode);
        IsPreparing = isAccepted;
        return isAccepted;
    }

    internal ICommand OpenFolderCommand(string path) => new AsyncRelayCommand(() => Desktop.OpenFolderAsync(path));

    internal ICommand UseImageCommand(string path) => new AsyncRelayCommand(() => GoAsync(Flash, byAction: true, () => Flash.UseFile(path)));

    protected override void ShowBar()
    {
        Secondary = CurrentScreen == AdvancedScreen.S015 && _job is not null
            ? new BottomBarButton(Strings.Get("common.button.ok"), ConfirmResultCommand)
            : null;
        Primary = CurrentScreen switch
        {
            AdvancedScreen.S004 => new BottomBarButton(
                Strings.Get("common.button.refresh"), RefreshCommand, IsAccent: true, IsBusy: Monitor.IsRefreshing),
            AdvancedScreen.S014 => new BottomBarButton(Strings.Get("common.button.stop"), StopCommand),
            AdvancedScreen.S015 when Secondary is not null =>
                new BottomBarButton(Strings.Get("common.button.retry"), RetryCommand, IsAccent: true),
            AdvancedScreen.S009 or AdvancedScreen.S015 =>
                new BottomBarButton(Strings.Get("common.button.ok"), ConfirmResultCommand, IsAccent: true),
            _ => new BottomBarButton(Strings.Get(SelectedFeature.RunKey), RunCommand, IsAccent: true),
        };
    }

    protected override void OnTaskChanged()
    {
        Monitor.IsPaused = IsBusy;
        OnPropertyChanged(nameof(IsListEnabled));
        NotifyFileCommands();
        MainCommand.NotifyCanExecuteChanged();
        SelectFeatureCommand.NotifyCanExecuteChanged();
        UpdateState();
    }

    protected override void OnHistoryOpened(string id) => _historyId = id;

    partial void OnIsPreparingChanged(bool value)
    {
        NotifyFileCommands();
        UpdateState();
    }

    private void NotifyFileCommands()
    {
        Flash.NotifyCommands();
        Sin.NotifyCommands();
    }

    private DependencyInfo? DependencyOf(string id) => _dependencies?.FirstOrDefault(item => item.Id == id);

    /// <summary>필수 프로그램과 EFS 프로필은 페이지에 들어올 때 한 번 읽는다. 이동하려다 취소됐으면 다음 기능을 열 때 다시 읽는다.</summary>
    private async void LoadPage()
    {
        if (_isLoadingPage)
        {
            return;
        }

        _isLoadingPage = true;
        await Task.WhenAll(RunInBackgroundAsync(LoadDependenciesAsync), RunInBackgroundAsync(LoadProfileAsync));
        _isLoadingPage = false;
    }

    private async Task LoadDependenciesAsync(CancellationToken cancellation)
    {
        if (_dependencies is not null)
        {
            return;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(DependencyLimit);
        var result = await Context.Engine.QueryAsync(EngineCommand.Query("dependencies check", "--for=adv"), limit.Token);
        if (!cancellation.IsCancellationRequested)
        {
            _dependencies = result.IsDone ? [.. result.Items.Select(DependencyInfo.FromItem)] : [];
            UpdateState();
        }
    }

    private async Task LoadProfileAsync(CancellationToken cancellation)
    {
        if (Efs.HasStatus)
        {
            return;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(ProfileLimit);
        var result = await Context.Engine.QueryAsync(EngineCommand.Query("patches status"), limit.Token);
        if (!cancellation.IsCancellationRequested)
        {
            Efs.ShowStatus(result);
        }
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        foreach (var group in Groups)
        {
            group.Refresh();
        }
    }

    private void OnDevicesUpdated()
    {
        SelectedFeature.OnDevicesUpdated();
        UpdateState();
    }

    private void OnMonitorChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DeviceMonitor.IsRefreshing):
                RefreshCommand.NotifyCanExecuteChanged();
                if (CurrentScreen == AdvancedScreen.S004)
                {
                    ShowBar();
                }

                break;
            case nameof(DeviceMonitor.Target):
                Reboot.OnDevicesUpdated();
                Efs.OnDevicesUpdated();
                UpdateState();
                break;
        }
    }

    /// <summary>입력, 기기나 프로그램이 바뀌면 실행할 수 있는지와 이유를 다시 알린다.</summary>
    private void UpdateState()
    {
        OnPropertyChanged(nameof(ExtraText));
        OnPropertyChanged(nameof(ExtraLabel));
        OnPropertyChanged(nameof(NeedKeys));
        OnPropertyChanged(nameof(MissingToolText));
        OnPropertyChanged(nameof(MissingToolLinkText));
        OnPropertyChanged(nameof(HasMissingTool));
        RunCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    private void Show(AdvancedScreen screen)
    {
        CurrentScreen = screen;
        ShowBar();
        foreach (var name in new[]
        {
            nameof(RunStatusKind), nameof(HasProgress), nameof(ProgressValue), nameof(ItemsText), nameof(Causes), nameof(HasCauses), nameof(ShowsRootGuide),
            nameof(Notes), nameof(ResultLinkText), nameof(StopKind), nameof(RunAppendedText),
        })
        {
            OnPropertyChanged(name);
        }

        ConfirmResultCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        UpdateState();
    }

    private void Open(AdvancedFeature feature, bool byAction)
    {
        SelectedFeature.Leave();
        _featureCancel.Cancel();
        _featureCancel = new CancellationTokenSource();
        IsPreparing = false;
        _job = null;
        _outcome = null;
        LogLines.Clear();
        EntersByAction = byAction;
        SelectedFeature = feature;
        Show(feature.Screen);
        LoadPage();
        feature.Enter();
    }

    private void ShowOutcome(AdvancedJob job, AdvancedOutcome outcome)
    {
        // 다시 시도할 수 없으면 입력했던 언락 코드도 남기지 않는다.
        _job = outcome is { Screen: AdvancedScreen.S015, IsStopped: false } && job.CanRetry ? job : null;
        _outcome = outcome;
        SetRunMessage(outcome.Text);
        Show(outcome.Screen);
    }

    /// <summary>조회 중이면 물은 뒤 멈추고 기능을 연다. 표시용 조회는 묻지 않는다.</summary>
    private async Task GoAsync(AdvancedFeature feature, bool byAction, Action? prepare = null)
    {
        if (_isMoving || !await Context.Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Page) || _isMoving || IsLeaving)
        {
            return;
        }

        _isMoving = true;
        try
        {
            if (IsBusy)
            {
                await CancelRunningAsync();
                if (RunningKind == EngineTaskKind.Write)
                {
                    // 취소하는 사이에 기록이 시작됐다. 실행 화면에 남아 결과를 보인다.
                    return;
                }
            }

            prepare?.Invoke();
            Open(feature, byAction);
        }
        finally
        {
            _isMoving = false;
        }
    }

    private async Task LeaveAsync(AppPage page)
    {
        if (IsLeaving || !await Context.Dialogs.ConfirmLeaveAsync(this, page == AppPage.Home ? LeaveTarget.Home : LeaveTarget.Page) || IsLeaving)
        {
            return;
        }

        IsLeaving = true;
        await CancelRunningAsync();
        if (RunningKind == EngineTaskKind.Write)
        {
            IsLeaving = false;
            return;
        }

        await CloseHistoryAsync();
        Context.Navigator.Open(page);
    }

    private bool CanMove() => RunningKind != EngineTaskKind.Write && !IsLeaving;

    // 이동을 묻는 동안 버튼이 비활성이면 대화상자를 닫은 뒤 포커스가 돌아오지 못한다.
    [RelayCommand(CanExecute = nameof(CanMove), AllowConcurrentExecutions = true)]
    private Task MainAsync() => LeaveAsync(AppPage.Home);

    [RelayCommand(CanExecute = nameof(CanMove), AllowConcurrentExecutions = true)]
    private Task SelectFeatureAsync(AdvancedFeature feature) => GoAsync(feature, byAction: false);

    [RelayCommand]
    private Task GoRebootAsync() => GoAsync(Reboot, byAction: true);

    [RelayCommand]
    private Task GoVolteAsync() => GoAsync(Volte, byAction: true);

    /// <summary>빠진 프로그램을 확인할 페이지로 간다.</summary>
    [RelayCommand]
    private Task OpenMissingToolAsync() => MissingTool is { } id ? LeaveAsync(ToolLink(id).Page) : Task.CompletedTask;

    /// <summary>기기 표의 오류가 알려 준 필수 프로그램 설치로 간다.</summary>
    [RelayCommand]
    private Task OpenDependenciesAsync() => LeaveAsync(AppPage.Dependencies);

    [RelayCommand]
    private Task OpenResultLinkAsync() => _outcome?.Link is { } link ? LeaveAsync(link.Page) : Task.CompletedTask;

    private bool CanRefresh() => !Monitor.IsRefreshing;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => Monitor.RefreshAsync();

    private bool CanRun() =>
        !IsLeaving
        && !IsBusy
        && !IsPreparing
        && CurrentScreen == SelectedFeature.Screen
        && MissingTool is null
        && SelectedFeature.IsReady
        && (!ShowsDevice || (Monitor.HasResult && Monitor.CanUse(SelectedFeature.Modes)));

    // 확인을 묻는 동안 비활성이면 대화상자를 닫은 뒤 포커스가 돌아오지 못한다.
    [RelayCommand(CanExecute = nameof(CanRun), AllowConcurrentExecutions = true)]
    private async Task RunAsync()
    {
        var feature = SelectedFeature;
        var visit = _featureCancel;
        DeviceInfo? device = null;
        if (ShowsDevice && ((device = await FindDeviceAsync(feature.Modes)) is null || !IsStillOn(visit)))
        {
            return;
        }

        await StartAsync(feature.CreateJob(device));
    }

    private bool CanStop() => CurrentScreen == AdvancedScreen.S014 && IsBusy && !IsStopping && StopKind is not null;

    [RelayCommand(CanExecute = nameof(CanStop), AllowConcurrentExecutions = true)]
    private Task Stop() => StopAsync();

    private bool CanConfirmResult() => _outcome is not null;

    [RelayCommand(CanExecute = nameof(CanConfirmResult))]
    private void ConfirmResult() => Open(SelectedFeature, byAction: true);

    private bool CanRetry() =>
        !IsLeaving && !IsPreparing && CurrentScreen == AdvancedScreen.S015 && _job is not null;

    [RelayCommand(CanExecute = nameof(CanRetry), AllowConcurrentExecutions = true)]
    private Task RetryAsync()
    {
        if (_job is not { } job)
        {
            return Task.CompletedTask;
        }

        // 언락과 락처럼 앞 실행이 모드를 바꿨을 수 있다. 지금 보이지 않으면 엔진이 다시 확인한다.
        var device = Monitor.Devices.FirstOrDefault(item => item.Serial == job.Device?.Serial && item.IsSelectable)?.Info ?? job.Device;
        return StartAsync(job.Retry(device));
    }

    /// <summary>대상 기기. 정해지지 않았으면 고르게 하고, 고르지 않으면 null이다.</summary>
    private async Task<DeviceInfo?> FindDeviceAsync(DeviceModes modes)
    {
        if (Monitor.Target is { } target)
        {
            return target;
        }

        if (await Context.Dialogs.SelectDeviceAsync(modes, [.. Monitor.Devices.Select(item => item.Info)]) is not { } serial)
        {
            return null;
        }

        Monitor.Choose(serial);
        if (Monitor.Target?.Serial != serial)
        {
            // 대화상자가 목록을 새로 읽어 여기에 아직 없는 기기를 골랐을 수 있다.
            if (!await PrepareAsync(Monitor.RefreshAsync))
            {
                return null;
            }
        }

        if (Monitor.Target is { } chosen && chosen.IsIn(modes))
        {
            return chosen;
        }

        RunDeclined?.Invoke(this, EventArgs.Empty);
        return null;
    }

    /// <summary>버튼을 누른 기능을 떠나지 않았고 다른 작업을 시작하지 않았다. 취소 토큰은 기능을 열 때마다 새로 만든다.</summary>
    private bool IsStillOn(CancellationTokenSource visit) => visit == _featureCancel && !IsLeaving && !IsBusy;

    /// <summary>실행을 준비하는 동안 실행을 막는다. 그사이 다른 기능을 열었으면 그 기능의 준비 상태는 건드리지 않는다.</summary>
    /// <returns>버튼을 누른 기능에 그대로 있다.</returns>
    private async Task<bool> PrepareAsync(Func<Task> work)
    {
        var visit = _featureCancel;
        IsPreparing = true;
        try
        {
            await work();
        }
        finally
        {
            if (visit == _featureCancel)
            {
                IsPreparing = false;
            }
        }

        return IsStillOn(visit);
    }

    private async Task StartAsync(AdvancedJob job)
    {
        var before = _outcome;
        var isConfirmed = false;
        if (!await PrepareAsync(async () => isConfirmed = await job.PrepareAsync(this)))
        {
            return;
        }

        if (!isConfirmed)
        {
            if (ReferenceEquals(_outcome, before))
            {
                RunDeclined?.Invoke(this, EventArgs.Empty);
            }
            else if (before is not null)
            {
                ResultReplaced?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        if (job.Device is { } device)
        {
            Monitor.Choose(device.Serial);
        }

        _job = job;
        _outcome = null;
        _historyId = null;
        LogLines.Clear();
        SetHistoryUnsaved(false);
        SetRunMessage(job.RunText);
        Show(AdvancedScreen.S014);
        await RunWorkAsync(async cancellation =>
        {
            var result = await RunCommandAsync(job.Command, cancellation, job.Start, Follow);
            var outcome = job.Finish(this, result);
            CloseHistory(result, outcome);
            if (_isMoving || IsLeaving)
            {
                return;
            }

            SetHistoryUnsaved(result.HasWarning("history-unsaved"));
            AnnounceAutoSwitch();
            if (outcome.Screen == AdvancedScreen.S009)
            {
                SelectedFeature.Leave();
            }

            ShowOutcome(job, outcome);
        });
    }

    private void Follow(EngineEvent message)
    {
        AddLog(message);
        if (_job is not { } job || message is LogEvent)
        {
            return;
        }

        var text = job.RunText;
        job.Follow(message);
        if (!ReferenceEquals(text, job.RunText))
        {
            SetRunMessage(job.RunText);
        }

        OnPropertyChanged(nameof(HasProgress));
        OnPropertyChanged(nameof(ProgressValue));
        if (job.IsClosingDiag)
        {
            OnPropertyChanged(nameof(StopKind));
            StopCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>결과 화면으로 갔으면 뒤따르는 재부팅이 남았어도 완료로 닫는다. 화면은 기다리지 않는다.</summary>
    private void CloseHistory(EngineResult result, AdvancedOutcome outcome)
    {
        if (_historyId is { } id)
        {
            _historyId = null;
            _historyClosing = Context.Engine.FinishHistoryAsync(
                id,
                outcome.Screen == AdvancedScreen.S009 ? "done" : result.Exit switch
                {
                    EngineExit.Partial => "partial",
                    EngineExit.Cancelled => "cancelled",
                    // 엔진이 종료 코드를 남기지 못했으면 마친 항목으로 정한다.
                    _ when result.Reason == EngineResult.EngineExitReason
                        && (result.HasDone("common.step.flash") || result.HasDone("common.step.efs.upload")) => "partial",
                    _ => "failed",
                },
                outcome.Text);
        }
    }
}
