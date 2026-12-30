namespace SonyVoLTE.Core.Tools;

/// <summary>Pixel IMS 설정(<c>V05-01-012</c>)이 따라갈 기기. 상태와 실행은 <see cref="PixelImsPanelViewModel"/>이 맡는다.</summary>
public sealed partial class ToolsPageViewModel
{
    // 상태를 읽은 때의 연결된 기기. 바뀌면 다시 읽는다.
    private string? _pixelImsDevices;

    public PixelImsPanelViewModel PixelIms { get; }

    /// <summary>연결된 기기가 바뀌었으면 상태를 다시 읽는다. 여러 대에서 고른 기기의 결과도 그때까지만 둔다.</summary>
    private void FollowPixelIms()
    {
        if (_pixelImsDevices != DescribeDevices())
        {
            _ = ReadPixelImsAsync();
        }
        else if (OnlySerial is not null && PixelIms.CanReadAgain)
        {
            // 다시 읽을 때까지 '확인하지 못함'을 그대로 둔다.
            _ = ReadPixelImsAsync(isRetry: true);
        }
    }

    private Task ReadPixelImsAsync(bool isRetry = false)
    {
        _pixelImsDevices = DescribeDevices();
        return PixelIms.ReadAsync(IsAdbReady ? OnlySerial : null, isRetry);
    }
}
