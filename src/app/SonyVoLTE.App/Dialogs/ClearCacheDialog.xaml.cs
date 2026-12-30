using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Dialogs;

/// <summary>저장된 EFS 프로필을 모두 삭제할지 묻는다(<c>V07-01-003</c>).</summary>
public sealed partial class ClearCacheDialog : ContentDialog
{
    public ClearCacheDialog(int commitCount, long size)
    {
        Summary = new Dictionary<string, object> { ["count"] = commitCount, ["size"] = Strings.Size(size) };
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public IReadOnlyDictionary<string, object> Summary { get; }
}
