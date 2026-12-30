using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App;

/// <summary>작업을 실행하는 페이지. 창을 닫거나 다른 페이지로 가기 전에 실행 중인 작업을 확인한다.</summary>
public interface ITaskPage
{
    IPageTask PageTask { get; }
}
