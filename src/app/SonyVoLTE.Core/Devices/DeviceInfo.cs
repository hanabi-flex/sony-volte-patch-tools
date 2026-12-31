using System.Text.Json;

namespace SonyVoLTE.Core.Devices;

/// <summary>작업이 받는 연결 모드.</summary>
[Flags]
public enum DeviceModes
{
    None = 0,
    Adb = 1,
    Recovery = 2,
    Bootloader = 4,
    Fastboot = 8,

    /// <summary>
    /// 드라이버가 없어 Fastboot로 보이는 기기. USB 번호로 정한 임시 모드라 다른 제조사의 Bootloader일 수 있다.
    /// </summary>
    DriverlessFastboot = 16,
}

/// <summary>기종에 따라 다르게 할 일(gui-planning 'modelTraits의 값').</summary>
[Flags]
public enum ModelTraits
{
    None = 0,

    /// <summary>VoLTE를 Pixel IMS 앱에서 켠다.</summary>
    PixelIms = 1,

    /// <summary>소프트뱅크 모뎀과 고정 패치를 쓴다.</summary>
    SoftbankModem = 2,

    /// <summary>U+에서 로밍을 켰다가 꺼야 할 수 있다.</summary>
    RoamingToggle = 4,
}

/// <summary>엔진이 돌려준 기기 하나. 전체 시리얼은 엔진에 넘기기만 하고 화면과 기록에 남기지 않는다.</summary>
public sealed record DeviceInfo(
    string Serial,
    string MaskedSerial,
    string Mode,
    string State,
    string? ModelName,
    string? ModelCode,
    string? ExpectedPartition,
    string? Build = null)
{
    public const string Ready = "device";
    public const string Unauthorized = "unauthorized";

    /// <summary>Bootloader나 Fastboot로 연결됐지만 Windows 드라이버가 없다. 실행하면 엔진이 연결한다.</summary>
    public const string NoDriver = "no-driver";

    /// <summary>모르는 기종이면 null이다.</summary>
    public ModelTraits? ModelTraits { get; init; }

    /// <summary>부팅 슬롯(<c>a</c>, <c>b</c>). 모르면 null이다. ADB이면 지금 부팅한 슬롯, Bootloader나 Fastboot이면 다음에 부팅할 슬롯이다.</summary>
    public string? Slot { get; init; }

    /// <summary>모르는 모드이면 어느 작업도 받지 않는다.</summary>
    public bool IsIn(DeviceModes allowed) =>
        (allowed & DeviceModeNames.Parse(Mode)) != DeviceModes.None
        || allowed.HasFlag(DeviceModes.DriverlessFastboot) && State == NoDriver && Mode == "fastbootd";

    /// <summary>모르는 기종이면 false다.</summary>
    public bool Has(ModelTraits trait) => ModelTraits?.HasFlag(trait) == true;

    public static DeviceInfo? FromJson(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || Text(value, "serial") is not { } serial)
        {
            return null;
        }

        return new DeviceInfo(
            serial,
            Text(value, "maskedSerial") ?? string.Empty,
            Text(value, "mode") ?? string.Empty,
            Text(value, "state") ?? string.Empty,
            Text(value, "modelName"),
            Text(value, "modelCode"),
            Text(value, "expectedPartition"),
            Text(value, "build"))
        {
            ModelTraits = TraitsOf(value),
            Slot = Text(value, "slot"),
        };
    }

    /// <summary><paramref name="data"/>의 <c>devices</c> 배열.</summary>
    public static IReadOnlyList<DeviceInfo> ListFromJson(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("devices", out var devices)
            && devices.ValueKind == JsonValueKind.Array
            ? [.. devices.EnumerateArray().Select(FromJson).OfType<DeviceInfo>()]
            : [];

    private static ModelTraits? TraitsOf(JsonElement device) =>
        device.TryGetProperty("modelTraits", out var traits) && traits.ValueKind == JsonValueKind.Array
            ? traits.EnumerateArray().Aggregate(Devices.ModelTraits.None, (all, trait) => all | trait.ToString() switch
            {
                "pixel-ims" => Devices.ModelTraits.PixelIms,
                "softbank-modem" => Devices.ModelTraits.SoftbankModem,
                "roaming-toggle" => Devices.ModelTraits.RoamingToggle,
                _ => Devices.ModelTraits.None,
            })
            : null;

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

public static class DeviceModeNames
{
    /// <summary>엔진의 모드 값을 읽는다. 모르는 값은 어느 작업도 받지 않는다.</summary>
    public static DeviceModes Parse(string mode) => mode switch
    {
        "adb" => DeviceModes.Adb,
        "recovery" => DeviceModes.Recovery,
        "bootloader" => DeviceModes.Bootloader,
        "fastbootd" => DeviceModes.Fastboot,
        _ => DeviceModes.None,
    };

    /// <summary>화면에 보이는 이름. 번역하지 않는다.</summary>
    public static string Display(string mode) => Parse(mode) switch
    {
        DeviceModes.Adb => "ADB",
        DeviceModes.None => mode,
        var known => known.ToString(),
    };
}
