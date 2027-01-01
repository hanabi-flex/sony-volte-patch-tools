# SONY VoLTE Patch Tools

[한국어](README.md) | **English** | [日本語](README.ja.md)

This is a Windows program that patches Sony Xperia phones so that you can use VoLTE on the Korean carriers SKT, KT and LG U+. The on-screen instructions guide you through unlocking the bootloader, rooting the device, applying the EFS patch, unrooting the device and relocking the bootloader.

![Main screen](docs/images/en/home.png)

The version shown in the image is an example.

> [!WARNING]
> - To apply the VoLTE patch, you must root the device. Unless you use temporary rooting, you must unlock the bootloader first. Unlocking the bootloader or locking it again erases all data on the Xperia.
> - According to Sony, unlocking the bootloader may void your device and carrier warranties. You will no longer receive official software updates, and some features, such as advanced camera functions, may be affected. Read [Sony's page on unlocking](https://developer.sony.com/open-source/aosp-on-xperia-open-devices/get-started/unlock-bootloader) before you unlock.
> - This program is not perfect. Using it may damage your device or corrupt your data, and the developer is not responsible for any problems that occur.

## Main features

| Menu | What you can do |
| --- | --- |
| Install required programs | Install or remove the drivers and ADB required for the patch |
| VoLTE patch | Unlock bootloader → Root → EFS patch → Unroot → Lock bootloader, in order |
| Advanced mode | Run only the tasks you need, such as rebooting, flashing images, uploading EFS and converting sin → img |
| Other tools | Post-update optimization, APK installation, Shizuku activation, Pixel IMS setup, manual update preparation and guidance on restoring to stock |
| Task history | Check the results of tasks you ran and export logs for support |
| Settings | Check tool paths and storage locations, view program information and update the program |

You can also run the same tasks with commands (CLI), or have an AI agent do them using the included skill.

## Supported environments

- **PC**: Windows 10 (22H2) or Windows 11 with an Intel or AMD processor. ARM PCs are not supported.
- **Languages**: Korean, English and Japanese. You can add a [translation file](docs/guide/translate.en.md) to use another language.
- **Models**: Sony Xperia models whose bootloader can be unlocked. Some models require additional steps, so check [Differences by model](docs/guide/usage.en.md#differences-by-model) first.

So far, we have verified the process only on the Xperia 1 VIII: rooting, EFS patching, unrooting and then VoLTE calls on both SIMs. **We have not yet verified unlocking or locking the bootloader with this program on a real device of any model.** For other models, the program follows methods known in the community, and verification is still in progress.

## Download and user guides

- [Download page](https://cafe.naver.com/x1smart/618260) (Sony user community on Naver Cafe, in Korean)
- [GitHub Releases](https://github.com/hanabi-flex/sony-volte-patch-tools/releases): program files for each released version. Versions with `-dev` in the version number are for testing.
- [Changelog](CHANGELOG.en.md): changes in each version
- [User guide](docs/guide/usage.en.md): preparation, installation, VoLTE patch steps and troubleshooting
- [Asking for help](docs/guide/usage.en.md#asking-for-help): where to ask and which file to attach
- [CLI user guide](docs/guide/cli.en.md)
- [Skill user guide](docs/guide/skill.en.md)
- [Creating a translation file](docs/guide/translate.en.md): how to use another language, and translation templates

## Building

### Prerequisites

- 64-bit Windows 10 (22H2) or Windows 11. Run the commands in PowerShell.
- [Git](https://git-scm.com)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 10.0.405 or a later 10.0.4xx version. Visual Studio is not required.
- 64-bit Python 3.12.16 or a later 3.12 version. Use [cpython-3.12.16+20261215-x86_64-pc-windows-msvc-install_only_stripped.tar.gz](https://github.com/astral-sh/python-build-standalone/releases/tag/20261215) from python-build-standalone. The SHA-256 of the file is `51ce1061f62891598a63d3adefd55d4e6381ac82f2d2dbc7fe352511789831da`.

### 1. Get the source

```powershell
git clone https://github.com/hanabi-flex/sony-volte-patch-tools.git
cd sony-volte-patch-tools
```

`main` may contain changes that have not been released yet. To build from the source of a released version, use `git checkout` to select the tag of that version.

Extract the contents of the `python` folder in the Python archive to the `build\python\3.12.16` folder of the repository. The Python setup is complete if `build\python\3.12.16\python.exe` exists. Keep the folder name `3.12.16` even if you use a later 3.12 version, because the commands below and the automated tests use this path.

### 2. Build the app and CLI

```powershell
dotnet publish src/app/SonyVoLTE.App -c Release -o build/app
build\python\3.12.16\python.exe -B src/cli/build.py build/app
```

The build creates the app at `build\app\SonyVoLTE.exe` and the CLI at `build\app\cli\sonyvolte.exe`. The packages required to build the app are downloaded automatically from nuget.org.

### 3. Add the programs used with the app

EfsTools, Magisk, ADB and the drivers are separate from this program, so they are not included in the repository. If you have a released copy of the program, copy the `util` and `필수 프로그램` folders from its folder to `build\app`. To prepare them yourself, follow the steps below.

For EfsTools, build the [modified version](https://github.com/hanabi-flex/EfsTools). Run the commands in the repository folder.

```powershell
git clone https://github.com/hanabi-flex/EfsTools.git ..\EfsTools
git -C ..\EfsTools checkout v0.15
$out = "$PWD\build\app\util\EfsTools"
dotnet publish ..\EfsTools\EfsTools\EfsTools.csproj -c Release -r win-x64 --self-contained true -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=none -o $out
(Get-Content "$out\EfsTools.dll.config" -Raw).Replace('port="COM7"', 'port="auto"') | Set-Content "$out\EfsTools.dll.config" -NoNewline
Copy-Item ..\EfsTools\License.md $out
```

If you do not want to build it, extract the ZIP file from the [EfsTools 0.15 release](https://github.com/hanabi-flex/EfsTools/releases/tag/v0.15), copy the contents of the `EfsTools-0.15` folder to `build\app\util\EfsTools`, and change `port` to `auto` in `EfsTools.dll.config`. Leave out `THIRD-PARTY-NOTICES.txt`, the `licenses` folder and the three files whose names start with `README`. If they are there, `tools/release.py` does not create the release ZIP file.

Download the rest and put them in the folders under `build\app`.

| File to download | Where to put it | What to put there |
| --- | --- | --- |
| `Magisk-v30.7.apk` from [Magisk 30.7](https://github.com/topjohnwu/Magisk/releases/tag/v30.7) | `util` | The APK file, renamed to `Magisk-30.7(30700).apk` |
| [Platform-Tools 35.0.2](https://dl.google.com/android/repository/platform-tools_r35.0.2-win.zip) | `필수 프로그램\platform-tools` | `adb.exe`, `fastboot.exe`, `AdbWinApi.dll`, `AdbWinUsbApi.dll`, `libwinpthread-1.dll`, `NOTICE.txt`, `source.properties` |
| `qud-win-v1.00.95.10_64bit_signed.zip` from [Qualcomm USB driver 1.00.95.10](https://github.com/qualcomm/qcom-usb-kernel-drivers/releases/tag/release-win-v1.00.95.10) | `필수 프로그램\Driver\qud-win-v1.00.95.10` | `qcfilter.inf`, `qcwdfser.inf`, `qcwdfmdm.inf`, `qcwwan.inf`, `qdbusb.inf`, `qcfilter.cat`, `qcwdfserial.cat`, `qcwwan.cat`, `qdbusb.cat`, `filter\amd64\qcusbfilter.sys`, `wdfserial\amd64\qcwdfserial.sys`, `ndis\amd64\qcusbwwan.sys`, `qdss\amd64\qdbusb.sys`. Keep the subfolder structure as it is. |

### Tests

```powershell
dotnet run --project tests/app/SonyVoLTE.Core.Tests
build\python\3.12.16\python.exe -B -X utf8 -m unittest discover -s tests/engine
build\python\3.12.16\python.exe -B -X utf8 -m unittest discover -s tests/cli
```

The tests use sample output instead of a real device, so you do not need to connect an Xperia.

## Source layout

| Folder | Contents |
| --- | --- |
| `src/app` | WinUI 3 app (C#) |
| `src/engine` | Task engine shared by the app and CLI (Python) |
| `src/cli` | Tool that packages the task engine as `sonyvolte.exe` |
| `src/lang`, `src/skills` | Language files for the app, and the skill for AI agents |
| `tests` | Automated tests |
| `docs`, `design` | User guides, and design and implementation materials. For details, see the [development guide](docs/개발%20안내.md) (Korean). |

## License

Copyright (C) 2026 hanabi-flex

You can use, modify and distribute this program under the [GNU GPL version 3](LICENSE). The additional terms are in [NOTICE.txt](NOTICE.txt). This program comes with no warranty of any kind.

When you distribute the original or a modified version, follow the conditions below. This is only a summary to help you understand them. Only the original texts of LICENSE and NOTICE.txt have legal effect.

- Whether you distribute it gratis or for a fee, you must provide the recipients with the complete Corresponding Source for the executable files you distribute, under GPL version 3. You do not need to provide the source code of the Microsoft libraries listed in NOTICE.txt.
- You must include LICENSE, NOTICE.txt and the copyright notices when you distribute it.
- If you distribute a modified version, you must state that you modified it and give the date, and make it clear that it is different from the original version. No trademark rights are granted to use the name of this program for modified versions, so please choose a different name.
- The program icon is not covered by the GPL. If you distribute a program built from modified source code, you must replace the icon with your own.

Each piece of software distributed with this program is covered by its own license, and some Microsoft files are not open source. The list and the licenses are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt). When you distribute a program you built, you must also include this file and the `licenses` folder, and comply with the terms of each license.

EFS profiles are not included in this program and are downloaded from [hellojo011/Xperia_KR_EFS_REPO](https://github.com/hellojo011/Xperia_KR_EFS_REPO).

This is an unofficial program that is not made, endorsed or supported by Sony, Qualcomm, Google, Microsoft or any mobile carrier.
