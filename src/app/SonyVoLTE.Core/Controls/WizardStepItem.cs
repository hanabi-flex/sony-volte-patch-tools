namespace SonyVoLTE.Core.Controls;

/// <summary>마법사 단계 하나의 결과.</summary>
public enum WizardStepState
{
    Todo,
    Done,
    Partial,
    Skipped,
    Failed,
}

/// <summary>단계 목록의 항목.</summary>
/// <param name="Number">1부터 센 번호.</param>
/// <param name="NameKey"><c>common.wizard.step.*</c>.</param>
public sealed record WizardStepItem(int Number, string NameKey, WizardStepState State = WizardStepState.Todo)
{
    /// <summary>번호 대신 체크를 보인다. 일부 적용은 접근성 이름과 결과 화면에서 알린다.</summary>
    public bool IsChecked => State is WizardStepState.Done or WizardStepState.Partial;

    /// <summary><c>1단계 부트로더 언락, 현재 단계</c>. 현재 단계에 결과가 있으면 뒤에 잇는다.</summary>
    public string AccessibleName(Strings strings, bool isCurrent) =>
        strings.Format("common.wizard.step.a11y", new Dictionary<string, object>
        {
            ["number"] = Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["step"] = strings.Get(NameKey),
            ["state"] = !isCurrent ? strings.Get(StateKey)
                : State == WizardStepState.Todo ? strings.Get("common.wizard.step.state.current")
                : strings.Get("common.wizard.step.state.current") + ", " + strings.Get(StateKey),
        });

    private string StateKey => State switch
    {
        WizardStepState.Done => "common.status.done",
        WizardStepState.Partial => "common.status.partial",
        WizardStepState.Skipped => "common.status.skipped",
        WizardStepState.Failed => "common.status.failed",
        _ => "common.wizard.step.state.todo",
    };
}
