using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>VoLTE 패치의 단계를 시험할 엔진, 대화상자와 이동. 시리얼은 지어낸 값이다.</summary>
internal sealed class WizardFixture : FakeShell, IDisposable, IWizardHost
{
    public const string Serial = "QV71TEST00A2";

    private readonly string _folder = Directory.CreateTempSubdirectory("sonyvolte-wizard-").FullName;
    private readonly Dictionary<string, Func<ScriptedSession, Task>> _script = [];

    public WizardFixture()
    {
        Engine = new ScriptedEngine(session =>
        {
            var script = _script.GetValueOrDefault(session.Command);
            if (script is null)
            {
                session.Result(0);
            }

            return script?.Invoke(session) ?? Task.CompletedTask;
        });
        var client = new EngineClient(Engine) { CancelLimit = TimeSpan.FromSeconds(1) };
        Session = new WizardSession(client);
        Strings = Shipped.Strings("ko-KR");
        var settings = new SettingsStore(AppSettings.Load(_folder), client);
        Context = new WizardContext(client, Strings, settings, Session, this, this, this)
        {
            Profile = new ProfileCardViewModel(client, settings, Strings, _ => Task.FromResult<PatchTag?>(null)),
        };
    }

    public ScriptedEngine Engine { get; }

    public WizardSession Session { get; }

    public Strings Strings { get; }

    public WizardContext Context { get; }

    /// <summary>이동 확인과 중지 확인의 답.</summary>
    public Func<Task<bool>> Confirm { get; set; } = () => Task.FromResult(true);

    public List<object> Asked { get; } = [];

    public string? PickedSerial { get; set; }

    public IReadOnlyList<DeviceInfo>? OfferedDevices { get; private set; }

    /// <summary>가져올 파일 선택의 답. 목록의 첫 파일이 기본이다.</summary>
    public Func<IReadOnlyList<PatchedFile>, Task<string?>> PicksPatchedFile { get; set; } = files => Task.FromResult<string?>(files[0].Name);

    /// <summary>가져올 파일을 고르게 할 때마다 보인 목록.</summary>
    public List<(IReadOnlyList<PatchedFile> Files, bool HasExcluded, bool IsTimeReliable)> OfferedFiles { get; } = [];

    public bool GoesToDependencies { get; set; }

    public IReadOnlyList<DependencyItem>? MissingItems { get; private set; }

    public Action? OnMissing { get; set; }

    /// <summary>Magisk 설치 여부의 답.</summary>
    public Func<Task<bool>> InstallsMagisk { get; set; } = () => Task.FromResult(true);

    public string? OfferedMagisk { get; private set; }

    /// <summary>읽을 수 있는 파일. 이름에 <c>missing</c>이 있으면 없는 파일이다.</summary>
    public Func<string, bool> IsReadable { get; set; } = path => !path.Contains("missing", StringComparison.Ordinal);

    public List<(AppPage Page, object? Parameter)> Opened { get; } = [];

    /// <summary>연 단계. 0은 결과 화면이다.</summary>
    public List<int> OpenedSteps { get; } = [];

    public string? PickedFile { get; set; }

    /// <summary>락 차단과 순정 상태 미확인의 답.</summary>
    public bool AcceptsLock { get; set; }

    /// <summary>락 차단이나 순정 상태 미확인에 마지막으로 보인 확인 결과.</summary>
    public BootCheck? ShownBoot { get; private set; }

    public EfsWarning? ShownEfsWarning { get; private set; }

    public EfsWarningChoice EfsChoice { get; set; }

    public int EfsWarnings { get; private set; }

    /// <summary>순정이 아닌 다른 파티션을 알릴 때마다 보인 파티션.</summary>
    public List<string> ShownOthers { get; } = [];

    public bool AcceptsOthers { get; set; }

    /// <summary>소프트뱅크 모뎀 확인의 답. 묻지 않을 때 물으면 실패한다.</summary>
    public Func<Task<ModemChoice>>? ModemAnswer { get; set; }

    public int ModemQuestions { get; private set; }

    /// <summary>단계를 떠나 연 기타 도구.</summary>
    public ToolsTarget? OpenedTools { get; private set; }

    public static object Device(string mode = "adb", string serial = Serial) =>
        new { serial, maskedSerial = "QV71••••A2", mode, state = "device" };

    /// <summary>기종을 읽은 기기.</summary>
    public static object KnownDevice(params string[] modelTraits) => new
    {
        serial = Serial, maskedSerial = "QV71••••A2", mode = "adb", state = "device", modelName = "Xperia TEST", modelTraits,
    };

    public static object Item(string nameKey, string status) => new { id = nameKey, nameKey, status };

    public static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.IsTrue(condition());
    }

    public void Answer(string command, Action<ScriptedSession> answer) => Script(command, session =>
    {
        answer(session);
        return Task.CompletedTask;
    });

    public void Script(string command, Func<ScriptedSession, Task> script) => _script[command] = script;

    /// <summary>명령을 부른 인수. 부른 순서다.</summary>
    public IReadOnlyList<string> CallsOf(string command) =>
        [.. Engine.Calls.ToList().Select(call => string.Join(' ', call)).Where(call => call.StartsWith(command, StringComparison.Ordinal))];

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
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
        return await Confirm() && page.StopKind is not null;
    }

    public override Task<string?> SelectDeviceAsync(DeviceModes allowed, IReadOnlyList<DeviceInfo> devices)
    {
        OfferedDevices = devices;
        return Task.FromResult(PickedSerial);
    }

    public override Task<string?> SelectPatchedFileAsync(IReadOnlyList<PatchedFile> files, bool hasExcluded, bool isTimeReliable)
    {
        OfferedFiles.Add((files, hasExcluded, isTimeReliable));
        return PicksPatchedFile(files);
    }

    public override Task<bool> ShowMissingDependenciesAsync(string stepKey, IReadOnlyList<DependencyItem> items)
    {
        MissingItems = items;
        OnMissing?.Invoke();
        return Task.FromResult(GoesToDependencies);
    }

    /// <summary>폴더 열기를 요청받은 경로와 그 답.</summary>
    public List<string> OpenedFolders { get; } = [];

    public Func<string, bool> OpensFolder { get; set; } = _ => true;

    public override Task<bool> OpenFolderAsync(string path)
    {
        OpenedFolders.Add(path);
        return Task.FromResult(OpensFolder(path));
    }

    public override Task<bool> ConfirmMagiskInstallAsync(string name)
    {
        OfferedMagisk = name;
        return InstallsMagisk();
    }

    public override bool CanRead(string path) => IsReadable(path);

    public override Task<string?> PickFileAsync(params IReadOnlyList<string> extensions) => Task.FromResult(PickedFile);

    public override Task<bool> ShowLockBlockedAsync(BootCheck check, bool offersUnroot)
    {
        Assert.IsTrue(offersUnroot);
        Asked.Add("blocked");
        ShownBoot = check;
        return Task.FromResult(AcceptsLock);
    }

    public override Task<bool> ConfirmLockUnverifiedAsync(BootCheck check, bool isOtherMode)
    {
        Assert.IsFalse(isOtherMode);
        Asked.Add("unverified");
        ShownBoot = check;
        return Task.FromResult(AcceptsLock);
    }

    public override Task<EfsWarningChoice> ShowEfsWarningAsync(EfsWarning warning)
    {
        ShownEfsWarning = warning;
        EfsWarnings++;
        return Task.FromResult(EfsChoice);
    }

    public override Task<bool> ConfirmUnrootOthersAsync(string partition, IReadOnlyList<string> others)
    {
        ShownOthers.Add($"{partition}: {string.Join(",", others)}");
        return Task.FromResult(AcceptsOthers);
    }

    public override Task<ModemChoice> ShowSoftbankModemAsync()
    {
        ModemQuestions++;
        return ModemAnswer!();
    }

    public override void Open(AppPage page, object? parameter) => Opened.Add((page, parameter));

    Task IWizardHost.OpenStepAsync(int step)
    {
        OpenedSteps.Add(step);
        return Task.CompletedTask;
    }

    Task IWizardHost.OpenToolsAsync(ToolsTarget target)
    {
        OpenedTools = target;
        return Task.CompletedTask;
    }

    Task IWizardHost.OpenResultAsync()
    {
        OpenedSteps.Add(0);
        return Task.CompletedTask;
    }
}
