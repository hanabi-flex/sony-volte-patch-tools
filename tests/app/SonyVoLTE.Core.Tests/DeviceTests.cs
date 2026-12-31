using System.Text.Json;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

/// <summary>시리얼은 지어낸 값이다.</summary>
[TestClass]
public class DeviceTests
{
    private readonly Queue<object[]?> _answers = new();
    private ScriptedEngine? _engine;

    [TestMethod]
    public void Broken_entries_are_skipped()
    {
        var data = JsonSerializer.SerializeToElement(new { devices = new object[] { new { mode = "adb" }, 3, Device("A") } });

        Assert.AreEqual("SERIAL-A", DeviceInfo.ListFromJson(data).Single().Serial);
        Assert.IsEmpty(DeviceInfo.ListFromJson(default));
    }

    [TestMethod]
    public void Slot_is_null_when_the_engine_could_not_read_it()
    {
        Assert.AreEqual("b", Parse(new { serial = "SERIAL-A", slot = "b" }).Slot);
        Assert.IsNull(Parse(new { serial = "SERIAL-A", slot = (string?)null }).Slot);
        Assert.IsNull(Parse(new { serial = "SERIAL-A" }).Slot);
    }

    [TestMethod]
    [DataRow("adb", "device", true, "")]
    [DataRow("adb", "unauthorized", false, "common.dialog.device.hint.unauthorized")]
    [DataRow("fastbootd", "device", false, "common.dialog.device.hint.mode")]
    [DataRow("fastbootd", "unauthorized", false, "common.dialog.device.hint.mode")]
    [DataRow("other", "device", false, "common.dialog.device.hint.mode")]
    public void Row_tells_why_it_cannot_be_chosen(string mode, string state, bool isSelectable, string hintKey)
    {
        var strings = Shipped.Strings("ko-KR");
        var item = new DeviceItem(Parse(Device("A", mode, state)), DeviceModes.Adb | DeviceModes.Recovery, strings);

        Assert.AreEqual(isSelectable, item.IsSelectable);
        Assert.AreEqual(hintKey.Length == 0 ? string.Empty : strings.Get(hintKey), item.HelpText);
        Assert.DoesNotContain("SERIAL-A", item.AccessibleName);
    }

    /// <summary>드라이버가 없는 기기는 실행하면 엔진이 연결하므로 고를 수 있다.</summary>
    [TestMethod]
    [DataRow("bootloader", "no-driver", DeviceModes.Bootloader, true)]
    [DataRow("fastbootd", "no-driver", DeviceModes.Adb | DeviceModes.Fastboot, true)]
    [DataRow("fastbootd", "no-driver", DeviceModes.Adb, false)]
    [DataRow("fastbootd", "no-driver", DeviceModes.Bootloader, false)]
    [DataRow("fastbootd", "no-driver", DeviceModes.Bootloader | DeviceModes.DriverlessFastboot, true)]
    [DataRow("fastbootd", "device", DeviceModes.Bootloader | DeviceModes.DriverlessFastboot, false)]
    [DataRow("bootloader", "no-driver", DeviceModes.DriverlessFastboot, false)]
    public void Device_without_a_driver_can_be_chosen(string mode, string state, DeviceModes allowed, bool isSelectable)
    {
        var strings = Shipped.Strings("ko-KR");
        var item = new DeviceItem(Parse(Device("A", mode, state)), allowed, strings);

        Assert.AreEqual(isSelectable, item.IsSelectable);
        Assert.AreEqual(isSelectable ? string.Empty : strings.Get("common.dialog.device.hint.mode"), item.HelpText);
        Assert.AreEqual(state, item.State);
    }

    [ScreenTestMethod]
    public async Task Refresh_keeps_the_chosen_row_until_it_disappears()
    {
        var dialog = Open(Device("A"), Device("B"));
        var chosen = dialog.SelectedDevice = dialog.Devices[1];
        var lost = 0;
        dialog.SelectedDeviceLost += (_, _) => lost++;

        _answers.Enqueue([Device("C"), Device("B"), Device("A")]);
        await dialog.RefreshCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { "SERIAL-C", "SERIAL-B", "SERIAL-A" }, dialog.Devices.Select(item => item.Serial).ToArray());
        Assert.AreSame(chosen, dialog.Devices[1]);
        Assert.AreSame(chosen, dialog.SelectedDevice);
        Assert.AreEqual(0, lost);
        Assert.IsTrue(dialog.CanConfirm);

        _answers.Enqueue([Device("A"), Device("B", state: "unauthorized")]);
        await dialog.RefreshCommand.ExecuteAsync(null);
        Assert.IsNull(dialog.SelectedDevice);
        Assert.AreEqual(1, lost);
        Assert.IsFalse(chosen.IsSelected);
        Assert.IsTrue(dialog.HasUnauthorized);
        Assert.IsFalse(dialog.CanConfirm);
    }

    /// <summary>목록은 옮긴 줄의 선택과 포커스를 놓치므로 앞줄이 빠져도 남은 줄을 건드리지 않아야 한다.</summary>
    [ScreenTestMethod]
    public async Task Unplugging_an_earlier_device_only_removes_its_row()
    {
        var dialog = Open(Device("A"), Device(""), Device("B"), Device(""));
        List<string> changes = [];
        dialog.Devices.CollectionChanged += (_, e) => changes.Add($"{e.Action} {e.OldStartingIndex}");

        _answers.Enqueue([Device(""), Device("B")]);
        await dialog.RefreshCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { "Remove 0", "Remove 2" }, changes);
    }

    [ScreenTestMethod]
    public async Task Failed_query_empties_the_list_and_recovers()
    {
        var dialog = Open(Device("A"));

        _answers.Enqueue(null);
        await dialog.RefreshCommand.ExecuteAsync(null);
        Assert.IsTrue(dialog.HasError);
        Assert.IsEmpty(dialog.Devices);
        Assert.IsTrue(dialog.CanRefresh);

        _answers.Enqueue([Device("A")]);
        await dialog.RefreshCommand.ExecuteAsync(null);
        Assert.IsFalse(dialog.HasError);
        Assert.HasCount(1, dialog.Devices);
    }

    [TestMethod]
    public void Devices_without_a_serial_stay_separate()
    {
        var dialog = Open(Device(""), Device(""));

        Assert.HasCount(2, dialog.Devices);
        Assert.AreNotSame(dialog.Devices[0], dialog.Devices[1]);
    }

    [ScreenTestMethod]
    public async Task Polling_repeats_until_closed()
    {
        for (var i = 0; i < 100; i++)
        {
            _answers.Enqueue([Device("A")]);
        }

        var dialog = Open();
        dialog.Open();
        for (var i = 0; _engine!.Calls.Count < 3; i++)
        {
            Assert.IsLessThan(500, i);
            await Task.Delay(10);
        }

        await dialog.CloseAsync();
        var calls = _engine.Calls.Count;
        await Task.Delay(100);

        Assert.HasCount(calls, _engine.Calls);
        Assert.HasCount(1, dialog.Devices);
        Assert.IsFalse(dialog.IsQuerying);
    }

    private static object Device(string name, string mode = "adb", string state = "device") =>
        new { serial = "SERIAL-" + name, maskedSerial = "S••••" + name, mode, state };

    private static DeviceInfo Parse(object device) => DeviceInfo.FromJson(JsonSerializer.SerializeToElement(device))!;

    /// <summary>이 대화상자는 부팅 슬롯을 보이지 않으므로 답하지 않는 기기에 되풀이해 묻지 않는다.</summary>
    [ScreenTestMethod]
    public async Task Selection_never_asks_for_the_slot()
    {
        var dialog = Open(Device("A", "bootloader"));
        for (var i = 0; i < 1000; i++)
        {
            _answers.Enqueue([Device("A", "bootloader")]);
        }

        dialog.Open();
        await WizardFixture.WaitForAsync(() => _engine!.Calls.Count >= 2);
        await dialog.RefreshCommand.ExecuteAsync(null);
        await dialog.CloseAsync();

        Assert.IsTrue(_engine!.Calls.All(call => call.Contains("--no-slot")));
    }

    private DeviceSelectDialogViewModel Open(params object[] devices)
    {
        _engine = new ScriptedEngine(session =>
        {
            if (_answers.Dequeue() is { } answer)
            {
                session.Result(0, data: new { devices = answer });
            }
            else
            {
                session.Result(1, "tool-missing");
            }

            return Task.CompletedTask;
        });
        return new DeviceSelectDialogViewModel(
            new EngineClient(_engine), Shipped.Strings("ko-KR"), DeviceModes.Adb, [.. devices.Select(Parse)])
        {
            Interval = TimeSpan.FromMilliseconds(10),
        };
    }
}
