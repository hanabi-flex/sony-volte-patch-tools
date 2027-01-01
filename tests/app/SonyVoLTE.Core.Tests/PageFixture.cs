using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>설정과 작업 기록을 시험할 엔진, 대화상자, 이동과 Windows에 맡기는 일.</summary>
internal sealed class PageFixture : FakeShell, IDisposable
{
    private readonly Dictionary<string, Func<ScriptedSession, Task>> _script = [];

    public PageFixture(string locale = "ko-KR")
    {
        Folder = Directory.CreateTempSubdirectory("sonyvolte-page-").FullName;
        File.WriteAllText(
            Path.Combine(Folder, "defaults.json"),
            """{"formatVersion": 1, "settings": {"patches.repository": "hellojo011/Xperia_KR_EFS_REPO"}}""");
        Engine = new ScriptedEngine(session => _script[session.Command](session));
        var client = new EngineClient(Engine) { CancelLimit = TimeSpan.FromSeconds(1) };
        Strings = Shipped.Strings(locale);
        Context = new WizardContext(
            client, Strings, new SettingsStore(AppSettings.Load(Folder), client), new WizardSession(client), this, this, this)
        {
            Update = new AppUpdate(client, "1.0-dev5"),
        };
    }

    /// <summary>앱 폴더. 시험이 끝나면 지운다.</summary>
    public string Folder { get; }

    public ScriptedEngine Engine { get; }

    public Strings Strings { get; }

    public WizardContext Context { get; }

    /// <summary>대화상자의 답.</summary>
    public Func<Task<bool>> Confirm { get; set; } = () => Task.FromResult(true);

    public List<object> Asked { get; } = [];

    public List<(AppPage Page, object? Parameter)> Opened { get; } = [];

    /// <summary>고르는 창이 돌려줄 경로. null이면 취소다.</summary>
    public string? Picked { get; set; }

    /// <summary>고르는 창에 넘긴 확장자나 파일 이름.</summary>
    public List<string> PickRequests { get; } = [];

    /// <summary>탐색기로 연 폴더, 고른 채로 보인 파일과 실행한 문서.</summary>
    public List<string> Shown { get; } = [];

    public List<string> Copied { get; } = [];

    public bool CanCopy { get; set; } = true;

    public bool CanOpenText { get; set; } = true;

    public bool CanClose { get; set; } = true;

    public int CloseCount { get; private set; }

    public static Task WaitForAsync(Func<bool> condition) => WizardFixture.WaitForAsync(condition);

    public void Answer(string command, Action<ScriptedSession> answer) => Script(command, session =>
    {
        answer(session);
        return Task.CompletedTask;
    });

    public void Script(string command, Func<ScriptedSession, Task> script) => _script[command] = script;

    /// <summary>답을 미룬다. 돌려준 것을 끝내면 앞서 정한 대로 답한다. 그 전에 취소하면 취소 결과를 낸다.</summary>
    public TaskCompletionSource Hold(string command)
    {
        var release = new TaskCompletionSource();
        var answer = _script[command];
        _script[command] = async session =>
        {
            var cancelled = WaitForCancelAsync(session);
            if (await Task.WhenAny(release.Task, cancelled) == cancelled)
            {
                session.Result(4, cancelRequested: true);
                return;
            }

            await answer(session);
        };
        return release;

        // 이동할지 묻는 동안에는 기록을 미루라는 메시지도 온다.
        static async Task WaitForCancelAsync(ScriptedSession session)
        {
            while (await session.ReceiveAsync() != EngineMessage.Cancel)
            {
            }
        }
    }

    /// <summary>명령을 부른 인수. 부른 순서다.</summary>
    public IReadOnlyList<string> CallsOf(string command) =>
        [.. Engine.Calls.ToList().Select(call => string.Join(' ', call)).Where(call => call.StartsWith(command, StringComparison.Ordinal))];

    public void Dispose()
    {
        Directory.Delete(Folder, recursive: true);
        Assert.IsNull(Engine.Error);
    }

    public override Task<bool> ConfirmLeaveAsync(IPageTask page, LeaveTarget target, string? stepKey) => page.AskToLeaveAsync(() =>
    {
        Asked.Add(target);
        return Confirm();
    });

    public override Task<bool> ConfirmClearCacheAsync(int commitCount, long size)
    {
        Asked.Add((commitCount, size));
        return Confirm();
    }

    public override void Open(AppPage page, object? parameter) => Opened.Add((page, parameter));

    public override Task<string?> PickFileAsync(params IReadOnlyList<string> extensions)
    {
        PickRequests.Add(string.Join(';', extensions));
        return Task.FromResult(Picked);
    }

    public override Task<string?> PickSaveFileAsync(string name, string extension, string typeName)
    {
        PickRequests.Add(name + extension);
        return Task.FromResult(Picked);
    }

    public override Task<bool> OpenFolderAsync(string path) => Show(path);

    public override Task<bool> ShowFileAsync(string path) => Show("파일 " + path);

    public override bool Start(string path) => Show("실행 " + path).Result;

    public override bool OpenText(string path) => Show("메모장 " + path).Result && CanOpenText;

    public override bool CopyText(string text)
    {
        if (CanCopy)
        {
            Copied.Add(text);
        }

        return CanCopy;
    }

    public override Task<bool> CloseAppAsync()
    {
        CloseCount++;
        return Task.FromResult(CanClose);
    }

    private Task<bool> Show(string text)
    {
        Shown.Add(text);
        return Task.FromResult(true);
    }
}
