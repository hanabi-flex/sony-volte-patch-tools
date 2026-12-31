using System.Threading.Channels;

namespace SonyVoLTE.Core.Engine;

/// <summary>
/// 실행 중인 엔진 명령 하나. 상태와 이벤트는 만든 스레드의 <see cref="SynchronizationContext"/>에서 바뀌므로
/// UI 스레드에서 시작하면 화면을 바로 갱신해도 된다.
/// </summary>
public sealed class EngineRun
{
    private readonly TimeSpan _cancelLimit;
    private readonly TimeSpan _driverCancelLimit;
    private readonly Channel<EngineEvent> _events = Channel.CreateUnbounded<EngineEvent>();
    private readonly TaskCompletionSource<EngineResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _finished = new();
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Func<Task> _waitToReport;
    private readonly List<EngineItem> _items = [];
    private readonly IEngineProcess? _process;
    private Task<bool>? _killing;
    private string? _historyId;

    /// <param name="launcher">null이면 엔진을 시작하지 않고 취소한 것으로 끝낸다.</param>
    /// <param name="waitToReport">결과를 알려도 될 때까지 기다린다.</param>
    internal EngineRun(
        EngineCommand command,
        IEngineLauncher? launcher,
        TimeSpan cancelLimit,
        TimeSpan driverCancelLimit,
        Func<Task> waitToReport)
    {
        Command = command;
        Kind = command.Kind;
        _cancelLimit = cancelLimit;
        _driverCancelLimit = driverCancelLimit;
        _waitToReport = waitToReport;
        IsCancelRequested = launcher is null;
        try
        {
            _process = launcher?.Start(command.ToArguments());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            // 시작하지 못한 것도 결과 없이 끝난 것과 같게 알린다.
        }
    }

    /// <summary>새 단계를 시작했다. <see cref="Kind"/>도 이때 바뀐다.</summary>
    public event Action<EngineRun>? StepStarted;

    /// <summary>결과가 나왔다. <see cref="Completion"/>보다 먼저 온다.</summary>
    public event Action<EngineRun>? Finished;

    /// <summary>
    /// 지금 하는 일의 종류. 마지막으로 시작한 단계를 따르므로 기록 단계 사이에 잠깐 풀리지 않는다.
    /// </summary>
    public EngineTaskKind Kind { get; private set; }

    /// <summary>마지막으로 시작한 단계.</summary>
    public StepEvent? Step { get; private set; }

    public EngineCommand Command { get; }

    public bool IsCancelRequested { get; private set; }

    /// <summary>
    /// 기기에 Windows 기본 드라이버를 연결하는 중이다(gui-planning '드라이버 자동 연결'). 이때의 취소는 연결이 끝난 뒤 적용된다.
    /// </summary>
    public bool IsConnectingDriver { get; private set; }

    /// <summary>취소했지만 끝내지 못한 엔진. 없으면 null.</summary>
    internal IEngineProcess? Leftover { get; private set; }

    /// <summary>엔진이 결과를 냈거나 끝났다. 결과를 알리기 전일 수 있다.</summary>
    internal Task Ended => _ended.Task;

    /// <summary>받은 순서대로의 이벤트. 마지막은 항상 <see cref="ResultEvent"/>다. 한 곳에서만 읽는다.</summary>
    public IAsyncEnumerable<EngineEvent> Events => _events.Reader.ReadAllAsync();

    /// <summary>예외를 내지 않는다. 엔진이 비정상으로 끝나도 결과를 만든다.</summary>
    public Task<EngineResult> Completion => _completion.Task;

    /// <summary>조회와 대기는 바로, 기록은 지금 명령이 끝난 뒤 멈추게 한다.</summary>
    public void Cancel()
    {
        if (IsCancelRequested || Kind == EngineTaskKind.None || _process is null)
        {
            return;
        }

        IsCancelRequested = true;
        _ = CancelAsync(_process);
    }

    public Task SendActionDoneAsync(string action) => SendAsync(EngineMessage.ActionDone(action));

    public Task SendUnlockCodeAsync(string code) => SendAsync(EngineMessage.UnlockCode(code));

    /// <summary>되돌릴 수 없는 기록(언락과 락)을 미루거나 이어 가게 한다. 이미 시작한 기록은 멈추지 않는다.</summary>
    public Task HoldWriteAsync(bool isHeld) => SendAsync(isHeld ? EngineMessage.Hold : EngineMessage.Resume);

    internal async void Start()
    {
        EngineResult result;
        if (_process is null)
        {
            result = IsCancelRequested
                ? EngineResult.Cancelled(Command.Name, [])
                : EngineResult.EngineExited(Command.Name, [], cancelRequested: false);
        }
        else
        {
            var received = await PumpAsync(_process);
            result = received is null || IsCrash(received) ? await MakeResultAsync(_process, received) : received;
            result = result with { HistoryId = result.HistoryId ?? _historyId };
            if (Leftover is null)
            {
                _process.Dispose();
            }
        }

        Kind = EngineTaskKind.None;
        _finished.Cancel();
        _ended.SetResult();
        await _waitToReport();
        _events.Writer.TryWrite(new ResultEvent(result));
        _events.Writer.TryComplete();
        try
        {
            Finished?.Invoke(this);
        }
        finally
        {
            _completion.TrySetResult(result);
        }
    }

    /// <summary>조회를 바로 끝낸다.</summary>
    internal Task KillAsync()
    {
        if (_killing is null && _process is not null)
        {
            // 시작하기 전에 적어 두어야 엔진이 바로 끝나도 결과가 취소로 남는다.
            _killing = NewKill(_process);
            _killing.Start(TaskScheduler.Default);
        }

        return _killing ?? Task.CompletedTask;
    }

    /// <summary>
    /// 프로세스 목록을 훑느라 화면이 멈추지 않게 다른 스레드에서 끝낸다. 엔진의 출력을 읽는 동안 스레드 풀의 스레드를 붙잡으므로
    /// 풀에서 차례를 기다리지 않게 한다.
    /// </summary>
    internal static Task<bool> NewKill(IEngineProcess process) => new(process.Kill, TaskCreationOptions.LongRunning);

    private Task SendAsync(string line) =>
        _process is null || Kind == EngineTaskKind.None ? Task.CompletedTask : _process.SendAsync(line);

    private async Task<EngineResult?> PumpAsync(IEngineProcess process)
    {
        while (await process.ReadLineAsync() is { } line)
        {
            switch (EngineMessage.Parse(line))
            {
                case ResultEvent received:
                    return received.Result;
                case StepEvent step:
                    Track(step);
                    _events.Writer.TryWrite(step);
                    break;
                case LogEvent log:
                    Track(log);
                    _events.Writer.TryWrite(log);
                    break;
                case { } other:
                    _events.Writer.TryWrite(other);
                    break;
            }
        }

        return null;
    }

    private void Track(LogEvent log)
    {
        IsConnectingDriver = log.Line.Key switch
        {
            "common.driver.log.found" => true,
            "common.driver.log.ok" or "common.driver.log.failed" or "common.driver.log.failed.code" => false,
            _ => IsConnectingDriver,
        };
    }

    private void Track(StepEvent step)
    {
        _historyId = step.HistoryId ?? _historyId;
        var index = _items.FindIndex(item => item.Id == step.Id);
        var nameKey = step.NameKey;
        if (index >= 0)
        {
            // 끝을 알릴 때는 이름을 빼고 보낼 수 있다.
            nameKey ??= _items[index].NameKey;
            _items.RemoveAt(index);
        }

        // 끝을 알리지 않은 기록 단계는 적용됐는지 알 수 없다.
        var status = step.IsStart ? (step.Kind == EngineTaskKind.Write ? "unknown" : "failed") : step.Status;
        var item = new EngineItem(step.Id, nameKey, step.Args, status, step.IsStart ? EngineResult.EngineExitReason : null, default);
        _items.Insert(index >= 0 ? index : _items.Count, item);

        if (step.IsStart)
        {
            Kind = step.Kind;
            Step = step;
            StepStarted?.Invoke(this);
        }
    }

    /// <summary>엔진이 잡지 못한 오류를 스스로 알린 결과. 항목이 비어 있어 받은 단계로 채운다.</summary>
    private static bool IsCrash(EngineResult result) =>
        result is { Reason: EngineResult.EngineExitReason, Items.Count: 0 };

    private async Task<EngineResult> MakeResultAsync(IEngineProcess process, EngineResult? received)
    {
        if (_killing is not null && received is null)
        {
            if (!await _killing)
            {
                Leftover = process;
            }

            // 멈춘 조회는 실패가 아니라 하지 않은 것이다.
            return EngineResult.Cancelled(
                Command.Name,
                [.. _items.Select(item => item is { Status: "failed", Reason: EngineResult.EngineExitReason }
                    ? item with { Status = "skipped", Reason = null }
                    : item)]);
        }

        if (Kind == EngineTaskKind.Write)
        {
            // 엔진이 띄운 도구가 아직 기기에 쓰고 있을 수 있어 기록 구간을 유지한다.
            await process.WaitForToolsAsync(Command.ToolLimit);
        }

        return received is null
            ? EngineResult.EngineExited(Command.Name, _items, IsCancelRequested)
            : received with { Items = _items };
    }

    private async Task CancelAsync(IEngineProcess process)
    {
        await process.SendAsync(EngineMessage.Cancel);

        // 기록 중에는 끝내지 않는다. 기록이 끝나 조회로 넘어가면 그때부터 센다. 드라이버 연결의 앞뒤에서도 새로 센다.
        var waited = TimeSpan.Zero;
        var isConnecting = IsConnectingDriver;
        var step = _cancelLimit / 50;
        try
        {
            while (waited < (isConnecting ? _driverCancelLimit : _cancelLimit))
            {
                await Task.Delay(step, _finished.Token);
                waited = Kind == EngineTaskKind.Write || isConnecting != IsConnectingDriver ? TimeSpan.Zero : waited + step;
                isConnecting = IsConnectingDriver;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _ = KillAsync();
    }
}
