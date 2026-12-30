namespace SonyVoLTE.Core.Engine;

/// <summary>명령마다 엔진 프로세스를 하나씩 실행한다(STYLE_GUIDE '엔진 연결').</summary>
public sealed class EngineClient(IEngineLauncher launcher)
{
    private static readonly TimeSpan FinishHistoryLimit = TimeSpan.FromSeconds(3);

    private readonly List<EngineRun> _runs = [];
    private readonly List<IEngineProcess> _leftovers = [];

    /// <summary>취소를 보낸 조회와 대기가 끝나기를 기다리는 시간. 넘기면 프로세스를 끝낸다.</summary>
    public TimeSpan CancelLimit { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>기기에 드라이버를 연결하는 동안의 <see cref="CancelLimit"/>. 연결은 30초까지 걸리고 도중에 멈출 수 없다.</summary>
    public TimeSpan DriverCancelLimit { get; init; } = TimeSpan.FromSeconds(35);

    /// <summary>기기나 PC에 기록하는 중인 실행이 바뀌었거나 그 실행이 다음 단계로 넘어갔다.</summary>
    public event Action? WritingChanged;

    /// <summary>기록하는 중인 실행. 없으면 null.</summary>
    public EngineRun? Writing => _runs.Find(run => run.Kind == EngineTaskKind.Write);

    /// <summary>명령을 시작한다. 엔진이 없거나 시작하지 못해도 예외 대신 실패 결과를 낸다.</summary>
    public EngineRun Start(EngineCommand command)
    {
        foreach (var leftover in _leftovers)
        {
            // 앞서 취소했지만 끝나지 않은 조회가 기기를 잡고 있을 수 있다.
            _ = Task.Run(leftover.Kill);
        }

        _leftovers.Clear();

        var run = new EngineRun(command, launcher, CancelLimit, DriverCancelLimit);
        _runs.Add(run);
        run.StepStarted += _ => WritingChanged?.Invoke();
        run.Finished += OnFinished;
        run.Start();
        if (command.Kind == EngineTaskKind.Write)
        {
            WritingChanged?.Invoke();
        }

        return run;
    }

    /// <summary>결과만 필요한 명령을 실행한다. 취소해도 예외를 내지 않고 취소 결과를 돌려준다.</summary>
    public async Task<EngineResult> QueryAsync(EngineCommand command, CancellationToken cancellation = default)
    {
        if (cancellation.IsCancellationRequested)
        {
            return EngineResult.Cancelled(command.Name, []);
        }

        var run = Start(command);

        // useSynchronizationContext로 등록하면 타이머가 취소할 때 UI 스레드를 기다리므로, UI 스레드가 등록을 푸는 때와 겹치면 멈춘다.
        var context = SynchronizationContext.Current;
        using var registration = cancellation.Register(() =>
        {
            if (context is null || context == SynchronizationContext.Current)
            {
                run.Cancel();
            }
            else
            {
                context.Post(_ => run.Cancel(), null);
            }
        });
        return await run.Completion;
    }

    /// <summary>열어 둔 작업 기록을 닫는다. 창을 닫을 때도 부르므로 3초까지만 기다린다.</summary>
    public async Task FinishHistoryAsync(
        string id,
        string outcome,
        Message? message = null)
    {
        List<string> arguments = [id, $"--outcome={outcome}"];
        if (message is not null)
        {
            arguments.Add($"--message-key={message.Key}");
            if (message.Args is { } args)
            {
                arguments.Add($"--message-args={EngineMessage.WriteArgs(args)}");
            }
        }

        var run = Start(EngineCommand.Query("history finish", [.. arguments]));
        await Task.WhenAny(run.Completion, Task.Delay(FinishHistoryLimit));
    }

    private void OnFinished(EngineRun run)
    {
        _runs.Remove(run);
        if (run.Leftover is { } leftover)
        {
            _leftovers.Add(leftover);
        }

        WritingChanged?.Invoke();
    }
}
