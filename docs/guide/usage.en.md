# User guide

[한국어](usage.md) | **English** | [日本語](usage.ja.md)

This guide explains how to prepare for and apply the VoLTE patch with SONY VoLTE Patch Tools. For an introduction to the program and license information, see the [README](../../README.en.md).

The screenshots were taken in dark mode, and the devices and versions shown are examples.

> [!WARNING]
> - Unlocking the bootloader or locking it again erases all data on the Xperia. Back up your data before you start.
> - According to Sony, unlocking the bootloader may void your device and carrier warranties. You will no longer receive official software updates, and some features, such as advanced camera functions, may be affected. Read [Sony's page on unlocking](https://developer.sony.com/open-source/aosp-on-xperia-open-devices/get-started/unlock-bootloader) before you unlock.
> - If you lock the bootloader while the device is rooted, it may not boot. Always unroot the device before locking.
> - This program is not perfect. Using it may damage your device or corrupt your data, and the developer is not responsible for any problems that occur.

## Contents

- [Before you start](#before-you-start)
- [Differences by model](#differences-by-model)
- [Installation](#installation)
- [How to use](#how-to-use)
- [More features](#more-features)
- [Troubleshooting](#troubleshooting)
- [CLI and skill](#cli-and-skill)
- [Moving to a new version](#moving-to-a-new-version)

## Before you start

- A PC with an Intel or AMD processor running Windows 10 (22H2) or Windows 11, and administrator rights. ARM PCs are not supported.
- A USB cable that supports data transfer
- An Xperia with sufficient battery charge
- **Stock firmware that matches** the current build number of the Xperia. It is used for rooting and unrooting. To learn how to download it, see the [guide to using XperiFirm](https://cafe.naver.com/x1smart/618258) (Korean).
- **OMD registration** with your carrier. You need this to use VoLTE, and it is separate from the patch. See the [guide to OMD registration by carrier](https://cafe.naver.com/x1smart/612037) (Korean).

On the Xperia, tap **Build number** in **Settings > About phone** repeatedly to enable Developer options, then turn on **USB debugging** in **Developer options**. To unlock the bootloader, you must also turn on **OEM unlocking**.

The bootloader cannot be unlocked on models sold by Japanese carriers or on U.S. models sold factory-unlocked. On the Xperia 1 V, 5 V, 10 VI and earlier models, you can try [temporary rooting with a kernel vulnerability](https://cafe.naver.com/x1smart/617759) (Korean).

On a temporarily rooted device, the bootloader is still locked, and root access is removed when the device reboots. Therefore, skip steps 1 and 2 of the VoLTE patch and do **only step 3 (EFS patch)**. You do not need to unroot the device or lock the bootloader, so select **Skip** at step 4. Step 5 is skipped too and the patch finishes. In step 3, the program applies the VoLTE activation settings and then reboots the device. It is fine that root access is removed at that point. If the device reboots before that, or if you want to run the EFS patch again, repeat the temporary rooting first. **Do not flash a boot image to a device with a locked bootloader.**

## Differences by model

| Model | What else you need to do |
| --- | --- |
| Xperia 1 II, 5 II, PRO | These models have a separate modem chip, and we could not confirm that the EFS files are uploaded to the correct modem. Until this is confirmed, we do not recommend the EFS patch |
| Models from the Xperia 1 III, 5 III and 10 III generation or earlier, and the PRO-I | After the EFS patch, [turn on VoLTE in the Pixel IMS app](#set-up-pixel-ims) |
| Xperia 1 IV, 5 IV | [Flash the SoftBank modem](#prepare-the-softbank-modem-for-the-xperia-1-iv-and-5-iv) first. Turn on **Fixed patch (1 IV and 5 IV)** during the EFS patch |
| Xperia 1 VIII | If VoLTE does not turn on with U+, turn roaming on and then off again |

So far, we have verified the process only on the Xperia 1 VIII: rooting, EFS patching, unrooting and then VoLTE calls on both SIMs. **We have not yet verified unlocking or locking the bootloader with this program on a real device of any model.** For other models, the program follows methods known in the community, and verification is still in progress.

## Installation

1. Download the zip file from the [download page](https://cafe.naver.com/x1smart/618260) (Korean) or [GitHub Releases](https://github.com/hanabi-flex/sony-volte-patch-tools/releases). Versions with `-dev` in the version number are for testing. The file whose name ends in `-cleanup.zip` is a [cleanup tool for sony-volte v0.1](#if-you-used-the-old-tool), so you do not need it to install this program. You do not need the `.json` files either. They are templates for [creating a translation file](translate.en.md).

   To see the SHA-256 of the file, run the command below in PowerShell. Change the file name to that of the file you downloaded, and check that the result matches the value given where you downloaded it. Uppercase and lowercase letters do not matter.

   ```powershell
   Get-FileHash "$HOME\Downloads\SonyVoLTE.zip" -Algorithm SHA256 | Format-List
   ```

2. Right-click the zip file and open **Properties**. If **Unblock** appears at the bottom, select it, then select **OK**. If it does not appear, just continue.
3. Extract the zip file to a **path whose folder names contain only English letters and digits**, such as `C:\SonyVoLTE`. Do not run the program from inside the zip file.

   Other accounts on the PC can also change the files in `C:\SonyVoLTE`. If several people use the PC, extract to a folder that other accounts cannot write to. If the path of your user folder (`C:\Users\<username>`) contains only English letters and digits, you can extract it there.

4. Run `SonyVoLTE.exe`, which is at the top level of the extracted folder. If a SmartScreen warning appears, select **More info > Run anyway**.

   `SonyVoLTE.exe` does not run if you move only that file to another place. Keep the folder as it is, and create a shortcut if you want to run the program from the desktop.

5. Read the warning and agree to it.

> [!NOTE]
> If **Smart App Control** is turned on in Windows 11, it blocks the program from running. This is because the program is not digitally signed, and Smart App Control has no setting to allow individual programs. You can check its status in **Windows Security > App & browser control**. Turning it off also stops it from blocking other unsigned programs, and on some Windows versions you may have to reset the PC to turn it on again. Decide for yourself whether to turn it off.

There is no separate installation process. Settings, task history and modem data backups are saved in the `data` folder inside the program folder.

### If you used the old tool

A PC on which you used the old tool (sony-volte v0.1) may still have the drivers and programs it installed. You can leave them. To remove them, download the file whose name ends in `-cleanup.zip` from [GitHub Releases](https://github.com/hanabi-flex/sony-volte-patch-tools/releases) and run the cleanup tool. **The old tool will no longer work after removal.** We recommend doing this before installing the required programs for SONY VoLTE Patch Tools.

1. Check and extract the downloaded file in the same way as in steps 1 to 3 above.
2. Disconnect the Xperia from the PC. Drivers of connected devices are not removed.
3. Run `이전 도구 정리.bat`. When the User Account Control (UAC) prompt appears, select **Yes**.
4. Check the items it found and enter `Y` only for the items you want to remove. If another program or device uses an item, or you are not sure, enter `N`.
5. When it finishes, restart the PC.

The cleanup tool can remove the following:

- Drivers whose files are identical to those bundled with the old tool. The cleanup tool asks separately about drivers not used by any device and drivers for disconnected devices. You cannot choose drivers one by one.
- The old tool's ADB in `C:\adb` and its entry in the system PATH. If a different version of ADB is there, it is kept.
- .NET SDK 5.0.408, Python 3.12.4 and QPST 2.7.496

The Sony flash mode driver may also be removed. If newflasher cannot find the device later, enter `Y` at the first newflasher prompt to create the driver installer, then run the installer.

Before removing drivers, the tool backs them up to a folder whose name starts with `Cleanup backup` (`정리 백업` if the tool is shown in Korean), in the same folder as the batch file. To restore them, replace `<backup folder>` in the command below with the path of that folder and run it in a terminal opened as administrator. ADB and programs are not backed up.

```powershell
pnputil /add-driver "<backup folder>\Driver\*.inf" /subdirs /install
```

## How to use

### 1. Install required programs

On the main screen, select **Install required programs**. The items that need to be installed are selected automatically, so select **Install**, and when the User Account Control (UAC) prompt appears, select **Yes**.

![Required programs installation screen](../images/en/dependencies.png)

### 2. Download the EFS profile

Under **EFS profile information** on the main screen, select **Check for updates**, and if there is a new version, select **Update**. Unless you have a specific reason not to, use **Stable** as the update channel.

### 3. VoLTE patch

Select **VoLTE patch** on the main screen to go through five steps in order. For steps you have already completed, select **Skip**.

> [!IMPORTANT]
> Do not disconnect the USB cable while a task is in progress unless the program tells you to. During the EFS patch, connect only the Xperia you are working on to the PC.

#### Step 1: Unlock bootloader

Get an unlock code from the Sony unlock code site and enter it to unlock the bootloader. **This erases all data on the Xperia.** After unlocking, finish the initial setup and turn USB debugging on again.

![Unlock bootloader screen](../images/en/unlock.png)

#### Step 2: Root

1. Select the partition for your model. Use `init_boot` for the 1 V and later 1 series models, the 5 V and later 5 series models, and the 10 VII and later 10 series models. Use `boot` for all other models, including the 10 V and 10 VI. The partition of the 10 VII and 10 VIII has not been verified yet, so first make sure that the stock firmware contains an `init_boot*.sin` file.
2. Select the `init_boot*.sin` or `boot*.sin` file from the stock firmware that matches the current build number of the Xperia. The program converts it to an img file, copies it to the Xperia and installs Magisk.
3. Patch the image in the Magisk app on the Xperia. For details, see the [guide to patching an image with Magisk](https://cafe.naver.com/x1smart/618261) (Korean).
4. When patching is complete, select **Copy from device**. The program finds the patched `magisk*.img` file in the `Download` folder of the Xperia, copies it to the PC and selects it. You do not need to change the USB connection mode, and the files on the Xperia are not deleted.
   - If there are multiple files, the program copies the most recent one patched from the image converted in step 2. If all of them were patched from other images, nothing is copied. Patch the converted image in the Magisk app, then select **Copy from device** again.
   - If the program cannot determine which file to use, a list appears. Select the file patched for the firmware version currently on the Xperia, then select **Copy**. If you just patched the image, look for the most recently modified file.
   - If **Check the copied file** appears, check the file name and when the file was last modified to make sure that it is the file you just patched.
   - To select the file yourself, copy the `magisk*.img` file to the PC, then select it with **Browse**.
5. Select **Next** to flash the patched image and reboot.

Do not delete the converted stock image, because it is used again for unrooting.

![Screen for selecting the patched file](../images/en/root-patch.png)

#### Step 3: EFS patch

1. Select the carrier you use for each SIM slot. Leave slots you do not use set to **Do not patch**.

   ![Carrier selection screen](../images/en/efs-carrier.png)

2. Check the changes to be applied and select **Next**. If a root access prompt appears on the Xperia, allow it. Magisk 31.1 or later does not show this prompt, so tap **+** in **Superuser** in the Magisk app and add **Shell**.
3. The program backs up the modem data, then opens the diagnostic port and uploads the EFS files.

   ![Screen showing a completed EFS upload](../images/en/efs-done.png)

4. Select **Next**, then disconnect and reconnect the USB cable as instructed on the screen. Once the cable is reconnected, the program applies the VoLTE activation settings and reboots the device.
5. On the Xperia, turn on **VoLTE calling** in **Settings > Network & internet > SIMs**, then place a call to check that it works. If the 5G or 4G connection is maintained during the call, VoLTE is working.

If VoLTE does not work, check your OMD registration and run the EFS patch again **before unrooting**.

> [!CAUTION]
> The modem data backup (`data\backup`) contains information unique to your device. Do not send it to other people or post it on the internet.
>
> This program has no function to restore the backup, and we have not verified any way to restore it. Never write a backup from another device.

#### Step 4: Unroot

This step flashes the stock image to remove root. Your data is not erased. To keep the device rooted, skip this step. If you skip it, the program also skips locking the bootloader.

#### Step 5: Lock bootloader

This step locks the bootloader again. **This erases all data on the Xperia once more.** To keep the bootloader unlocked, skip this step.

Before locking, the program checks whether the device booted with the stock image, and does not lock the bootloader if the boot image is not stock. On some models this cannot be checked, so do not lock the bootloader unless you are sure that unrooting is complete.

Locking the bootloader with this program has not been verified on a real device yet. The EFS patch remains after the bootloader is locked. Make sure that VoLTE works before you lock it.

### Set up Pixel IMS

On models from the Xperia 1 III, 5 III and 10 III generation or earlier, and on the PRO-I, you must turn on VoLTE in the Pixel IMS app. Instructions appear during the VoLTE patch, and you can also do this separately in **Other tools > Set up Pixel IMS**.

We verified that the apps install and open on the Xperia 1 VIII, but we have not yet verified that VoLTE turns on for the models that need this setup.

1. Select **Install and activate**. The program downloads and installs Shizuku and Pixel IMS from GitHub, starts the Shizuku service, and opens Pixel IMS on your Xperia.
2. Allow Pixel IMS to use Shizuku. If the permission prompt does not appear, tap the refresh icon in the upper-right corner. If the prompt still does not appear, grant Pixel IMS access in the Shizuku app.
   1. On the Xperia, open the Shizuku app and tap **Tap to manage authorized apps**.
   2. In the list of apps, turn on **Pixel IMS**.
   3. Close Pixel IMS from the recent apps screen, then open it again. If your SIM does not appear at the bottom of the screen, tap the refresh icon in the upper-right corner.
3. At the bottom of the Pixel IMS screen, select the SIM you use. On the **SIM Config** screen, turn on **Enable VoLTE**. If you use two SIMs, turn it on for each.

Locking the bootloader erases the data, so you must do this setup again afterward.

![Set up Pixel IMS screen](../images/en/pixel-ims.png)

### Prepare the SoftBank modem for the Xperia 1 IV and 5 IV

On these two models, you must flash the modem (`modem`, `dsp`) from the SoftBank firmware for the same model before the EFS patch.

Flashing this modem and using the fixed patch have not yet been verified on either model.

1. Update the Xperia to the latest firmware. This is because XperiFirm only offers the latest firmware for each Android version. If the device is already rooted, you must root it again after the update.
2. In XperiFirm, download the SoftBank firmware that has the **same Android version as the one installed on your Xperia**. The SoftBank model number is `A201SO` for the 1 IV and `A204SO` for the 5 IV.
3. Make a copy of the downloaded firmware folder, then select the copy in **Other tools > Prepare manual update**.
4. newflasher is not included in the program. Download the [newflasher zip file](https://xdaforums.com/t/tool-newflasher-xperia-command-line-flasher.3619426), then select it with **Browse** in the **Prepare newflasher** row.
5. Select **Keep only modem images (modem, dsp) and delete everything else (use on a copy of the folder)** and **Prepare newflasher**, then select **Prepare**. In the confirmation window, check that the selected folder is the copy you made, then select **Delete all**.
6. Flash the modem as described in the [guide to using newflasher](https://cafe.naver.com/x1smart/618259) (Korean). After flashing, check that the camera and sound work normally.

When you select the carrier in the EFS patch, turn on **Fixed patch (1 IV and 5 IV)**. Once the fixed patch is applied, international roaming will no longer work, and the changes already applied remain even if you turn this option off later.

![Prepare manual update screen](../images/en/manual-update.png)

The option that keeps only the modem images is at the bottom of the screen. Scroll down to see it.

![Prepare manual update screen, scrolled down](../images/en/manual-update-modem.png)

## More features

### Advanced mode

Run only the tasks you need. You can reboot, unlock or lock the bootloader, flash img files, open the diagnostic port, upload EFS, apply the VoLTE activation settings and convert sin → img.

**Reboot** also shows the **Boot slot** (A or B) of the connected device. This is for information only, and the program cannot change the slot.

![Advanced mode screen](../images/en/advanced.png)

### Firmware updates

Updating the firmware with `modem` included resets the VoLTE patch. To update while keeping the patch, exclude `modem*.sin` and `dsp*.sin` in **Other tools > Prepare manual update**, then update with newflasher.

### Use another language

If you add a translation file, the program can also be shown in languages other than Korean, English and Japanese. To learn how to get a template and translate it, see [Creating a translation file](translate.en.md).

## Troubleshooting

| Symptom | Solution |
| --- | --- |
| The device is not recognized | Check the USB cable and USB debugging, then reconnect the cable. Also check that the required drivers are installed. |
| The diagnostic port is not recognized | Change the USB connection mode of the Xperia to **File transfer (MTP)**, then change it back to **No data transfer**. |
| Root access could not be confirmed | Check that **Shell** is allowed in **Superuser** in the Magisk app. If it is not listed, tap **+** to add it. |
| The EFS upload was only partially completed | Before unrooting, change the USB connection mode of the Xperia to **File transfer (MTP)**, change it back to **No data transfer**, then select **Try again** to retry the EFS upload for the SIM slot whose upload was not completed. |
| VoLTE does not turn on after patching | Check your OMD registration and [Differences by model](#differences-by-model). |
| Flashing failed | Do not reboot. Reconnect the USB cable, then select **Try again** so that the image is written to both boot slots (A and B). |
| The device does not boot | See the [guide to recovery with newflasher](https://cafe.naver.com/x1smart/618259) (Korean). |
| `adb.exe` is still running after you close the program | ADB started by the program is stopped when you close the program. It is left running if another program is using it, if you selected a different ADB in Settings, or if you used only the CLI. |

### Asking for help

Ask on the [download page](https://cafe.naver.com/x1smart/618260) (Korean) or in [GitHub Issues](https://github.com/hanabi-flex/sony-volte-patch-tools/issues).

Select the task in **Task history**, select **Export log**, and attach only the saved file. The unlock code is not saved, and the serial number, IMEI and PC username are masked when the log is saved. Check the contents before you attach the file.

Do not upload files from the `data` folder. When you post a screenshot or CLI output, hide the serial number.

![Task history screen](../images/en/history.png)

## CLI and skill

You can run the same tasks with commands or have an AI agent do them. The CLI and skill are optional if you only want to apply the VoLTE patch.

- [CLI user guide](cli.en.md)
- [Skill user guide](skill.en.md)

## Moving to a new version

If a new version is available when you start the program, a message appears. Select **Update** to download the new version. The program then closes and restarts as the new version. Your settings, task history, modem data backups and any translation files you added are kept. You can also check for updates and install them in **Settings > About**.

- Before you update, close the CLI and any other programs that are using files in the program folder.
- If you use the skill, copy the `skills\sony-volte` folder to the skills folder of your AI agent again after the update.

### Moving manually

Version 1.0-dev4 and earlier cannot update themselves. If you use one of these versions, or if the update fails, move to the new version manually.

1. Extract the new version to a new folder.
2. Copy the `data` folder from the previous program folder to the new folder. This carries over your settings, task history and modem data backups.
3. If you have [translation files you added yourself](translate.en.md#when-you-move-to-a-new-version), copy only those files from the `lang` folder of the previous program folder to the `lang` folder of the new one. Do not copy the included `ko-KR.json`, `en-US.json` and `ja-JP.json` files.
4. If you use the skill, copy the `skills\sony-volte` folder from the new version to the skills folder of your AI agent again.

Before you delete the previous folder, check that the modem data backups in `data\backup` were copied to the new folder.
