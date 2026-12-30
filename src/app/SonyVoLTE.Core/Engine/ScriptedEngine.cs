using System.Text.Json;
using System.Threading.Channels;

namespace SonyVoLTE.Core.Engine;

/// <summary>
/// 정해 둔 이벤트와 결과를 돌려주는 시험용 엔진. 자동 시험과 개발용 화면이 기기 없이 모든 상태를 만드는 데 쓴다.
/// Debug 빌드에만 들어간다.
/// </summary>
public sealed class ScriptedEngine(Func<ScriptedSession, Task> script) : IEngineLauncher
{
    /// <summary>지금까지 실행한 명령의 인수.</summary>
    public List<IReadOnlyList<string>> Calls { get; } = [];

    /// <summary>대본이 잘못되어 난 예외. 화면에는 엔진이 죽은 것과 같게 보이므로 시험이 따로 확인한다.</summary>
    public Exception? Error { get; private set; }

    public IEngineProcess Start(IReadOnlyList<string> arguments)
    {
        Calls.Add(arguments);
        var session = new ScriptedSession(arguments);
        _ = RunAsync(session);
        return session;
    }

    private async Task RunAsync(ScriptedSession session)
    {
        try
        {
            await script(session);
        }
        catch (OperationCanceledException)
        {
            // 앱이 프로세스를 끝냈다.
        }
        catch (Exception e)
        {
            Error = e;
        }
        finally
        {
            session.End();
        }
    }
}

/// <summary>시험용 엔진의 실행 하나. 대본이 이벤트를 보내고 표준 입력을 읽는다.</summary>
public sealed class ScriptedSession(IReadOnlyList<string> arguments) : IEngineProcess
{
    private readonly Channel<string> _output = Channel.CreateUnbounded<string>();
    private readonly Channel<string> _input = Channel.CreateUnbounded<string>();
    private readonly CancellationTokenSource _killed = new();

    public IReadOnlyList<string> Arguments { get; } = arguments;

    /// <summary>옵션 앞까지의 명령 이름.</summary>
    public string Command { get; } = string.Join(' ', arguments.TakeWhile(argument => !argument.StartsWith("--", StringComparison.Ordinal)));

    /// <summary>앱이 프로세스를 끝내면 취소된다.</summary>
    public CancellationToken Killed => _killed.Token;

    public bool WasKilled => _killed.IsCancellationRequested;

    /// <summary>엔진이 끝난 뒤에도 도구가 실행 중인 시간.</summary>
    public TimeSpan ToolTime { get; set; }

    public void EmitLine(string line) => _output.Writer.TryWrite(line);

    public void Emit(object message) => EmitLine(JsonSerializer.Serialize(message));

    public void StepStart(string id, string kind, string? nameKey = null, object? args = null, string? historyId = null) =>
        Emit(new { type = "step", id, phase = "start", kind, nameKey, args, historyId });

    public void StepEnd(string id, string kind, string status = "done", string? nameKey = null, object? args = null) =>
        Emit(new { type = "step", id, phase = "end", kind, nameKey, args, status });

    public void Log(string line, string text, string level = "normal") => Emit(new { type = "log", line, level, text });

    public void Verdict(string key, object? args = null, string level = "normal") =>
        Emit(new { type = "log", line = "verdict", level, key, args });

    public void Progress(string id, double? value, int? current = null, int? total = null) =>
        Emit(new { type = "progress", id, value, current, total });

    public void Action(string action, object? args = null) => Emit(new { type = "action", action, args });

    public void Result(
        int exitCode,
        string? reason = null,
        object? data = null,
        object? items = null,
        object? args = null,
        bool cancelRequested = false,
        string? historyId = null,
        string[]? warnings = null) =>
        Emit(new { type = "result", command = Command, exitCode, reason, args, items, data, cancelRequested, historyId, warnings });

    public Task Delay(double seconds) => Task.Delay(TimeSpan.FromSeconds(seconds), Killed);

    /// <summary>앱이 표준 입력으로 보낸 다음 줄.</summary>
    public ValueTask<string> ReceiveAsync() => _input.Reader.ReadAsync(Killed);

    internal void End() => _output.Writer.TryComplete();

    async Task<string?> IEngineProcess.ReadLineAsync() =>
        await _output.Reader.WaitToReadAsync() && _output.Reader.TryRead(out var line) ? line : null;

    Task IEngineProcess.SendAsync(string line)
    {
        _input.Writer.TryWrite(line);
        return Task.CompletedTask;
    }

    bool IEngineProcess.Kill()
    {
        _killed.Cancel();
        return true;
    }

    Task IEngineProcess.WaitForToolsAsync(TimeSpan limit) => Task.Delay(ToolTime < limit ? ToolTime : limit);

    void IDisposable.Dispose()
    {
    }
}
