namespace SonyVoLTE.Core.Engine;

/// <summary><c>image inspect</c>로 읽은 부팅 이미지의 판정. 루팅, 언루팅과 고급 모드가 함께 쓴다.</summary>
public static class BootImage
{
    /// <summary>boot에는 커널이 있어야 하고 init_boot에는 없어야 한다. 커널이 있는지 모르면 맞는 것으로 본다.</summary>
    /// <param name="partition">boot나 init_boot. 슬롯을 붙인 이름도 된다.</param>
    public static bool IsOtherPartition(string partition, bool? hasKernel) =>
        hasKernel == partition.StartsWith("init_boot", StringComparison.Ordinal);
}
