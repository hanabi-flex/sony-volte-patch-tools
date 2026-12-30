using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Dialogs;

/// <summary>앱 폴더 경로에 오류를 일으킬 수 있는 문자가 있다고 알린다(<c>V01-01-012</c>).</summary>
public sealed partial class PathWarningDialog : ContentDialog
{
    public PathWarningDialog(string path)
    {
        Path = path;
        InitializeComponent();

        // 기본으로는 본문의 첫 컨트롤인 체크박스가 포커스를 받는다.
        Opened += (_, _) => (GetTemplateChild("CloseButton") as Control)?.Focus(FocusState.Programmatic);
    }

    public Strings Strings { get; } = App.Current.Strings;

    public string Path { get; }

    /// <summary>이 경로에서는 다시 보이지 않게 골랐다. 확인을 누르지 않고 닫혔으면 false다.</summary>
    public bool IsDismissed { get; private set; }

    private void OnCloseButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args) =>
        IsDismissed = DontShowAgain.IsChecked == true;
}
