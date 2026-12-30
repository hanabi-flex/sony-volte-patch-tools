namespace SonyVoLTE.Core.Engine;

/// <summary>엔진에 넘기는 작업 기록 인수(gui-planning '작업 기록 인수').</summary>
/// <param name="Task"><c>common.task.</c> 뒤의 이름.</param>
/// <param name="Source"><c>wizard</c>, <c>adv</c>, <c>tools</c>, <c>deps</c>, <c>home</c>.</param>
/// <param name="History"><c>new</c>, <c>none</c> 또는 이어 쓸 기록의 id.</param>
/// <param name="Group">같은 VoLTE 패치 실행을 묶는 id.</param>
/// <param name="Notes">첫 로그 줄과 기록에 남길 문자열 키.</param>
public sealed record HistoryArguments(
    string Task,
    string Source,
    string History = "new",
    string? Group = null,
    IReadOnlyList<string>? Notes = null);

/// <summary>실행할 엔진 명령 하나.</summary>
public sealed record EngineCommand
{
    private EngineCommand(string name, IReadOnlyList<string> arguments, bool reportsProgress)
    {
        Name = name;
        Arguments = arguments;
        ReportsProgress = reportsProgress;
    }

    /// <summary><c>devices wait</c> 같은 명령 이름.</summary>
    public string Name { get; }

    public IReadOnlyList<string> Arguments { get; }

    /// <summary>true이면 <c>--events</c>, false이면 <c>--json</c>으로 부른다.</summary>
    public bool ReportsProgress { get; }

    /// <summary>첫 단계를 알리기 전의 작업 종류. 단계를 알리지 않는 기록 명령은 <see cref="EngineTaskKind.Write"/>로 둔다.</summary>
    public EngineTaskKind Kind { get; init; } = EngineTaskKind.Read;

    public HistoryArguments? History { get; init; }

    /// <summary>엔진이 결과 없이 끝났을 때 엔진이 띄운 도구가 끝나기를 기다리는 최대 시간.</summary>
    public TimeSpan ToolLimit { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>결과만 필요한 명령.</summary>
    public static EngineCommand Query(string name, params string[] arguments) => new(name, arguments, false);

    /// <summary>진행을 화면에 보이는 명령.</summary>
    public static EngineCommand Run(string name, params string[] arguments) => new(name, arguments, true);

    /// <summary>프로세스에 넘길 인수. 값은 <c>--</c>로 시작할 수 있으므로 <c>--이름=값</c>으로 붙인다.</summary>
    public IReadOnlyList<string> ToArguments()
    {
        List<string> result = [.. Name.Split(' '), ReportsProgress ? "--events" : "--json"];
        if (History is { } history)
        {
            result.Add($"--task={history.Task}");
            result.Add($"--source={history.Source}");
            result.Add($"--history={history.History}");
            if (history.Group is not null)
            {
                result.Add($"--group={history.Group}");
            }

            result.AddRange((history.Notes ?? []).Select(note => $"--note={note}"));
        }

        return [.. result, .. Arguments];
    }
}
