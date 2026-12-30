using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Dialogs;

/// <summary>기기에 Magisk 앱을 설치할지 묻는다(<c>V03-03-014</c>).</summary>
public sealed partial class MagiskInstallDialog : ContentDialog
{
    /// <param name="appName">버전을 붙인 앱 이름.</param>
    public MagiskInstallDialog(string appName)
    {
        AppName = appName;
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public string AppName { get; }
}
