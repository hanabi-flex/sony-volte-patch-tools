using System.Text.Json;

namespace SonyVoLTE.Core.Engine;

/// <summary>루트로 읽은 파티션 하나.</summary>
/// <param name="Partition">슬롯을 붙이지 않은 이름.</param>
/// <param name="Expected">서명된 vbmeta에 적힌 순정 내용의 SHA-256. 얻지 못했으면 null이다.</param>
public sealed record InspectedPartition(string Partition, BootState State, string? Expected);

/// <summary>
/// <c>boot inspect</c>의 결과. 언루팅하기 전에 펌웨어를 비교하고 순정이 아닌 다른 파티션을 찾는 데 쓴다.
/// 루트를 승인받지 못한 실패에도 <see cref="Build"/>와 <see cref="SecurityPatch"/>는 있다.
/// </summary>
/// <param name="Slot"><c>a</c>나 <c>b</c>.</param>
/// <param name="IsReferenceSaved">나중에 비교할 순정 값을 PC에 저장했다.</param>
/// <param name="Denial">루트를 승인받지 못한 이유. 승인받았으면 null이다.</param>
public sealed record BootInspection(
    IReadOnlyList<InspectedPartition> Partitions,
    string? Build,
    string? SecurityPatch,
    string? Slot,
    bool IsReferenceSaved,
    string? Denial)
{
    public static BootInspection FromResult(EngineResult result) => new(
        result.DataValue("partitions") is { ValueKind: JsonValueKind.Array } partitions
            ? [.. partitions.EnumerateArray().Select(PartitionOf).OfType<InspectedPartition>()]
            : [],
        result.DataText("build"),
        result.DataText("securityPatch"),
        result.DataText("slot"),
        result.DataFlag("referenceSaved") == true,
        result.DataText("denial"));

    private static InspectedPartition? PartitionOf(JsonElement item) => BootCheck.Text(item, "partition") is { } name
        ? new InspectedPartition(name, BootCheck.StateOf(BootCheck.Text(item, "state")), BootCheck.Text(item, "expected"))
        : null;
}
