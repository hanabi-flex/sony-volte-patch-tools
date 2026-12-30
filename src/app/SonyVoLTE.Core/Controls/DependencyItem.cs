namespace SonyVoLTE.Core.Controls;

/// <summary>필수 프로그램 점검 결과의 항목 하나 가운데 안내에 필요한 값.</summary>
/// <param name="NameKey"><c>deps.item.*.name</c>.</param>
/// <param name="IsBundled">앱 폴더에 들어 있어야 하는 파일. 아니면 필수 프로그램 설치에서 설치하는 항목이다.</param>
/// <param name="NeedsReboot">설치했고 PC 재부팅을 기다린다.</param>
public sealed record DependencyItem(string NameKey, bool IsBundled, bool NeedsReboot)
{
    public string StatusKey =>
        NeedsReboot ? "deps.status.reboot"
        : IsBundled ? "wizard.deps.state.missingfile"
        : "deps.status.required";
}
