using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Dialogs;

/// <summary>진행 중인 조회를 멈추고 이동할지 묻는다(<c>V08-01-008</c>).</summary>
public sealed partial class LeaveConfirmDialog : ContentDialog
{
    private readonly string _keyPrefix;
    private readonly string? _stepKey;

    /// <param name="stepKey"><see cref="LeaveTarget.Step"/>일 때 갈 단계의 문자열 키.</param>
    public LeaveConfirmDialog(LeaveTarget target, string? stepKey)
    {
        _stepKey = stepKey;
        _keyPrefix = "common.dialog.leave" + target switch
        {
            LeaveTarget.Previous => ".prev",
            LeaveTarget.Step => ".step",
            LeaveTarget.Page => ".page",
            LeaveTarget.CloseApp => ".close",
            _ => string.Empty,
        };
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public string TitleKey => _keyPrefix + ".title";

    private string Body(string locale) => _stepKey is null
        ? Strings.Get(_keyPrefix + ".body")
        : Strings.Format(_keyPrefix + ".body", "step", Strings.Get(_stepKey));
}
