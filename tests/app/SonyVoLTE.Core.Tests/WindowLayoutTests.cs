using SonyVoLTE.Core;

namespace SonyVoLTE.Core.Tests;

[TestClass]
public class WindowLayoutTests
{
    // Windows 10에서 잰 값(100%): 좌우와 아래 7px은 보이지 않고 1px만 보인다.
    private static readonly WindowFrame Frame = new(7, 0, 7, 7, 2, 1);

    private static PixelRect Visible(PixelRect window) => new(
        window.X + Frame.HiddenLeft,
        window.Y + Frame.HiddenTop,
        window.Width - Frame.HiddenLeft - Frame.HiddenRight,
        window.Height - Frame.HiddenTop - Frame.HiddenBottom);

    [TestMethod]
    public void Center_uses_drawn_size_and_ignores_hidden_border()
    {
        var window = WindowLayout.Center(new PixelRect(0, 0, 1920, 1050), 1.0, Frame);

        Assert.AreEqual(new PixelRect(440, 236, 1040, 584), window);
        Assert.AreEqual(new PixelRect(447, 236, 1026, 577), Visible(window));
    }

    // STYLE_GUIDE '작업 영역 맞춤': 1366 × 768에서 작업 표시줄 논리 40을 뺀 작업 영역.
    [TestMethod]
    [DataRow(1.0, 728, 1026, 577)]
    [DataRow(1.25, 718, 1282, 718)]
    [DataRow(1.5, 708, 1366, 708)]
    [DataRow(2.0, 688, 1366, 688)]
    [DataRow(3.0, 648, 1366, 648)]
    public void Window_stays_inside_minimum_resolution(double scale, int workHeight, int width, int height)
    {
        var workArea = new PixelRect(0, 0, 1366, workHeight);

        var visible = Visible(WindowLayout.Center(workArea, scale, Frame));

        Assert.AreEqual((width, height), (visible.Width, visible.Height));
        Assert.IsTrue(visible.X >= 0 && visible.Y >= 0);
        Assert.IsTrue(visible.X + visible.Width <= workArea.Width && visible.Y + visible.Height <= workArea.Height);
    }

    [TestMethod]
    public void KeepInside_keeps_position_when_it_fits()
    {
        var window = WindowLayout.KeepInside(new PixelRect(0, 0, 1920, 1050), 1.0, Frame, 100, 50);

        Assert.AreEqual((100, 50), (window.X, window.Y));
    }

    [TestMethod]
    public void KeepInside_moves_back_into_monitor_with_negative_origin()
    {
        var workArea = new PixelRect(-1920, 40, 1920, 1040);

        var visible = Visible(WindowLayout.KeepInside(workArea, 1.0, Frame, -200, 900));

        Assert.AreEqual(new PixelRect(-1026, 40 + 1040 - 577, 1026, 577), visible);
    }

    [TestMethod]
    public void Estimate_matches_measured_frame()
    {
        Assert.AreEqual(Frame, WindowFrame.Estimate(16, 8));
        Assert.AreEqual(new WindowFrame(0, 0, 0, 0, 0, 0), WindowFrame.Estimate(0, 0));
    }
}
