using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Settings;
using Windows.Graphics;
using Windows.System;

namespace SonyVoLTE.App;

/// <summary>고정 크기 창. 제목 표시줄, 창 크기와 위치, 배경을 맡고 페이지는 <c>RootFrame</c>에 연다.</summary>
public sealed partial class MainWindow : Window
{
    /// <summary>닫기 전에 설정 저장을 기다리는 시간. 보통 0.2초 안에 끝난다.</summary>
    private static readonly TimeSpan SaveLimit = TimeSpan.FromSeconds(3);

    private readonly nint _hwnd;
    private readonly OverlappedPresenter _presenter;
    private readonly App _app;
    private readonly DialogService _dialogs;

    // 창이 살아 있는 동안 네이티브 쪽이 부르므로 참조를 유지한다.
    private readonly NativeMethods.SubclassProc _subclassProc;

    private bool _isMoving;
    private bool _isRefitQueued;
    private nint _smallIcon;
    private nint _taskbarIcon;

    private bool _isWriting;
    private bool _isAskingToClose;
    private bool _isClosing;

    public MainWindow(App app)
    {
        _app = app;
        _dialogs = app.Dialogs;
        Strings = app.Strings;
        InitializeComponent();

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _presenter = (OverlappedPresenter)AppWindow.Presenter;
        _presenter.IsResizable = false;
        _presenter.IsMaximizable = false;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragArea);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;

        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
        else
        {
            RootGrid.Style = (Style)Application.Current.Resources["SolidWindowBackgroundStyle"];
        }

        _dialogs.Attach(RootGrid, TitleSmoke);
        _app.Navigator.Attach(RootFrame);
        (_app.Desktop as Desktop)?.Attach(this);
        RootFrame.FontFamily = AppFont.Family;
        Strings.PropertyChanged += (_, _) => ApplyLanguage();
        ApplyLanguage();

        ApplyIcons();
        Apply(CenteredRect());
        Activated += OnFirstActivated;
        _subclassProc = OnWindowMessage;
        NativeMethods.SetWindowSubclass(_hwnd, _subclassProc, 1, 0);
        AppWindow.Closing += OnClosing;
        _app.Engine.WritingChanged += ProtectWriting;

#if DEBUG
        if (App.IsDevelopment)
        {
            OpenDevelopmentPage();
            return;
        }
#endif
        if (_app.Update.Restart is not null && AppStart.IsAgreed(_app.Settings))
        {
            // 업데이트를 시작한 화면에서 결과를 보인다.
            _app.Navigator.Open(AppPage.Settings, new SettingsTarget(SettingsCategory.About));
            return;
        }

        _app.Navigator.Open(AppPage.Home);
    }

    public Strings Strings { get; }

    /// <summary>앱을 다시 실행했을 때 기존 창을 복원해 앞으로 가져온다. 열린 대화상자와 작업은 그대로 둔다.</summary>
    public void BringToFront()
    {
        if (_presenter.State == OverlappedPresenterState.Minimized)
        {
            _presenter.Restore();
        }

        NativeMethods.SetForegroundWindow(_hwnd);
    }

#if DEBUG
    private void OpenDevelopmentPage()
    {
        RootGrid.RequestedTheme = Dev.DevOptions.Theme;
        if (Dev.DevOptions.Language is { } language)
        {
            Strings.SetLanguage(language);
        }

        if (Dev.DevOptions.Page is { } page)
        {
            _app.Navigator.Open(page, Dev.DevOptions.Parameter);
        }
        else if (Dev.DevOptions.Scene is { } scene)
        {
            RootFrame.Navigate(typeof(Dev.ScenePage), scene);
        }
        else
        {
            RootFrame.Navigate(typeof(Dev.DevPage));
        }
    }
#endif

    /// <summary>표시한 뒤 잰 테두리가 추정과 다르면 시작 위치를 다시 맞춘다.</summary>
    private void OnFirstActivated(object sender, WindowActivatedEventArgs args)
    {
        Activated -= OnFirstActivated;
        DispatcherQueue.TryEnqueue(() =>
        {
            var rect = CenteredRect();
            var (position, size) = (AppWindow.Position, AppWindow.Size);
            if (rect != new PixelRect(position.X, position.Y, size.Width, size.Height))
            {
                Apply(rect);
            }
        });
    }

    /// <summary>같은 한자라도 언어에 맞는 글꼴로 보이게 한다.</summary>
    private void ApplyLanguage()
    {
        RootGrid.Language = Strings.Locale;
        _dialogs.UpdateLanguage(Strings.Locale);
        if (_isWriting)
        {
            NativeMethods.ShutdownBlockReasonCreate(_hwnd, Strings.Get("common.dialog.closeblocked.shutdown"));
        }
    }

    /// <summary>기록 중에는 창을 닫지 않고, 조회 중이면 묻고 멈춘 뒤 닫는다(V08-01 '대화상자와 계기').</summary>
    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isClosing)
        {
            return;
        }

        args.Cancel = true;
        await CloseAsync();
    }

    /// <returns>닫지 못했으면 false.</returns>
    public async Task<bool> CloseAsync()
    {
        // 다른 확인을 기다리는 동안에도 기록 중이면 왜 닫히지 않는지 알린다.
        if (await ShowBlockedIfWritingAsync() || _isAskingToClose)
        {
            return false;
        }

        _isAskingToClose = true;
        var task = (RootFrame.Content as ITaskPage)?.PageTask;
        try
        {
            if (task is not null)
            {
                if (!await _dialogs.ConfirmLeaveAsync(task, LeaveTarget.CloseApp))
                {
                    return false;
                }

                task.SetClosing(true);
                await task.CancelRunningAsync();
                if (await ShowBlockedIfWritingAsync())
                {
                    return false;
                }

                await task.CloseHistoryAsync();
            }

            await Task.WhenAny(_app.Settings.Saving, Task.Delay(SaveLimit));

            // 기다리는 동안 새 작업을 시작했을 수 있다. 엔진은 앱보다 오래 남으므로 조회도 끝내고 닫는다.
            if (task is { RunningKind: EngineTaskKind.Read })
            {
                await task.CancelRunningAsync();
            }

            if (await ShowBlockedIfWritingAsync())
            {
                return false;
            }

            // 남은 표시용 조회가 ADB 서버를 다시 띄우지 않게 엔진부터 멈춘다(gui-planning '앱을 닫을 때의 ADB 서버').
            if (!await _app.Engine.StopAsync())
            {
                await ShowBlockedIfWritingAsync();
                return false;
            }

            if (_app.AdbServer is { } server)
            {
                await server.StopAsync();
            }

            // 그사이 바꾼 설정도 저장한다.
            await Task.WhenAny(_app.Settings.Saving, Task.Delay(SaveLimit));
            _isClosing = true;
            Close();
            return true;
        }
        finally
        {
            _isAskingToClose = false;
            if (!_isClosing)
            {
                task?.SetClosing(false);
            }
        }
    }

    /// <returns>기록 중이어서 창을 닫을 수 없으면 true.</returns>
    private async Task<bool> ShowBlockedIfWritingAsync()
    {
        if (RootFrame.Content is not ITaskPage { PageTask: var task }
            || (task.RunningKind != EngineTaskKind.Write && _app.Engine.Writing is null))
        {
            return false;
        }

        await _dialogs.ShowCloseBlockedAsync(task);
        return true;
    }

    /// <summary>기록하는 동안 PC가 절전으로 들어가거나 말없이 종료되지 않게 한다(STYLE_GUIDE '작업 보호').</summary>
    private void ProtectWriting()
    {
        var isWriting = _app.Engine.Writing is not null;
        if (isWriting == _isWriting)
        {
            return;
        }

        _isWriting = isWriting;
        if (isWriting)
        {
            NativeMethods.SetThreadExecutionState(NativeMethods.EsContinuous | NativeMethods.EsSystemRequired);
            NativeMethods.ShutdownBlockReasonCreate(_hwnd, Strings.Get("common.dialog.closeblocked.shutdown"));
        }
        else
        {
            NativeMethods.SetThreadExecutionState(NativeMethods.EsContinuous);
            NativeMethods.ShutdownBlockReasonDestroy(_hwnd);
        }
    }

    /// <summary>누르고 있는 키의 반복 입력이 화면이 바뀐 뒤 새로 포커스를 받은 버튼까지 누르지 않게 한다.</summary>
    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.KeyStatus.WasKeyDown
            && (e.Key == VirtualKey.Enter
                || (e.Key == VirtualKey.Space && e.OriginalSource is not (TextBox or PasswordBox))))
        {
            e.Handled = true;
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => _presenter.Minimize();

    // Window.Close()는 AppWindow.Closing을 거치지 않으므로 시스템 닫기 버튼과 같은 명령을 보낸다.
    private void OnCloseClick(object sender, RoutedEventArgs e) =>
        NativeMethods.PostMessage(_hwnd, NativeMethods.WmSysCommand, NativeMethods.ScClose, 0);

    /// <summary>
    /// 창 목록의 작은 아이콘(논리 16)과 작업 표시줄 아이콘(논리 24)을 배율에 맞는 크기로 넣는다.
    /// <c>AppWindow.SetIcon</c>은 두 자리에 모두 32px 그림을 넣어 작은 크기용 그림을 쓰지 못한다.
    /// </summary>
    private void ApplyIcons()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        _smallIcon = Replace(NativeMethods.IconSmall, 16, _smallIcon);
        _taskbarIcon = Replace(NativeMethods.IconBig, 24, _taskbarIcon);

        nint Replace(nuint kind, int size, nint old)
        {
            var pixels = (int)Math.Round(size * Scale());
            var icon = NativeMethods.LoadIconFile(path, pixels);
            if (icon == 0)
            {
                return old;
            }

            NativeMethods.SendMessage(_hwnd, NativeMethods.WmSetIcon, kind, icon);
            if (old != 0)
            {
                NativeMethods.DestroyIcon(old);
            }

            return icon;
        }
    }

    private double Scale() => NativeMethods.GetDpiForWindow(_hwnd) / 96.0;

    private PixelRect WorkArea()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        return new PixelRect(area.X, area.Y, area.Width, area.Height);
    }

    /// <summary>지금 배율에서 Windows가 더한 테두리를 잰다.</summary>
    private WindowFrame Frame()
    {
        var (position, size, client) = (AppWindow.Position, AppWindow.Size, AppWindow.ClientSize);
        if (!AppWindow.IsVisible || NativeMethods.GetVisibleBounds(_hwnd) is not { } visible)
        {
            // 표시하기 전에는 Windows가 보이지 않는 테두리까지 보이는 범위로 알려 준다.
            return WindowFrame.Estimate(size.Width - client.Width, size.Height - client.Height);
        }

        return new WindowFrame(
            visible.Left - position.X,
            visible.Top - position.Y,
            position.X + size.Width - visible.Right,
            position.Y + size.Height - visible.Bottom,
            visible.Right - visible.Left - client.Width,
            visible.Bottom - visible.Top - client.Height);
    }

    private PixelRect CenteredRect() => WindowLayout.Center(WorkArea(), Scale(), Frame());

    private void Apply(PixelRect rect) =>
        AppWindow.MoveAndResize(new RectInt32(rect.X, rect.Y, rect.Width, rect.Height));

    /// <summary>배율, 모니터나 작업 영역이 바뀐 뒤 창 크기를 다시 맞춘다.</summary>
    private void Refit()
    {
        _isRefitQueued = false;
        if (_presenter.State == OverlappedPresenterState.Minimized)
        {
            return;
        }

        var position = AppWindow.Position;
        var rect = WindowLayout.KeepInside(WorkArea(), Scale(), Frame(), position.X, position.Y);
        if (_isMoving)
        {
            // 끌고 있는 창의 위치는 사용자가 정한다.
            AppWindow.Resize(new SizeInt32(rect.Width, rect.Height));
        }
        else
        {
            Apply(rect);
        }
    }

    private void QueueRefit()
    {
        // 메시지를 처리하는 중에는 새 배율과 작업 영역이 아직 반영되지 않았을 수 있다.
        if (!_isRefitQueued)
        {
            _isRefitQueued = DispatcherQueue.TryEnqueue(Refit);
        }
    }

    private nint OnWindowMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        switch (message)
        {
            case NativeMethods.WmEnterSizeMove:
                _isMoving = true;
                break;
            case NativeMethods.WmExitSizeMove:
                _isMoving = false;
                break;
            case NativeMethods.WmQueryEndSession when _isWriting:
                return 0;
            case NativeMethods.WmDpiChanged:
                ApplyIcons();
                QueueRefit();
                break;
            case NativeMethods.WmDisplayChange:
            case NativeMethods.WmSettingChange when wParam == NativeMethods.SpiSetWorkArea:
                QueueRefit();
                break;
        }

        return NativeMethods.DefSubclassProc(hwnd, message, wParam, lParam);
    }
}
