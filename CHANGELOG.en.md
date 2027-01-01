# Changelog

[한국어](CHANGELOG.md) | **English** | [日本語](CHANGELOG.ja.md)

Changes in each version, newest first. Versions with `-dev` in the version number are test versions released before the final version.

## [1.0-dev5](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/tag/1.0-dev5) - 2027-01-02

### Added

- You can now update from within the program. If a new version is available when you start the program, a message appears. Select **Update** to download it and restart as the new version. Your settings, task history and modem data backups are kept. Version 1.0-dev4 and earlier do not have this feature, so you need to [move to this version manually](docs/guide/usage.en.md#moving-manually).
- An `About` screen in Settings. It shows the program version and links to the GitHub repository and open-source licenses, and lets you check for updates and install them.
- CLI: the `update check` and `update install` commands. See the [CLI guide](docs/guide/cli.en.md) for details.

## [1.0-dev4](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/tag/1.0-dev4) - 2027-01-01

The program works the same as 1.0-dev3.

### Changed

- The agreement and the bootloader unlock introduction now say that you do not need to unlock the bootloader if you use temporary rooting. Because the agreement changed, the program asks you to agree again the first time you run it.
- The bootloader unlock and rooting introductions now explain more precisely when the device will no longer boot: when you flash a patched boot image without unlocking the bootloader first.
- Improved the English and Japanese text in the program and guides, and the English text in the cleanup tool.

## [1.0-dev3](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/tag/1.0-dev3) - 2026-12-31

### Added

- A `Copy from device` button on the screen where you select the patched file during rooting. It copies the patched `magisk*.img` file from the Download folder on the device, so you do not need to change the USB connection mode or copy the file yourself. If there are multiple files, it looks for the one patched from the image you converted, and asks you to choose if it cannot tell.
- The current boot slot is shown on the Reboot screen in Advanced mode.
- A [translation guide](docs/guide/translate.en.md) that explains how to create a translation file and show the program in another language. Korean, English and Japanese templates can be downloaded directly.
- CLI: the `files pull-patched` command, which copies the patched file, and the boot slot in `devices list`. See the [CLI guide](docs/guide/cli.en.md) for details.

### Changed

- Reorganized the folder. After you extract the ZIP file, the top level contains only `SonyVoLTE.exe`, a few documents and a few folders. The other program files are in the `bin` folder. Do not extract over an earlier version. Extract to a new folder, then copy your `data` folder.
- Blank text in a translation file you added is now shown in English instead of being left blank.

### Fixed

- `adb.exe` kept running after the program was closed. The program leaves ADB running if another program is using it.
- Installing or removing ADB under Required programs could also stop another program's ADB instance.

## [1.0-dev2](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/tag/1.0-dev2) - 2026-12-31

The program works the same as 1.0-dev1.

### Added

- A cleanup tool that finds and removes the drivers and programs installed by the old tool (sony-volte v0.1). It is distributed separately from the program, as `SonyVoLTE-1.0-dev2-cleanup.zip`. For instructions, see the [user guide](docs/guide/usage.en.md#if-you-used-the-old-tool).
- This changelog

## [1.0-dev1](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/tag/1.0-dev1) - 2026-12-31

The first public test version.

### Added

- **Install required programs**: install and remove the drivers and ADB needed for patching
- **VoLTE patch**: unlock the bootloader, root, patch EFS, unroot and lock the bootloader, in order
- **Advanced mode**: run only the tasks you need, such as rebooting, flashing images, uploading EFS and converting sin to img
- **Other tools**: optimize after an update, install APKs, activate Shizuku, set up Pixel IMS, prepare a manual update, and view instructions for restoring the stock firmware
- **Task history**: check the results of tasks and export logs for support
- A CLI that runs the same tasks from the command line, and a skill for AI agents
- Screens and user guides in Korean, English and Japanese

### Known limitations

- Unlocking and locking the bootloader have not been verified on a real device of any model.
- On the Xperia 1 II, 5 II and PRO, we do not recommend the EFS patch until we confirm that the EFS files are uploaded to the correct modem.
