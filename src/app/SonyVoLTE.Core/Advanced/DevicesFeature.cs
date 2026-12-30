using SonyVoLTE.Core.Devices;

namespace SonyVoLTE.Core.Advanced;

/// <summary>기기 목록 확인(<c>V04-01-004</c>). 표의 줄과 조회는 <see cref="DeviceMonitor"/>가 맡는다.</summary>
public sealed partial class DevicesFeature(AdvancedPageViewModel page) : AdvancedFeature(page, AdvancedScreen.S004, "devices", "connect")
{
    public override string RunKey => "common.button.refresh";

    /// <summary>표 자리에 보이는 오류. 없으면 비어 있다.</summary>
    public string ErrorText => Page.Monitor.Failure switch
    {
        null => string.Empty,
        "tool-missing" => Strings.Get("adv.devices.error.tool"),
        _ => Strings.Get("adv.devices.error.timeout"),
    };

    public string? ErrorLinkText => Page.Monitor.Failure == "tool-missing" ? Strings.Get("common.page.deps") : null;

    /// <summary>조회에 쓴 도구에 보이는 기기가 없을 때 표 끝에 두는 줄.</summary>
    public IReadOnlyList<string> EmptyLines
    {
        get
        {
            if (!Page.Monitor.HasResult)
            {
                return [];
            }

            var modes = Page.Monitor.Devices.Select(item => DeviceModeNames.Parse(item.Info.Mode)).ToList();
            List<string> lines = [];
            Add("ADB", DeviceModes.Adb | DeviceModes.Recovery);
            Add("Fastboot", DeviceModes.Bootloader | DeviceModes.Fastboot);
            return lines;

            void Add(string tool, DeviceModes shown)
            {
                if (!modes.Any(mode => (mode & shown) != 0))
                {
                    lines.Add(Strings.Format("adv.devices.empty", "mode", tool));
                }
            }
        }
    }

    internal override void OnDevicesUpdated() => Refresh();
}
