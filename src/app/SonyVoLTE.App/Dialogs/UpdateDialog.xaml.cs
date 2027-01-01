using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Dialogs;

/// <summary>프로그램의 새 버전을 알리고 업데이트할지 묻는다(<c>V01-01-014</c>).</summary>
public sealed partial class UpdateDialog : ContentDialog
{
    public UpdateDialog(AppUpdate update)
    {
        Update = update;
        InitializeComponent();
        CloseButtonClick += (_, _) => IsDismissed = DontShowAgain.IsChecked == true;

        if (!update.CanInstall)
        {
            DefaultButton = ContentDialogButton.Close;
        }

        // 기본으로는 본문의 첫 컨트롤인 링크가 포커스를 받는다. 앱을 막 실행했을 때는 Loaded가 Opened보다 늦을 수 있다.
        Opened += (_, _) => FocusButton();
        Loaded += (_, _) => FocusButton();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public AppUpdate Update { get; }

    /// <summary>이 버전은 다시 알리지 않게 골랐다. <c>나중에</c>를 누르지 않고 닫혔으면 false다.</summary>
    public bool IsDismissed { get; private set; }

    private string Current => Strings.Format("home.app.version", "version", Update.Version);

    private string Latest => Strings.Format("home.app.version", "version", Update.Latest ?? string.Empty);

    private void FocusButton() =>
        (GetTemplateChild(Update.CanInstall ? "PrimaryButton" : "CloseButton") as Control)?.Focus(FocusState.Programmatic);

    private string Note(string locale) => Strings.Get(Update.CanInstall ? "settings.about.note" : "settings.about.manual");
}
