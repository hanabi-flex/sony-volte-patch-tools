using CommunityToolkit.Mvvm.ComponentModel;

namespace SonyVoLTE.Core.Devices;

/// <summary>기기 표의 한 줄. 다시 조회하면 같은 줄의 값만 바꿔 선택과 포커스를 지킨다.</summary>
public sealed partial class DeviceItem : ObservableObject
{
    private readonly Strings _strings;
    private readonly DeviceModes _allowed;
    private DeviceInfo _info;

    public DeviceItem(DeviceInfo info, DeviceModes allowed, Strings strings)
    {
        _info = info;
        _allowed = allowed;
        _strings = strings;
    }

    /// <summary>표에서 고른 줄이다.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; internal set; }

    public DeviceInfo Info => _info;

    public string Serial => _info.Serial;

    public string MaskedSerial => _info.MaskedSerial;

    public string Mode => DeviceModeNames.Display(_info.Mode);

    public string Model => _info.ModelName ?? _info.ModelCode ?? _strings.Get("common.device.model.unknown");

    public string State => _info.State;

    public bool IsModeAllowed => _info.IsIn(_allowed);

    public bool IsUnauthorized => _info.State == DeviceInfo.Unauthorized;

    public bool IsSelectable => IsModeAllowed && _info.State is DeviceInfo.Ready or DeviceInfo.NoDriver;

    public string AccessibleName => string.Join(", ", Mode, MaskedSerial, Model, State);

    /// <summary>고를 수 없는 이유. 허용해도 고를 수 없는 모드이면 모드를 먼저 알린다.</summary>
    public string HelpText =>
        !IsModeAllowed ? _strings.Get("common.dialog.device.hint.mode")
        : IsUnauthorized ? _strings.Get("common.dialog.device.hint.unauthorized")
        : string.Empty;

    public void Update(DeviceInfo info)
    {
        if (info != _info)
        {
            _info = info;
            Refresh();
        }
    }

    /// <summary>언어가 바뀌면 번역한 값을 다시 읽게 한다.</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);
}
