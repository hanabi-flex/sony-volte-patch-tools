using System.Diagnostics;
using System.Text;

namespace SonyVoLTE.Core.Engine;

/// <summary>실제 엔진을 실행한다. 배포한 앱은 <c>cli\sonyvolte.exe</c>, 개발 중에는 소스의 Python 엔진을 쓴다.</summary>
public sealed class EngineLauncher : IEngineLauncher
{
    private readonly string _appFolder;
    private readonly string _executable;
    private readonly IReadOnlyList<string> _prefix;
    private readonly IReadOnlyDictionary<string, string> _environment;

    private EngineLauncher(
        string appFolder,
        string executable,
        IReadOnlyList<string> prefix,
        IReadOnlyDictionary<string, string> environment)
    {
        _appFolder = appFolder;
        _executable = executable;
        _prefix = prefix;
        _environment = environment;
    }

    public static EngineLauncher ForApp(string appFolder) =>
        new(appFolder, Path.Combine(appFolder, "cli", "sonyvolte.exe"), [], new Dictionary<string, string>());

    /// <summary>소스에서 실행한다. 엔진이 읽고 쓰는 앱 폴더를 이 앱의 폴더로 맞춘다.</summary>
    public static EngineLauncher ForSource(string python, string engineFolder, string appFolder) =>
        new(appFolder, python, ["-B", "-P", "-m", "sonyvolte"], new Dictionary<string, string>
        {
            ["PYTHONPATH"] = engineFolder,
            ["SONYVOLTE_APP_DIR"] = appFolder,
        });

    /// <summary>앞선 실행이 남긴 작업별 폴더와 완성되지 않은 백업을 지운다. 앱을 시작할 때 엔진을 부르기 전에 한 번 부른다.</summary>
    public Task DeleteLeftoverWork() =>
        WorkFolder.DeleteLeftovers(Path.Combine(_appFolder, "data"), () => WorkFolder.IsInUse(_executable));

    /// <summary>창을 닫을 때 끝낼 앱 폴더의 ADB 서버.</summary>
    public AdbServer CreateAdbServer() => new(_appFolder, () => WorkFolder.IsInUse(_executable));

    public IEngineProcess Start(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(_executable)
        {
            // 앱을 실행한 폴더에 있는 파일을 도구나 모듈로 잘못 읽지 않게 한다.
            WorkingDirectory = _appFolder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in _prefix.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in _environment)
        {
            start.Environment[name] = value;
        }

        return new EngineProcess(Process.Start(start) ?? throw new InvalidOperationException("엔진을 시작하지 못했습니다."));
    }

    private sealed class EngineProcess : IEngineProcess
    {
        // 엔진이 끝난 뒤 남은 출력을 읽는 시간. 도구가 출력 핸들을 물려받아 닫지 않아도 넘어간다.
        private static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(1);

        private readonly Process _process;
        private readonly ProcessTree _tree;
        private readonly SemaphoreSlim _writing = new(1, 1);
        private readonly Task _exited;
        private readonly TaskCompletionSource _killed = new();

        public EngineProcess(Process process)
        {
            _process = process;
            _tree = new ProcessTree(process);
            _exited = process.WaitForExitAsync(CancellationToken.None);

            // 읽지 않으면 엔진이 오류를 쓰다가 멈춘다. 자세한 내용은 엔진이 자기 로그에 남긴다.
            // BeginErrorReadLine으로 읽으면 핸들을 물려받은 도구가 끝날 때까지 WaitForExitAsync가 끝나지 않는다.
            _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        }

        public async Task<string?> ReadLineAsync()
        {
            var reading = _process.StandardOutput.ReadLineAsync();
            try
            {
                if (await Task.WhenAny(reading, WaitForExitAndDrainAsync()) == reading)
                {
                    return await reading;
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }

            return null;
        }

        public async Task SendAsync(string line)
        {
            await _writing.WaitAsync();
            try
            {
                await _process.StandardInput.WriteLineAsync(line);
                await _process.StandardInput.FlushAsync();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // 이미 끝난 엔진이다.
            }
            finally
            {
                _writing.Release();
            }
        }

        public bool Kill()
        {
            var ended = _tree.Kill();

            // 끝낼 수 없는 프로세스여도 화면은 더 기다리지 않는다.
            _killed.TrySetResult();
            return ended;
        }

        public Task WaitForToolsAsync(TimeSpan limit) => _tree.WaitForToolsAsync(limit);

        public void Dispose()
        {
            _process.StandardOutput.Dispose();
            _process.Dispose();
        }

        private async Task WaitForExitAndDrainAsync()
        {
            // 읽을 줄이 남아 있는 동안에는 줄마다 새로 기다리므로 줄이 많아도 끊기지 않는다.
            await Task.WhenAny(_exited, _killed.Task);
            await Task.Delay(DrainLimit);
        }
    }
}
