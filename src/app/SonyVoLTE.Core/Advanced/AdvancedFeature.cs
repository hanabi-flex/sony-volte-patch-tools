using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Devices;

namespace SonyVoLTE.Core.Advanced;

/// <summary>기능 목록의 그룹.</summary>
public sealed partial class AdvancedFeatureGroup(Strings strings, string nameKey, IReadOnlyList<AdvancedFeature> items) : ObservableObject
{
    public string Name => strings.Get(nameKey);

    public IReadOnlyList<AdvancedFeature> Items { get; } = items;

    /// <summary>화면 읽기 프로그램이 그룹의 이름으로 읽는다.</summary>
    public override string ToString() => Name;

    internal void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        foreach (var item in Items)
        {
            item.Refresh();
        }
    }
}

/// <summary>고급 모드의 기능 하나. 입력과 실행 조건을 맡고 실행은 <see cref="AdvancedJob"/>이 한다.</summary>
public abstract partial class AdvancedFeature(AdvancedPageViewModel page, AdvancedScreen screen, string name, string group) : ObservableObject
{
    public AdvancedPageViewModel Page { get; } = page;

    /// <summary>입력 화면.</summary>
    public AdvancedScreen Screen { get; } = screen;

    public string ScreenId => $"V04-01-{Screen.ToString()[1..]}";

    public string NameKey => $"adv.list.{name}";

    public string GroupKey => $"adv.list.group.{group}";

    public string Name => Strings.Get(NameKey);

    public string Group => Strings.Get(GroupKey);

    /// <summary>입력 위의 안내.</summary>
    public string Description => string.Join('\n', DescriptionKeys.Select(Strings.Get));

    /// <summary>안내 바로 아래의 작은 글. 없으면 비어 있다. null이면 x:Bind 함수가 다시 계산되지 않는다.</summary>
    public virtual string Caption => string.Empty;

    /// <summary>받는 연결 모드. 기기가 필요 없으면 None이다.</summary>
    public virtual DeviceModes Modes => DeviceModes.None;

    /// <summary>받는 연결이 아닐 때의 문구. 없으면 실행만 막는다.</summary>
    public virtual string? ConnectionNeedKey => null;

    /// <summary>연결 말고 더 필요한 것의 문구.</summary>
    public virtual string? InputNeedKey => null;

    /// <summary>필요한 프로그램. 먼저 적은 것을 먼저 알린다.</summary>
    public virtual IReadOnlyList<string> Tools => [];

    /// <summary>입력을 채웠다. 기기와 프로그램은 페이지가 본다.</summary>
    public virtual bool IsReady => true;

    public virtual string RunKey => "common.button.run";

    /// <summary>연결된 기기 줄 오른쪽의 필드 이름. 없으면 비어 있다.</summary>
    public virtual string ExtraLabel => string.Empty;

    public virtual string ExtraText => string.Empty;

    protected virtual IReadOnlyList<string> DescriptionKeys => [$"adv.{name}.desc"];

    protected Strings Strings => Page.Texts;

    /// <summary>입력 화면에 들어왔다. 결과 화면의 확인으로 돌아온 때도 부른다.</summary>
    internal virtual void Enter()
    {
    }

    /// <summary>다른 기능이나 페이지로 간다.</summary>
    internal virtual void Leave()
    {
    }

    /// <summary>기기 목록을 다시 읽었거나 대상 기기가 바뀌었다.</summary>
    internal virtual void OnDevicesUpdated()
    {
    }

    internal virtual AdvancedJob CreateJob(DeviceInfo? device) => throw new NotSupportedException();

    internal void Refresh() => OnPropertyChanged(string.Empty);
}
