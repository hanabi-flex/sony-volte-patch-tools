namespace SonyVoLTE.Core.Controls;

/// <summary>실행 전 확인 대화상자의 이름과 값 한 줄.</summary>
/// <param name="NameKey">이름의 문자열 키.</param>
/// <param name="Value">번역이 필요하면 <see cref="Message"/>, 아니면 문자열. 여러 값은 <c>object[]</c>로 주면 쉼표로 잇는다.</param>
public sealed record ConfirmField(string NameKey, object Value)
{
    /// <summary>명령어처럼 고정폭으로 보인다.</summary>
    public bool IsCommand { get; init; }

    /// <summary>여러 값을 쉼표로 잇지 않고 한 줄에 하나씩 보인다.</summary>
    public bool IsList { get; init; }

    /// <summary>값을 줄여 보일 때의 전체 값.</summary>
    public string? ToolTip { get; init; }
}

/// <summary>이름과 값 아래에 보이는 문장.</summary>
public sealed record ConfirmNote(Message Text, bool IsCaution = false);

/// <summary>실행 전 확인 대화상자의 내용(<c>V04-01-008</c>과 같은 형식). 기본 버튼은 <c>취소</c>다.</summary>
public sealed record ConfirmRequest(string TitleKey, string PrimaryKey)
{
    public IReadOnlyList<ConfirmField> Fields { get; init; } = [];

    public IReadOnlyList<ConfirmNote> Notes { get; init; } = [];

    /// <summary>기본 버튼을 주 버튼으로 한다. 기기에 기록하거나 파일을 지우지 않는 작업만 쓴다.</summary>
    public bool IsPrimaryDefault { get; init; }

    /// <summary>체크해야 주 버튼을 누를 수 있는 이해 확인. 없으면 null이다.</summary>
    public string? AgreeKey { get; init; }

    /// <summary>실행 직전에 다시 확인한다는 줄. <see cref="Target"/>이 바뀌면 <c>adv.confirm.changed</c>로 바뀐다.</summary>
    public string? RecheckKey { get; init; }

    /// <summary>열려 있는 동안 대상 기기가 그대로인지 알린다. 기기를 쓰지 않는 작업은 null이다.</summary>
    public IConfirmTarget? Target { get; init; }
}

/// <summary>확인하는 동안 대상 기기를 지켜본다.</summary>
public interface IConfirmTarget
{
    event EventHandler? Changed;

    /// <summary>처음 확인한 기기가 같은 모드로 연결되어 있다.</summary>
    bool IsUnchanged { get; }
}
