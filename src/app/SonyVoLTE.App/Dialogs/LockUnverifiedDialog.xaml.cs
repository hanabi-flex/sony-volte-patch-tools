using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dialogs;

/// <summary>순정인지 확인하지 못한 기기를 락하기 전에 체크를 받는다(<c>V03-06-008</c>). 열 때마다 체크를 비운다.</summary>
public sealed partial class LockUnverifiedDialog : ContentDialog
{
    private readonly BootCheck _check;
    private readonly bool _isOtherMode;

    /// <param name="isOtherMode">Android가 아닌 모드로 연결된 기기다.</param>
    public LockUnverifiedDialog(BootCheck check, bool isOtherMode)
    {
        _check = check;
        _isOtherMode = isOtherMode;
        InitializeComponent();
        Opened += (_, _) => AgreeCheck.Focus(FocusState.Programmatic);
    }

    public Strings Strings { get; } = App.Current.Strings;

    private string ImageKey => _check.ImageKey(_isOtherMode);

    private string LeftText => string.Join(", ", _check.Left);

    private Visibility LeftVisibility => _check.Left.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private string Record(string locale) => _check.Unrooted switch
    {
        null => Strings.Get("common.status.none"),
        { At: null } record => record.Partition,
        { At: { } at } record => Strings.Format("common.lock.unverified.record.value", new Dictionary<string, object>
        {
            ["time"] = Strings.DateTime(at),
            ["partition"] = record.Partition,
        }),
    };

    private void OnAgreeChanged(object sender, RoutedEventArgs e) =>
        IsPrimaryButtonEnabled = AgreeCheck.IsChecked == true;
}
