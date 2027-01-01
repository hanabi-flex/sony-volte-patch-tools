using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;

namespace SonyVoLTE.Core.Wizard;

/// <summary>앱의 뷰 모델이 함께 쓰는 것. 마법사 밖의 페이지는 <paramref name="Session"/>을 필수 프로그램에 다녀오는 데만 쓴다.</summary>
public sealed record WizardContext(
    EngineClient Engine,
    Strings Strings,
    SettingsStore Settings,
    WizardSession Session,
    IDialogs Dialogs,
    INavigator Navigator,
    IDesktop Desktop)
{
    /// <summary>메인과 EFS 패치가 함께 쓰는 EFS 프로필 카드.</summary>
    public ProfileCardViewModel Profile { get; init; } = null!;

    public AppUpdate Update { get; init; } = null!;
}

/// <summary>단계를 연 마법사. 단계가 끝나거나 건너뛰면 다음으로 갈 곳을 부른다.</summary>
public interface IWizardHost
{
    /// <summary>지금 단계를 떠나 그 단계의 첫 화면을 연다. 묻지 않는다.</summary>
    Task OpenStepAsync(int step);

    /// <summary>지금 단계를 떠나 결과 화면을 연다.</summary>
    Task OpenResultAsync();

    /// <summary>지금 단계를 떠나 기타 도구의 기능을 연다. 묻지 않는다.</summary>
    Task OpenToolsAsync(ToolsTarget target);
}

/// <summary>마법사 단계의 공통 부분: 필수 프로그램 확인, 기기 연결 확인의 흐름, 떠날 때의 정리.</summary>
public abstract class WizardStepViewModel : EngineTaskViewModel, IWizardStep
{
    /// <param name="number">1부터 센 단계. 결과 화면은 0이다.</param>
    protected WizardStepViewModel(int number, WizardContext context)
        : base(context) => Number = number;

    /// <summary>시작하기 전에 띄운 안내에서 취소해 작업 전 화면에 남았다. 하단 버튼에 포커스를 돌려준다.</summary>
    public event Action? StartDeclined;

    public int Number { get; }

    public abstract string ScreenId { get; }

    /// <summary>이 단계를 연 마법사. 필수 프로그램 설치에서 돌아오면 바뀐다.</summary>
    public IWizardHost Host { get; set; } = null!;

    protected WizardSession Session => Context.Session;

    /// <summary>
    /// 기기에 기록(V03-01 '단계 결과를 정하는 규칙')을 시작했고 아직 끝 화면에 도착하지 않았다. 이때 떠나면 단계 결과가 실패다.
    /// </summary>
    protected bool HasWritten { get; set; }

    /// <summary>기록을 시작해 기기를 바꿨거나 바꿨는지 알 수 없다. 이때 실패한 단계는 건너뛰어도 실패로 남는다.</summary>
    protected virtual bool HasChangedDevice => HasWritten;

    /// <summary>끝 화면에 도착하기 전에 떠날 때 작업 기록에 남길 결과(V06-01 '기록 단위와 저장 항목').</summary>
    protected virtual string LeaveOutcome => HasWritten ? "failed" : "cancelled";

    /// <summary>떠날 때 작업 기록에 함께 남길 상태 문장.</summary>
    protected virtual Message? LeaveMessage => null;

    /// <summary><see cref="EnsureDependenciesAsync"/>가 찾은 빠진 프로그램.</summary>
    protected IReadOnlyList<DependencyItem> MissingDependencies { get; private set; } = [];

    /// <summary>필수 프로그램 설치에서 이 단계로 돌아왔다.</summary>
    public virtual void Resume()
    {
    }

    /// <summary>마법사 페이지를 떠났다. 돌아와 다시 여는 단계에는 부르지 않는다.</summary>
    public void Close() => Detach();

    public override Task CloseHistoryAsync() => Session.CloseHistoryAsync(LeaveOutcome, LeaveMessage);

    /// <summary>단계를 떠난다. 실행 중인 작업은 먼저 취소해 둔다. 입력값은 이 객체와 함께 버려진다.</summary>
    public virtual async Task LeaveAsync()
    {
        IsLeaving = true;
        Detach();
        var (outcome, message) = (LeaveOutcome, LeaveMessage);
        RecordFailure();
        Session.ClearTarget();
        await Session.CloseHistoryAsync(outcome, message);
    }

    /// <summary>안내의 '건너뛰기'. 앞서 기록하다 실패했으면 작업 기록과 단계 결과를 그 실행의 것으로 남긴다.</summary>
    /// <param name="detailKey">결과에 덧붙일 이유. 없으면 null.</param>
    protected void SkipStep(string? detailKey = null)
    {
        _ = CloseHistoryAsync();
        RecordFailure();
        Session.Skip(Number, detailKey);
    }

    protected override void OnHistoryOpened(string id) => Session.KeepHistory(id);

    /// <summary>기록 단계가 시작되면 <see cref="HasWritten"/>을 켠다.</summary>
    /// <param name="nameKey">기기에 기록하는 단계의 문자열 키. 앞뒤의 재부팅과 파일 복사는 여기에 들지 않는다.</param>
    protected void FollowWrite(EngineEvent message, string nameKey)
    {
        AddLog(message);
        if (message is StepEvent { IsStart: true } step && step.NameKey == nameKey)
        {
            HasWritten = true;
        }
    }

    private void RecordFailure()
    {
        if (HasWritten)
        {
            Session.SetResult(Number, WizardStepState.Failed, hasChangedDevice: HasChangedDevice);
            HasWritten = false;
        }
    }

    /// <summary>필수 프로그램을 확인한 뒤 기기를 찾는다.</summary>
    /// <param name="find"><see cref="DeviceConnection.FindAsync(CancellationToken)"/>나 <see cref="DeviceConnection.RebootAndFindAsync"/>.</param>
    /// <param name="check">찾은 기기를 단계에 맞게 확인하고 <see cref="DeviceConnection.Succeed"/>나 <see cref="DeviceConnection.Fail"/>로 끝낸다.</param>
    /// <param name="showStart">취소했거나 빠진 프로그램이 있을 때 확인하기 전 화면으로 돌아간다.</param>
    /// <param name="showResult"><see cref="DeviceConnection.State"/>에 맞는 화면을 연다.</param>
    protected async Task ConnectAsync(
        DeviceConnection connection,
        Func<CancellationToken, Task<DeviceInfo?>> find,
        Func<DeviceInfo, CancellationToken, Task> check,
        Action showStart,
        Action showResult)
    {
        connection.Start();
        var isMissing = false;
        await RunWorkAsync(async cancellation =>
        {
            if (!await EnsureDependenciesAsync(cancellation))
            {
                isMissing = MissingDependencies.Count > 0;
                showStart();
                return;
            }

            if (await find(cancellation) is { } device)
            {
                await check(device, cancellation);
            }

            if (cancellation.IsCancellationRequested)
            {
                showStart();
                return;
            }

            AnnounceAutoSwitch();
            showResult();
        });

        if (isMissing)
        {
            await ShowMissingDependenciesAsync();
        }
    }

    /// <summary>단계의 첫 작업 전에 빠진 프로그램이 없는지 본다. 점검하지 못했으면 막지 않는다.</summary>
    /// <returns>작업을 시작해도 되면 true. 취소했거나 빠진 것이 있으면 false.</returns>
    protected async Task<bool> EnsureDependenciesAsync(CancellationToken cancellation)
    {
        MissingDependencies = [];
        if (Session.DependencyCheck is not { } check)
        {
            return true;
        }

        IReadOnlyList<Dependencies.DependencyInfo> items;
        try
        {
            items = await check.WaitAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        MissingDependencies = [.. items.Where(item => item.Blocks).Select(item => item.ToMissingItem())];
        return MissingDependencies.Count == 0;
    }

    /// <summary>빠진 프로그램을 알리고, 설치하러 가면 이 단계를 보관한다. 작업 전 화면으로 되돌린 뒤 부른다.</summary>
    protected async Task ShowMissingDependenciesAsync()
    {
        if (await Context.Dialogs.ShowMissingDependenciesAsync(WizardSession.StepNameKey(Number), MissingDependencies))
        {
            Session.PausedStep = this;
            Context.Navigator.Open(AppPage.Dependencies, new WizardReturnTarget(Number, ScreenId));
        }
        else
        {
            OnStartDeclined();
        }
    }

    protected void OnStartDeclined() => StartDeclined?.Invoke();
}
