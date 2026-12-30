namespace SonyVoLTE.Core;

public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// <summary>
/// Windows가 창에 더하는 테두리. 창 위치와 크기에는 화면에 보이지 않는 부분(<c>Hidden*</c>)도 들어 있다.
/// </summary>
/// <param name="HiddenLeft">보이지 않는 왼쪽 테두리.</param>
/// <param name="HiddenTop">보이지 않는 위쪽 테두리.</param>
/// <param name="HiddenRight">보이지 않는 오른쪽 테두리.</param>
/// <param name="HiddenBottom">보이지 않는 아래쪽 테두리.</param>
/// <param name="VisibleWidth">그리는 영역 밖에 보이는 테두리의 좌우 합.</param>
/// <param name="VisibleHeight">그리는 영역 밖에 보이는 테두리의 위아래 합.</param>
public readonly record struct WindowFrame(
    int HiddenLeft, int HiddenTop, int HiddenRight, int HiddenBottom, int VisibleWidth, int VisibleHeight)
{
    /// <summary>창을 표시하기 전의 추정값. 좌우와 아래 테두리에서 바깥쪽 1px만 보인다고 본다.</summary>
    /// <param name="width">창 폭에서 그리는 영역의 폭을 뺀 값.</param>
    /// <param name="height">창 높이에서 그리는 영역의 높이를 뺀 값.</param>
    public static WindowFrame Estimate(int width, int height)
    {
        var side = Math.Max((width / 2) - 1, 0);
        var bottom = Math.Max(height - 1, 0);
        return new WindowFrame(side, 0, side, bottom, width - (side * 2), height - bottom);
    }
}

/// <summary>
/// 고정 창의 크기와 위치를 물리 픽셀로 계산한다(STYLE_GUIDE '고정 창과 HiDPI'). 그리는 영역이 기본 크기이고,
/// 작업 영역에는 눈에 보이는 창을 맞춘다. 돌려주는 값은 보이지 않는 테두리까지 더한 창 위치와 크기다.
/// </summary>
public static class WindowLayout
{
    public const int LogicalWidth = 1024;
    public const int LogicalHeight = 576;

    /// <summary>작업 영역 중앙에 둔다.</summary>
    public static PixelRect Center(PixelRect workArea, double scale, WindowFrame frame)
    {
        var (width, height) = FitVisible(workArea, scale, frame);
        return AddHidden(
            workArea.X + ((workArea.Width - width) / 2),
            workArea.Y + ((workArea.Height - height) / 2),
            width,
            height,
            frame);
    }

    /// <summary>지금 창 위치(<paramref name="x"/>, <paramref name="y"/>)를 되도록 지키면서 크기를 다시 맞추고 작업 영역 안에 둔다.</summary>
    public static PixelRect KeepInside(PixelRect workArea, double scale, WindowFrame frame, int x, int y)
    {
        var (width, height) = FitVisible(workArea, scale, frame);
        return AddHidden(
            Math.Clamp(x + frame.HiddenLeft, workArea.X, workArea.X + workArea.Width - width),
            Math.Clamp(y + frame.HiddenTop, workArea.Y, workArea.Y + workArea.Height - height),
            width,
            height,
            frame);
    }

    /// <summary>눈에 보이는 창의 크기. 작업 영역보다 크면 그 안으로 줄인다.</summary>
    private static (int Width, int Height) FitVisible(PixelRect workArea, double scale, WindowFrame frame) => (
        Math.Min((int)Math.Round(LogicalWidth * scale) + frame.VisibleWidth, workArea.Width),
        Math.Min((int)Math.Round(LogicalHeight * scale) + frame.VisibleHeight, workArea.Height));

    private static PixelRect AddHidden(int x, int y, int width, int height, WindowFrame frame) => new(
        x - frame.HiddenLeft,
        y - frame.HiddenTop,
        width + frame.HiddenLeft + frame.HiddenRight,
        height + frame.HiddenTop + frame.HiddenBottom);
}
