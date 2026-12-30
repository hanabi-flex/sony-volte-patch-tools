using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SonyVoLTE.App.Dialogs;

/// <summary>
/// 버튼이 셋이거나 버튼의 문구가 긴 대화상자의 바탕. 번역이 길거나 글자가 크면 두 줄로 바꾸고 버튼의 높이를 맞춘다.
/// </summary>
public abstract partial class WrappingButtonDialog : ContentDialog
{
    /// <summary>강조 스타일이 바뀌어도 남게 버튼에 직접 넣는다.</summary>
    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        foreach (var name in new[] { "PrimaryButton", "SecondaryButton", "CloseButton" })
        {
            var button = (Button)GetTemplateChild(name);
            button.ContentTemplate = (DataTemplate)Application.Current.Resources["WrappingButtonTemplate"];
            button.VerticalAlignment = VerticalAlignment.Stretch;
        }
    }
}
