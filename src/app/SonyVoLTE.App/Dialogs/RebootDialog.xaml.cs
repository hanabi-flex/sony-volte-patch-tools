using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Dialogs;

/// <summary>지금 Windows를 다시 시작할지 묻는다(V02-01).</summary>
public sealed partial class RebootDialog : ContentDialog
{
    public RebootDialog()
    {
        InitializeComponent();
    }

    public Strings Strings { get; } = App.Current.Strings;
}
