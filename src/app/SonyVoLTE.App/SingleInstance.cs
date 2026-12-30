using System.Security.AccessControl;
using System.Security.Principal;

namespace SonyVoLTE.App;

/// <summary>
/// Windows 사용자마다 앱을 하나만 실행한다. 앱 폴더가 다른 사본도 같은 기기를 다루므로 이름에 경로를 넣지 않는다.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle activate)
    {
        _mutex = mutex;
        _activate = activate;
    }

    /// <summary>처음 실행한 프로세스면 소유권을, 아니면 기존 창에 신호를 보내고 null을 돌려준다.</summary>
    public static SingleInstance? TryAcquire()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var name = $@"Global\SonyVoLTE-PatchTools-{user.Value}";

        try
        {
            var mutexSecurity = new MutexSecurity();
            mutexSecurity.AddAccessRule(new MutexAccessRule(user, MutexRights.FullControl, AccessControlType.Allow));
            var eventSecurity = new EventWaitHandleSecurity();
            eventSecurity.AddAccessRule(new EventWaitHandleAccessRule(user, EventWaitHandleRights.FullControl, AccessControlType.Allow));

            var activate = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name + "-activate", out _, eventSecurity);
            var mutex = MutexAcl.Create(false, name, out var isFirst, mutexSecurity);
            if (isFirst)
            {
                return new SingleInstance(mutex, activate);
            }

            // 새로 실행한 이 프로세스만 앞으로 나올 권한이 있으므로 기존 프로세스에 넘긴다.
            NativeMethods.AllowSetForegroundWindow(NativeMethods.AnyProcess);
            activate.Set();
            activate.Dispose();
            mutex.Dispose();
        }
        catch (UnauthorizedAccessException)
        {
            // 관리자 권한으로 실행 중인 앱의 개체는 열 수 없다. 이미 실행 중인 것으로 본다.
        }

        return null;
    }

    /// <summary>다른 프로세스가 실행을 시도할 때마다 부른다. 스레드 풀에서 부르므로 UI 스레드로 넘겨야 한다.</summary>
    public void OnActivationRequested(Action action) =>
        _wait = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => action(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _wait?.Unregister(null);
        _activate.Dispose();
        _mutex.Dispose();
    }
}
