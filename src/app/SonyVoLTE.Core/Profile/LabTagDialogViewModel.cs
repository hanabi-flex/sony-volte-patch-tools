using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Profile;

public enum LabTagState
{
    Loading,
    Ready,
    Empty,
    Error,
}

/// <summary>실험 채널 태그 선택(<c>V01-01-008</c>). 열릴 때 목록을 한 번 조회한다.</summary>
/// <param name="currentTag">쓰고 있는 실험 태그. 목록에 있으면 먼저 고른다.</param>
public sealed partial class LabTagDialogViewModel(EngineClient engine, string? currentTag) : ObservableObject
{
    private readonly CancellationTokenSource _closing = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelect))]
    public partial LabTagState State { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<PatchTag> Tags { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelect))]
    public partial PatchTag? SelectedTag { get; set; }

    public bool CanSelect => State == LabTagState.Ready && SelectedTag is not null;

    public async Task LoadAsync()
    {
        var result = await engine.QueryAsync(EngineCommand.Query("patches list", "--channel=lab"), _closing.Token);
        if (!result.IsDone || PatchTag.ListFromJson(result.Data) is not { } tags)
        {
            State = LabTagState.Error;
            return;
        }

        Tags = tags;
        SelectedTag = tags.FirstOrDefault(tag => tag.Tag == currentTag) ?? tags.FirstOrDefault();
        State = tags.Count > 0 ? LabTagState.Ready : LabTagState.Empty;
    }

    /// <summary>진행 중인 조회를 취소한다.</summary>
    public void Close() => _closing.Cancel();
}
