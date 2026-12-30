using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>Pixel IMS 설정의 상태, 설치와 중지(<c>V03-04-029</c>, <c>V05-01-012</c>).</summary>
[TestClass]
public class PixelImsTests
{
    private const string StatusCommand = "tools pixelims-status";
    private const string SetupCommand = "tools pixelims-setup";

    private readonly List<(string Outcome, string? Key)> _closed = [];
    private WizardFixture _wizard = null!;
    private Sample _page = null!;
    private PixelImsPanelViewModel _panel = null!;
    private string? _serial = WizardFixture.Serial;

    [TestInitialize]
    public void Prepare()
    {
        _wizard = new WizardFixture();
        _page = new Sample(_wizard.Context);
        _panel = new PixelImsPanelViewModel(_page, _wizard.Context)
        {
            FindSerial = () => Task.FromResult(_serial),
            History = () => new HistoryArguments("tools.pixelims", "tools", "new"),
            CloseHistory = (outcome, message) =>
            {
                _closed.Add((outcome, message?.Key));
                return Task.CompletedTask;
            },
            OtherDeviceKey = "common.device.changed.body",
        };
        Status(shizuku: true, running: false);
    }

    [TestCleanup]
    public void Clean() => _wizard.Dispose();

    [ScreenTestMethod]
    public async Task Nothing_is_shown_without_a_device()
    {
        await _panel.ReadAsync(null);

        Assert.AreEqual(("-", "-", "-"), Texts());
        Assert.IsEmpty(_wizard.CallsOf(StatusCommand));
    }

    [ScreenTestMethod]
    [DataRow("1.3.0", "older", "설치됨 · 1.3.0", null)]
    [DataRow("1.3.2", "same", "설치됨 · 1.3.2", null)]
    [DataRow("1.4.0", "newer", "설치됨 · 1.4.0 (확인한 버전은 1.3.2)", StatusLineKind.Warning)]
    [DataRow(null, null, "설치됨", null)]
    public async Task Installed_app_shows_its_version(string? version, string? state, string text, StatusLineKind? kind)
    {
        Status(shizuku: true, running: true, version, state, isInstalled: true);
        await _panel.ReadAsync(_serial);

        Assert.AreEqual(("설치됨", "실행 중", text), Texts());
        Assert.AreEqual((null, StatusLineKind.Done, kind), (_panel.ShizukuApp.Kind, _panel.ShizukuService.Kind, _panel.PixelImsApp.Kind));
        Assert.IsTrue(_panel.SetupCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow("pixel-ims", false)]
    [DataRow("softbank-modem", true)]
    [DataRow("", true)]
    [DataRow(null, false)]
    public async Task Other_models_do_not_need_it(string? trait, bool isNotNeeded)
    {
        Status(shizuku: false, running: false, traits: trait is null ? null : trait.Length == 0 ? [] : [trait]);
        await _panel.ReadAsync(_serial);

        Assert.AreEqual(("설치 안 됨", "실행 중 아님", "설치 안 됨"), Texts());
        Assert.AreEqual(isNotNeeded, _panel.IsNotNeeded);
        Assert.IsTrue(_panel.SetupCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Button_waits_for_the_first_reading()
    {
        var release = new TaskCompletionSource();
        _wizard.Script(StatusCommand, async session =>
        {
            await release.Task;
            session.Result(1, "command-failed");
        });
        var reading = _panel.ReadAsync(_serial);
        Assert.AreEqual(("확인 중...", "확인 중...", "확인 중..."), Texts());
        Assert.IsFalse(_panel.SetupCommand.CanExecute(null));

        // 읽지 못해도 설치할 수 있다.
        release.SetResult();
        await reading;
        Assert.AreEqual(("확인하지 못함", "확인하지 못함", "확인하지 못함"), Texts());
        Assert.IsTrue(_panel.SetupCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Leaving_the_screen_drops_the_reading()
    {
        Wait(StatusCommand);
        var reading = _panel.ReadAsync(_serial);
        _panel.CancelQuery();
        await reading;

        Assert.IsFalse(_panel.IsReading);
        Assert.AreEqual("확인 중...", _panel.ShizukuApp.Text);
    }

    [ScreenTestMethod]
    public async Task Setting_up_follows_every_step()
    {
        await _panel.ReadAsync(_serial);
        List<string> shown = [];
        _panel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PixelImsPanelViewModel.ShizukuService) or nameof(PixelImsPanelViewModel.PixelImsApp))
            {
                shown.Add(e.PropertyName == nameof(PixelImsPanelViewModel.PixelImsApp) ? _panel.PixelImsApp.Text : _panel.ShizukuService.Text);
            }
        };
        _wizard.Answer(SetupCommand, session =>
        {
            session.StepStart("download-pixelims", "write", "common.step.pixelims.download", new { name = "Pixel IMS" }, "h1");
            session.Progress("download-pixelims", 0.426);
            session.StepEnd("download-pixelims", "write");
            session.StepStart("install-pixelims", "write", "common.step.install", new { name = "Pixel IMS" });
            session.StepEnd("install-pixelims", "write");
            session.StepStart("shizuku", "write", "common.step.shizuku");
            session.StepEnd("shizuku", "write");
            session.StepStart("open", "write", "common.step.pixelims.open");
            session.StepEnd("open", "write");
            Status(shizuku: true, running: true, "1.3.2", "same", isInstalled: true);
            session.Result(0, data: Fields(true, true, "1.3.2", "same", true, null), historyId: "h1");
        });
        await _panel.SetupCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(
            new[]
            {
                "내려받는 중 0%", "내려받는 중 42%", "설치하는 중...", "설치됨 · 1.3.2",
                "Shizuku 서비스를 시작하는 중...", "실행 중",
            },
            shown);
        Assert.AreEqual(("설치됨", "실행 중", "설치됨 · 1.3.2"), Texts());
        Assert.AreEqual(
            $"tools pixelims-setup --events --task=tools.pixelims --source=tools --history=new --serial={_serial} --yes",
            _wizard.CallsOf(SetupCommand).Single());
        Assert.AreEqual(("done", null), _closed.Single());
        Assert.IsNull(_panel.ErrorText);
        Assert.HasCount(2, _wizard.CallsOf(StatusCommand));
        Assert.IsFalse(_panel.IsRunning);
    }

    [ScreenTestMethod]
    [DataRow(1, "network", "common.pixelims.error.download")]
    [DataRow(1, "http", "common.pixelims.error.download")]
    [DataRow(1, "integrity", "common.pixelims.error.hash")]
    [DataRow(2, "not-applied", "tools.shizuku.error.start")]
    [DataRow(1, "device-not-found", "common.device.notfound.body")]
    [DataRow(1, "device-other-serial", "common.device.changed.body")]
    [DataRow(1, "locked", "common.run.locked.body")]
    [DataRow(1, "history-unwritable", "common.run.history.body")]
    public async Task Failure_is_explained_and_can_be_retried(int exit, string reason, string key)
    {
        _wizard.Answer(SetupCommand, session => session.Result(exit, reason));
        await _panel.SetupCommand.ExecuteAsync(null);

        Assert.AreEqual(_wizard.Strings.Get(key), _panel.ErrorText);
        Assert.AreEqual((exit == 2 ? "partial" : "failed", key), _closed.Single());
        Assert.AreEqual(("설치됨", "실행 중 아님", "설치 안 됨"), Texts());
        Assert.IsTrue(_panel.SetupCommand.CanExecute(null));

        _wizard.Answer(SetupCommand, session => session.Result(0));
        await _panel.SetupCommand.ExecuteAsync(null);
        Assert.IsNull(_panel.ErrorText);
    }

    [ScreenTestMethod]
    [DataRow(0, null, "done", null)]
    [DataRow(1, "network", "failed", "common.pixelims.error.download")]
    public async Task Unsaved_history_is_told_after_the_failure(int exit, string? reason, string outcome, string? key)
    {
        _wizard.Answer(SetupCommand, session => session.Result(exit, reason, warnings: ["history-unsaved"]));
        await _panel.SetupCommand.ExecuteAsync(null);

        var unsaved = _wizard.Strings.Get("common.run.historyunsaved.body");
        Assert.AreEqual(key is null ? unsaved : _wizard.Strings.Get(key) + "\n" + unsaved, _panel.ErrorText);
        Assert.AreEqual((outcome, key), _closed.Single());
    }

    [ScreenTestMethod]
    public async Task Refused_install_names_the_app_and_the_code()
    {
        _wizard.Answer(SetupCommand, session => session.Result(1, "command-failed", items: new[]
        {
            new { id = "install-pixelims", status = "failed", args = new { name = "Pixel IMS", code = "INSTALL_FAILED_VERSION_DOWNGRADE" } },
        }));
        await _panel.SetupCommand.ExecuteAsync(null);

        StringAssert.Contains(_panel.ErrorText, "Pixel IMS", StringComparison.Ordinal);
        StringAssert.Contains(_panel.ErrorText, "INSTALL_FAILED_VERSION_DOWNGRADE", StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    [DataRow("download-shizuku", 0)]
    [DataRow("install-shizuku", 1)]
    public async Task Stopping_is_confirmed_only_after_installing_started(string step, int questions)
    {
        _wizard.Script(SetupCommand, async session =>
        {
            session.StepStart(step, "write");
            await CancelAsync(session);
            session.Result(4, cancelRequested: true);
        });
        var running = _panel.SetupCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _panel.ShizukuApp.Key.StartsWith("common.pixelims.state", StringComparison.Ordinal));
        Assert.IsFalse(_panel.SetupCommand.CanExecute(null));
        Assert.IsTrue(_panel.StopCommand.CanExecute(null));

        await _panel.StopCommand.ExecuteAsync(null);
        await running;

        Assert.HasCount(questions, _wizard.Asked);
        Assert.AreEqual(("cancelled", null), _closed.Single());
        Assert.IsNull(_panel.ErrorText);
        Assert.IsFalse(_panel.IsRunning);
    }

    [ScreenTestMethod]
    public async Task Choosing_no_device_runs_nothing()
    {
        _serial = null;
        await _panel.SetupCommand.ExecuteAsync(null);

        Assert.IsEmpty(_wizard.CallsOf(SetupCommand));
        Assert.IsEmpty(_closed);
    }

    private static async Task CancelAsync(ScriptedSession session)
    {
        while (!(await session.ReceiveAsync()).Contains("cancel", StringComparison.Ordinal))
        {
        }
    }

    private static object Fields(
        bool shizuku, bool running, string? version, string? state, bool isInstalled, string[]? traits) => new
        {
            device = new { serial = WizardFixture.Serial, maskedSerial = "QV71••••A2", mode = "adb", state = "device", modelTraits = traits },
            shizuku = new { installed = shizuku, running, version = shizuku ? "13.6.0" : null },
            pixelIms = new { installed = isInstalled, version, expected = "1.3.2", state },
        };

    private (string Shizuku, string Service, string App) Texts() =>
        (_panel.ShizukuApp.Text, _panel.ShizukuService.Text, _panel.PixelImsApp.Text);

    private void Status(
        bool shizuku, bool running, string? version = null, string? state = "missing", bool isInstalled = false, string[]? traits = null) =>
        _wizard.Answer(
            StatusCommand, session => session.Result(0, data: Fields(shizuku, running, version, state, isInstalled, traits)));

    private void Wait(string command) => _wizard.Script(command, async session =>
    {
        await CancelAsync(session);
        session.Result(4, cancelRequested: true);
    });

    private sealed class Sample(WizardContext context) : EngineTaskViewModel(context)
    {
        public override StopKind? StopKind => RunningKind == EngineTaskKind.Write ? Controls.StopKind.Task : null;

        protected override void ShowBar()
        {
        }
    }
}
