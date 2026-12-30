using System.ComponentModel;
using System.Windows.Input;

namespace SonyVoLTE.Core.Controls;

/// <summary>하단 버튼 하나. 비활성은 <see cref="Command"/>의 CanExecute로만 나타낸다.</summary>
/// <param name="IsAccent">주 동작이면 true. 강조 색이고 <c>Enter</c>에 연결된다. 멈추는 버튼은 false다.</param>
/// <param name="IsBusy">버튼 안에 작은 진행 표시를 둔다.</param>
public sealed record BottomBarButton(string Text, ICommand Command, bool IsAccent = false, bool IsBusy = false);

public enum BottomBarProgressState
{
    Normal,
    Error,
    Paused,
}

/// <param name="Value">0~1.</param>
public sealed record BottomBarProgress(double Value, BottomBarProgressState State = BottomBarProgressState.Normal);

/// <summary>하단 버튼 줄에 보일 내용. 페이지의 뷰 모델이 구현한다(STYLE_GUIDE '하단 버튼 줄 연결').</summary>
public interface IBottomBarSource : INotifyPropertyChanged
{
    /// <summary>
    /// 엔진 이벤트로 화면이 스스로 바뀌었다. 하단 버튼 줄은 잠깐 입력을 받지 않아, 바뀌기 전 버튼을 누르려던
    /// 클릭과 <c>Enter</c>가 새 버튼을 누르지 않게 한다. 바뀐 값을 알리기 전에 올린다.
    /// </summary>
    event EventHandler? AutoSwitching;

    bool ShowMain { get; }

    /// <summary>보조 2.</summary>
    BottomBarButton? Tertiary { get; }

    /// <summary>보조 1.</summary>
    BottomBarButton? Secondary { get; }

    BottomBarButton? Primary { get; }

    /// <summary>동의 체크박스의 문구. 없으면 null.</summary>
    string? ConsentText { get; }

    bool IsConsentChecked { get; set; }

    /// <summary>자리가 모자랄 때 체크박스를 버튼 위로 올리지 않고 페이지가 본문 끝에 보인다.</summary>
    bool MovesConsentToBody { get; }

    string? StatusText { get; }

    /// <summary>상태 문구 앞에 아이콘을 둘 때의 종류. 로그 진행 틀만 쓴다.</summary>
    StatusLineKind? StatusKind { get; }

    /// <summary>글리프나 링크가 필요한 페이지의 내용. 있으면 <see cref="StatusText"/> 대신 보인다.</summary>
    object? StatusContent { get; }

    BottomBarProgress? Progress { get; }
}

/// <summary>마법사 단계 페이지의 뷰 모델.</summary>
public interface IWizardStep : IBottomBarSource, IPageTask
{
    /// <summary><c>V03-03-004</c> 같은 전체 화면 ID.</summary>
    string ScreenId { get; }
}
