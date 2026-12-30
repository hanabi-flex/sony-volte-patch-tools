using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

/// <summary>고급 모드와 기타 도구의 기기 조회와 대상 기기. 시리얼은 지어낸 값이다.</summary>
[TestClass]
public sealed class DeviceMonitorTests
{
    private const DeviceModes AllModes = DeviceModes.Adb | DeviceModes.Bootloader | DeviceModes.Fastboot;

    private object[]? _devices = [];
    private int _queries;

    [ScreenTestMethod]
    public async Task SelectsTheOnlyUsableDevice()
    {
        var monitor = Create();
        Assert.AreEqual("확인 중...", monitor.ConnectedText);

        await Show(monitor, Device("A"), Device("B", state: "unauthorized"));

        Assert.AreEqual("SERIAL-A", monitor.Target?.Serial);
        Assert.AreSame(monitor.Devices[0], monitor.TargetItem);
        Assert.IsTrue(monitor.CanUse(DeviceModes.Adb));
        Assert.IsFalse(monitor.CanUse(DeviceModes.Fastboot));
    }

    [ScreenTestMethod]
    public async Task SelectsADeviceWithoutADriver()
    {
        var monitor = Create();
        await Show(monitor, Device("A", mode: "fastbootd", state: "no-driver"), Device("B", state: "unauthorized"));

        Assert.AreEqual("SERIAL-A", monitor.Target?.Serial);
        Assert.IsTrue(monitor.CanUse(DeviceModes.Fastboot));
        Assert.IsFalse(monitor.CanUse(DeviceModes.Bootloader));
        Assert.IsTrue(monitor.CanUse(DeviceModes.Bootloader | DeviceModes.DriverlessFastboot));

        // 대상이 없을 때도 받을 수 있는 기기가 있는지 같은 기준으로 본다.
        await Show(monitor, Device("B", mode: "fastbootd", state: "no-driver"), Device("C", mode: "fastbootd"));
        Assert.IsNull(monitor.Target);
        Assert.IsTrue(monitor.CanUse(DeviceModes.Bootloader | DeviceModes.DriverlessFastboot));
        Assert.IsFalse(monitor.CanUse(DeviceModes.Bootloader));
    }

    [ScreenTestMethod]
    public async Task NeverMovesToAnotherDeviceWhenTheChosenOneDisappears()
    {
        var monitor = Create();
        await Show(monitor, Device("A"), Device("B"));
        Assert.IsNull(monitor.Target);

        monitor.TargetItem = monitor.Devices[0];
        await Show(monitor, Device("B"));
        Assert.IsNull(monitor.Target);

        // 남은 기기로 실행할 수는 있다. 누르면 기기를 고르게 한다.
        Assert.IsTrue(monitor.CanUse(DeviceModes.Adb));

        await Show(monitor, Device("B"), Device("A", mode: "bootloader"));
        Assert.AreEqual("bootloader", monitor.Target?.Mode);
    }

    [ScreenTestMethod]
    public async Task MarksTheTargetRowAndIgnoresTheSameRowSentBack()
    {
        var monitor = Create();
        await Show(monitor, Device("A"), Device("B"));
        monitor.TargetItem = monitor.Devices[1];
        Assert.IsFalse(monitor.Devices[0].IsSelected);
        Assert.IsTrue(monitor.Devices[1].IsSelected);

        var changes = 0;
        monitor.PropertyChanged += (_, _) => changes++;
        monitor.TargetItem = monitor.TargetItem;
        Assert.AreEqual(0, changes);
    }

    [ScreenTestMethod]
    public async Task KeepsTheAutomaticTargetWhenAnotherDeviceJoinsAndTheTargetLeaves()
    {
        var monitor = Create();
        await Show(monitor, Device("A"));
        await Show(monitor, Device("A"), Device("B"));
        Assert.AreEqual("SERIAL-A", monitor.Target?.Serial);

        await Show(monitor, Device("B"));
        Assert.IsNull(monitor.Target);
    }

    [ScreenTestMethod]
    public async Task HasNoTargetAmongSeveralDevicesWhenItDoesNotKeepOne()
    {
        var monitor = Create(DeviceModes.Adb, keepsTarget: false);
        await Show(monitor, Device("A"));
        Assert.AreEqual("SERIAL-A", monitor.Target?.Serial);

        await Show(monitor, Device("A"), Device("B"));
        Assert.IsNull(monitor.Target);

        await Show(monitor, Device("B"));
        Assert.AreEqual("SERIAL-B", monitor.Target?.Serial);
    }

    [ScreenTestMethod]
    public async Task KeepsTheLastDevicesWhenAQueryFails()
    {
        var monitor = Create();
        await Show(monitor, Device("A"));

        _devices = null;
        await monitor.RefreshAsync();

        Assert.AreEqual("tool-missing", monitor.Failure);
        Assert.AreEqual("SERIAL-A", monitor.Target?.Serial);
    }

    [ScreenTestMethod]
    public async Task StopsWhilePausedAndAsksAgainWhenResumed()
    {
        var monitor = Create();
        monitor.Open();
        await WizardFixture.WaitForAsync(() => _queries >= 2);

        monitor.IsPaused = true;
        await Task.Delay(50);
        var paused = _queries;
        await Task.Delay(100);
        Assert.AreEqual(paused, _queries);

        monitor.IsPaused = false;
        await WizardFixture.WaitForAsync(() => _queries > paused);
        await monitor.CloseAsync();
        var closed = _queries;
        await Task.Delay(50);
        Assert.AreEqual(closed, _queries);
    }

    [ScreenTestMethod]
    public async Task TellsAnOpenConfirmationThatTheDeviceChanged()
    {
        var monitor = Create();
        await Show(monitor, Device("A", mode: "fastbootd"));
        var watched = monitor.Watch(monitor.Target!);
        var changes = 0;
        watched.Changed += (_, _) => changes++;

        await Show(monitor, Device("A", mode: "fastbootd"));
        Assert.IsTrue(watched.IsUnchanged);

        await Show(monitor, Device("A"));
        Assert.IsFalse(watched.IsUnchanged);
        Assert.AreEqual(2, changes);
    }

    private static object Device(string name, string mode = "adb", string state = "device") =>
        new { serial = "SERIAL-" + name, maskedSerial = "S••••" + name, mode, state };

    private async Task Show(DeviceMonitor monitor, params object[] devices)
    {
        _devices = devices;
        await monitor.RefreshAsync();
    }

    private DeviceMonitor Create(DeviceModes allowed = AllModes, bool keepsTarget = true)
    {
        var engine = new ScriptedEngine(session =>
        {
            _queries++;
            if (_devices is null)
            {
                session.Result(1, "tool-missing");
            }
            else
            {
                session.Result(0, data: new { devices = _devices });
            }

            return Task.CompletedTask;
        });
        return new DeviceMonitor(new EngineClient(engine), Shipped.Strings("ko-KR"), allowed, keepsTarget)
        {
            Interval = TimeSpan.FromMilliseconds(10),
        };
    }
}
