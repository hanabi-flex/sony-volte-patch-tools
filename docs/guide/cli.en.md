# CLI user guide

[한국어](cli.md) | **English** | [日本語](cli.ja.md)

This guide explains how to use the features of SONY VoLTE Patch Tools from the command line. You do not need the CLI if you only want to apply the VoLTE patch. You can do the same work in the **VoLTE patch** menu of the program.

To use the CLI through an AI agent, see the [Skill user guide](skill.en.md).

## Contents

- [Before you start](#before-you-start)
- [How to run the CLI](#how-to-run-the-cli)
- [Basic usage](#basic-usage)
- [Common commands](#common-commands)
- [EFS upload and VoLTE activation](#efs-upload-and-volte-activation)
- [Check whether the device booted with the stock image after unrooting and before locking](#check-whether-the-device-booted-with-the-stock-image-after-unrooting-and-before-locking)
- [Troubleshooting](#troubleshooting)

## Before you start

- Keep the program folder at a path whose folder names contain only English letters and digits, such as `D:\SonyVoLTE`.
- First install the drivers and ADB from the **Install required programs** menu of the program.
- Turn on USB debugging on the Xperia, connect it to the PC, then approve the USB debugging prompt that appears on the Xperia.
- Root access is required for the EFS upload and VoLTE activation.

> [!WARNING]
> - Unlocking or locking the bootloader erases all data on the Xperia. We have not yet verified unlocking or locking with this program on a real device.
> - Flashing images and uploading EFS can also cause boot or network problems if done incorrectly, so be sure to check the execution plan.
> - If you lock the bootloader while the device is rooted, it may not boot. Always unroot the device first.

## How to run the CLI

1. In the program, go to **Settings > CLI** and select **Copy path**.

   ![CLI screen in Settings](../images/en/settings-cli.png)

2. Open PowerShell and enter the following. Put the path you copied inside the quotation marks.

   ```powershell
   Set-Alias sonyvolte "D:\SonyVoLTE\cli\sonyvolte.exe"
   ```

3. Check the version and the full list of commands.

   ```powershell
   sonyvolte version
   sonyvolte --help
   ```

You must enter `Set-Alias` again each time you open a new PowerShell window. To avoid this, add the `cli` folder to PATH.

1. In the Windows Start menu, search for **environment variables** and open **Edit environment variables for your account**.
2. Under the user variables, edit **Path** and add the path of the `cli` folder, such as `D:\SonyVoLTE\cli`.
3. Restart PowerShell and your AI agent.

## Basic usage

### Check the plan before running

For commands that change the device or PC, add `plan` right after `sonyvolte` to show only the plan without running anything.

```powershell
sonyvolte plan device reboot --to bootloader
```

Even without `plan`, the command shows the plan first and asks whether to continue. It proceeds only if you enter `y`. However, some commands that do not change the device, such as converting sin → img or changing settings, run right away without asking.

### Common options

| Option | Description |
| --- | --- |
| `--serial SERIAL` | Specify the target device by serial number, for commands that work with a device |
| `--json` | Print the result as one line of JSON |
| `--events` | Print progress and the result as JSON Lines |
| `--timeout SECONDS` | Set a time limit. `0` means no limit. Cannot be used with commands that start with `run` |
| `--lang LOCALE` | Set the output language: `ko-KR`, `en-US`, `ja-JP` or the language code of a [translation file you added](translate.en.md) |
| `--yes` | Run right away without asking, for commands that ask for confirmation. Use this only if you have checked the plan first |

If you use `--json` or `--events` without `--yes` on a command that asks for confirmation, it ends with exit code 3 without asking or running anything. Check the plan, then run the command again with `--yes`.

### Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Completed |
| 1 | Failed |
| 2 | Partially applied |
| 3 | User confirmation or action required |
| 4 | Canceled |
| 5 | Invalid command or value |

In PowerShell, you can check the exit code with `$LASTEXITCODE` right after running a command.

## Common commands

| Task | Command |
| --- | --- |
| List connected devices | `sonyvolte devices list` |
| Device information | `sonyvolte devices info` |
| Check required programs | `sonyvolte dependencies check` |
| Check root access | `sonyvolte root check` |
| Before unrooting, check for partitions that are not stock | `sonyvolte boot inspect` |
| Check whether the device booted with the stock image | `sonyvolte boot check` |
| Reboot to Android | `sonyvolte device reboot --to system` |
| Install an APK | `sonyvolte apk install --file "D:\Files\app.apk"` |
| Convert sin → img | `sonyvolte firmware convert-sin --input "D:\FW\init_boot.sin" --output "D:\FW"` |
| Optimize apps after an update | `sonyvolte tools optimize-apps` |
| Install and activate Pixel IMS | `sonyvolte tools pixelims-setup` |
| List task history | `sonyvolte history list` |
| Check for a new version of the program | `sonyvolte update check` |
| Update the program | `sonyvolte update install` |

The file paths are examples, so replace them with your actual paths. You can find the other commands with `sonyvolte --help`.

To unlock the bootloader from the CLI, you must provide the unlock code in a specific JSON format. We recommend unlocking and locking in the program instead.

In the output of `sonyvolte devices list --json`, `slot` is the boot slot of the device (`a` or `b`), or `null` if it could not be read. If you add `--no-slot`, the slot is not read from devices in Bootloader or Fastboot mode. There is no command to change the slot.

### Copy the file patched with Magisk

Run this after you patch the image in the Magisk app on the Xperia. The command finds the `magisk*.img` file in the `Download` folder of the Xperia and saves it to the folder specified with `--to`. For `--stock`, specify the original, unpatched stock image.

```powershell
sonyvolte files pull-patched --stock "D:\FW\init_boot.img" --to "D:\FW"
```

- You do not need to change the USB connection mode, and the files on the Xperia are not deleted. If the folder on the PC already has a file with the same name, it is overwritten without asking.
- If there are multiple files, the command copies the most recent one patched from the image specified with `--stock`. If all of them were patched from other images, nothing is copied. If no file matches and there is exactly one file whose source image cannot be identified, the command copies that file.
- If the right file could not be determined, the command lists the files and ends with exit code 5 without saving anything. From the list, find the file patched for the firmware version currently on the Xperia, and specify it with `--name`.

  ```powershell
  sonyvolte files pull-patched --name "magisk_patched-30700_ab12C.img" --to "D:\FW"
  ```

If you use `--stock` together with `--json`, `stockMatch` in the result shows whether the file was patched from that image. It is `true` if the file was patched from that image and `false` if it was patched from another image. If it is `null`, this could not be checked, so make sure that it is the right file before flashing. For a file on the PC, use the command below.

```powershell
sonyvolte image inspect --file "D:\FW\magisk_patched-30700_ab12C.img" --stock "D:\FW\init_boot.img" --json
```

## EFS upload and VoLTE activation

This example is for an Xperia that is already rooted and uses SKT in SIM slot 1 and KT in SIM slot 2.

> [!IMPORTANT]
> On the Xperia 1 IV and 5 IV, you must flash the SoftBank modem before uploading EFS, and add the fixed patch option `--fixed 1,2` to the commands in steps 3 and 4. If you use only one SIM, enter only the slot you use, such as `--fixed 1`. Once the fixed patch is applied, international roaming will no longer work. This method has not yet been verified on either model. To learn how to prepare, see the [User guide](usage.en.md#prepare-the-softbank-modem-for-the-xperia-1-iv-and-5-iv).
>
> On the Xperia 1 II, 5 II and PRO, we could not confirm that the EFS files are uploaded to the correct modem. Until this is confirmed, we do not recommend uploading EFS.

1. Download the latest EFS profile and note its commit hash.

   ```powershell
   sonyvolte patches update
   sonyvolte patches status
   ```

2. Connect only the Xperia you are working on to the PC, then check the device connection and root access. The upload fails if other devices are also connected. You must grant root access to **Shell** in Magisk. If no root access prompt appears, tap **+** in **Superuser** in the Magisk app and add **Shell**.

   ```powershell
   sonyvolte devices list
   sonyvolte root check
   ```

3. Check the execution plan. Replace `COMMIT` with the full 40-character commit hash from step 1.

   ```powershell
   sonyvolte plan run efs --sim1 SKT --sim2 KT --commit COMMIT
   ```

   For the carrier, enter `SKT`, `KT` or `LGU` (U+). If you use only one SIM, include only the option for the slot you use.

4. Upload EFS. The command backs up the modem data, opens the diagnostic port, uploads the EFS files and restores the original diagnostic port setting, in that order. Do not disconnect the USB cable until it finishes.

   ```powershell
   sonyvolte run efs --sim1 SKT --sim2 KT --commit COMMIT
   ```

5. If the upload finishes with the result "Completed", apply the VoLTE activation settings and reboot.

   ```powershell
   sonyvolte run volte --close-diag --reboot-after
   ```

6. On models from the Xperia 1 III, 5 III and 10 III generation or earlier, and on the PRO-I, run the command below. It installs Shizuku and Pixel IMS, starts the Shizuku service, then opens Pixel IMS on the Xperia. Then allow Pixel IMS to use Shizuku (if the permission prompt does not appear, see step 2 of [Set up Pixel IMS](usage.en.md#set-up-pixel-ims)), and turn on **Enable VoLTE** on the **SIM Config** screen for the SIM you use. Skip this step on other models.

   ```powershell
   sonyvolte tools pixelims-setup
   ```

7. On the Xperia, turn on **VoLTE calling** in **Settings > Network & internet > SIMs**, then check that calls are made over VoLTE. To use VoLTE, you must complete OMD registration with your carrier separately from the patch. See the [guide to OMD registration by carrier](https://cafe.naver.com/x1smart/612037) (Korean).

> [!CAUTION]
> The modem data backup is saved in `data\backup` in the program folder. It contains information unique to your device, so do not send it to other people or post it on the internet. Deleting the program folder also deletes the backup, so copy it somewhere else before you delete the folder or move to a new version.
>
> This program has no function to restore the backup, and we have not verified any way to restore it. Never write a backup from another device.

## Check whether the device booted with the stock image after unrooting and before locking

1. Before unrooting, run the command below. It shows the partitions that are not stock and saves the reference values (hashes) of the stock images on the PC for comparison after unrooting. It requires root access, so you cannot run it after unrooting.

   ```powershell
   sonyvolte boot inspect
   ```

2. After unrooting and rebooting, check whether the device booted with the stock image. The command waits up to 180 seconds for the device to boot.

   ```powershell
   sonyvolte boot check --wait 180
   ```

3. To lock the bootloader from the CLI, use the command below while the device is running Android. Before locking the bootloader, the CLI checks again whether the device booted with the stock image, and does not lock the bootloader if the image is not stock or this cannot be checked.

   ```powershell
   sonyvolte run lock --reboot-first --reboot-after
   ```

> [!WARNING]
> On some models, it is not possible to check whether the device booted with the stock image. If you add `--allow-unverified`, locking proceeds even if this could not be checked. Locking the bootloader while the boot image is not stock may prevent the device from booting, so use this option only when you are sure that unrooting is complete. If the boot image is confirmed to be non-stock, the CLI does not lock the bootloader even with this option.

## Troubleshooting

| Symptom | Solution |
| --- | --- |
| No connected device could be detected | Check the USB cable and USB debugging, then reconnect the cable. |
| Multiple devices are connected | Find the serial number with `sonyvolte devices list` and specify the device with `--serial`. The EFS upload does not proceed while multiple devices are connected, even if you specify a serial number, so disconnect the other devices. |
| The diagnostic port is not recognized | Change the USB connection mode of the Xperia to **File transfer (MTP)**, then change it back to **No data transfer**. If it is still not recognized, check the driver. |
| The command did not run because confirmation is required | You used `--json` or `--events`, or the environment cannot accept input. Check the plan, then add `--yes`. |
| The bootloader was not locked because the image is not stock | Unroot the device first. If this still happens after unrooting, restore the firmware as described in **Other tools > Restore to stock** in the program. |
| The bootloader was not locked because the program could not check whether the device booted with the stock image | Start Android on the device, connect it, and run step 3 of [Check whether the device booted with the stock image](#check-whether-the-device-booted-with-the-stock-image-after-unrooting-and-before-locking) again. |
| The EFS upload was only partially completed | Before unrooting, follow [Retry the EFS upload for the remaining SIM slot](#retry-the-efs-upload-for-the-remaining-sim-slot). |

### Retry the EFS upload for the remaining SIM slot

1. Change the USB connection mode of the Xperia to **File transfer (MTP)**, then change it back to **No data transfer**.
2. In the task history list, find the history ID of the upload whose result is "Partially applied". It is the value at the beginning of each line.

   ```powershell
   sonyvolte history list
   ```

3. Retry the EFS upload, specifying only the SIM slot whose upload was not completed. This example is for when only SIM slot 2 (KT) failed. Replace `HISTORY_ID` with the ID from step 2, and `COMMIT` with the full 40-character commit hash shown by `sonyvolte patches status`. If you used `--bandset` or `--fixed` the first time, add it again to match the slot you are retrying.

   ```powershell
   sonyvolte run efs --sim2 KT --commit COMMIT --history HISTORY_ID
   ```

4. If the upload finishes with the result "Completed", continue from step 5 of [EFS upload and VoLTE activation](#efs-upload-and-volte-activation).

### Save a log for support

Find the ID of the task in the task history list, then save the log to a file. Replace `HISTORY_ID` with that ID.

```powershell
sonyvolte history list
sonyvolte history export HISTORY_ID --output "$HOME\sonyvolte-log.txt"
```

The file is saved in your user folder (`$HOME`, for example `C:\Users\<username>`). If a file with the same name exists, it is overwritten.

The unlock code is not saved, and the serial number, IMEI and PC username are masked when the log is saved. Check the contents before you attach the file to a support request. If you post a screenshot or copied text from PowerShell, hide the serial number yourself. For support options, see [Asking for help](usage.en.md#asking-for-help) in the user guide.
