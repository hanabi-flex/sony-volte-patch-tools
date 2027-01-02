using SonyVoLTE.Core.Advanced;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>고급 모드를 시험할 엔진, 대화상자와 이동. 시리얼은 지어낸 값이다.</summary>
internal sealed class AdvancedFixture : FakeShell, IDisposable
{
    public const string Serial = "QV71TEST00A2";
    public const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private readonly Dictionary<string, Func<ScriptedSession, Task>> _script = [];

    public AdvancedFixture()
    {
        Folder = Directory.CreateTempSubdirectory("sonyvolte-advanced-").FullName;
        Engine = new ScriptedEngine(session =>
        {
            if (_script.GetValueOrDefault(session.Command) is { } script)
            {
                return script(session);
            }

            session.Result(0);
            return Task.CompletedTask;
        });
        var client = new EngineClient(Engine) { CancelLimit = TimeSpan.FromSeconds(1) };
        Page = new AdvancedPageViewModel(
            new WizardContext(
                client,
                Shipped.Strings("ko-KR"),
                new SettingsStore(AppSettings.Load(Folder), client),
                new WizardSession(client),
                this,
                this,
                this),
            Folder,
            TimeSpan.FromHours(1));
        Show(Device());
        Answer("patches status", session => session.Result(0, data: new
        {
            tag = "261111-0655",
            displayVersion = "261111-0655",
            commit = Commit,
            integrity = "ok",
        }));
        Answer("dependencies check", session => session.Result(0, items: Array.Empty<object>()));
    }

    public string Folder { get; }

    public ScriptedEngine Engine { get; }

    public AdvancedPageViewModel Page { get; }

    /// <summary>실행 전 확인, 이동 확인과 중지 확인의 답.</summary>
    public Func<Task<bool>> Confirm { get; set; } = () => Task.FromResult(true);

    public List<object> Asked { get; } = [];

    public List<ConfirmRequest> Requests { get; } = [];

    /// <summary>순정 상태 미확인의 답.</summary>
    public bool AcceptsLock { get; set; } = true;

    /// <summary>락하기 전에 띄운 대화상자. 순정이 아니면 <c>blocked</c>, 확인하지 못했으면 부팅 이미지 줄의 키다.</summary>
    public List<string> LockDialogs { get; } = [];

    public string? PickedSerial { get; set; }

    public string? PickedFile { get; set; }

    public IReadOnlyList<DeviceInfo>? OfferedDevices { get; private set; }

    public List<(AppPage Page, object? Parameter)> Opened { get; } = [];

    public List<string> OpenedFolders { get; } = [];

    public static object Device(string mode = "adb", string serial = Serial, string state = "device", params string[] modelTraits) =>
        new { serial, maskedSerial = "QV71••••A2", mode, state, modelName = "Xperia 1 VI", modelTraits };

    public static object Tool(string id, string kind = "install", string state = "missing", bool rebootPending = false) =>
        new { id, nameKey = $"deps.item.{id}.name", status = "done", kind, required = true, state, rebootPending };

    public static object Item(string nameKey, string status, object? args = null) => new { id = nameKey, nameKey, status, args };

    public void Answer(string command, Action<ScriptedSession> answer) => Script(command, session =>
    {
        answer(session);
        return Task.CompletedTask;
    });

    public void Script(string command, Func<ScriptedSession, Task> script) => _script[command] = script;

    public void Show(params object[] devices) => Answer("devices list", session => session.Result(0, data: new { devices }));

    /// <summary>기능을 열고 표시용 조회가 끝날 때까지 기다린다.</summary>
    public async Task OpenAsync(string screenId)
    {
        Page.Enter(screenId);
        await WizardFixture.WaitForAsync(() => Page.Monitor.HasResult && Page.Efs.HasProfile | Page.Efs.InputNeedKey is not null);
        await WizardFixture.WaitForAsync(() => !Page.Monitor.IsRefreshing && CallsOf("dependencies check").Count > 0);
        await Task.Delay(30);
    }

    public Task RunAsync() => Page.RunCommand.ExecuteAsync(null);

    /// <summary>명령을 부른 인수. 부른 순서다.</summary>
    public IReadOnlyList<string> CallsOf(string command) =>
        [.. Engine.Calls.ToList().Select(call => string.Join(' ', call)).Where(call => call.StartsWith(command, StringComparison.Ordinal))];

    public string NewFile(string name, int size = 16)
    {
        var path = Path.Combine(Folder, name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    public void Dispose()
    {
        Page.Close();
        // 저장할 폴더에 쓸 수 있는지 확인하던 파일이 아직 열려 있을 수 있다.
        TestFolder.Delete(Folder);
        Assert.IsNull(Engine.Error);
    }

    // 실제 대화상자처럼 조회 중일 때만 묻는다.
    public override Task<bool> ConfirmLeaveAsync(IPageTask page, LeaveTarget target, string? stepKey) => page.AskToLeaveAsync(() =>
    {
        Asked.Add(target);
        return Confirm();
    });

    public override async Task<bool> ConfirmStopAsync(IPageTask page)
    {
        Asked.Add(page.StopKind!);
        return await Confirm();
    }

    public override Task<bool> ConfirmRunAsync(ConfirmRequest request)
    {
        Requests.Add(request);
        return Confirm();
    }

    public override Task<bool> ShowLockBlockedAsync(BootCheck check, bool offersUnroot)
    {
        Assert.IsFalse(offersUnroot);
        LockDialogs.Add("blocked");
        return Task.FromResult(false);
    }

    public override Task<bool> ConfirmLockUnverifiedAsync(BootCheck check, bool isOtherMode)
    {
        LockDialogs.Add(check.ImageKey(isOtherMode).Split('.')[^1]);
        return Task.FromResult(AcceptsLock);
    }

    public override Task<string?> SelectDeviceAsync(DeviceModes allowed, IReadOnlyList<DeviceInfo> devices)
    {
        OfferedDevices = devices;
        return Task.FromResult(PickedSerial);
    }

    public override Task<string?> PickFileAsync(params IReadOnlyList<string> extensions) => Task.FromResult(PickedFile);

    public override Task<bool> OpenFolderAsync(string path)
    {
        OpenedFolders.Add(path);
        return Task.FromResult(true);
    }

    public override void Open(AppPage page, object? parameter) => Opened.Add((page, parameter));
}
