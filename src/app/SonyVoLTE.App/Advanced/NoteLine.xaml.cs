using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.App.Controls;

namespace SonyVoLTE.App.Advanced;

/// <summary>입력 아래의 안내, 오류와 주의 문구. 보이는 동안 바뀌면 읽는다.</summary>
public sealed partial class NoteLine : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(NoteLine), new PropertyMetadata(null, OnTextChanged));

    public static readonly DependencyProperty IsErrorProperty = DependencyProperty.Register(
        nameof(IsError), typeof(bool), typeof(NoteLine), new PropertyMetadata(false, OnLookChanged));

    public static readonly DependencyProperty IsCautionProperty = DependencyProperty.Register(
        nameof(IsCaution), typeof(bool), typeof(NoteLine), new PropertyMetadata(false, OnLookChanged));

    public NoteLine()
    {
        InitializeComponent();
        ShowLook();
    }

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool IsError
    {
        get => (bool)GetValue(IsErrorProperty);
        set => SetValue(IsErrorProperty, value);
    }

    /// <summary>주의 글리프와 본문 크기의 주의 색 글.</summary>
    public bool IsCaution
    {
        get => (bool)GetValue(IsCautionProperty);
        set => SetValue(IsCautionProperty, value);
    }

    private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var line = (NoteLine)sender;
        line.Root.Visibility = string.IsNullOrEmpty(line.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (line.IsLoaded)
        {
            line.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (line.IsLoaded && line.Label.ActualHeight > 0)
                {
                    LiveRegion.Announce(line.Label);
                }
            });
        }
    }

    private static void OnLookChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) => ((NoteLine)sender).ShowLook();

    private void ShowLook()
    {
        Icon.Visibility = IsCaution ? Visibility.Visible : Visibility.Collapsed;
        Root.ColumnSpacing = IsCaution ? 8 : 0;
        Label.Style = (Style)Resources[IsCaution ? "CautionStyle" : IsError ? "ErrorStyle" : "NormalStyle"];
    }
}
