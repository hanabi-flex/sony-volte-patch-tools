using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core;

/// <summary>
/// 엔진 작업을 실행하는 페이지와 마법사 단계의 공통 부분: 하단 버튼 줄, 명령 실행과 중지, 표시용 조회, 상태 줄과 로그.
/// </summary>
public abstract partial class EngineTaskViewModel : ObservableObject, IBottomBarSource, IPageTask
{
    private readonly List<Task> _background = [];
    private CancellationTokenSource? _backgroundCancel;
    private CancellationTokenSource? _cancel;
    private EngineRun? _run;
    private Task _idle = Task.CompletedTask;
    private Func<StepEvent, bool>? _endsQuiet;
    private TaskCompletionSource? _lateWrite;
    private TaskCompletionSource? _question;
    private Message? _runMessage;
    private bool _isHistoryUnsaved;
    private bool _isAskingAdmin;

    protected EngineTaskViewModel(WizardContext context)
    {
        Context = context;
        Strings.PropertyChanged += OnLanguageChanged;
    }

    public event EventHandler? AutoSwitching;

    public virtual bool ShowMain => true;

    [ObservableProperty]
    public partial BottomBarButton? Tertiary { get; protected set; }

    [ObservableProperty]
    public partial BottomBarButton? Secondary { get; protected set; }

    [ObservableProperty]
    public partial BottomBarButton? Primary { get; protected set; }

    [ObservableProperty]
    public partial string? ConsentText { get; protected set; }

    [ObservableProperty]
    public partial bool IsConsentChecked { get; set; }

    public virtual bool MovesConsentToBody => false;

    public virtual string? StatusText => IsStopping ? Strings.Get("common.status.stopping") : null;

    public virtual StatusLineKind? StatusKind => null;

    public virtual object? StatusContent => null;

    public virtual BottomBarProgress? Progress => null;

    [ObservableProperty]
    public partial EngineTaskKind RunningKind { get; protected set; }

    /// <summary>
    /// 작업이 실행 중이다. 묻지 않고 취소할 수 있는 재확인 중에는 <see cref="RunningKind"/>가 None이어도 true다.
    /// </summary>
    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsStopping { get; private set; }

    /// <summary>
    /// 페이지나 단계를 떠나거나 창을 닫는 중이다. 작업 기록을 닫는 동안에도 화면은 그대로이므로, 이때 누른 버튼이 새 명령을 시작하지 않게 한다.
    /// </summary>
    [ObservableProperty]
    public partial bool IsLeaving { get; set; }

    public virtual StopKind? StopKind => null;

    /// <summary>상태 줄의 문구. 드라이버를 연결할 관리자 권한을 기다리는 동안은 그 안내다.</summary>
    public virtual string RunText =>
        _isAskingAdmin ? Strings.Get(DriverConsent.TextKey)
        : _runMessage is null ? string.Empty
        : Strings.Format(_runMessage);

    /// <summary>작업 기록을 저장하지 못했을 때 결과 화면의 상태 줄에 더하는 문구.</summary>
    public virtual string? RunAppendedText =>
        _isHistoryUnsaved && IsRunFinished ? Strings.Get("common.run.historyunsaved.body") : null;

    /// <summary>한 작업의 실행 화면들이 이어 쓴다. 로그를 나눠 보관하는 단계는 화면에 맞는 목록으로 바꾼다.</summary>
    [ObservableProperty]
    public partial ObservableCollection<LogLine> LogLines { get; protected set; } = [];

    protected WizardContext Context { get; }

    protected Strings Strings => Context.Strings;

    /// <summary>실행이 끝난 화면(완료, 실패, 일부 적용)이다.</summary>
    protected virtual bool IsRunFinished => false;

    /// <summary>
    /// 실행 중인 작업과 표시용 조회를 취소하고 끝날 때까지 기다린다. 취소가 닿기 전에 기록이 시작됐으면 기다리지 않고 돌아오며,
    /// 이때 <see cref="RunningKind"/>는 Write다. 부른 쪽은 이동하지 않는다.
    /// </summary>
    public virtual async Task CancelRunningAsync()
    {
        if (_cancel is not null && _run is { IsConnectingDriver: true })
        {
            // 연결이 끝나야 멈춘다.
            IsStopping = true;
        }

        _cancel?.Cancel();
        _backgroundCancel?.Cancel();
        _backgroundCancel = null;
        _lateWrite ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Task.WhenAny(Task.WhenAll([_idle, .. _background]), _lateWrite.Task);
    }

    public void HoldWrite(bool isHeld)
    {
        _ = _run?.HoldWriteAsync(isHeld);
        if (isHeld)
        {
            _question ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        else
        {
            _question?.TrySetResult();
            _question = null;
        }
    }

    public virtual void SetClosing(bool isClosing) => IsLeaving = isClosing;

    public virtual Task CloseHistoryAsync() => Task.CompletedTask;

    /// <summary>현재 화면과 언어에 맞게 하단 버튼과 문구를 다시 만든다.</summary>
    protected abstract void ShowBar();

    /// <summary>
    /// <see cref="RunningKind"/>, <see cref="IsBusy"/>, <see cref="IsStopping"/>이나 <see cref="IsLeaving"/>이 바뀌었다.
    /// 명령의 활성 여부를 다시 알린다.
    /// </summary>
    protected virtual void OnTaskChanged()
    {
    }

    /// <summary>명령이 작업 기록을 새로 열었거나 이어 썼다. 결과보다 먼저 올 수 있고 여러 번 온다.</summary>
    protected virtual void OnHistoryOpened(string id)
    {
    }

    /// <summary>엔진 이벤트로 화면이 스스로 바뀌기 직전에 부른다.</summary>
    protected void AnnounceAutoSwitch() => AutoSwitching?.Invoke(this, EventArgs.Empty);

    /// <summary>언어 변경을 더 받지 않는다. 페이지를 떠날 때 부른다.</summary>
    protected void Detach() => Strings.PropertyChanged -= OnLanguageChanged;

    protected void SetRunMessage(Message message)
    {
        _runMessage = message;
        OnPropertyChanged(nameof(RunText));
    }

    protected void SetHistoryUnsaved(bool value)
    {
        _isHistoryUnsaved = value;
        OnPropertyChanged(nameof(RunAppendedText));
    }

    /// <summary>
    /// 작업 하나를 실행한다. 엔진 명령을 여러 개 부를 수 있고, 취소하면 남은 명령을 부르지 않는다.
    /// 끝날 화면은 <paramref name="work"/> 안에서 바꾼다.
    /// </summary>
    /// <param name="endsQuiet">
    /// 기록하기 전의 재확인처럼 묻지 않고 취소할 수 있는 조회로 시작한다. 이 단계가 오면 그때부터 작업 종류를 알린다.
    /// 기록 단계는 넘기지 않아도 된다.
    /// </param>
    protected internal async Task RunWorkAsync(Func<CancellationToken, Task> work, Func<StepEvent, bool>? endsQuiet = null)
    {
        if (IsLeaving)
        {
            return;
        }

        using var cancel = new CancellationTokenSource();
        var done = new TaskCompletionSource();
        _cancel = cancel;
        _idle = done.Task;
        _endsQuiet = endsQuiet;

        // 이동하기로 한 물음은 풀지 않으므로 앞 작업의 것이 남아 있을 수 있다.
        _question = null;
        IsBusy = true;
        RunningKind = QuietOr(EngineTaskKind.Read);
        try
        {
            await work(cancel.Token);
        }
        finally
        {
            _cancel = null;
            _endsQuiet = null;
            IsStopping = false;
            RunningKind = EngineTaskKind.None;
            IsBusy = false;
            done.SetResult();
        }
    }

    /// <summary><see cref="RunWorkAsync"/> 안에서, 이동할지 묻고 있으면 그대로 머물기로 하거나 작업을 취소할 때까지 기다린다.</summary>
    protected async Task WaitForAnswerAsync(CancellationToken cancellation)
    {
        if (_question is { } question)
        {
            await Task.WhenAny(question.Task, Task.Delay(Timeout.Infinite, cancellation));
        }
    }

    /// <summary><see cref="RunWorkAsync"/> 안에서 엔진 명령 하나를 실행하고 작업 종류를 따라간다.</summary>
    protected internal async Task<EngineResult> RunCommandAsync(
        EngineCommand command, CancellationToken cancellation, Action<EngineRun>? started = null, Action<EngineEvent>? received = null)
    {
        if (cancellation.IsCancellationRequested)
        {
            return EngineResult.Cancelled(command.Name, []);
        }

        var run = Context.Engine.Start(command);
        _run = run;
        started?.Invoke(run);
        RunningKind = QuietOr(run.Kind);
        using var registration = cancellation.Register(run.Cancel);
        await foreach (var message in run.Events)
        {
            if (_isAskingAdmin != DriverConsent.IsAsked(message))
            {
                _isAskingAdmin = !_isAskingAdmin;
                OnPropertyChanged(nameof(RunText));
            }

            if (run.IsConnectingDriver && cancellation.IsCancellationRequested)
            {
                // 취소가 닿기 전에 연결이 시작됐다.
                IsStopping = true;
            }

            if (message is StepEvent { IsStart: true } step)
            {
                if (step.Kind == EngineTaskKind.Write || _endsQuiet?.Invoke(step) == true)
                {
                    _endsQuiet = null;
                }

                if (step.HistoryId is { } id && KeepsHistory(command))
                {
                    OnHistoryOpened(id);
                }

                RunningKind = QuietOr(step.Kind);
                if (step.Kind == EngineTaskKind.Write && cancellation.IsCancellationRequested)
                {
                    // 취소가 닿기 전에 기록이 시작됐다. 실행 화면에서 중지를 요청한 것과 같다.
                    IsStopping = true;
                    _lateWrite?.TrySetResult();
                    _lateWrite = null;
                }
            }

            received?.Invoke(message);
        }

        var result = await run.Completion;
        _run = null;
        RunningKind = QuietOr(EngineTaskKind.Read);
        if (result.HistoryId is { } historyId && KeepsHistory(command))
        {
            OnHistoryOpened(historyId);
        }

        return result;
    }

    /// <summary>
    /// 화면이 스스로 시작한 표시용 조회를 실행한다. 이동과 창 닫기를 막거나 묻지 않으며 <see cref="CancelRunningAsync"/>가 함께 취소한다.
    /// </summary>
    /// <param name="work">취소된 뒤에는 화면을 바꾸지 않아야 한다.</param>
    protected internal async Task RunInBackgroundAsync(Func<CancellationToken, Task> work)
    {
        if (IsLeaving)
        {
            return;
        }

        _backgroundCancel ??= new CancellationTokenSource();
        var task = work(_backgroundCancel.Token);
        _background.Add(task);
        try
        {
            await task;
        }
        finally
        {
            _background.Remove(task);
        }
    }

    /// <summary>멈추는 버튼. 기록 중이면 묻고, 지금 명령이 끝난 뒤 멈춘다.</summary>
    /// <param name="asks">기기에 아직 기록하지 않아 바로 멈춰도 되면 false.</param>
    protected internal async Task StopAsync(bool asks = true)
    {
        if (asks && RunningKind == EngineTaskKind.Write && !await Context.Dialogs.ConfirmStopAsync(this))
        {
            return;
        }

        if (_cancel is { } cancel)
        {
            IsStopping = true;
            cancel.Cancel();
        }
    }

    protected void AddLog(EngineEvent message)
    {
        if (message is LogEvent log)
        {
            LogLines.Add(log.Line);
        }
    }

    /// <summary>엔진이 끝나 남기지 못한 판정 줄을 더한다.</summary>
    protected void AddVerdict(string key, LogLevel level = LogLevel.Warning)
    {
        if (LogLines.All(line => line.Key != key))
        {
            LogLines.Add(new LogLine(LogLineKind.Verdict, level, null, key));
        }
    }

    partial void OnRunningKindChanged(EngineTaskKind value) => OnTaskChanged();

    partial void OnIsBusyChanged(bool value) => OnTaskChanged();

    partial void OnIsStoppingChanged(bool value) => OnTaskChanged();

    partial void OnIsLeavingChanged(bool value) => OnTaskChanged();

    private static bool KeepsHistory(EngineCommand command) => command.History is { History: not "none" };

    private EngineTaskKind QuietOr(EngineTaskKind kind) => _endsQuiet is null ? kind : EngineTaskKind.None;

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ShowBar();
        OnPropertyChanged(string.Empty);
    }
}
