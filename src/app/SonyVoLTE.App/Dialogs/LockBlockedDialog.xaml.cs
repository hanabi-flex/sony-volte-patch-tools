using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dialogs;

/// <summary>순정이 아닌 기기의 락을 막는다(<c>V03-06-007</c>).</summary>
public sealed partial class LockBlockedDialog : WrappingButtonDialog
{
    private readonly BootCheck _check;
    private readonly bool _canGo;

    /// <param name="offersUnroot">언루팅으로 되돌릴 수 있으면 언루팅으로 이동하는 버튼을 보인다. 고급 모드는 보이지 않는다.</param>
    public LockBlockedDialog(BootCheck check, bool offersUnroot)
    {
        _check = check;
        _canGo = offersUnroot && check.CanUnroot;
        InitializeComponent();
        DefaultButton = _canGo ? ContentDialogButton.Primary : ContentDialogButton.Close;
    }

    public Strings Strings { get; } = App.Current.Strings;

    private string CloseKey => _canGo ? "common.button.cancel" : "common.button.ok";

    private string GuideKey => _check.CanUnroot ? "common.lock.modified.guide" : "common.lock.modified.guide.firmware";

    // 비우면 버튼이 하나가 된다.
    private string Primary(string locale) => _canGo ? Strings.Get("common.lock.modified.goto") : string.Empty;

    private string Body(string locale) => _check.IsRooted
        ? Strings.Get("common.lock.modified.body.rooted")
        : Strings.Format("common.lock.modified.body.digest", "partitions", string.Join(", ", _check.Partitions));
}
