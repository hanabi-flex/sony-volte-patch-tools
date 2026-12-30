# Skill user guide

[한국어](skill.md) | **English** | [日本語](skill.ja.md)

The skill is a file that tells AI agents how to use the SONY VoLTE Patch Tools [CLI](cli.en.md). With the skill installed, you can ask an AI agent to do tasks in your own words instead of entering commands yourself.

You need an AI agent that can run commands on the PC and supports skills. You do not need the skill if you only want to apply the VoLTE patch.

## Before you start

- First install the drivers and ADB from the **Install required programs** menu of the program.
- Turn on USB debugging on the Xperia, connect it to the PC, then approve the USB debugging prompt that appears on the Xperia.
- Unlock and lock the bootloader yourself in the program instead of leaving it to the agent.

## Installation

1. In the program, go to **Settings > Skill** and select **Open folder**. File Explorer opens inside the `sony-volte` folder, so go up one level to the `skills` folder.

   ![Skill screen in Settings](../images/en/settings-skill.png)

2. Copy the entire `sony-volte` folder to the skills folder of the AI agent you use. For Claude Code, the skills folder is `%USERPROFILE%\.claude\skills`. You can open it by entering that path in the File Explorer address bar. If the folder does not exist, create it. For other agents, see the instructions for that agent.

3. In **Settings > CLI**, select **Copy path** and give the path of the CLI executable to the agent, or [add the `cli` folder to PATH](cli.en.md#how-to-run-the-cli).

After you update the program, copy the `sony-volte` folder from the new version again so that the skill matches the program version.

## Example requests

- Show me the details of the connected Xperia. The CLI is at `D:\SonyVoLTE\cli\sonyvolte.exe`.
- Check whether all required programs are installed.
- Before uploading SKT EFS to SIM slot 1, show me only the execution plan.
- I unrooted the device. Check whether it booted with the stock image.
- Look at the history of the task that just failed and tell me the cause.

For tasks that change the device or PC, the agent shows you the execution plan first and runs the task only after you approve it.

## Precautions

- Before you approve the execution plan, check the target device, the carrier and the SIM slot yourself. Also check whether the task will erase any data.
- Do not set the agent to run all commands without asking.
- What the agent reads may be sent to its AI service. The device list and device information show the full serial number.
- Do not enter the unlock code in the AI chat.
- If the agent tries to lock the bootloader with `--allow-unverified`, do not approve it. This option allows the bootloader to be locked even if it is not possible to check whether the device booted with the stock image.
- Do not disconnect the USB cable or close the agent while a task is in progress.
- AI agents can give incorrect guidance. Do not approve a task you do not understand.

If you have a problem, see [Troubleshooting](cli.en.md#troubleshooting) in the CLI user guide.
