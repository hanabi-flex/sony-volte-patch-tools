namespace SonyVoLTE.Core.Controls;

/// <summary>하단 버튼 줄의 폭 계산(STYLE_GUIDE '줄어든 창', '텍스트 크기와 긴 문구').</summary>
public static class BottomBarLayout
{
    public const double Gap = 16;
    public const double NormalWidth = 163;
    public const double MaxWidth = 208;
    public const double MinWidth = 96;

    /// <summary>이보다 좁으면 상태 자리를 버튼 위로 올린다.</summary>
    public const double NarrowWidth = 900;

    /// <summary>창 폭에서 내용 폭을 뺀 바깥 여백(왼쪽 20, 오른쪽 24).</summary>
    public const double WindowMargin = 44;

    /// <param name="width">창이 아니라 내용의 폭.</param>
    public static bool IsNarrow(double width) => width < NarrowWidth;

    /// <summary>보이는 버튼이 모두 같이 쓰는 폭.</summary>
    /// <param name="width">줄 전체의 폭.</param>
    /// <param name="count">보이는 버튼 수.</param>
    /// <param name="widestText">가장 긴 버튼의 안쪽 여백까지 더한 한 줄 폭.</param>
    public static double ButtonWidth(double width, int count, double widestText)
    {
        var wanted = Math.Clamp(Math.Ceiling(widestText), NormalWidth, MaxWidth);
        if (!IsNarrow(width) || count == 0)
        {
            return wanted;
        }

        return Math.Clamp(Math.Floor((width - (Gap * (count - 1))) / count), MinWidth, NormalWidth);
    }

    /// <summary>버튼 옆에 남는 상태 자리의 폭.</summary>
    public static double StatusWidth(double width, int count, double buttonWidth) =>
        Math.Max(0, width - (count * (buttonWidth + Gap)));
}
