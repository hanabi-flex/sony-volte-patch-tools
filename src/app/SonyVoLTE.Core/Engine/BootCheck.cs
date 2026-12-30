using System.Globalization;
using System.Text.Json;

namespace SonyVoLTE.Core.Engine;

/// <summary>부팅 이미지나 파티션이 순정인지의 판정(gui-planning '부팅 이미지 확인').</summary>
public enum BootState
{
    /// <summary>확인하지 못했다.</summary>
    Unknown,
    Stock,
    Modified,
}

/// <summary>이 앱에서 마지막으로 언루팅한 기록.</summary>
/// <param name="At">읽지 못했으면 null이다.</param>
public sealed record UnrootRecord(string Partition, DateTimeOffset? At);

/// <summary><c>boot check</c>의 결과. 락 단계, 고급 모드의 락과 언루팅 완료가 함께 쓴다.</summary>
/// <param name="Cause">엔진의 이유 코드. 순정이거나 명령이 실패했으면 null이다.</param>
/// <param name="Partitions">순정과 다른 파티션.</param>
/// <param name="Left">앞서 순정이 아니었고 아직 확인하지 못한 파티션.</param>
public sealed record BootCheck(
    BootState State,
    string? Cause,
    IReadOnlyList<string> Partitions,
    IReadOnlyList<string> Left,
    UnrootRecord? Unrooted)
{
    /// <summary>순정으로 확인하고 락할 때 기록에 남기는 문구.</summary>
    public const string StockNote = "common.boot.stock";

    /// <summary>확인하지 못해 체크를 받고 락할 때 기록에 남기는 문구.</summary>
    public const string AcceptedNote = "common.lock.unverified.log.accepted";

    public bool IsRooted => Cause == "rooted";

    /// <summary>언루팅으로 되돌릴 수 있다. 아니면 펌웨어를 복구해야 한다.</summary>
    public bool CanUnroot => IsRooted || Partitions.Any(name => name is "boot" or "init_boot");

    /// <summary>명령이 실패했으면 확인하지 못한 것으로 본다.</summary>
    public static BootCheck FromResult(EngineResult result) => !result.IsDone
        ? new BootCheck(BootState.Unknown, null, [], [], null)
        : new BootCheck(
            StateOf(result.DataText("state")),
            result.DataText("cause"),
            NamesOf(result.DataValue("partitions")),
            NamesOf(result.DataValue("left")),
            RecordOf(result.DataValue("unrooted")));

    /// <summary>확인하지 못한 이유의 문자열 키(<c>V03-06-008</c>의 부팅 이미지 줄).</summary>
    /// <param name="isOtherMode">Android로 부팅한 기기가 아니라 이유와 관계없이 확인할 수 없다.</param>
    public string ImageKey(bool isOtherMode) => "common.lock.unverified.image." + (isOtherMode ? "bootloader" : Cause switch
    {
        "no-digest" => "nodigest",
        "no-reference" or "firmware-changed" => "noreference",
        _ => "failed",
    });

    internal static BootState StateOf(string? state) => state switch
    {
        "stock" => BootState.Stock,
        "modified" => BootState.Modified,
        _ => BootState.Unknown,
    };

    private static IReadOnlyList<string> NamesOf(JsonElement names) => names.ValueKind == JsonValueKind.Array
        ? [.. names.EnumerateArray().Select(name => name.GetString()!)]
        : [];

    internal static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static UnrootRecord? RecordOf(JsonElement record)
    {
        if (record.ValueKind != JsonValueKind.Object || Text(record, "partition") is not { } partition)
        {
            return null;
        }

        return new UnrootRecord(
            partition,
            DateTimeOffset.TryParse(Text(record, "at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                ? time
                : null);
    }
}
