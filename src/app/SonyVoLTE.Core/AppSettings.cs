using System.Text.Json;

namespace SonyVoLTE.Core;

/// <summary>
/// <c>defaults.json</c> 위에 <c>data\settings.json</c>을 덮어 읽은 설정. 앱은 읽기만 하고 쓰기는 엔진의
/// <c>config set</c>이 한다(gui-planning '설정 키와 새 버전으로 옮기기').
/// </summary>
public sealed class AppSettings
{
    public const int SupportedFormatVersion = 1;

    private readonly Dictionary<string, JsonElement> _values = new(StringComparer.Ordinal);

    public static AppSettings Load(string appFolder)
    {
        var settings = new AppSettings();
        settings.Merge(Path.Combine(appFolder, "defaults.json"));
        settings.Merge(Path.Combine(appFolder, "data", "settings.json"));
        return settings;
    }

    public string? GetString(string key) =>
        _values.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private void Merge(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;

            // 모르는 더 새로운 형식은 읽지 않고 기본값으로 실행한다.
            if (root.GetProperty("formatVersion").GetInt32() > SupportedFormatVersion)
            {
                return;
            }

            foreach (var entry in root.GetProperty("settings").EnumerateObject())
            {
                _values[entry.Name] = entry.Value.Clone();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // 파일이 없거나 손상되면 앞서 읽은 값만 쓴다.
        }
    }
}
