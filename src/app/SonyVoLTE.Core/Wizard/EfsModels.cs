using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.Core.Wizard;

/// <summary>SIM에 적용할 통신사. 선택 막대의 순서와 같다.</summary>
public enum SimCarrier
{
    None,
    Skt,
    Kt,
    Lgu,
}

/// <summary>통신사의 저장소 폴더와 이름.</summary>
public static class SimCarriers
{
    /// <summary>엔진 인수와 저장소의 폴더 이름. 패치하지 않으면 null.</summary>
    public static string? CodeOf(SimCarrier carrier) => carrier switch
    {
        SimCarrier.Skt => "SKT",
        SimCarrier.Kt => "KT",
        SimCarrier.Lgu => "LGU",
        _ => null,
    };

    /// <summary>폴더 이름으로 찾은 통신사 이름의 문자열 키.</summary>
    public static string NameKeyOf(string? code) => code switch
    {
        "SKT" => "common.carrier.skt",
        "KT" => "common.carrier.kt",
        "LGU" => "common.carrier.lgu",
        _ => "common.carrier.none",
    };
}

/// <summary>소프트뱅크 모뎀 확인(<c>V03-04-030</c>)에서 고른 것.</summary>
public enum ModemChoice
{
    Cancel,

    /// <summary>준비했으므로 이어서 진행한다.</summary>
    Ready,

    /// <summary>수동 업데이트 준비를 연다.</summary>
    OpenTools,
}

/// <summary>SIM 슬롯 하나의 선택(<c>V03-04-013</c>).</summary>
public sealed partial class SimSlotViewModel : ObservableObject
{
    private readonly FixedPatchChoice _fixed;
    private readonly Func<bool> _isFixedPatchModel;

    /// <param name="isFixedPatchModel">마지막으로 확인한 기기가 고정 패치를 쓰는 기종인지.</param>
    public SimSlotViewModel(int slot, Func<bool> isFixedPatchModel)
    {
        Slot = slot;
        _isFixedPatchModel = isFixedPatchModel;
        _fixed = new FixedPatchChoice(value => IsFixed = value);
    }

    public int Slot { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelected))]
    public partial SimCarrier Carrier { get; set; }

    public bool IsSelected => Carrier != SimCarrier.None;

    public string? Code => SimCarriers.CodeOf(Carrier);

    /// <summary>고정 패치를 함께 넣는다.</summary>
    [ObservableProperty]
    public partial bool IsFixed { get; set; }

    /// <summary>기종에 맞춰 고정 패치를 다시 정한다. 사용자가 정한 것은 그대로 둔다.</summary>
    public void DecideFixed() => _fixed.Decide(IsSelected, _isFixedPatchModel());

    partial void OnCarrierChanged(SimCarrier value) => DecideFixed();

    partial void OnIsFixedChanged(bool value) => _fixed.Remember(value);
}

/// <summary>선택한 프로필 파일의 검증 결과.</summary>
public enum VerifyState
{
    Checking,
    Ok,
    Mismatch,

    /// <summary>커밋이나 SIM 경로가 캐시에 없다.</summary>
    Missing,

    /// <summary>엔진 종료, 제한 시간 초과나 오류로 확인을 마치지 못했다. 파일이 손상되었는지는 모른다.</summary>
    Unknown,
}

public enum SimUploadState
{
    Waiting,
    Running,
    Done,
    Error,
    Unknown,
    Skipped,
}

/// <summary>SIM 하나의 업로드 진행과 결과.</summary>
public sealed class SimUploadRowViewModel : ObservableObject
{
    private readonly Strings _strings;

    /// <param name="carrier">저장소의 폴더 이름. 패치하지 않는 SIM이면 null.</param>
    public SimUploadRowViewModel(Strings strings, int slot, string? carrier)
    {
        _strings = strings;
        Slot = slot;
        Carrier = carrier;
        State = carrier is null ? SimUploadState.Skipped : SimUploadState.Waiting;
    }

    public int Slot { get; }

    public string? Carrier { get; private set; }

    public SimUploadState State { get; private set; }

    /// <summary>패치하기로 한 SIM이다.</summary>
    public bool IsSelected => State != SimUploadState.Skipped;

    public bool IsDone => State == SimUploadState.Done;

    public string Name => _strings.Format("efs.upload.row", new Dictionary<string, object>
    {
        ["slot"] = Slot,
        ["carrier"] = _strings.Get(SimCarriers.NameKeyOf(Carrier)),
    });

    public string StateText => State switch
    {
        SimUploadState.Waiting => _strings.Get("efs.upload.state.waiting"),
        SimUploadState.Running => _strings.Get("efs.upload.state.running"),
        SimUploadState.Done => _strings.Get("efs.upload.state.done"),
        SimUploadState.Error => _strings.Get("efs.upload.state.error"),
        SimUploadState.Unknown => _strings.Get("common.status.unknown"),
        _ => _strings.Get("common.status.skipped"),
    };

    /// <summary>상태 문구 앞의 아이콘. 없으면 null.</summary>
    public StatusLineKind? Kind => State switch
    {
        SimUploadState.Done => StatusLineKind.Done,
        SimUploadState.Error => StatusLineKind.Failed,
        SimUploadState.Unknown => StatusLineKind.Warning,
        _ => null,
    };

    /// <summary>0이나 1. 도구가 전체 파일 수를 알리지 않아 끝난 SIM만 채우고, 실패는 막대 전체를 칠한다.</summary>
    public double Value => State is SimUploadState.Done or SimUploadState.Error or SimUploadState.Unknown ? 1 : 0;

    public bool ShowError => State is SimUploadState.Error or SimUploadState.Unknown;

    /// <summary>엔진의 <c>sims[].status</c>와 같은 이름.</summary>
    public string Status => State switch
    {
        SimUploadState.Done => "done",
        SimUploadState.Error => "failed",
        SimUploadState.Skipped => "skipped",
        SimUploadState.Waiting => "waiting",
        _ => "unknown",
    };

    public static SimUploadState StateOf(string? status) => status switch
    {
        "done" => SimUploadState.Done,
        "failed" => SimUploadState.Error,
        "waiting" => SimUploadState.Waiting,
        "skipped" => SimUploadState.Skipped,
        _ => SimUploadState.Unknown,
    };

    public void Set(SimUploadState state) => Set(state, Carrier);

    /// <summary>실행이 끝난 뒤 엔진의 <c>sims</c>로 맞춘다.</summary>
    public void Set(SimUploadState state, string? carrier)
    {
        (State, Carrier) = (state, carrier);
        Refresh();
    }

    /// <summary>값이 서로 이어져 있어 한 번에 다시 읽게 한다. 언어를 바꿨을 때도 부른다.</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>USB 재연결 순서의 한 줄(<c>V03-04-022</c>).</summary>
/// <param name="AccessibleName">번호 원은 읽지 않으므로 번호와 마쳤는지를 이어 쓴 이름.</param>
public sealed record ReconnectStep(int Number, string Text, string AccessibleName, bool IsDone, bool IsLast)
{
    public bool IsPending => !IsDone;
}

/// <summary>결과 확인의 한 줄(<c>V03-04-025</c>).</summary>
/// <param name="Kind">상태 앞의 아이콘. 없으면 흐린 글자로만 보인다.</param>
public sealed record EfsResultRow(string Name, string Value, StatusLineKind? Kind)
{
    /// <summary>하지 않은 항목.</summary>
    public bool IsMuted => Kind is null;
}

/// <summary>정상 패치 확인의 항목 하나(<c>V03-04-027</c>). 사용자가 직접 확인한 표시일 뿐 결과에 쓰지 않는다.</summary>
public sealed partial class EfsCheckItem : ObservableObject
{
    /// <summary>전화 앱에 입력하는 코드. 번역하지 않는다.</summary>
    private const string DialCode = "*#*#4636#*#*";

    private readonly HashSet<string> _checked;
    private readonly string _id;

    /// <param name="checkedIds">체크한 항목의 이름을 담아 두는 곳.</param>
    /// <param name="position">1부터 세는 순서.</param>
    public EfsCheckItem(Strings strings, HashSet<string> checkedIds, string id, int position, int count)
    {
        (_checked, _id, Position, Count) = (checkedIds, id, position, count);
        var parts = strings.Get("efs.check.item." + id.ToLowerInvariant()).Split("{code}");
        Lead = parts[0];
        (Code, Rest) = parts.Length > 1 ? (DialCode, parts[1]) : (string.Empty, string.Empty);
        IsChecked = checkedIds.Contains(id);
    }

    public string Lead { get; }

    public string Code { get; }

    public string Rest { get; }

    public string Text => Lead + Code + Rest;

    /// <summary>화면 읽기 프로그램이 읽는 순서.</summary>
    public int Position { get; }

    public int Count { get; }

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    partial void OnIsCheckedChanged(bool value)
    {
        if (value)
        {
            _checked.Add(_id);
        }
        else
        {
            _checked.Remove(_id);
        }
    }
}
