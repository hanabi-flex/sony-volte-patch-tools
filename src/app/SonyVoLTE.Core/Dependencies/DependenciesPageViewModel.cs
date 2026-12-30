using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Dependencies;

/// <summary>필수 프로그램 설치의 화면. 이름은 화면 ID의 끝 번호다.</summary>
public enum DependenciesScreen
{
    /// <summary>재부팅 필요.</summary>
    S005,

    /// <summary>점검 중.</summary>
    S008,

    /// <summary>점검 결과와 항목 선택.</summary>
    S009,

    /// <summary>설치 중.</summary>
    S010,

    /// <summary>제거 중.</summary>
    S011,

    /// <summary>완료.</summary>
    S012,

    /// <summary>실패나 중단.</summary>
    S013,
}

public enum DependencyOperation
{
    Install,
    Remove,
}

/// <summary>필수 프로그램의 점검, 설치와 제거(V02-01).</summary>
public sealed partial class DependenciesPageViewModel : ObservableObject, IBottomBarSource, IPageTask
{
    private readonly WizardContext _context;
    private readonly Func<bool> _reboot;

    private EngineRun? _check;
    private Task _checking = Task.CompletedTask;
    private bool _isCheckCancelled;
    private bool _isLeaving;

    private EngineRun? _run;
    private IReadOnlyList<DependencyRow> _targets = [];
    private readonly HashSet<string> _started = [];
    private readonly HashSet<string> _ended = [];
    private readonly HashSet<string> _done = [];
    private DependencyRow? _current;
    private bool _isWaitingForConsent;

    private RunResult? _result;

    // 실패한 항목만 다시 시도해도 앞서 마친 항목의 재부팅은 남아 있다.
    private readonly HashSet<DependencyRow> _rebootRows = [];
    private Task _historyClosing = Task.CompletedTask;
    private bool _hasRebootFailed;

    /// <param name="reboot">Windows를 다시 시작한다. 거부되면 false.</param>
    public DependenciesPageViewModel(WizardContext context, Func<bool> reboot)
    {
        _context = context;
        _reboot = reboot;
    }

    public event EventHandler? AutoSwitching;

    /// <summary>점검이 끝나기를 기다리는 시간. 넘기면 점검하지 못한 것으로 본다.</summary>
    public TimeSpan CheckLimit { get; init; } = TimeSpan.FromSeconds(30);

    // 화면이 바뀔 때는 여러 값이 함께 바뀐다. 하단 버튼 줄과 대화상자가 중간 값을 보지 않게 모두 바꾼 뒤 Refresh로 한꺼번에 알린다.
    public DependenciesScreen CurrentScreen { get; private set; } = DependenciesScreen.S008;

    public DependencyOperation Operation { get; private set; }

    /// <summary>설치를 마치면 돌아갈 VoLTE 패치의 위치. 다른 곳에서 들어왔으면 null.</summary>
    public WizardReturnTarget? ReturnTarget { get; private set; }

    public ObservableCollection<DependencyRow> Items { get; } = [];

    /// <summary>상세 패널에 보일 항목.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedItem))]
    public partial DependencyRow? SelectedItem { get; set; }

    public ObservableCollection<LogLine> LogLines { get; } = [];

    public EngineTaskKind RunningKind { get; private set; }

    /// <summary>화면이 스스로 시작한 점검 중이다. 묻지 않고 취소할 수 있다.</summary>
    public bool IsAutoChecking { get; private set; }

    /// <summary>설치나 제거 직전에 상태를 다시 확인하고 있다.</summary>
    public bool IsVerifying { get; private set; }

    public bool IsStopping { get; private set; }

    public StopKind? StopKind => CurrentScreen switch
    {
        DependenciesScreen.S010 => Controls.StopKind.Install,
        DependenciesScreen.S011 => Controls.StopKind.Remove,
        _ => null,
    };

    public bool IsListArea => CurrentScreen is DependenciesScreen.S008 or DependenciesScreen.S009;

    public bool IsRunArea => !IsListArea;

    public bool HasCheckError { get; private set; }

    public bool HasCheckResult => CurrentScreen == DependenciesScreen.S009 && !HasCheckError;

    public bool HasSelectedItem => SelectedItem is not null;

    /// <summary>항목을 하나도 받지 못했으면 오류 문구만 보인다.</summary>
    public bool ShowToggleAll => Items.Count > 0 || !HasCheckError;

    public bool? AllChecked
    {
        get
        {
            var rows = Items.Where(row => !row.IsCustom).ToList();
            return rows.Any(row => row.IsChecked) ? rows.All(row => row.IsChecked) ? true : null : false;
        }
    }

    public bool ShowRemoveHint => CurrentScreen == DependenciesScreen.S009 && Checked is { Count: > 0 } rows && !rows.All(row => row.CanRemove);

    public string PageTitle => Strings.Get(CurrentScreen switch
    {
        DependenciesScreen.S010 or DependenciesScreen.S011 => Key("title", installPrefix: "install."),
        DependenciesScreen.S012 or DependenciesScreen.S005 => Key("done.title"),
        DependenciesScreen.S013 => Key(IsCancelled ? "cancelled.title" : "failed.title"),
        _ => "common.page.deps",
    });

    public string LogLabel => Strings.Get(Operation == DependencyOperation.Install ? "deps.log.install" : "deps.log.remove");

    public int TotalCount => _targets.Count;

    public int CompletedCount => _ended.Count;

    public bool ShowMain => IsListArea;

    public BottomBarButton? Tertiary =>
        CurrentScreen == DependenciesScreen.S009 ? Button("deps.button.recheck", RecheckCommand) : null;

    public BottomBarButton? Secondary => CurrentScreen switch
    {
        DependenciesScreen.S008 or DependenciesScreen.S009 => Button("deps.button.remove", RemoveCommand),
        DependenciesScreen.S005 or DependenciesScreen.S013 => Button("common.button.ok", OkCommand),
        _ => null,
    };

    public BottomBarButton? Primary => CurrentScreen switch
    {
        DependenciesScreen.S010 or DependenciesScreen.S011 => Button("common.button.cancel", CancelCommand),
        DependenciesScreen.S012 => Button("common.button.ok", OkCommand, isAccent: true),
        DependenciesScreen.S005 => Button("deps.button.rebootnow", RebootCommand, isAccent: true),
        DependenciesScreen.S013 => Button("common.button.retry", RetryCommand, isAccent: true),
        _ => Button("deps.button.install", InstallCommand, isAccent: true),
    };

    public string? ConsentText => null;

    public bool IsConsentChecked { get; set; }

    public bool MovesConsentToBody => false;

    public object? StatusContent => null;

    public string? StatusText => CurrentScreen switch
    {
        DependenciesScreen.S008 or DependenciesScreen.S009 => null,
        DependenciesScreen.S010 or DependenciesScreen.S011 => RunText(),
        _ when _hasRebootFailed => Strings.Get("deps.reboot.failed"),
        _ => Strings.Format(_result!.Status) + (_result.IsHistoryUnsaved ? "\n" + Strings.Get("common.run.historyunsaved.body") : string.Empty),
    };

    public StatusLineKind? StatusKind => CurrentScreen switch
    {
        DependenciesScreen.S008 or DependenciesScreen.S009 => null,
        DependenciesScreen.S010 or DependenciesScreen.S011 => StatusLineKind.Running,
        DependenciesScreen.S012 => StatusLineKind.Done,
        DependenciesScreen.S005 => _hasRebootFailed ? StatusLineKind.Failed : StatusLineKind.Warning,
        _ => IsCancelled ? StatusLineKind.Warning : StatusLineKind.Failed,
    };

    public BottomBarProgress? Progress => CurrentScreen switch
    {
        DependenciesScreen.S008 or DependenciesScreen.S009 => null,
        DependenciesScreen.S010 or DependenciesScreen.S011 => new BottomBarProgress((double)CompletedCount / TotalCount),
        DependenciesScreen.S012 or DependenciesScreen.S005 => new BottomBarProgress(1),
        _ => new BottomBarProgress(
            (double)_result!.DoneCount / TotalCount, IsCancelled ? BottomBarProgressState.Paused : BottomBarProgressState.Error),
    };

    public bool HasResultCard => CurrentScreen is DependenciesScreen.S005 or DependenciesScreen.S013;

    public StatusCardKind ResultCardKind =>
        CurrentScreen == DependenciesScreen.S005 || IsCancelled ? StatusCardKind.Warning : StatusCardKind.Failed;

    public string ResultCardTitle => CurrentScreen switch
    {
        DependenciesScreen.S005 => Strings.Get("deps.reboot.card.title"),
        DependenciesScreen.S013 when IsCancelled => Strings.Get("deps.cancelled.card"),
        DependenciesScreen.S013 => Strings.Get(Key(_result!.DoneCount > 0 ? "failed.card.partial" : "failed.card.all")),
        _ => string.Empty,
    };

    public string ResultCardBody => CurrentScreen switch
    {
        DependenciesScreen.S005 => Strings.Format(
            "deps.reboot.card.body", "name", string.Join(", ", Items.Where(_rebootRows.Contains).Select(row => row.Name))),
        DependenciesScreen.S013 when _result!.ErrorKey is { } key => Strings.Get(key),
        DependenciesScreen.S013 => string.Join('\n', _result!.Items.Select(ResultLine)),
        _ => string.Empty,
    };

    private Strings Strings => _context.Strings;

    private IReadOnlyList<DependencyRow> Checked => [.. Items.Where(row => row.IsChecked)];

    private bool IsCancelled => _result?.Exit == EngineExit.Cancelled;

    private bool IsReady => CurrentScreen == DependenciesScreen.S009 && !IsVerifying;

    private bool CanLeave => IsListArea && !_isLeaving;

    public bool CanToggleAll => IsReady && Items.Any(row => row.CanCheck);

    private bool CanInstall => IsReady && Checked.Count > 0;

    private bool CanRemove => CanInstall && Checked.All(row => row.CanRemove);

    private bool CanCancel => CurrentScreen is DependenciesScreen.S010 or DependenciesScreen.S011 && !IsStopping;

    private bool CanConfirm => CurrentScreen is DependenciesScreen.S012 or DependenciesScreen.S005 or DependenciesScreen.S013;

    private bool CanRetry => CurrentScreen == DependenciesScreen.S013 && _result!.DoneCount < TotalCount;

    private bool CanReboot => CurrentScreen == DependenciesScreen.S005;

    /// <summary>페이지에 들어왔다. 점검을 스스로 시작한다.</summary>
    public Task EnterAsync(WizardReturnTarget? target)
    {
        ReturnTarget = target;
        Strings.PropertyChanged += OnLanguageChanged;
        return CheckAsync(isAuto: true);
    }

    /// <summary>페이지를 떠났다.</summary>
    public void Close() => Strings.PropertyChanged -= OnLanguageChanged;

    public Task CancelRunningAsync()
    {
        if (!_checking.IsCompleted)
        {
            _isCheckCancelled = true;
            _check!.Cancel();
        }

        return _checking;
    }

    /// <summary>설치나 제거의 기록과 돌아갈 단계의 기록을 닫는다.</summary>
    public Task CloseHistoryAsync() => Task.WhenAll(_historyClosing, _context.Session.DropPausedStepAsync());

    [RelayCommand(CanExecute = nameof(CanLeave), AllowConcurrentExecutions = true)]
    private async Task MainAsync()
    {
        if (!await _context.Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Home) || _isLeaving)
        {
            return;
        }

        _isLeaving = true;
        MainCommand.NotifyCanExecuteChanged();
        await CancelRunningAsync();
        await _context.Session.DropPausedStepAsync();
        _context.Navigator.Open(AppPage.Home);
    }

    /// <summary>모두 골랐으면 모두 풀고, 아니면 모두 고른다.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleAll))]
    private void ToggleAll()
    {
        var isChecked = AllChecked != true;
        foreach (var row in Items.Where(row => row.CanCheck))
        {
            row.IsChecked = isChecked;
        }
    }

    [RelayCommand(CanExecute = nameof(IsReady))]
    private Task RecheckAsync() => CheckAsync(isAuto: false);

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private Task InstallAsync() => VerifyAndRunAsync(DependencyOperation.Install);

    // 대화상자가 떠 있는 동안 버튼이 비활성이면 닫은 뒤 포커스가 돌아오지 못한다. 같은 대화상자는 두 번 뜨지 않는다.
    [RelayCommand(CanExecute = nameof(CanRemove), AllowConcurrentExecutions = true)]
    private async Task RemoveAsync()
    {
        var rows = Checked;
        if (await _context.Dialogs.ConfirmRemoveDependenciesAsync([.. rows.Select(row => row.NameKey)], rows.Any(row => row.IsUnrecorded))
            && CanRemove)
        {
            await VerifyAndRunAsync(DependencyOperation.Remove);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel), AllowConcurrentExecutions = true)]
    private async Task CancelAsync()
    {
        // 관리자 권한을 기다리는 동안에는 아직 시작한 명령이 없어 묻지 않는다.
        if ((_isWaitingForConsent || await _context.Dialogs.ConfirmStopAsync(this)) && CanCancel)
        {
            IsStopping = true;
            _run!.Cancel();
            Refresh();
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private Task OkAsync()
    {
        // 단계에 필요한 항목이 전부터 재부팅을 기다리고 있으면 돌아가도 다시 막힌다.
        if (CurrentScreen == DependenciesScreen.S012 && Operation == DependencyOperation.Install && ReturnTarget is not null
            && !Items.Any(row => row is { Status: DependencyStatus.Reboot, Info.IsRequired: true }))
        {
            _context.Navigator.Open(AppPage.Wizard, ReturnTarget);
            return Task.CompletedTask;
        }

        return CheckAsync(isAuto: true);
    }

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync() => RunAsync(Operation, [.. _result!.Items.Where(item => !item.IsDone).Select(item => item.Row)]);

    [RelayCommand(CanExecute = nameof(CanReboot), AllowConcurrentExecutions = true)]
    private async Task RebootAsync()
    {
        if (!await _context.Dialogs.ConfirmRebootAsync() || !CanReboot)
        {
            return;
        }

        // Windows가 끝나면 엔진도 끝나므로 작업 기록을 먼저 닫는다.
        await _historyClosing;
        _hasRebootFailed = !_reboot();
        Refresh();
        if (!_hasRebootFailed)
        {
            await _context.Session.DropPausedStepAsync();
        }
    }

    private async Task CheckAsync(bool isAuto)
    {
        foreach (var row in Items)
        {
            row.IsChecked = false;
            row.ShowChecking();
        }

        CurrentScreen = DependenciesScreen.S008;
        HasCheckError = false;
        IsAutoChecking = isAuto;
        RunningKind = isAuto ? EngineTaskKind.None : EngineTaskKind.Read;
        Refresh();

        var found = await QueryAsync(AddChecking);
        IsAutoChecking = false;
        RunningKind = EngineTaskKind.None;
        if (_isCheckCancelled)
        {
            Refresh();
            return;
        }

        AnnounceAutoSwitch();
        if (found is null)
        {
            ShowCheckError();
            return;
        }

        ShowFound(found);
        foreach (var row in Items)
        {
            row.IsChecked = row is { Status: DependencyStatus.Required, IsCustom: false } && (ReturnTarget is null || row.Info!.IsRequired);
        }

        CurrentScreen = DependenciesScreen.S009;
        Refresh();
    }

    private void ShowCheckError()
    {
        foreach (var row in Items)
        {
            row.ShowError();
        }

        CurrentScreen = DependenciesScreen.S009;
        HasCheckError = true;
        Refresh();
    }

    /// <summary>고른 항목이 화면에 보인 상태 그대로일 때만 실행한다.</summary>
    private async Task VerifyAndRunAsync(DependencyOperation operation)
    {
        var targets = Checked;
        IsVerifying = true;
        RunningKind = EngineTaskKind.Read;
        Refresh();

        var found = await QueryAsync(received: null);
        if (_isCheckCancelled || found is null)
        {
            IsVerifying = false;
            RunningKind = EngineTaskKind.None;
            if (_isCheckCancelled)
            {
                Refresh();
            }
            else
            {
                AnnounceAutoSwitch();
                ShowCheckError();
            }

            return;
        }

        AnnounceAutoSwitch();
        if (targets.Any(row => found.FirstOrDefault(info => info.Id == row.Id) is not { } info || row.DiffersFrom(info)))
        {
            IsVerifying = false;
            await CheckAsync(isAuto: true);
            return;
        }

        // 조회와 기록 사이에 작업이 없는 순간을 두지 않는다.
        _rebootRows.Clear();
        await RunAsync(operation, targets);
    }

    /// <summary>점검 명령을 실행한다. 취소했는지는 <see cref="_isCheckCancelled"/>로 본다.</summary>
    /// <returns>설치 항목. 점검하지 못했으면 null.</returns>
    private Task<IReadOnlyList<DependencyInfo>?> QueryAsync(Action<StepEvent>? received)
    {
        string[] arguments = ReturnTarget is { } target ? [$"--for={WizardSession.StepName(target.Step)}"] : [];
        _isCheckCancelled = false;
        var run = _check = _context.Engine.Start(EngineCommand.Run("dependencies check", arguments));
        _ = LimitAsync();
        var checking = ReadAsync();
        _checking = checking;
        return checking;

        async Task LimitAsync()
        {
            await Task.WhenAny(run.Completion, Task.Delay(CheckLimit));
            run.Cancel();
        }

        async Task<IReadOnlyList<DependencyInfo>?> ReadAsync()
        {
            await foreach (var message in run.Events)
            {
                if (message is StepEvent { IsStart: true } step && !_isCheckCancelled)
                {
                    received?.Invoke(step);
                }
            }

            var result = await run.Completion;
            IReadOnlyList<DependencyInfo> found = [.. result.Items.Select(DependencyInfo.FromItem).Where(info => !info.IsBundled)];
            return result.IsDone && found.Count > 0 ? found : null;
        }
    }

    /// <summary>점검을 시작한 항목의 줄을 만든다. 번들 도구는 여기서 설치할 수 없어 넣지 않는다.</summary>
    private void AddChecking(StepEvent step)
    {
        if (step.Args.GetValueOrDefault("kind") is "install" && Items.All(row => row.Id != step.Id))
        {
            Insert(Items.Count, step.Id, step.NameKey ?? $"deps.item.{step.Id}.name");
            SelectedItem ??= Items[0];
        }
    }

    /// <summary>목록을 엔진의 항목과 순서에 맞춘다.</summary>
    private void ShowFound(IReadOnlyList<DependencyInfo> found)
    {
        var selected = SelectedItem?.Id;
        for (var index = 0; index < found.Count; index++)
        {
            var info = found[index];
            var old = Items.FirstOrDefault(row => row.Id == info.Id);
            if (old is null)
            {
                Insert(index, info.Id, info.NameKey);
            }
            else if (Items.IndexOf(old) is var place && place != index)
            {
                Items.Move(place, index);
            }

            Items[index].Show(info);
        }

        while (Items.Count > found.Count)
        {
            Items[^1].PropertyChanged -= OnRowChanged;
            Items.RemoveAt(Items.Count - 1);
        }

        // 줄을 옮기거나 지우면 목록 컨트롤이 선택을 푼다.
        SelectedItem = Items.FirstOrDefault(row => row.Id == selected) ?? Items[0];
    }

    private void Insert(int index, string id, string nameKey)
    {
        var row = new DependencyRow(id, nameKey, Strings);
        row.PropertyChanged += OnRowChanged;
        Items.Insert(index, row);
    }

    private async Task RunAsync(DependencyOperation operation, IReadOnlyList<DependencyRow> targets)
    {
        _targets = targets;
        _started.Clear();
        _ended.Clear();
        _done.Clear();
        _current = targets[0];
        _isWaitingForConsent = false;
        LogLines.Clear();
        Operation = operation;
        CurrentScreen = operation == DependencyOperation.Install ? DependenciesScreen.S010 : DependenciesScreen.S011;
        IsVerifying = false;
        IsStopping = false;
        RunningKind = EngineTaskKind.Write;

        // 첫 단계를 알리기 전에 취소해도 설치 프로그램을 끊지 않게 처음부터 기록으로 둔다.
        var name = operation == DependencyOperation.Install ? "install" : "remove";
        var run = _run = _context.Engine.Start(EngineCommand.Run($"dependencies {name}", ["--yes", .. targets.Select(row => row.Id)]) with
        {
            Kind = EngineTaskKind.Write,
            History = new HistoryArguments($"deps.{name}", "deps"),
        });
        Refresh();

        await foreach (var message in run.Events)
        {
            if (message is not ResultEvent)
            {
                Receive(message);
            }
        }

        var result = await run.Completion;
        if (result.Reason == "recheck")
        {
            // 앱이 확인한 뒤에 상태가 바뀌어 엔진이 실행하지 않았다. 앱의 재확인에서 찾은 때와 같다.
            CloseHistory(result, new Message(Key("failed.status"), new Dictionary<string, object> { ["count"] = 0, ["total"] = TotalCount }));
            AnnounceAutoSwitch();
            IsStopping = false;
            await CheckAsync(isAuto: true);
            return;
        }

        Finish(result);
    }

    private void Receive(EngineEvent message)
    {
        _isWaitingForConsent = message is ActionEvent { Action: "admin-consent" };
        switch (message)
        {
            case StepEvent { IsStart: true } step when _targets.FirstOrDefault(row => row.Id == step.Id) is { } row:
                _started.Add(step.Id);
                _current = row;

                // 줄 전체를 자리 표시자로 둔 값은 문자열 키가 아니어서 그대로 틀이 된다. 항목 이름은 언어를 바꾸면 따라 바뀐다.
                LogLines.Add(new LogLine(LogLineKind.Heading, LogLevel.Normal, null, "[{current}/{total}] {step}", new Dictionary<string, object>
                {
                    ["current"] = _started.Count,
                    ["total"] = TotalCount,
                    ["step"] = new Message(
                        Operation == DependencyOperation.Install ? "common.step.install" : "common.step.remove",
                        new Dictionary<string, object> { ["name"] = new Message(row.NameKey) }),
                }));
                break;
            case StepEvent { IsStart: false } step when _targets.Any(row => row.Id == step.Id):
                _ended.Add(step.Id);
                if (step.Status == "done")
                {
                    _done.Add(step.Id);
                }

                break;
            case LogEvent log:
                LogLines.Add(log.Line);
                break;
        }

        Refresh();
    }

    private void Finish(EngineResult result)
    {
        IReadOnlyList<ItemResult> items = [.. _targets.Select(row => ItemOf(row, result))];
        var done = items.Count(item => item.IsDone);
        _rebootRows.UnionWith(items.Where(item => item.NeedsReboot).Select(item => item.Row));
        var needsReboot = _rebootRows.Count > 0;
        var screen = !result.IsDone ? DependenciesScreen.S013
            : needsReboot ? DependenciesScreen.S005
            : DependenciesScreen.S012;
        var statusKey = result.Exit switch
        {
            EngineExit.Done => Key(needsReboot ? "reboot.status" : "done.status"),
            EngineExit.Cancelled => "deps.cancelled.status",
            _ => Key("failed.status"),
        };
        var status = new Message(statusKey, new Dictionary<string, object> { ["count"] = done, ["total"] = TotalCount });
        _result = new RunResult(result.Exit, items, done, status, ErrorKeyOf(result), result.HasWarning("history-unsaved"));
        _hasRebootFailed = false;
        CloseHistory(result, status);
        AnnounceAutoSwitch();
        if (result.IsDone)
        {
            LogLines.Add(new LogLine(
                LogLineKind.Verdict,
                needsReboot ? LogLevel.Warning : LogLevel.Ok,
                null,
                Key(needsReboot ? "reboot.summary" : "done.summary"),
                new Dictionary<string, object> { ["count"] = TotalCount }));
        }

        CurrentScreen = screen;
        IsStopping = false;
        RunningKind = EngineTaskKind.None;
        Refresh();
    }

    private void CloseHistory(EngineResult result, Message status)
    {
        if (result.HistoryId is { } id)
        {
            _historyClosing = _context.Engine.FinishHistoryAsync(id, OutcomeOf(result.Exit), status);
        }
    }

    private ItemResult ItemOf(DependencyRow row, EngineResult result)
    {
        var item = result.Items.FirstOrDefault(item => item.Id == row.Id);
        if (item is null ? result.IsDone || _done.Contains(row.Id) : item.Status == "done")
        {
            return item is not null && DependencyInfo.FromItem(item).IsRebootPending
                ? new ItemResult(row, true, true, new Message("deps.reason.reboot"))
                : new ItemResult(row, true, false, new Message(ReasonKey("ok")));
        }

        return new ItemResult(row, false, false, item?.Status switch
        {
            "unknown" => new Message("common.status.unknown"),
            "failed" => item.Reason switch
            {
                "uac" => new Message("deps.reason.uac"),
                "command-failed" when item.Args.ContainsKey("code") => new Message(ReasonKey("exitcode"), item.Args),
                "verify" => new Message("deps.reason.verify"),
                "missing" => new Message("deps.reason.missing"),
                "inuse" => new Message("deps.reason.inuse"),
                _ => new Message("common.status.failed"),
            },
            _ => new Message("common.status.skipped"),
        });
    }

    /// <summary>작업을 시작하지 못했거나 엔진이 끝나 항목별 결과가 없을 때의 문구. 있으면 null.</summary>
    private static string? ErrorKeyOf(EngineResult result) => result.Reason switch
    {
        _ when result.Exit is EngineExit.Done or EngineExit.Cancelled => null,
        "locked" => "common.run.locked.body",
        "history-unwritable" => "common.run.history.body",
        "tool-missing" => "common.run.toolmissing.body",
        EngineResult.EngineExitReason => "common.run.engine.body",
        _ when result.Exit is EngineExit.Failed or EngineExit.Partial && result.Items.Count > 0 => null,
        "timeout" => "common.run.timeout.body",
        "save-failed" => "common.run.savefailed.body",
        _ => "common.run.engine.body",
    };

    private static string OutcomeOf(EngineExit exit) => exit switch
    {
        EngineExit.Done => "done",
        EngineExit.Partial => "partial",
        EngineExit.Cancelled => "cancelled",
        _ => "failed",
    };

    private string RunText()
    {
        var name = Operation == DependencyOperation.Install ? "install" : "remove";
        return IsStopping ? Strings.Get($"deps.{name}.cancelling")
            : _isWaitingForConsent ? Strings.Get("deps.install.uac")
            : Strings.Format($"deps.{name}.status", new Dictionary<string, object>
            {
                ["name"] = _current!.Name,
                ["current"] = Math.Max(1, _started.Count),
                ["total"] = TotalCount,
            });
    }

    private string ResultLine(ItemResult item) => Strings.Format("deps.result.line", new Dictionary<string, object>
    {
        ["name"] = item.Row.Name,
        ["state"] = Strings.Format(item.Reason).Replace('\n', ' '),
    });

    /// <summary>설치 문구의 키. 제거 문구는 같은 이름 앞에 <c>remove.</c>가 붙는다.</summary>
    private string Key(string name, string installPrefix = "") =>
        "deps." + (Operation == DependencyOperation.Install ? installPrefix : "remove.") + name;

    private string ReasonKey(string name) => "deps.reason." + (Operation == DependencyOperation.Install ? string.Empty : "remove.") + name;

    private BottomBarButton Button(string key, IRelayCommand command, bool isAccent = false) => new(Strings.Get(key), command, isAccent);

    private void AnnounceAutoSwitch() => AutoSwitching?.Invoke(this, EventArgs.Empty);

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DependencyRow.IsChecked))
        {
            OnPropertyChanged(nameof(AllChecked));
            OnPropertyChanged(nameof(ShowRemoveHint));
            InstallCommand.NotifyCanExecuteChanged();
            RemoveCommand.NotifyCanExecuteChanged();
        }
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        foreach (var row in Items)
        {
            row.Refresh();
        }

        Refresh();
    }

    private void Refresh()
    {
        foreach (var row in Items)
        {
            row.IsLocked = !IsReady;
        }

        OnPropertyChanged(string.Empty);
        MainCommand.NotifyCanExecuteChanged();
        ToggleAllCommand.NotifyCanExecuteChanged();
        RecheckCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        OkCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        RebootCommand.NotifyCanExecuteChanged();
    }

    private sealed record ItemResult(DependencyRow Row, bool IsDone, bool NeedsReboot, Message Reason);

    /// <param name="ErrorKey">항목별 결과 대신 보일 문구의 키.</param>
    private sealed record RunResult(
        EngineExit Exit, IReadOnlyList<ItemResult> Items, int DoneCount, Message Status, string? ErrorKey, bool IsHistoryUnsaved);
}
