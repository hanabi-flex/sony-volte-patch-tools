using System.Text.Json;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

/// <summary><c>boot check</c>와 <c>boot inspect</c>의 결과 읽기.</summary>
[TestClass]
public sealed class BootCheckTests
{
    [TestMethod]
    public void Check_reads_every_value()
    {
        var check = BootCheck.FromResult(Result(new
        {
            state = "modified",
            cause = "digest",
            partitions = new[] { "init_boot", "vendor_boot" },
            left = new[] { "dtbo" },
            unrooted = new { partition = "init_boot", at = "2026-12-28T14:32:00.0000000+09:00" },
        }));

        Assert.AreEqual(BootState.Modified, check.State);
        Assert.AreEqual("digest", check.Cause);
        CollectionAssert.AreEqual(new[] { "init_boot", "vendor_boot" }, check.Partitions.ToArray());
        CollectionAssert.AreEqual(new[] { "dtbo" }, check.Left.ToArray());
        Assert.AreEqual(new UnrootRecord("init_boot", new DateTimeOffset(2026, 12, 28, 14, 32, 0, TimeSpan.FromHours(9))), check.Unrooted);
    }

    /// <summary>실패한 명령이나 모르는 값을 순정으로 보지 않는다.</summary>
    [TestMethod]
    [DataRow(1, "stock")]
    [DataRow(4, "stock")]
    [DataRow(0, "later")]
    [DataRow(0, null)]
    public void Anything_else_is_unknown(int exit, string? state)
    {
        var check = BootCheck.FromResult(Result(new { state, unrooted = (object?)null }, exit));

        Assert.AreEqual(BootState.Unknown, check.State);
        Assert.IsEmpty(check.Partitions);
        Assert.IsEmpty(check.Left);
        Assert.IsNull(check.Unrooted);
    }

    [TestMethod]
    [DataRow("rooted", "", true)]
    [DataRow("digest", "boot", true)]
    [DataRow("digest", "vendor_boot,init_boot", true)]
    [DataRow("digest", "vendor_boot,dtbo", false)]
    public void Only_root_and_boot_partitions_can_be_unrooted(string cause, string partitions, bool expected)
    {
        var names = partitions.Split(',', StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual(expected, BootCheck.FromResult(Result(new { state = "modified", cause, partitions = names })).CanUnroot);
    }

    [TestMethod]
    [DataRow("no-digest", false, "nodigest")]
    [DataRow("no-reference", false, "noreference")]
    [DataRow("firmware-changed", false, "noreference")]
    [DataRow("unconfirmed", false, "failed")]
    [DataRow("timeout", false, "failed")]
    [DataRow("not-connected", false, "failed")]
    [DataRow(null, false, "failed")]
    [DataRow("not-connected", true, "bootloader")]
    [DataRow("no-digest", true, "bootloader")]
    public void Reason_is_told_in_the_boot_image_row(string? cause, bool isOtherMode, string expected)
    {
        var key = BootCheck.FromResult(Result(new { state = "unknown", cause })).ImageKey(isOtherMode);

        Assert.AreEqual("common.lock.unverified.image." + expected, key);
        Assert.AreNotEqual(key, Shipped.Strings("ko-KR").Get(key));
    }

    [TestMethod]
    public void Inspection_reads_every_value()
    {
        var inspection = BootInspection.FromResult(Result(new
        {
            partitions = new object[]
            {
                new { partition = "init_boot", state = "modified", expected = "ab12" },
                new { partition = "vbmeta", state = "stock", expected = (string?)null },
                new { partition = "boot", state = "unknown", expected = "cd34" },
            },
            build = "69.1.A.2.78",
            securityPatch = "2026-11-01",
            slot = "a",
            referenceSaved = true,
            denial = (string?)null,
        }));

        CollectionAssert.AreEqual(
            new InspectedPartition[]
            {
                new("init_boot", BootState.Modified, "ab12"),
                new("vbmeta", BootState.Stock, null),
                new("boot", BootState.Unknown, "cd34"),
            },
            inspection.Partitions.ToArray());
        Assert.AreEqual(("69.1.A.2.78", "2026-11-01", "a"), (inspection.Build, inspection.SecurityPatch, inspection.Slot));
        Assert.IsTrue(inspection.IsReferenceSaved);
        Assert.IsNull(inspection.Denial);
    }

    [TestMethod]
    public void Denied_inspection_still_has_the_firmware()
    {
        var inspection = BootInspection.FromResult(Result(new { build = "69.1.A.2.78", denial = "denied" }, exit: 1));

        Assert.IsEmpty(inspection.Partitions);
        Assert.AreEqual("69.1.A.2.78", inspection.Build);
        Assert.AreEqual("denied", inspection.Denial);
        Assert.IsFalse(inspection.IsReferenceSaved);
    }

    private static EngineResult Result(object data, int exit = 0) =>
        new() { Exit = (EngineExit)exit, Data = JsonSerializer.SerializeToElement(data) };
}
