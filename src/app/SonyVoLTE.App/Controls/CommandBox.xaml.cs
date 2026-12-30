using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Controls;

/// <summary>실행하기 전에 보이는 <c>실행할 명령어</c>(STYLE_GUIDE '명령 상자').</summary>
public sealed partial class CommandBox : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(CommandBox), new PropertyMetadata(string.Empty));

    public CommandBox() => InitializeComponent();

    public Strings Strings { get; } = App.Current.Strings;

    /// <summary>한 줄에 명령어 하나.</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}
