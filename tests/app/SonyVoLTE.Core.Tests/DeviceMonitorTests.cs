using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

/// <summary>고급 모드와 기타 도구의 기기 조회와 대상 기기. 시리얼은 지어낸 값이다.</summary>
[TestClass]
public sealed class DeviceMonitorTests
{
    private const DeviceModes AllModes = DeviceModes.Adb | DeviceModes.Bootloader | DeviceModes.Fastboot;

    private DeviceData[]? _devices = [];
    private int _queries;
    private bool _askedSlot;
    private int _slotQuestions;

    // 앞으로 이만큼은 슬롯을 물어도 답하지 않는다.
    private int _silentQuestions;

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

    /// <summary>화면은 알림이 올 때마다 연결된 기기를 읽는다.</summary>
    [ScreenTestMethod]
    public async Task TellsTheConnectedDeviceOnlyWhenTheTextChanges()
    {
        var monitor = Create();
        List<string> texts = [];
        monitor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(monitor.ConnectedText))
            {
                texts.Add(monitor.ConnectedText);
            }
        };

        await Show(monitor);
        await Show(monitor);
        await Show(monitor, Device("A", slot: "a"));
        await Show(monitor, Device("A", slot: "a"));
        await Show(monitor, Device("A", slot: "b"));
        await Show(monitor, Device("A", "bootloader"));

        CollectionAssert.AreEqual(
            new[] { "연결된 기기 없음", "확인 안 됨 · ADB", "확인 안 됨 · Bootloader" }, texts);
    }

    [ScreenTestMethod]
    [DataRow("bootloader")]
    [DataRow("fastbootd")]
    public async Task StopsAskingForTheSlotAfterTwoEmptyAnswers(string mode)
    {
        var monitor = Create();
        await Open(monitor, Device("A", mode));
        Assert.IsFalse(_askedSlot);
        Assert.AreEqual(2, _slotQuestions);
        Assert.IsNull(monitor.Target!.Slot);

        // 물으면 이제 답하지만 연결된 동안에는 묻지 않는다.
        await Poll(monitor, Device("A", mode, slot: "b"));
        Assert.AreEqual(2, _slotQuestions);
        Assert.IsNull(monitor.Target!.Slot);

        await monitor.RefreshAsync();
        Assert.AreEqual("b", monitor.Target!.Slot);
        await monitor.CloseAsync();
    }

    [ScreenTestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task StopsAskingForTheSlotOnceItIsKnown(int silentQuestions)
    {
        var monitor = Create();
        _silentQuestions = silentQuestions;
        await Open(monitor, Device("A", "bootloader", slot: "b"));
        Assert.IsFalse(_askedSlot);
        Assert.AreEqual(silentQuestions + 1, _slotQuestions);
        Assert.AreEqual("b", monitor.Target!.Slot);
        await monitor.CloseAsync();
    }

    [ScreenTestMethod]
    [DataRow("A", "fastbootd", false)]
    [DataRow("B", "bootloader", false)]
    [DataRow("A", "bootloader", true)]
    public async Task AsksForTheSlotAgainWhenTheDeviceChanges(string name, string mode, bool isUnplugged)
    {
        var monitor = Create();
        monitor.Open();
        await Poll(monitor, Device("A", "bootloader"));
        Assert.IsFalse(_askedSlot);

        if (isUnplugged)
        {
            await Poll(monitor);
            Assert.IsTrue(_askedSlot);
        }

        await Poll(monitor, Device(name, mode, slot: "a"));
        Assert.AreEqual("a", monitor.Devices.Single().Info.Slot);
        Assert.IsFalse(_askedSlot);
        await monitor.CloseAsync();
    }

    [ScreenTestMethod]
    public async Task KeepsTheKnownSlotWhileAnotherDeviceDoesNotAnswer()
    {
        var monitor = Create();
        await Open(monitor, Device("A", "bootloader", slot: "b"), Device("C", slot: "a"));
        Assert.IsFalse(_askedSlot);

        // 새 기기 때문에 다시 묻는 동안 답하지 않아도 알던 값을 보인다. ADB의 슬롯은 --no-slot이어도 새로 온다.
        await Poll(monitor, Device("A", "bootloader"), Device("B", "bootloader"), Device("C", slot: "b"));
        Assert.IsFalse(_askedSlot);
        Assert.AreEqual(3, _slotQuestions);
        CollectionAssert.AreEqual(
            new[] { ("SERIAL-A", "b"), ("SERIAL-B", null), ("SERIAL-C", "b") },
            monitor.Devices.Select(item => (item.Serial, item.Info.Slot)).Order().ToArray());
        await monitor.CloseAsync();
    }

    [ScreenTestMethod]
    [DataRow("adb", "device")]
    [DataRow("adb", "unauthorized")]
    [DataRow("recovery", "device")]
    [DataRow("bootloader", "no-driver")]
    [DataRow("fastbootd", "no-driver")]
    public async Task KeepsAskingWhenTheEngineNeverAskedTheDevice(string mode, string state)
    {
        var monitor = Create();
        monitor.Open();
        await Poll(monitor, Device("A", mode, state));
        Assert.IsTrue(_askedSlot);
        await monitor.CloseAsync();
    }

    [ScreenTestMethod]
    public async Task AsksForTheSlotAgainAfterATask()
    {
        var monitor = Create();
        monitor.Open();
        await Poll(monitor, Device("A", "bootloader"));
        monitor.IsPaused = true;
        _devices = [Device("A", "bootloader", slot: "a")];
        monitor.IsPaused = false;
        await WizardFixture.WaitForAsync(() => monitor.Target?.Slot == "a");
        await monitor.CloseAsync();
    }

    private static DeviceData Device(string name, string mode = "adb", string state = "device", string? slot = null) =>
        new("SERIAL-" + name, "S••••" + name, mode, state, slot);

    /// <summary>이 기기들이 연결된 채로 주기 조회를 시작한다.</summary>
    private Task Open(DeviceMonitor monitor, params DeviceData[] devices)
    {
        _devices = devices;
        monitor.Open();
        return Poll(monitor, devices);
    }

    /// <summary>주기 조회가 이 기기들을 보고 슬롯을 더 묻지 않을 만큼 되풀이할 때까지 기다린다.</summary>
    private async Task Poll(DeviceMonitor monitor, params DeviceData[] devices)
    {
        var updates = 0;
        void Count(object? sender, EventArgs e) => updates++;
        _devices = devices;
        monitor.Updated += Count;
        await WizardFixture.WaitForAsync(() => updates >= 5);
        monitor.Updated -= Count;
    }

    private async Task Show(DeviceMonitor monitor, params DeviceData[] devices)
    {
        _devices = devices;
        await monitor.RefreshAsync();
    }

    private DeviceMonitor Create(DeviceModes allowed = AllModes, bool keepsTarget = true)
    {
        var engine = new ScriptedEngine(session =>
        {
            _queries++;
            _askedSlot = !session.Arguments.Contains("--no-slot");
            _slotQuestions += _askedSlot ? 1 : 0;
            var answersSlot = _askedSlot && --_silentQuestions < 0;
            if (_devices is null)
            {
                session.Result(1, "tool-missing");
            }
            else
            {
                session.Result(0, data: new
                {
                    devices = _devices.Select(device => new
                    {
                        serial = device.Serial,
                        maskedSerial = device.MaskedSerial,
                        mode = device.Mode,
                        state = device.State,
                        slot = answersSlot || device.Mode == "adb" ? device.Slot : null,
                    }),
                });
            }

            return Task.CompletedTask;
        });
        return new DeviceMonitor(new EngineClient(engine), Shipped.Strings("ko-KR"), allowed, keepsTarget)
        {
            Interval = TimeSpan.FromMilliseconds(10),
        };
    }

    private sealed record DeviceData(string Serial, string MaskedSerial, string Mode, string State, string? Slot);
}
