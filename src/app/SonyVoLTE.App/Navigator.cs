using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using SonyVoLTE.Core;

namespace SonyVoLTE.App;

/// <summary><c>RootFrame</c>에 페이지를 연다. 뒤로 가기는 쓰지 않는다.</summary>
public sealed class Navigator : INavigator
{
    private Frame? _frame;
    private AppPage? _current;

    public void Attach(Frame frame) => _frame = frame;

    public void Open(AppPage page, object? parameter = null)
    {
        var frame = _frame ?? throw new InvalidOperationException("페이지를 열 창이 없습니다.");
        var from = _current;
        _current = page;
        var type = page switch
        {
            AppPage.Home => typeof(HomePage),
            AppPage.Dependencies => typeof(DependenciesPage),
            AppPage.Advanced => typeof(AdvancedPage),
            AppPage.Wizard => typeof(WizardPage),
            AppPage.History => typeof(HistoryPage),
            AppPage.Settings => typeof(SettingsPage),
            AppPage.Tools => typeof(ToolsPage),
            _ => throw new ArgumentOutOfRangeException(nameof(page)),
        };

        // 메인은 돌아왔을 때 그 페이지를 연 카드나 버튼에 포커스를 둔다.
        parameter = page == AppPage.Home ? from : parameter;
        frame.Navigate(type, parameter, new SuppressNavigationTransitionInfo());
        frame.BackStack.Clear();
    }
}
