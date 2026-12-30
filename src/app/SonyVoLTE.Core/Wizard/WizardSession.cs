using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Dependencies;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>마법사 단계 하나의 결과.</summary>
/// <param name="DetailKey">결과 화면에서 상태 대신 보일 문구의 문자열 키(건너뛴 이유).</param>
/// <param name="Serial">결과를 만든 기기. 다음 단계가 같은 기기인지 비교하는 데만 쓴다.</param>
public sealed record StepResult(WizardStepState State = WizardStepState.Todo, string? DetailKey = null, string? Serial = null)
{
    /// <summary>2단계에서 플래싱한 파티션.</summary>
    public string? Partition { get; init; }

    /// <summary>3단계에서 기록한 SIM. 앞선 실행에서 마친 SIM도 들어 있다.</summary>
    public IReadOnlyList<SimResult> Sims { get; init; } = [];

    /// <summary>실패하기 전에 기기를 바꿨거나 바꿨는지 알 수 없다. 이 결과는 건너뛰어도 실패로 남는다.</summary>
    public bool HasChangedDevice { get; init; }

    /// <summary>메인에서 들어올 때 이 단계를 지나친다.</summary>
    public bool IsFinished => State is WizardStepState.Done or WizardStepState.Partial or WizardStepState.Skipped;
}

/// <summary>SIM 하나의 EFS 패치 결과.</summary>
/// <param name="Carrier">저장소의 폴더 이름(<c>SKT</c>, <c>KT</c>, <c>LGU</c>).</param>
/// <param name="Status">엔진의 <c>sims[].status</c>.</param>
public sealed record SimResult(int Slot, string Carrier, string Status)
{
    public bool IsDone => Status == "done";
}

/// <summary>마지막으로 확인한 기기(V03-01 '마지막으로 확인한 기기').</summary>
/// <param name="Traits">모르는 기종이면 null이다.</param>
public sealed record LastDevice(string Serial, string? Model, ModelTraits? Traits)
{
    public bool Has(ModelTraits trait) => Traits?.HasFlag(trait) == true;
}

/// <summary>루팅 단계에서 변환한 이미지. 언루팅이 같은 기기일 때 이어 쓴다.</summary>
/// <param name="PathBuild">원본 <c>.sin</c>의 경로에서 읽은 빌드 번호. 없으면 null이다.</param>
public sealed record ConvertedImage(
    string Path, string Sha256, string Partition, string Serial, string? PathBuild = null);

/// <summary>
/// VoLTE 패치의 상태. 앱에 하나이며 앱을 끝내면 사라진다(STYLE_GUIDE '마법사 상태', V03-01 '단계 결과를 정하는 규칙').
/// </summary>
public sealed class WizardSession
{
    public const int StepCount = 5;

    private static readonly string[] StepNames = ["unlock", "root", "efs", "unroot", "lock"];

    // 점검이 늦어도 단계를 막지 않는다.
    private static readonly TimeSpan DependencyLimit = TimeSpan.FromSeconds(30);

    private readonly EngineClient _engine;
    private readonly StepResult[] _results = [.. Enumerable.Repeat(new StepResult(), StepCount)];
    private readonly List<string> _historyIds = [];
    private CancellationTokenSource? _dependencyCancel;
    private Task _closing = Task.CompletedTask;

    public WizardSession(EngineClient engine) => _engine = engine;

    /// <summary>단계 결과가 바뀌었다.</summary>
    public event Action? ResultsChanged;

    public IReadOnlyList<StepResult> Results => _results;

    /// <summary>같은 기기에 한 패치의 기록을 묶는 id.</summary>
    public string GroupId { get; private set; } = NewGroup();

    /// <summary>이번 패치에서 만든 작업 기록. 시작한 순서다.</summary>
    public IReadOnlyList<string> HistoryIds => _historyIds;

    /// <summary>지금 단계에서 이어 쓰는 작업 기록.</summary>
    public string? OpenHistoryId { get; private set; }

    /// <summary>지금 단계에서 고정한 기기.</summary>
    public string? TargetSerial { get; private set; }

    /// <summary>기종에 따라 달라지는 화면이 본다. 단계를 떠나도 남는다.</summary>
    public LastDevice? LastDevice { get; private set; }

    /// <summary>소프트뱅크 모뎀 확인에서 준비했다고 답한 기기.</summary>
    public HashSet<string> ModemCheckedSerials { get; } = [];

    /// <summary>플래싱이 끝나지 않은 기기.</summary>
    public HashSet<string> UnfinishedFlashSerials { get; } = [];

    public ConvertedImage? ConvertedImage { get; set; }

    /// <summary>루팅에서 마지막으로 고른 파티션.</summary>
    public string? LastPartition { get; set; }

    /// <summary>루팅의 연결 확인에서 읽은 기기와 빌드 번호. 언루팅이 순정 이미지를 고를 때 보인다.</summary>
    public (string Serial, string Build)? RootedBuild { get; set; }

    /// <summary>정상 패치 확인에서 체크한 항목.</summary>
    public HashSet<string> EfsCheckedItems { get; } = [];

    /// <summary>지금 단계의 필수 프로그램 점검. 점검하지 못하면 빈 목록이라 단계를 막지 않는다.</summary>
    public Task<IReadOnlyList<DependencyInfo>>? DependencyCheck { get; private set; }

    /// <summary>필수 프로그램 설치에 가 있는 동안 보관하는 단계.</summary>
    public WizardStepViewModel? PausedStep { get; set; }

    /// <summary>메인에서 들어올 때 열 단계. 다섯 단계가 모두 끝났으면 null.</summary>
    public int? FirstUnfinishedStep =>
        Array.FindIndex(_results, result => !result.IsFinished) is >= 0 and var index ? index + 1 : null;

    /// <summary><c>unlock</c> 같은 엔진의 단계 이름.</summary>
    public static string StepName(int step) => StepNames[step - 1];

    /// <summary>단계 이름의 문자열 키.</summary>
    public static string StepNameKey(int step) => "common.wizard.step." + StepName(step);

    public IReadOnlyList<WizardStepItem> StepItems() =>
        [.. _results.Select((result, index) => new WizardStepItem(index + 1, StepNameKey(index + 1), result.State))];

    /// <summary>연결 확인에서 찾은 기기를 대상으로 정하고 기종을 기억한다.</summary>
    public void UseDevice(DeviceInfo device)
    {
        // Fastboot 모드에서는 모델을 읽지 못한다. 앞에서 읽은 것을 그대로 둔다.
        if (LastDevice?.Serial != device.Serial || device.ModelTraits is not null || device.ModelName is not null)
        {
            LastDevice = new LastDevice(device.Serial, device.ModelName, device.ModelTraits);
        }

        UseDevice(device.Serial);
    }

    /// <summary>대상 기기를 정한다. 앞 단계와 다른 기기이면 새 패치로 본다.</summary>
    public void UseDevice(string serial)
    {
        TargetSerial = serial;
        var known = _results.Select(result => result.Serial).OfType<string>().ToList();
        if (known.Count == 0 || known.Contains(serial))
        {
            return;
        }

        Array.Fill(_results, new StepResult());
        _historyIds.Clear();
        if (OpenHistoryId is not null)
        {
            _historyIds.Add(OpenHistoryId);
        }

        GroupId = NewGroup();
        ResultsChanged?.Invoke();
    }

    /// <summary>
    /// 단계 결과를 정한다. 앞서 마친 결과는 새 실행이 끝 화면에 도착할 때만 바꾼다.
    /// </summary>
    public void SetResult(
        int step,
        WizardStepState state,
        string? detailKey = null,
        string? partition = null,
        IReadOnlyList<SimResult>? sims = null,
        bool hasChangedDevice = false)
    {
        if (state is WizardStepState.Skipped or WizardStepState.Failed
            && _results[step - 1].State is WizardStepState.Done or WizardStepState.Partial)
        {
            return;
        }

        // 다시 실행해 기록하기 전에 실패했어도 앞에서 바꾼 기기는 그대로다.
        hasChangedDevice |= _results[step - 1].HasChangedDevice;
        _results[step - 1] = new StepResult(state, detailKey, TargetSerial)
        {
            Partition = partition,
            Sims = sims ?? [],
            HasChangedDevice = state == WizardStepState.Failed && hasChangedDevice,
        };
        ResultsChanged?.Invoke();
    }

    /// <summary>마친 단계를 실패로 바꾼다. 건너뛰어도 실패로 남는다. 언루팅한 기기가 순정이 아닌 것을 확인한 때 쓴다.</summary>
    public void FailFinished(int step)
    {
        _results[step - 1] = _results[step - 1] with { State = WizardStepState.Failed, HasChangedDevice = true };
        ResultsChanged?.Invoke();
    }

    /// <summary>안내의 '건너뛰기'. 기기에 기록하다 실패한 단계는 실패로 남긴다.</summary>
    public void Skip(int step, string? detailKey = null)
    {
        if (!_results[step - 1].HasChangedDevice)
        {
            SetResult(step, WizardStepState.Skipped, detailKey);
        }
    }

    /// <summary>기록 명령에 붙일 작업 기록 인수. 단계 안의 명령은 같은 기록에 이어 쓴다.</summary>
    public HistoryArguments History(string task) => new(task, "wizard", OpenHistoryId ?? "new", GroupId);

    /// <summary>명령이 새로 연 작업 기록을 이어 쓸 수 있게 한다.</summary>
    public void KeepHistory(string id)
    {
        if (id != OpenHistoryId)
        {
            OpenHistoryId = id;
            _historyIds.Add(id);
        }
    }

    /// <summary>플래싱이 끝나지 않은 기기를 기억하거나 지운다(STYLE_GUIDE '마법사 상태').</summary>
    public void TrackFlash(string serial, FlashSlots slots)
    {
        if (slots.IsComplete)
        {
            UnfinishedFlashSerials.Remove(serial);
        }
        else if (slots.HasWritten)
        {
            UnfinishedFlashSerials.Add(serial);
        }
    }

    /// <summary>열어 둔 작업 기록을 닫는다. 끝 화면이 기다리지 않고 닫기 시작한 기록도 여기서 기다린다.</summary>
    /// <param name="outcome"><c>done</c>, <c>partial</c>, <c>failed</c>, <c>cancelled</c>.</param>
    /// <param name="message">기록에 남길 상태 문장.</param>
    public Task CloseHistoryAsync(string outcome, Message? message = null)
    {
        if (OpenHistoryId is not { } id)
        {
            return _closing;
        }

        OpenHistoryId = null;
        _closing = _engine.FinishHistoryAsync(id, outcome, message);
        return _closing;
    }

    public void ClearTarget() => TargetSerial = null;

    /// <summary>보관한 단계를 떠난 것으로 보고 입력값과 대상 기기를 지운다.</summary>
    public async Task DropPausedStepAsync()
    {
        if (PausedStep is { } step)
        {
            PausedStep = null;
            await step.LeaveAsync();
        }
    }

    /// <summary>단계를 시작하는 데 필요한 프로그램을 점검한다. 첫 작업 직전에 결과를 기다린다.</summary>
    public void StartDependencyCheck(int step)
    {
        CancelDependencyCheck();
        _dependencyCancel = new CancellationTokenSource(DependencyLimit);
        DependencyCheck = CheckDependenciesAsync(step, _dependencyCancel.Token);
    }

    public void CancelDependencyCheck()
    {
        _dependencyCancel?.Cancel();
        _dependencyCancel = null;
        DependencyCheck = null;
    }

    private async Task<IReadOnlyList<DependencyInfo>> CheckDependenciesAsync(int step, CancellationToken cancellation)
    {
        var result = await _engine.QueryAsync(
            EngineCommand.Query("dependencies check", $"--for={StepName(step)}"), cancellation);
        return [.. result.Items.Select(DependencyInfo.FromItem)];
    }

    private static string NewGroup() => Guid.NewGuid().ToString("N");
}
