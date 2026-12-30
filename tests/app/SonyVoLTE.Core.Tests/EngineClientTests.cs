using System.Diagnostics;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

[TestClass]
public class EngineClientTests
{
    private static readonly TimeSpan CancelLimit = TimeSpan.FromMilliseconds(300);

    private ScriptedSession? _session;

    [ScreenTestMethod]
    public async Task Events_arrive_in_order_and_end_with_the_result()
    {
        var run = Start(async engine =>
        {
            engine.StepStart("wait", "read");
            engine.Log("command", "adb devices");
            await Task.Yield();
            engine.EmitLine("not json");
            engine.StepEnd("wait", "read");
            engine.Result(0);
        });

        var events = await ReadAsync(run);

        CollectionAssert.AreEqual(
            new[] { typeof(StepEvent), typeof(LogEvent), typeof(StepEvent), typeof(ResultEvent) },
            events.Select(item => item.GetType()).ToArray());
        Assert.IsTrue((await run.Completion).IsDone);
        Assert.AreEqual(EngineTaskKind.None, run.Kind);
    }

    [ScreenTestMethod]
    public async Task Engine_that_cannot_start_fails_instead_of_throwing()
    {
        var client = new EngineClient(EngineLauncher.ForApp(Path.Combine(Path.GetTempPath(), "sonyvolte-none")));

        var result = await client.QueryAsync(EngineCommand.Query("version"));

        Assert.AreEqual(EngineExit.Failed, result.Exit);
        Assert.AreEqual(EngineResult.EngineExitReason, result.Reason);
    }

    [ScreenTestMethod]
    public async Task Missing_result_marks_started_writes_as_unknown()
    {
        var toolTime = TimeSpan.FromMilliseconds(200);
        var run = Start(engine =>
        {
            engine.ToolTime = toolTime;
            engine.StepStart("a", "write");
            engine.StepEnd("a", "write");
            engine.StepStart("b", "write");
            return Task.CompletedTask;
        });
        var clock = Stopwatch.StartNew();

        var result = await run.Completion;

        Assert.AreEqual(EngineResult.EngineExitReason, result.Reason);
        CollectionAssert.AreEqual(new[] { "done", "unknown" }, result.Items.Select(item => item.Status).ToArray());
        Assert.IsGreaterThan(toolTime * 0.8, clock.Elapsed);
    }

    [ScreenTestMethod]
    public async Task Cancelled_query_reports_what_the_engine_answers()
    {
        var run = Start(async engine =>
        {
            Assert.AreEqual(EngineMessage.Cancel, await engine.ReceiveAsync());
            engine.Result(0);
        });

        run.Cancel();
        run.Cancel();

        Assert.IsTrue((await run.Completion).IsDone);
        Assert.IsFalse(_session!.WasKilled);
    }

    [ScreenTestMethod]
    public async Task Query_that_ignores_cancel_is_killed()
    {
        var run = Start(engine => engine.Delay(60));

        run.Cancel();
        var result = await run.Completion;

        Assert.IsTrue(_session!.WasKilled);
        Assert.AreEqual(EngineExit.Cancelled, result.Exit);
        Assert.IsNull(result.Reason);
    }

    [ScreenTestMethod]
    public async Task Write_is_never_killed()
    {
        var run = Start(async engine =>
        {
            engine.StepStart("flash", "write");
            await engine.ReceiveAsync();
            await engine.Delay(CancelLimit.TotalSeconds * 3);
            engine.StepEnd("flash", "write");
            engine.Result(4);
        });
        await WaitForAsync(() => run.Kind == EngineTaskKind.Write);

        run.Cancel();
        var result = await run.Completion;

        Assert.IsFalse(_session!.WasKilled);
        Assert.AreEqual(EngineExit.Cancelled, result.Exit);
    }

    [ScreenTestMethod]
    [DataRow("common.driver.log.ok")]
    [DataRow("common.driver.log.failed")]
    [DataRow("common.driver.log.failed.code")]
    public async Task Connecting_a_driver_is_given_a_longer_limit(string verdictKey)
    {
        var run = Start(async engine =>
        {
            engine.StepStart("wait", "read");
            engine.Verdict("common.driver.log.found");
            await engine.ReceiveAsync();
            await engine.Delay(CancelLimit.TotalSeconds * 3);
            engine.Verdict(verdictKey);
            engine.Result(4);
        });
        await WaitForAsync(() => run.IsConnectingDriver);

        run.Cancel();
        var result = await run.Completion;

        Assert.IsFalse(_session!.WasKilled);
        Assert.IsFalse(run.IsConnectingDriver);
        Assert.AreEqual(EngineExit.Cancelled, result.Exit);
    }

    [ScreenTestMethod]
    [DataRow(false, 4)]
    [DataRow(true, 1)]
    public async Task Driver_connection_that_does_not_end_is_killed(bool hasConnected, int limits)
    {
        var clock = new Stopwatch();
        var run = Start(
            async engine =>
            {
                engine.StepStart("wait", "read");
                engine.Verdict("common.driver.log.found");
                await engine.ReceiveAsync();
                if (hasConnected)
                {
                    engine.Verdict("common.driver.log.ok");
                }

                await engine.Delay(60);
            },
            CancelLimit * 4);
        await WaitForAsync(() => run.IsConnectingDriver);

        clock.Start();
        run.Cancel();
        await run.Completion;

        Assert.IsTrue(_session!.WasKilled);
        Assert.IsGreaterThan(CancelLimit * limits * 0.8, clock.Elapsed);
    }

    [ScreenTestMethod]
    public void Driver_connection_may_take_thirty_five_seconds() =>
        Assert.AreEqual(TimeSpan.FromSeconds(35), new EngineClient(new ScriptedEngine(_ => Task.CompletedTask)).DriverCancelLimit);

    [ScreenTestMethod]
    public async Task Token_cancels_the_query()
    {
        using var source = new CancellationTokenSource();
        var client = Client(async engine =>
        {
            await engine.ReceiveAsync();
            engine.Result(4);
        });

        var query = client.QueryAsync(EngineCommand.Query("patches list"), source.Token);
        source.Cancel();

        Assert.AreEqual(EngineExit.Cancelled, (await query).Exit);
        Assert.AreEqual(EngineExit.Cancelled, (await client.QueryAsync(EngineCommand.Query("patches list"), source.Token)).Exit);
    }

    [ScreenTestMethod]
    public async Task Write_without_steps_is_protected_from_the_start()
    {
        var gate = new TaskCompletionSource();
        var client = Client(async engine =>
        {
            await gate.Task;
            engine.Result(0);
        });
        List<bool> writing = [];
        client.WritingChanged += () => writing.Add(client.Writing is not null);

        var run = client.Start(EngineCommand.Run("config clear") with { Kind = EngineTaskKind.Write });
        Assert.AreSame(run, client.Writing);
        gate.SetResult();
        await run.Completion;

        Assert.IsNull(client.Writing);
        CollectionAssert.AreEqual(new[] { true, false }, writing);
    }

    [ScreenTestMethod]
    public async Task Crash_reported_by_the_engine_keeps_received_steps()
    {
        var run = Start(engine =>
        {
            engine.StepStart("a", "write");
            engine.Result(1, EngineResult.EngineExitReason, historyId: "h1");
            return Task.CompletedTask;
        });

        var result = await run.Completion;

        Assert.AreEqual("unknown", result.Items.Single().Status);
        Assert.AreEqual("h1", result.HistoryId);
    }

    [ScreenTestMethod]
    public async Task Killed_query_items_are_skipped_not_failed()
    {
        var run = Start(async engine =>
        {
            engine.StepStart("wait", "read");
            await engine.Delay(60);
        });
        await WaitForAsync(() => run.Step is not null);

        run.Cancel();

        Assert.AreEqual("skipped", (await run.Completion).Items.Single().Status);
    }

    /// <summary>타이머가 취소할 때 화면 스레드를 기다리면, 화면 스레드가 등록을 푸는 때와 겹쳐 앱이 멈춘다.</summary>
    [ScreenTestMethod]
    public async Task Cancelling_from_another_thread_does_not_wait_for_the_screen()
    {
        var screen = new WaitingContext();
        using var source = new CancellationTokenSource();
        var client = Client(async engine =>
        {
            await engine.ReceiveAsync();
            engine.Result(4);
        });
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(screen);
        var query = client.QueryAsync(EngineCommand.Query("patches status"), source.Token);
        SynchronizationContext.SetSynchronizationContext(previous);

        await Task.Run(source.Cancel).WaitAsync(TimeSpan.FromSeconds(5));
        screen.RunUntil(query);

        Assert.AreEqual(EngineExit.Cancelled, (await query).Exit);
    }

    /// <summary>WinUI의 화면 스레드처럼 Send를 부른 쪽이 기다린다.</summary>
    private sealed class WaitingContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Run, object? State)> _queue = [];

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public override void Send(SendOrPostCallback d, object? state)
        {
            using var done = new ManualResetEventSlim();
            Post(_ => { d(state); done.Set(); }, null);
            done.Wait();
        }

        public void RunUntil(Task task)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            while (!task.IsCompleted && _queue.TryTake(out var work, TimeSpan.FromSeconds(5)))
            {
                work.Run(work.State);
            }

            SetSynchronizationContext(previous);
        }
    }

    private EngineClient Client(Func<ScriptedSession, Task> script, TimeSpan? driverLimit = null) =>
        new(new ScriptedEngine(engine =>
        {
            _session = engine;
            return script(engine);
        }))
        { CancelLimit = CancelLimit, DriverCancelLimit = driverLimit ?? TimeSpan.FromSeconds(30) };

    private EngineRun Start(Func<ScriptedSession, Task> script, TimeSpan? driverLimit = null) =>
        Client(script, driverLimit).Start(EngineCommand.Run("test"));

    private static async Task<List<EngineEvent>> ReadAsync(EngineRun run)
    {
        List<EngineEvent> events = [];
        await foreach (var item in run.Events)
        {
            events.Add(item);
        }

        return events;
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.IsLessThan(200, i);
            await Task.Delay(10);
        }
    }
}
