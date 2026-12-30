using SonyVoLTE.Core;
using Windows.System;

namespace SonyVoLTE.App;

internal sealed class LinkOpener : ILinkOpener
{
    public async Task<bool> OpenAsync(Uri address)
    {
        try
        {
            return await Launcher.LaunchUriAsync(address);
        }
        catch (Exception)
        {
            // 브라우저가 없거나 정책으로 막힌 PC에서는 예외 종류가 정해져 있지 않다.
            return false;
        }
    }
}
