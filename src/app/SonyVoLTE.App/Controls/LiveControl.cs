using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>
/// 상태 카드와 상태 줄의 바탕. 화면 읽기 프로그램에는 문구 하나로 보이고 Tab으로는 멈추지 않지만, 코드가 포커스를 줄 수 있다.
/// </summary>
public abstract partial class LiveControl : UserControl
{
    private bool _isAnnounceQueued;

    protected LiveControl()
    {
        IsTabStop = false;
        UseSystemFocusVisuals = true;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        LostFocus += (_, _) =>
        {
            if (FocusState == FocusState.Unfocused)
            {
                IsTabStop = false;
            }
        };
    }

    /// <summary>문구가 바뀌면 낭독한다. 진행 횟수처럼 자주 바뀌는 값만 달라질 때는 끈다.</summary>
    public bool AnnouncesChanges { get; set; } = true;

    /// <summary>포커스를 준다. 받는 동안에만 Tab 정지로 둔다.</summary>
    public bool FocusByCode()
    {
        IsTabStop = true;
        return Focus(FocusState.Programmatic);
    }

    /// <summary>문구가 바뀌었음을 한 번 읽게 한다. 함께 바뀌는 속성이 모두 반영된 뒤에 알린다.</summary>
    protected void Announce()
    {
        // 처음 나타날 때는 포커스가 읽게 하므로 알리지 않는다.
        if (!IsLoaded || !AnnouncesChanges || _isAnnounceQueued)
        {
            return;
        }

        _isAnnounceQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _isAnnounceQueued = false;
            LiveRegion.Announce(this);
        });
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed partial class Peer(LiveControl owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        // 자리만 남기고 비운 줄은 읽지 않게 페이지가 Raw로 둔다.
        private bool IsRead => AutomationProperties.GetAccessibilityView(Owner) != AccessibilityView.Raw;

        protected override bool IsControlElementCore() => IsRead;

        protected override bool IsContentElementCore() => IsRead;
    }
}

internal static class LiveRegion
{
    /// <summary><c>LiveSetting</c>만으로는 읽지 않으므로 이벤트를 직접 올린다.</summary>
    public static void Announce(UIElement element) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
}
