# Changelog

[한국어](CHANGELOG.md) | **English** | [日本語](CHANGELOG.ja.md)

Changes in each version, newest first. Versions with `-dev` in the version number are test versions released before the final version.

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
- **Other tools**: optimize after an update, install APKs, activate Shizuku, set up Pixel IMS, prepare a manual update, and a guide to restoring the stock firmware
- **Task history**: check the results of tasks and export logs for support
- A CLI that runs the same tasks from the command line, and a skill for AI agents
- Screens and user guides in Korean, English and Japanese

### Known limitations

- Unlocking and locking the bootloader have not been verified on a real device of any model.
- On the Xperia 1 II, 5 II and PRO, we do not recommend the EFS patch until we confirm that the EFS files are uploaded to the correct modem.
