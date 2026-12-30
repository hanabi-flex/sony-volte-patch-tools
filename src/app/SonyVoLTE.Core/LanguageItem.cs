using CommunityToolkit.Mvvm.ComponentModel;

namespace SonyVoLTE.Core;

/// <summary>언어 선택 목록의 한 줄. '시스템 언어'는 현재 언어로 표시하므로 이름이 바뀔 수 있다.</summary>
public sealed partial class LanguageItem(string language, string displayName) : ObservableObject
{
    public string Language { get; } = language;

    [ObservableProperty]
    public partial string DisplayName { get; set; } = displayName;
}
