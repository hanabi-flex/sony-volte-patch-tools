using System.Text.Json;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Dependencies;

public enum DependencyState
{
    /// <summary>확인하지 못했다. 엔진의 모르는 값도 여기에 든다.</summary>
    Error,
    Installed,
    Missing,
}

/// <summary><c>dependencies check</c> 결과의 항목 하나(gui-planning '필수 프로그램 점검').</summary>
public sealed record DependencyInfo(
    string Id,
    string NameKey,
    bool IsBundled,
    bool IsRequired,
    DependencyState State,
    string? Reason,
    string? Version,
    string? Path,
    string? Source,
    bool NeedsAdmin,
    bool IsRemovable,
    bool IsUnrecorded,
    bool IsRebootPending)
{
    /// <summary>단계를 시작할 수 없다. 확인하지 못한 항목은 막지 않는다.</summary>
    public bool Blocks => IsRequired && (IsRebootPending || State == DependencyState.Missing);

    public static DependencyInfo FromItem(EngineItem item)
    {
        var data = item.Data;
        return new DependencyInfo(
            item.Id,
            item.NameKey ?? $"deps.item.{item.Id}.name",
            Text("kind") == "bundled",
            Flag("required"),
            Text("state") switch
            {
                "installed" => DependencyState.Installed,
                "missing" => DependencyState.Missing,
                _ => DependencyState.Error,
            },
            item.Reason,
            Text("version"),
            Text("path"),
            Text("source"),
            Flag("needsAdmin"),
            Flag("removable"),
            Flag("unrecorded"),
            Flag("rebootPending"));

        string? Text(string name) => Value(name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

        bool Flag(string name) => Value(name).ValueKind == JsonValueKind.True;

        JsonElement Value(string name) =>
            data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) ? value : default;
    }

    public DependencyItem ToMissingItem() => new(NameKey, IsBundled, IsRebootPending);
}
