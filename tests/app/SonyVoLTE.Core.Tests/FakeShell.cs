using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

/// <summary>대화상자, 이동과 Windows에 맡기는 일을 흉내 낸다. 시험이 정하지 않은 것을 부르면 실패한다.</summary>
internal abstract class FakeShell : IDialogs, INavigator, IDesktop
{
    public event EventHandler? Returned;

    public virtual void Open(AppPage page, object? parameter = null) => throw new NotSupportedException();

    public virtual Task<bool> ConfirmLeaveAsync(IPageTask page, LeaveTarget target, string? stepKey = null) =>
        throw new NotSupportedException();

    public virtual bool IsOpen => false;

    public virtual Task Closed => Task.CompletedTask;

    public virtual Task<UpdateAnswer> ShowUpdateAsync(AppUpdate update) => throw new NotSupportedException();

    public virtual Task<bool> ConfirmStopAsync(IPageTask page) => throw new NotSupportedException();

    public virtual Task<string?> SelectDeviceAsync(DeviceModes allowed, IReadOnlyList<DeviceInfo> devices) =>
        throw new NotSupportedException();

    public virtual Task<bool> ShowMissingDependenciesAsync(string stepKey, IReadOnlyList<DependencyItem> items) =>
        throw new NotSupportedException();

    public virtual Task<bool> ConfirmRemoveDependenciesAsync(IReadOnlyList<string> nameKeys, bool hasUnrecorded) => throw new NotSupportedException();

    public virtual Task<bool> ConfirmClearCacheAsync(int commitCount, long size) => throw new NotSupportedException();

    public virtual Task<bool> ConfirmRebootAsync() => throw new NotSupportedException();

    public virtual Task<bool> ShowPathWarningAsync(string path) => throw new NotSupportedException();

    public virtual Task<bool> ShowLockBlockedAsync(BootCheck check, bool offersUnroot) => throw new NotSupportedException();

    public virtual Task<bool> ConfirmLockUnverifiedAsync(BootCheck check, bool isOtherMode = false) =>
        throw new NotSupportedException();

    public virtual Task<bool> ConfirmUnrootOthersAsync(string partition, IReadOnlyList<string> others) =>
        throw new NotSupportedException();

    public virtual Task<bool> ConfirmMagiskInstallAsync(string name) => throw new NotSupportedException();

    public virtual Task<string?> SelectPatchedFileAsync(IReadOnlyList<Wizard.PatchedFile> files, bool hasExcluded, bool isTimeReliable) =>
        throw new NotSupportedException();

    public virtual Task<Wizard.EfsWarningChoice> ShowEfsWarningAsync(Wizard.EfsWarning warning) => throw new NotSupportedException();

    public virtual Task<Wizard.ModemChoice> ShowSoftbankModemAsync() => throw new NotSupportedException();

    public virtual Task<bool> ConfirmRunAsync(ConfirmRequest request) => throw new NotSupportedException();

    public virtual Task ShowUnwritableFolderAsync(string path) => throw new NotSupportedException();

    public virtual Task<string?> PickFileAsync(params IReadOnlyList<string> extensions) => throw new NotSupportedException();

    public virtual Task<IReadOnlyList<string>> PickFilesAsync(params IReadOnlyList<string> extensions) =>
        throw new NotSupportedException();

    public virtual Task<string?> PickFolderAsync() => throw new NotSupportedException();

    public virtual bool CanRead(string path) => throw new NotSupportedException();

    public virtual Task<string?> PickSaveFileAsync(string name, string extension, string typeName) =>
        throw new NotSupportedException();

    public virtual Task<bool> OpenFolderAsync(string path) => throw new NotSupportedException();

    public virtual Task<bool> ShowFileAsync(string path) => throw new NotSupportedException();

    public virtual bool Start(string path) => throw new NotSupportedException();

    public virtual bool OpenText(string path) => throw new NotSupportedException();

    public virtual bool CopyText(string text) => throw new NotSupportedException();

    public virtual Task<bool> CloseAppAsync() => throw new NotSupportedException();

    /// <summary>다른 프로그램을 쓰다가 앱 창으로 돌아왔다.</summary>
    public void Return() => Returned?.Invoke(this, EventArgs.Empty);
}
