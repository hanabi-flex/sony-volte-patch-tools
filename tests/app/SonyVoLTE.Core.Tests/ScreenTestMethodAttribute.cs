using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace SonyVoLTE.Core.Tests;

/// <summary>
/// 화면처럼 한 스레드에서 이어지는 시험. 엔진 클라이언트는 UI 스레드에서만 부르므로, 명령이 겹치는 뷰 모델은 이렇게 시험한다.
/// </summary>
internal sealed class ScreenTestMethodAttribute([CallerFilePath] string file = "", [CallerLineNumber] int line = -1)
    : TestMethodAttribute(file, line)
{
    public override Task<TestResult[]> ExecuteAsync(ITestMethod testMethod)
    {
        var previous = SynchronizationContext.Current;
        var screen = new Screen();
        SynchronizationContext.SetSynchronizationContext(screen);
        try
        {
            var running = base.ExecuteAsync(testMethod);
            screen.RunUntil(running);
            return running;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class Screen : SynchronizationContext
    {
        private readonly BlockingCollection<Action> _queue = [];

        public override void Post(SendOrPostCallback callback, object? state) => _queue.Add(() => callback(state));

        public void RunUntil(Task task)
        {
            // 끝났음을 알리는 빈 일을 넣어 기다리던 줄을 깨운다.
            task.ContinueWith(_ => _queue.Add(() => { }), TaskScheduler.Default);
            while (!task.IsCompleted)
            {
                _queue.Take()();
            }
        }
    }
}
