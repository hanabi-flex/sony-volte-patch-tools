using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SonyVoLTE.Core.Tools;

/// <summary>기타 도구의 기능.</summary>
public enum ToolKind
{
    Optimize,
    Apk,
    Shizuku,
    PixelIms,
    PrepareUpdate,
    Restore,
}

/// <summary>기타 도구의 화면. 이름 뒤의 숫자는 <c>V05-01</c>의 화면 번호다.</summary>
public enum ToolsScreen
{
    S004,
    S005,
    S006,
    S007,
    S008,
    S009,
    S010,
    S011,
    S012,
}

/// <summary>기능 목록의 항목.</summary>
public sealed partial class ToolItem(ToolKind kind, string nameKey, string groupKey, Strings strings) : ObservableObject
{
    public ToolKind Kind { get; } = kind;

    public string Name => strings.Get(nameKey);

    public string GroupName => strings.Get(groupKey);

    public void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>기능 목록에서 머리글 하나에 모은 항목.</summary>
public sealed class ToolGroup(IEnumerable<ToolItem> items) : List<ToolItem>(items), INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name => this[0].GroupName;

    /// <summary>화면 읽기 프로그램이 목록의 묶음 이름으로 읽는다.</summary>
    public override string ToString() => Name;

    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        ForEach(item => item.Refresh());
    }
}
