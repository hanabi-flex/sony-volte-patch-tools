using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Dialogs;

/// <summary>기록 중인 작업을 멈출지 묻는다(<c>V08-01-011</c>).</summary>
public sealed partial class StopConfirmDialog : ContentDialog
{
    private readonly string _keyPrefix;

    public StopConfirmDialog(StopKind kind)
    {
        _keyPrefix = "common.dialog.stop" + kind switch
        {
            StopKind.Install => ".install",
            StopKind.Remove => ".remove",
            _ => string.Empty,
        };
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;

    public string TitleKey => _keyPrefix + ".title";

    public string BodyKey => _keyPrefix + ".body";
}
