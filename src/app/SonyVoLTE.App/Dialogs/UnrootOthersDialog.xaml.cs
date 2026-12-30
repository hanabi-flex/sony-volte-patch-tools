using Microsoft.UI.Xaml;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App.Dialogs;

/// <summary>고른 파티션 말고도 순정이 아닌 파티션이 있다(<c>V03-05-009</c>).</summary>
public sealed partial class UnrootOthersDialog : WrappingButtonDialog
{
    private readonly string _partition;
    private readonly IReadOnlyList<string> _others;

    /// <param name="partition">이번에 되돌릴 파티션.</param>
    /// <param name="others">순정이 아닌 다른 파티션.</param>
    public UnrootOthersDialog(string partition, IReadOnlyList<string> others)
    {
        _partition = partition;
        _others = others;
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;

    private Visibility BootVisibility => _others.Any(CanUnroot) ? Visibility.Visible : Visibility.Collapsed;

    private Visibility FirmwareVisibility => _others.All(CanUnroot) ? Visibility.Collapsed : Visibility.Visible;

    private static bool CanUnroot(string partition) =>
        partition is UnrootStepPageViewModel.InitBoot or UnrootStepPageViewModel.Boot;

    private string Body(string locale) => Strings.Format("unroot.others.body", new Dictionary<string, object>
    {
        ["partition"] = _partition,
        ["partitions"] = string.Join(", ", _others),
    });
}
