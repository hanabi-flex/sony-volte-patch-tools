using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Dialogs;

/// <summary>앱 폴더에 파일을 저장할 수 없다고 알린다(<c>V01-01-013</c>).</summary>
public sealed partial class UnwritableFolderDialog : ContentDialog
{
    public UnwritableFolderDialog(string path)
    {
        Path = path;
        InitializeComponent();

        // 기본으로는 본문에서 고를 수 있는 경로가 포커스를 받을 수 있다.
        Opened += (_, _) => (GetTemplateChild("CloseButton") as Control)?.Focus(FocusState.Programmatic);
    }

    public Strings Strings { get; } = App.Current.Strings;

    public string Path { get; }
}
