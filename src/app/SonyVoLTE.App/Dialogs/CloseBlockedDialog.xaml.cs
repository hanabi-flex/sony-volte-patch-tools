using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dialogs;

/// <summary>기록 중에는 창을 닫을 수 없음을 알린다(<c>V08-01-010</c>). 기록이 끝나도 스스로 닫히지 않는다.</summary>
public sealed partial class CloseBlockedDialog : ContentDialog
{
    private readonly IPageTask _page;
    private readonly EngineClient _engine;

    public CloseBlockedDialog(IPageTask page, EngineClient engine)
    {
        _page = page;
        _engine = engine;
        InitializeComponent();
        Opened += (_, _) =>
        {
            _page.PropertyChanged += OnChanged;
            _engine.WritingChanged += Show;
            Strings.PropertyChanged += OnChanged;
            Show();
        };
        Closed += (_, _) =>
        {
            _page.PropertyChanged -= OnChanged;
            _engine.WritingChanged -= Show;
            Strings.PropertyChanged -= OnChanged;
        };
        Show();
    }

    public Strings Strings { get; } = App.Current.Strings;

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Show();

    private void Show()
    {
        // 이미 중지를 요청했거나 화면에 멈추는 버튼이 없으면 버튼을 누르라고 하지 않는다.
        var stop = _page.IsStopping ? null : _page.StopKind;
        StopHint.Visibility = stop is null ? Visibility.Collapsed : Visibility.Visible;
        if (stop is not null)
        {
            StopHint.Text = Strings.Format(
                "common.dialog.closeblocked.stop",
                "button",
                Strings.Get(stop == StopKind.Task ? "common.button.stop" : "common.button.cancel"));
        }

        if (_engine.Writing is not { } writing)
        {
            // 기록이 끝났으면 마지막 내용을 그대로 둔다.
            return;
        }

        // PC의 캐시만 지우는 동안에는 기기가 부팅되지 않는다는 안내가 맞지 않는다.
        var isCacheClear = writing.Command.Name == "patches cache clear";
        RiskBar.Visibility = isCacheClear ? Visibility.Collapsed : Visibility.Visible;

        // 캐시 비우기는 작업 기록을 남기지 않아 명령에 작업 이름이 없다.
        var id = isCacheClear ? "patches.clear" : writing.Command.History?.Task;
        var task = id is null ? null : Strings.Get("common.task." + id);
        var step = writing.Step is { NameKey: { } key } started
            ? started.Args is { } args ? Strings.Format(key, args) : Strings.Get(key)
            : null;
        var text = string.Join(" · ", new[] { task, step }.Where(part => part is not null));
        CurrentTaskText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        text = Strings.Format("common.dialog.closeblocked.current", "task", text);
        if (CurrentTaskText.Text != text)
        {
            CurrentTaskText.Text = text;
            LiveRegion.Announce(CurrentTaskText);
        }
    }
}
