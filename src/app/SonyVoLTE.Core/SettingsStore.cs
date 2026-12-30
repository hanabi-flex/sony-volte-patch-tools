using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core;

/// <summary>
/// 설정을 읽고 엔진의 <c>config set</c>으로 저장한다. 저장하지 못해도 알리지 않고, 바꾼 값은 이번 실행 동안 쓴다
/// (V01-01 '설정 저장').
/// </summary>
public sealed class SettingsStore(AppSettings settings, EngineClient engine)
{
    private readonly Dictionary<string, string> _changes = new(StringComparer.Ordinal);

    /// <summary>요청한 저장이 모두 끝났다. 창을 닫기 전에 기다린다.</summary>
    public Task Saving { get; private set; } = Task.CompletedTask;

    /// <summary>값이 없거나 빈 문자열이면 null.</summary>
    public string? Get(string key)
    {
        var value = _changes.TryGetValue(key, out var changed) ? changed : settings.GetString(key);
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>함께 바꿀 값을 명령 하나로 저장한다. 연달아 바꾸면 바꾼 순서대로 저장한다.</summary>
    public void Set(params (string Key, string Value)[] values)
    {
        foreach (var (key, value) in values)
        {
            _changes[key] = value;
        }

        Saving = SaveAsync(Saving, [.. values.SelectMany(entry => new[] { entry.Key, entry.Value })]);
    }

    private async Task SaveAsync(Task previous, string[] arguments)
    {
        await previous;
        await engine.QueryAsync(EngineCommand.Query("config set", arguments));
    }
}
