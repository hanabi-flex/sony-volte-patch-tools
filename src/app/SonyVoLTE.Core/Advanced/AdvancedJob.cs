using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Advanced;

/// <summary>
/// 고급 모드의 실행 한 번. 누른 때의 입력을 담아 두므로 실패 화면의 다시 시도가 같은 내용으로 실행한다.
/// 엔진 명령 하나를 부르고, 받은 이벤트로 실행 중 문구를, 결과로 도착 화면을 정한다.
/// </summary>
/// <param name="device">대상 기기. 기기가 필요 없는 기능은 null이다.</param>
/// <param name="startKey">첫 단계를 알기 전의 상태 문구.</param>
public abstract class AdvancedJob(DeviceInfo? device, string startKey = "common.status.checking")
{
    protected static readonly IReadOnlyList<string> AdbCauses = ["common.cause.connect", "common.cause.debug"];
    protected static readonly IReadOnlyList<string> RootCauses = [.. AdbCauses, "common.cause.root"];

    public DeviceInfo? Device { get; } = device;

    /// <summary>상태 줄의 문구. <see cref="Follow"/>가 바꾼다.</summary>
    public Message RunText { get; protected set; } = new(startKey);

    /// <summary>끝난 항목 수 ÷ 전체 항목 수. 모르면 null이고 막대를 접는다.</summary>
    public double? Progress { get; protected set; }

    /// <summary>진단 포트 설정을 되돌리는 중이라 중지할 수 없다.</summary>
    public bool IsClosingDiag { get; protected set; }

    public abstract EngineCommand Command { get; }

    protected string SerialArgument => $"--serial={Device?.Serial}";

    /// <summary>실행 전 확인. 실행하지 않으려면 false다.</summary>
    public virtual Task<bool> PrepareAsync(AdvancedPageViewModel page) => Task.FromResult(true);

    public virtual void Start(EngineRun run)
    {
    }

    public virtual void Follow(EngineEvent message)
    {
    }

    public abstract AdvancedOutcome Finish(AdvancedPageViewModel page, EngineResult result);

    /// <summary>다시 시도할 항목이 남았다. 모두 마친 뒤에 실패했으면 false다.</summary>
    public virtual bool CanRetry => true;

    /// <summary>다시 시도할 작업. 마치지 못한 항목만 넣는다.</summary>
    /// <param name="device">같은 시리얼의 지금 상태.</param>
    public abstract AdvancedJob Retry(DeviceInfo? device);

    /// <summary>실패, 일부 적용과 중지의 화면. 확인에 쓰는 <c>plan</c>이 실패한 때도 쓴다.</summary>
    /// <param name="keptCauses">중지했어도 남기는 확인할 내용.</param>
    public AdvancedOutcome Fail(
        AdvancedPageViewModel page,
        EngineResult result,
        IReadOnlyList<Func<Strings, string>>? items = null,
        IReadOnlyList<string>? keptCauses = null)
    {
        if (result.Exit == EngineExit.Cancelled)
        {
            return new AdvancedOutcome(AdvancedScreen.S015, StatusLineKind.Warning, new Message("adv.fail.stopped"))
            {
                Items = items ?? [],
                Causes = keptCauses ?? [],
                IsStopped = true,
            };
        }

        var failure = Describe(page, result) ?? DescribeCommon(page, result);
        return new AdvancedOutcome(
            AdvancedScreen.S015, result.Exit == EngineExit.Partial ? StatusLineKind.Warning : StatusLineKind.Failed, failure.Text)
        {
            Items = items ?? [],
            Causes = [.. failure.Causes, .. keptCauses ?? []],
            Link = failure.Link,
        };
    }

    /// <summary>기능마다 다른 이유의 문구. 공통 문구를 쓰려면 null.</summary>
    protected virtual Failure? Describe(AdvancedPageViewModel page, EngineResult result) => null;

    /// <summary>공통 이유가 아닐 때의 문구.</summary>
    protected virtual Failure DescribeOther(EngineResult result) =>
        new(result.Exit == EngineExit.Partial ? "adv.fail.partial" : "adv.fail.title", RunCauses);

    /// <summary>명령을 보낸 뒤에 실패했을 때 확인할 내용.</summary>
    protected virtual IReadOnlyList<string> RunCauses => [];

    /// <summary>확인한 뒤 파일이나 프로필이 바뀌었을 때의 문구.</summary>
    protected virtual string FileChangedKey => "adv.fail.title";

    protected EngineCommand Run(string name, string task, params string[] arguments) =>
        EngineCommand.Run(name, arguments) with { History = new HistoryArguments(task, "adv") };

    /// <summary>확인 대화상자의 대상 기기. 계획에 기기가 있으면 그 모델과 모드를 쓴다.</summary>
    protected ConfirmField DeviceField(EngineResult plan)
    {
        var device = plan.DataValue("targets") is { ValueKind: System.Text.Json.JsonValueKind.Array } targets && targets.GetArrayLength() > 0
            ? DeviceInfo.FromJson(targets[0]) ?? Device!
            : Device!;
        return new ConfirmField("adv.confirm.device", new Message("adv.confirm.device.value", new Dictionary<string, object>
        {
            ["model"] = device.ModelName ?? device.ModelCode ?? Device!.ModelName ?? Device.ModelCode
                ?? (object)new Message("common.device.model.unknown"),
            ["mode"] = DeviceModeNames.Display(device.Mode.Length > 0 ? device.Mode : Device!.Mode),
        }));
    }

    private Failure DescribeCommon(AdvancedPageViewModel page, EngineResult result)
    {
        switch (result.Reason)
        {
            // 다시 시도 버튼이 없으므로 기기 상태만 확인하게 한다.
            case EngineResult.EngineExitReason when !CanRetry:
                return new Failure("common.run.engine.finished");
            case "recheck" when result.DataText("mismatch") is "file" or "commit":
                return new Failure(FileChangedKey);
            case "recheck" or "device-not-found" or "device-other-mode" or "device-other-serial" or "unauthorized":
                return new Failure("common.device.failed.title");
            case "root-denied":
                return new Failure("adv.error.root", RootCauses);
            case "tool-missing" when AdvancedTools.FromFileName(result.Args.GetValueOrDefault("name") as string) is { } tool:
                return new Failure(AdvancedTools.MissingKey(tool)) { Link = page.ToolLink(tool) };
            case "driver-failed" or "driver-missing":
                return new Failure(RunFailure.BodyKey(result.Reason)!, ["common.cause.connect"]);
            case "timeout" or "device-lost":
                return new Failure(RunFailure.BodyKey(result.Reason)!, RunCauses);
        }

        return RunFailure.BodyKey(result.Reason) is { } key ? new Failure(key) : DescribeOther(result);
    }

    protected sealed record Failure(Message Text, IReadOnlyList<string> Causes)
    {
        public Failure(string key, IReadOnlyList<string>? causes = null)
            : this(new Message(key), causes ?? [])
        {
        }

        public AdvancedPageLink? Link { get; init; }
    }
}
