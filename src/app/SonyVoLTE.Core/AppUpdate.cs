using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;
using SonyVoLTE.Core.Settings;

namespace SonyVoLTE.Core;

/// <summary>앱을 닫고 파일을 바꾼 뒤 다시 시작했을 때 받은 결과.</summary>
public enum UpdateRestart
{
    Done,

    /// <summary>파일을 바꾸지 못해 이전 버전으로 되돌렸다.</summary>
    Failed,

    /// <summary>앱이나 CLI가 끝나지 않아 바꾸지 않았다.</summary>
    InUse,

    /// <summary>바꾸지도 되돌리지도 못한 파일이 남았다. 앱을 다시 실행하면 이어서 한다.</summary>
    Incomplete,
}

/// <summary>새 버전 알림의 답.</summary>
/// <param name="IsAccepted">업데이트하기로 했다.</param>
/// <param name="IsDismissed">이 버전은 다시 알리지 않는다.</param>
public sealed record UpdateAnswer(bool IsAccepted, bool IsDismissed);

/// <summary>설정에서 먼저 열 분류.</summary>
/// <param name="StartsUpdate">정보를 열고 새 버전을 바로 설치한다.</param>
public sealed record SettingsTarget(SettingsCategory Category, bool StartsUpdate = false);

/// <summary>프로그램의 새 버전(gui-planning '프로그램 업데이트'). 메인의 알림과 설정의 정보가 함께 쓰며 앱에 하나다.</summary>
public sealed class AppUpdate(EngineClient engine, string version)
{
    /// <summary>엔진의 제한 시간보다 길다.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(40);

    private Task? _checking;
    private bool _isChecked;

    /// <summary>확인을 시작했거나 끝냈다.</summary>
    public event EventHandler? Changed;

    public string Version { get; } = version;

    public bool IsChecking => _checking is not null;

    /// <summary>이번 실행에서 확인에 성공했다.</summary>
    public bool IsChecked => _isChecked;

    /// <summary>마지막 확인이 실패한 이유 코드.</summary>
    public string? Error { get; private set; }

    /// <summary>지금보다 새로운 버전. 없거나 모르면 null.</summary>
    public string? Latest { get; private set; }

    public long Size { get; private set; }

    /// <summary>새 버전의 릴리스 페이지.</summary>
    public Uri? Address { get; private set; }

    /// <summary>앱이 스스로 업데이트할 수 있다.</summary>
    public bool CanInstall { get; private set; }

    /// <summary>업데이트하고 다시 시작한 결과. 평소처럼 실행했거나 사용자가 그 뒤에 확인이나 업데이트를 눌렀으면 null이다.</summary>
    public UpdateRestart? Restart { get; set; }

    /// <summary>새 버전을 이번 실행에서 이미 알렸다.</summary>
    public bool IsNoticeShown { get; set; }

    /// <summary>실행 인수의 <c>--update=</c> 값을 읽는다.</summary>
    public static UpdateRestart? ReadRestart(IEnumerable<string> arguments) =>
        arguments.FirstOrDefault(IsRestart)?[RestartName.Length..] switch
        {
            "done" => UpdateRestart.Done,
            "failed" => UpdateRestart.Failed,
            "inuse" => UpdateRestart.InUse,
            "incomplete" => UpdateRestart.Incomplete,
            _ => null,
        };

    /// <summary>
    /// 앱이 닫힌 뒤에 할 교체가 남아 있으면 이어서 하게 한다. true이면 앱을 열지 않고 끝낸다. 마치면 앱을 다시 실행해 준다.
    /// </summary>
    /// <param name="folder">앱 폴더.</param>
    /// <param name="arguments">앱의 실행 인수. 교체를 마치고 다시 실행된 것이면 이어서 하지 않는다.</param>
    public static bool Resume(string folder, IEnumerable<string> arguments)
    {
        var update = Path.Combine(folder, "data", "update");
        if (arguments.Any(IsRestart) || !File.Exists(Path.Combine(update, WorkFolder.UpdatePlan)))
        {
            return false;
        }

        try
        {
            using var runner = Process.Start(
                new ProcessStartInfo(Path.Combine(update, "runner", "sonyvolte.exe"), ["--apply-update", "--restart"])
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.SystemDirectory,
                });

            // 이 앱이 끝나기를 기다려야 하므로 먼저 끝났으면 실행하지 못한 것이다.
            return runner is not null && !runner.WaitForExit(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>파일을 바꾸다 말아 두 버전이 섞여 있다. 앱을 다시 실행하면 이어서 한다.</summary>
    public static bool IsUnfinished(string folder)
    {
        var update = Path.Combine(folder, "data", "update");
        return File.Exists(Path.Combine(update, WorkFolder.UpdatePlan)) && Directory.Exists(Path.Combine(update, "old"));
    }

    /// <summary>준비한 교체를 그만둔다. 앱이 닫히기를 기다리던 엔진은 아무것도 바꾸지 않고 끝난다.</summary>
    /// <returns>이미 바꾸다 만 것이라 그만둘 수 없으면 false. 지우면 두 버전이 섞인 폴더를 마칠 수 없다.</returns>
    public static async Task<bool> DiscardAsync(string folder)
    {
        if (IsUnfinished(folder))
        {
            return false;
        }

        // 엔진이 읽는 순간에는 지울 수 없다.
        for (var i = 0; i < 20; i++)
        {
            try
            {
                File.Delete(Path.Combine(folder, "data", "update", WorkFolder.UpdatePlan));
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(50);
            }
        }

        return false;
    }

    /// <summary>새 버전을 확인한다. 이미 확인하고 있으면 그것을 기다린다.</summary>
    public Task CheckAsync()
    {
        if (_checking is { } checking)
        {
            return checking;
        }

        var done = new TaskCompletionSource();
        _checking = done.Task;
        return RunAsync(done);
    }

    private const string RestartName = "--update=";

    private static bool IsRestart(string argument) => argument.StartsWith(RestartName, StringComparison.Ordinal);

    private async Task RunAsync(TaskCompletionSource done)
    {
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            using var limit = new CancellationTokenSource(Limit);
            Apply(await engine.QueryAsync(EngineCommand.Query("update check"), limit.Token));
        }
        finally
        {
            _checking = null;
            done.SetResult();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Apply(EngineResult result)
    {
        if (!result.IsDone)
        {
            // 앞서 찾은 버전은 그대로 둔다.
            Error = result.Reason ?? "timeout";
            return;
        }

        var data = result.Data;
        Error = null;
        _isChecked = true;
        Latest = IsTrue("isAvailable") ? data.Text("latest") : null;
        Size = result.DataValue("bytes") is { ValueKind: JsonValueKind.Number } size && size.TryGetInt64(out var bytes) ? bytes : 0;
        Address = Uri.TryCreate(data.Text("url"), UriKind.Absolute, out var address) ? address : null;
        CanInstall = IsTrue("canInstall");

        bool IsTrue(string name) => result.DataValue(name) is { ValueKind: JsonValueKind.True };
    }
}
