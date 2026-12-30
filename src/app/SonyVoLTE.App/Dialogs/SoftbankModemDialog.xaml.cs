using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Dialogs;

/// <summary>EFS를 패치하기 전에 소프트뱅크 모뎀을 준비했는지 묻는다(<c>V03-04-030</c>).</summary>
public sealed partial class SoftbankModemDialog : WrappingButtonDialog
{
    public SoftbankModemDialog()
    {
        InitializeComponent();

        // 기본으로는 본문의 첫 컨트롤인 링크가 포커스를 받는다.
        Opened += (_, _) => (GetTemplateChild("CloseButton") as Control)?.Focus(FocusState.Programmatic);
    }

    public Strings Strings { get; } = App.Current.Strings;

    private IReadOnlyList<string> FirstStep(string locale) => [Strings.Get("efs.modem.step1")];

    private IReadOnlyList<string> OtherSteps(string locale) => [Strings.Get("efs.modem.step2"), Strings.Get("efs.modem.step3")];
}
