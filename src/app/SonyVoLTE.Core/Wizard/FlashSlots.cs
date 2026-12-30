using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>플래싱한 슬롯 하나.</summary>
/// <param name="Partition"><c>init_boot_a</c> 같은 슬롯까지의 이름.</param>
public sealed record FlashSlot(string Partition, string? Status, string? Reason);

/// <summary><c>run flash</c>의 결과에서 두 슬롯이 어떻게 되었는지 읽는다. 루팅과 언루팅이 함께 쓴다.</summary>
public sealed class FlashSlots
{
    public const string StepKey = "common.step.flash";

    private readonly IReadOnlyList<FlashSlot> _slots;

    private FlashSlots(IReadOnlyList<FlashSlot> slots) => _slots = slots;

    /// <summary>두 슬롯을 모두 기록했다.</summary>
    public bool IsComplete => _slots.Count(slot => slot.Status == "done") >= 2;

    /// <summary>한 슬롯이라도 기록했거나 기록했을 수 있다.</summary>
    public bool HasWritten => _slots.Any(slot => slot.Status is "done" or "unknown");

    /// <summary>기록을 시작했으나 실패한 슬롯이 있다.</summary>
    public bool HasFailed => _slots.Any(slot => slot.Status == "failed");

    /// <summary>한 슬롯만 기록했고 기록했는지 모르는 슬롯은 없다. 이때는 오류가 아니라 주의로 보인다.</summary>
    public bool IsPartial => !IsComplete && Written is not null && _slots.All(slot => slot.Status != "unknown");

    /// <summary>기록을 마친 첫 슬롯. 없으면 null.</summary>
    public FlashSlot? Written => _slots.FirstOrDefault(slot => slot.Status == "done");

    public static FlashSlots Read(EngineResult result) => new(
    [
        .. result.Items
            .Where(item => item.NameKey == StepKey)
            .Select(item => new FlashSlot(item.Args.GetValueOrDefault("partition")?.ToString() ?? item.Id, item.Status, item.Reason)),
    ]);
}
