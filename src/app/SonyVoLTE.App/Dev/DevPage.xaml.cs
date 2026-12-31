using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App.Dev;

public sealed partial class DevPage : Page
{
    private static readonly string[] DialogNames =
    [
        "leave-home", "leave-prev", "leave-step", "leave-page", "leave-close",
        "stop-task", "stop-install", "stop-remove",
        "device-four", "device-six", "device-changing", "device-none", "device-fastboot", "device-nodriver",
        "patchedfile-three", "patchedfile-excluded", "patchedfile-clock", "patchedfile-many", "patchedfile-long",
        "closeblocked", "missing-install", "missing-bundled", "missing-both",
        "blocked-rooted", "blocked-boot", "blocked-firmware", "blocked-advanced", "blocked-advancedboot",
        "unverified-nodigest", "unverified-left", "unverified-none",
        "unverified-noreference", "unverified-failed", "unverified-bootloader",
        "others-both", "others-boot", "others-firmware",
        "modem", "labtag", "labtag-empty", "labtag-error",
        "replace", "language", "confirm-boot", "confirm-risk", "confirm-changed",
    ];

    public DevPage()
    {
        InitializeComponent();
        SceneList.ItemsSource = ScenePage.Names;
        DialogList.ItemsSource = DialogNames;
        Loaded += async (_, _) =>
        {
            if (DevOptions.Dialog is { } name)
            {
                await ShowAsync(name);
            }
        };
    }

    private void OnSceneClick(object sender, ItemClickEventArgs e) => Frame.Navigate(typeof(ScenePage), e.ClickedItem);

    private async void OnDialogClick(object sender, ItemClickEventArgs e) => await ShowAsync((string)e.ClickedItem);

    private async Task ShowAsync(string name)
    {
        var dialogs = App.Current.Dialogs;
        var state = name.Contains('-') ? name[(name.IndexOf('-') + 1)..] : name;
        object? result = null;
        switch (name.Split('-')[0])
        {
            case "leave":
                var reading = new SceneViewModel();
                _ = reading.RunAsync("slow-read");
                result = await dialogs.ConfirmLeaveAsync(
                    reading,
                    state switch
                    {
                        "prev" => LeaveTarget.Previous,
                        "step" => LeaveTarget.Step,
                        "page" => LeaveTarget.Page,
                        "close" => LeaveTarget.CloseApp,
                        _ => LeaveTarget.Home,
                    },
                    state == "step" ? "common.wizard.step.efs" : null);
                break;
            case "stop" or "closeblocked":
                var writing = new SceneViewModel();
                _ = writing.RunAsync("ok");
                await Task.Delay(3500);
                writing.StopKind = state switch
                {
                    "install" => StopKind.Install,
                    "remove" => StopKind.Remove,
                    _ => StopKind.Task,
                };
                if (name == "closeblocked")
                {
                    await dialogs.ShowCloseBlockedAsync(writing);
                }
                else
                {
                    result = await dialogs.ConfirmStopAsync(writing);
                }

                break;
            case "device":
                DevEngine.Devices = state;
                var devices = DeviceInfo.ListFromJson(
                    JsonSerializer.SerializeToElement(new { devices = DevEngine.DeviceFields(state) }));
                result = await dialogs.SelectDeviceAsync(
                    state is "fastboot" or "nodriver" ? DeviceModes.Adb | DeviceModes.Fastboot : DeviceModes.Adb, devices) is null ? "취소" : "선택함";
                break;
            case "patchedfile":
                var time = new DateTimeOffset(new DateTime(2026, 12, 30, 14, 32, 0, DateTimeKind.Local));
                PatchedFile[] files = [.. Enumerable.Range(0, state == "many" ? 9 : 3).Select(number => new PatchedFile(
                    $"magisk_patched-30700_ab12{(char)('C' + number)}{(state == "long" ? "_init_boot_X-FLASH-ALL-C93B" : string.Empty)}.img",
                    time.AddMinutes(-27 * number),
                    8388608))];
                result = await dialogs.SelectPatchedFileAsync(files, state == "excluded", state != "clock") ?? "취소";
                break;
            case "missing":
                DependencyItem[] items = state switch
                {
                    "install" =>
                    [
                        new("deps.item.adb.name", IsBundled: false, NeedsReboot: false),
                        new("deps.item.driver.name", IsBundled: false, NeedsReboot: true),
                    ],
                    "bundled" => [new("deps.item.magisk.name", IsBundled: true, NeedsReboot: false)],
                    _ =>
                    [
                        new("deps.item.adb.name", IsBundled: false, NeedsReboot: false),
                        new("deps.item.driver.name", IsBundled: false, NeedsReboot: true),
                        new("deps.item.efstools.name", IsBundled: false, NeedsReboot: false),
                        new("deps.item.magisk.name", IsBundled: true, NeedsReboot: false),
                    ],
                };
                result = await dialogs.ShowMissingDependenciesAsync("common.wizard.step.root", items);
                break;
            case "blocked":
                result = await dialogs.ShowLockBlockedAsync(
                    DevEngine.Boot(state switch { "advanced" => "rooted", "advancedboot" => "boot", _ => state }),
                    offersUnroot: !state.StartsWith("advanced", StringComparison.Ordinal));
                break;
            case "unverified":
                result = await dialogs.ConfirmLockUnverifiedAsync(
                    DevEngine.Boot(
                        state switch
                        {
                            "left" or "none" => "nodigest",
                            "failed" => "unconfirmed",
                            "bootloader" => "notconnected",
                            _ => state,
                        },
                        state == "left" ? "vendor_boot,dtbo" : null,
                        hasRecord: state != "none"),
                    isOtherMode: state == "bootloader");
                break;
            case "others":
                result = await dialogs.ConfirmUnrootOthersAsync(
                    "init_boot",
                    state switch
                    {
                        "boot" => ["boot"],
                        "firmware" => ["vendor_boot", "dtbo"],
                        _ => ["boot", "vendor_boot"],
                    });
                break;
            case "modem":
                result = await dialogs.ShowSoftbankModemAsync();
                break;
            case "labtag":
                DevEngine.Profile = state switch { "empty" => "nostable", "error" => "offline", _ => "latest" };
                result = (await dialogs.SelectLabTagAsync("261208-LAB"))?.Tag ?? "취소";
                break;
            case "replace":
                var first = dialogs.ConfirmLockUnverifiedAsync(DevEngine.Boot("nodigest"));
                await Task.Delay(3000);
                result = $"둘째 {await dialogs.SelectLabTagAsync(null)}, 첫째 {await first}";
                break;
            case "confirm":
                var target = new DevConfirmTarget();
                _ = state == "changed" ? target.ChangeAsync() : Task.CompletedTask;
                result = await dialogs.ConfirmRunAsync(new ConfirmRequest("adv.flash.confirm.title", "adv.flash.confirm.flash")
                {
                    Fields =
                    [
                        new("adv.confirm.device", new Message("adv.confirm.device.value", new Dictionary<string, object> { ["model"] = "Xperia 1 VI", ["mode"] = "Fastboot" })),
                        new("adv.flash.confirm.partition", new object[] { "init_boot_a", "init_boot_b" }),
                        new("adv.flash.confirm.file", "magisk_patched-30700_ab12C.img") { ToolTip = @"C:\Firmware\magisk_patched-30700_ab12C.img" },
                    ],
                    Notes = state == "risk" ? [new(new Message("adv.flash.confirm.risk"), IsCaution: true)] : [],
                    AgreeKey = state == "risk" ? "adv.flash.confirm.risk.agree" : null,
                    RecheckKey = "adv.confirm.recheck",
                    Target = target,
                });
                break;
            case "language":
                var shown = dialogs.ShowMissingDependenciesAsync(
                    "common.wizard.step.root", [new("deps.item.adb.name", IsBundled: false, NeedsReboot: false)]);
                foreach (var language in new[] { "en-US", "ja-JP", "ko-KR" })
                {
                    await Task.Delay(3000);
                    App.Current.Strings.SetLanguage(language);
                }

                result = await shown;
                break;
        }

        ResultText.Text = $"{name}: {result}";
    }

    private sealed class DevConfirmTarget : IConfirmTarget
    {
        public event EventHandler? Changed;

        public bool IsUnchanged { get; private set; } = true;

        public async Task ChangeAsync()
        {
            await Task.Delay(1500);
            IsUnchanged = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
