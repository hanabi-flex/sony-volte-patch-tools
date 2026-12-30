using System.ComponentModel;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Controls;

/// <summary>화면의 멈추는 버튼이 멈추는 작업. 확인 문구를 정한다.</summary>
public enum StopKind
{
    Task,
    Install,
    Remove,
}

/// <summary>이동 확인을 거쳐 갈 곳.</summary>
public enum LeaveTarget
{
    Home,
    Previous,
    Step,
    Page,
    CloseApp,
}

/// <summary>페이지가 실행하는 작업. 이동 확인과 창 닫기가 읽는다(STYLE_GUIDE '페이지 작업').</summary>
public interface IPageTask : INotifyPropertyChanged
{
    /// <summary>화면이 스스로 시작한 표시용 조회 중에는 <see cref="EngineTaskKind.None"/>이다.</summary>
    EngineTaskKind RunningKind { get; }

    /// <summary>중지를 요청했고 아직 끝나지 않았다.</summary>
    bool IsStopping { get; }

    /// <summary>지금 화면에 멈추는 버튼이 없으면 null.</summary>
    StopKind? StopKind { get; }

    /// <summary>실행 중인 작업과 표시용 조회를 취소하고 끝날 때까지 기다린다.</summary>
    Task CancelRunningAsync();

    /// <summary>이동을 묻는 동안 되돌릴 수 없는 기록(언락과 락)을 시작하지 못하게 한다. 이동하지 않으면 false로 되돌린다.</summary>
    void HoldWrite(bool isHeld)
    {
    }

    /// <summary>창을 닫는 동안 새 작업을 시작하지 못하게 한다. 닫지 못했으면 false로 되돌린다.</summary>
    void SetClosing(bool isClosing)
    {
    }

    /// <summary>창을 닫기 전에 열어 둔 작업 기록을 닫는다.</summary>
    Task CloseHistoryAsync() => Task.CompletedTask;
}

public static class PageTaskExtensions
{
    /// <summary>조회 중일 때만 이동해도 되는지 묻는다. 이동하기로 하면 부른 쪽이 작업을 취소한다.</summary>
    /// <param name="ask">대화상자를 띄운다. 이동하려면 true.</param>
    public static async Task<bool> AskToLeaveAsync(this IPageTask page, Func<Task<bool>> ask)
    {
        if (page.RunningKind != EngineTaskKind.Read)
        {
            return page.RunningKind == EngineTaskKind.None;
        }

        var isLeaving = false;
        page.HoldWrite(true);
        try
        {
            isLeaving = await ask() && page.RunningKind != EngineTaskKind.Write;
            return isLeaving;
        }
        finally
        {
            // 이동할 때 풀면 취소가 닿기 전에 기록을 시작할 수 있다.
            if (!isLeaving)
            {
                page.HoldWrite(false);
            }
        }
    }
}
