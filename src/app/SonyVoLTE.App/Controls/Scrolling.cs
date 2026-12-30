using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace SonyVoLTE.App.Controls;

/// <summary>글자가 커지거나 창이 작아졌을 때의 스크롤(STYLE_GUIDE '줄어든 창', '텍스트 크기와 긴 문구').</summary>
internal static class Scrolling
{
    private static readonly UISettings Settings = new();

    /// <summary>Windows의 텍스트 크기. 100%가 1이다.</summary>
    public static double TextScale => Settings.TextScaleFactor;

    /// <summary>본문이 넘칠 때만 <c>Tab</c>으로 들어가 화살표로 스크롤할 수 있게 한다.</summary>
    public static void AllowKeyboard(params ScrollViewer[] scrollers)
    {
        foreach (var scroller in scrollers)
        {
            scroller.UseSystemFocusVisuals = true;
            scroller.FocusVisualMargin = new Thickness(-6);
            scroller.IsTabStop = IsNeeded(scroller);
            scroller.RegisterPropertyChangedCallback(
                ScrollViewer.ScrollableHeightProperty, (_, _) => scroller.IsTabStop = IsNeeded(scroller));
        }
    }

    public static bool IsNeeded(ScrollViewer scroller) => scroller.ScrollableHeight > 0;

    /// <summary>
    /// 방금 바뀐 부분을 본문에 보이게 한다. 대기열의 차례가 배치보다 먼저 오면 크기가 0이라 스크롤되지 않고,
    /// 기다리는 사이에 숨은 부분을 보이려 하면 새 화면이 밀려난다. 그래서 배치를 마치고 아직 보이는지 확인한다.
    /// </summary>
    public static void Show(FrameworkElement element, BringIntoViewOptions? options = null) =>
        element.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            element.UpdateLayout();
            if (!IsHidden(element))
            {
                element.StartBringIntoView(options ?? new BringIntoViewOptions { AnimationDesired = false });
            }
        });

    /// <summary>화면들이 스크롤 하나를 함께 쓰는 본문에서 숨은 부분이 보이려는 요청을 거른다. 요청은 부른 뒤에 늦게 온다.</summary>
    public static void IgnoreHidden(ScrollViewer scroller) =>
        ((UIElement)scroller.Content).BringIntoViewRequested += (_, args) =>
            args.Handled = args.Handled || IsHidden(args.OriginalSource as DependencyObject);

    private static bool IsHidden(DependencyObject? element)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is UIElement { Visibility: Visibility.Collapsed })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 제목과 버튼 줄이 커져 본문 행이 최소 높이보다 작아질 때만 페이지 전체를 스크롤한다. 보통은 페이지가 보이는 높이를 그대로 쓴다.
    /// </summary>
    /// <param name="body"><paramref name="root"/>에서 남은 높이를 쓰는 행.</param>
    public static void KeepBody(ScrollViewer page, Grid root, int body)
    {
        page.SizeChanged += (_, _) => Fit();
        foreach (var child in root.Children.OfType<FrameworkElement>().Where(child => Grid.GetRow(child) != body))
        {
            child.SizeChanged += (_, _) => Fit();
        }

        void Fit()
        {
            var margin = root.Margin.Top + root.Margin.Bottom;
            var rows = root.RowDefinitions.Select((row, index) => index == body ? row.MinHeight : row.ActualHeight).Sum();
            root.Height = Math.Max(rows, page.ActualHeight - margin);
        }
    }
}
