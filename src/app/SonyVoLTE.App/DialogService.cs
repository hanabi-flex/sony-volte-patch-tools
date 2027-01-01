using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SonyVoLTE.App.Dialogs;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App;

/// <summary>
/// <see cref="ContentDialog"/>를 한 번에 하나만 띄운다(V08-01). UI 스레드에서만 부른다.
/// </summary>
public sealed class DialogService(EngineClient engine, Strings strings) : IDialogs
{
    private const double DialogWidth = 480;
    private const double WideDialogWidth = 548;
    private const double MinDialogWidth = 320;
    private const double DialogMargin = 24;

    private FrameworkElement? _root;
    private FrameworkElement? _titleSmoke;
    private ContentDialog? _current;
    private Task _closed = Task.CompletedTask;

    public bool IsOpen => _current is not null;

    /// <summary>지금 열린 대화상자가 닫히면 끝난다.</summary>
    public Task Closed => _closed;

    /// <summary>대화상자를 띄울 창을 정한다.</summary>
    /// <param name="root">창의 최상위 요소.</param>
    /// <param name="titleSmoke">대화상자가 열린 동안 제목 표시줄을 어둡게 하는 막. 입력은 받지 않는다.</param>
    public void Attach(FrameworkElement root, FrameworkElement titleSmoke) => (_root, _titleSmoke) = (root, titleSmoke);

    /// <summary>진행 중인 조회를 멈추고 이동해도 되는지 묻는다. 실행 중인 작업이 없으면 묻지 않는다.</summary>
    /// <param name="stepKey"><see cref="LeaveTarget.Step"/>일 때 갈 단계의 문자열 키.</param>
    public async Task<bool> ConfirmLeaveAsync(IPageTask page, LeaveTarget target, string? stepKey = null)
    {
        // 이미 묻고 있으면 먼저 물은 쪽이 미뤄 둔 기록을 여기서 풀지 않게 한다.
        if (page.RunningKind == EngineTaskKind.Read && _current is LeaveConfirmDialog)
        {
            return false;
        }

        // 묻는 동안 기록을 시작하면 이동할 수 없다. 조회가 끝나면 그대로 두고 답을 기다린다.
        return await page.AskToLeaveAsync(async () => await ShowWhileAsync(
            new LeaveConfirmDialog(target, stepKey), page, () => page.RunningKind != EngineTaskKind.Write) == ContentDialogResult.Primary);
    }

    /// <summary>기록 중인 작업을 멈출지 묻는다. 답하기 전에 작업이 끝나거나 멈출 수 없는 단계가 되면 닫고 false를 돌려준다.</summary>
    public async Task<bool> ConfirmStopAsync(IPageTask page)
    {
        var dialog = new StopConfirmDialog(page.StopKind ?? StopKind.Task);
        var result = await ShowWhileAsync(dialog, page, CanStop);
        return result == ContentDialogResult.Primary && CanStop();

        // 멈추는 버튼을 쓸 수 없는 마무리에 들어가면 닫는다(진단 포트 설정 되돌리기).
        bool CanStop() => page.RunningKind != EngineTaskKind.None && page.StopKind is not null;
    }

    public Task ShowCloseBlockedAsync(IPageTask page) => ShowAsync(new CloseBlockedDialog(page, engine));

    /// <summary>작업할 기기를 고른다. 취소하면 null이다.</summary>
    /// <param name="devices">먼저 보일 목록. 열려 있는 동안 스스로 다시 조회한다.</param>
    public async Task<string?> SelectDeviceAsync(DeviceModes allowed, IReadOnlyList<DeviceInfo> devices)
    {
        var dialog = new DeviceSelectDialog(new DeviceSelectDialogViewModel(engine, strings, allowed, devices));
        await ShowAsync(dialog);
        return dialog.Serial;
    }

    /// <summary>빠진 프로그램을 알린다. 필수 프로그램 설치로 가려면 true.</summary>
    /// <param name="stepKey">시작하려던 단계의 문자열 키.</param>
    public async Task<bool> ShowMissingDependenciesAsync(string stepKey, IReadOnlyList<DependencyItem> items) =>
        await ShowAsync(new MissingDependenciesDialog(stepKey, items)) == ContentDialogResult.Primary;

    /// <summary>순정이 아니어서 락할 수 없다고 알린다. 언루팅으로 이동하려면 true.</summary>
    public async Task<bool> ShowLockBlockedAsync(BootCheck check, bool offersUnroot) =>
        await ShowAsync(new LockBlockedDialog(check, offersUnroot)) == ContentDialogResult.Primary;

    /// <summary>순정인지 확인하지 못한 기기를 락해도 되는지 묻는다.</summary>
    public async Task<bool> ConfirmLockUnverifiedAsync(BootCheck check, bool isOtherMode = false) =>
        await ShowAsync(new LockUnverifiedDialog(check, isOtherMode)) == ContentDialogResult.Primary;

    public async Task<bool> ConfirmMagiskInstallAsync(string name) =>
        await ShowAsync(new MagiskInstallDialog(name)) == ContentDialogResult.Primary;

    public async Task<string?> SelectPatchedFileAsync(IReadOnlyList<PatchedFile> files, bool hasExcluded, bool isTimeReliable)
    {
        var dialog = new PatchedFileDialog(files, hasExcluded, isTimeReliable);
        await ShowAsync(dialog);
        return dialog.SelectedName;
    }

    public async Task<ModemChoice> ShowSoftbankModemAsync() => await ShowAsync(new SoftbankModemDialog()) switch
    {
        ContentDialogResult.Primary => ModemChoice.Ready,
        ContentDialogResult.Secondary => ModemChoice.OpenTools,
        _ => ModemChoice.Cancel,
    };

    public async Task<EfsWarningChoice> ShowEfsWarningAsync(EfsWarning warning) =>
        await ShowAsync(new EfsDisconnectWarningDialog(warning)) switch
        {
            ContentDialogResult.Primary => EfsWarningChoice.GoToEfs,
            ContentDialogResult.Secondary => EfsWarningChoice.Continue,
            _ => EfsWarningChoice.Stay,
        };

    /// <summary>고른 파티션 말고도 순정이 아닌 파티션이 있는 기기의 언루팅을 계속할지 묻는다.</summary>
    public async Task<bool> ConfirmUnrootOthersAsync(string partition, IReadOnlyList<string> others) =>
        await ShowAsync(new UnrootOthersDialog(partition, others)) == ContentDialogResult.Primary;

    public async Task<bool> ConfirmRunAsync(ConfirmRequest request) =>
        await ShowAsync(new ConfirmRunDialog(request)) == ContentDialogResult.Primary;

    public async Task<bool> ConfirmRemoveDependenciesAsync(IReadOnlyList<string> nameKeys, bool hasUnrecorded) =>
        await ShowAsync(new RemoveDependenciesDialog(nameKeys, hasUnrecorded)) == ContentDialogResult.Primary;

    public async Task<bool> ConfirmClearCacheAsync(int commitCount, long size) =>
        await ShowAsync(new ClearCacheDialog(commitCount, size)) == ContentDialogResult.Primary;

    public async Task<bool> ConfirmRebootAsync() => await ShowAsync(new RebootDialog()) == ContentDialogResult.Primary;

    public async Task<bool> ShowPathWarningAsync(string path)
    {
        var dialog = new PathWarningDialog(path);
        await ShowAsync(dialog);
        return dialog.IsDismissed;
    }

    public async Task<UpdateAnswer> ShowUpdateAsync(AppUpdate update)
    {
        var dialog = new UpdateDialog(update);
        return new UpdateAnswer(await ShowAsync(dialog) == ContentDialogResult.Primary, dialog.IsDismissed);
    }

    public Task ShowUnwritableFolderAsync(string path) => ShowAsync(new UnwritableFolderDialog(path));

    /// <summary>실험 태그를 고른다. 취소하면 null이다.</summary>
    public async Task<PatchTag?> SelectLabTagAsync(string? currentTag)
    {
        var viewModel = new LabTagDialogViewModel(engine, currentTag);
        return await ShowAsync(new LabTagDialog(viewModel)) == ContentDialogResult.Primary ? viewModel.SelectedTag : null;
    }

    /// <summary>
    /// 열린 대화상자가 있으면 취소로 닫은 뒤 띄운다. 같은 종류가 이미 열려 있으면 띄우지 않고 None을 돌려준다.
    /// </summary>
    public async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        while (_current is not null)
        {
            if (_current.GetType() == dialog.GetType())
            {
                return ContentDialogResult.None;
            }

            await CloseCurrentAsync();
        }

        var root = _root ?? throw new InvalidOperationException("대화상자를 띄울 창이 없습니다.");
        var closed = new TaskCompletionSource();
        _current = dialog;
        _closed = closed.Task;
        try
        {
            dialog.XamlRoot = root.XamlRoot;
            dialog.Language = root.Language;
            dialog.FontFamily = AppFont.Family;
            dialog.RequestedTheme = root.RequestedTheme;

            // XAML로 만든 파생 클래스에는 기본 스타일이 붙지 않으므로 직접 지정한다.
            dialog.Style ??= (Style)Application.Current.Resources["DefaultContentDialogStyle"];

            var width = Math.Clamp(root.XamlRoot.Size.Width - (DialogMargin * 2), MinDialogWidth, dialog is PatchedFileDialog ? WideDialogWidth : DialogWidth);
            dialog.Resources["ContentDialogMinWidth"] = width;
            dialog.Resources["ContentDialogMaxWidth"] = width;
            // 막은 대화상자를 여는 동안 만들어진다.
            dialog.Opened += (_, _) => KeepTitleBarUsable(root.XamlRoot);
            return await dialog.ShowAsync();
        }
        finally
        {
            _titleSmoke!.Visibility = Visibility.Collapsed;
            _current = null;
            closed.SetResult();
        }
    }

    /// <summary>
    /// 창 전체를 덮는 어두운 막이 직접 그린 최소화와 닫기 버튼까지 막지 않게 제목 표시줄 아래에서 시작한다.
    /// </summary>
    private void KeepTitleBarUsable(XamlRoot root)
    {
        var smoke = VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            .Select(popup => popup.Child)
            .OfType<FrameworkElement>()
            .FirstOrDefault(child => child.Name == "SmokeLayerBackground");
        if (smoke is not null && _titleSmoke is not null)
        {
            _titleSmoke.Visibility = Visibility.Visible;
            _titleSmoke.UpdateLayout();
            smoke.Margin = new Thickness(0, _titleSmoke.ActualHeight, 0, 0);
        }
    }

    /// <summary>열린 대화상자를 닫고 닫힐 때까지 기다린다. 결과는 None이라 취소와 같다.</summary>
    public async Task CloseCurrentAsync()
    {
        _current?.Hide();
        await _closed;
    }

    /// <summary>페이지의 작업이 조건을 벗어나면 대화상자를 취소로 닫는다.</summary>
    private async Task<ContentDialogResult> ShowWhileAsync(ContentDialog dialog, IPageTask page, Func<bool> isValid)
    {
        page.PropertyChanged += OnPageChanged;
        dialog.Opened += OnOpened;
        try
        {
            return await ShowAsync(dialog);
        }
        finally
        {
            page.PropertyChanged -= OnPageChanged;
            dialog.Opened -= OnOpened;
        }

        void OnPageChanged(object? sender, PropertyChangedEventArgs e) => CloseIfInvalid();

        // 열리는 중에는 닫을 수 없으므로 열린 뒤 다시 확인한다.
        void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => CloseIfInvalid();

        void CloseIfInvalid()
        {
            if (!isValid())
            {
                dialog.Hide();
            }
        }
    }

    /// <summary>언어가 바뀌면 열린 대화상자의 글꼴 대체도 새 언어를 따르게 한다.</summary>
    public void UpdateLanguage(string locale)
    {
        if (_current is not null)
        {
            _current.Language = locale;
        }
    }
}
