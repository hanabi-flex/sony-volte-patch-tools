# Creating a translation file

[한국어](translate.md) | **English** | [日本語](translate.ja.md)

This guide explains how to create and add a translation file that shows SONY VoLTE Patch Tools in another language. Korean, English and Japanese are included in the program, so you do not need to add them. To learn how to use the program, see the [user guide](usage.en.md).

A translation file is a single JSON file that contains the text of the program. You can edit it in Notepad, and you do not need to build the program again.

> [!WARNING]
> Take care not to change the meaning of text about erasing data, devices that no longer boot, or locking the bootloader. An incorrect translation could damage a user's device or corrupt their data. When you use a translation file made by someone else, check that this text is correct as well.

## Contents

- [Get a template](#get-a-template)
- [Add a translation file](#add-a-translation-file)
- [How to translate](#how-to-translate)
- [Check the translation file](#check-the-translation-file)
- [How language affects display](#how-language-affects-display)
- [When you move to a new version](#when-you-move-to-a-new-version)
- [Troubleshooting](#troubleshooting)

## Get a template

If you already have the program, copy a file from the `lang` folder in the program folder. Its text matches the version you use exactly.

If you do not have the program, download a file below. Selecting a link saves the file right away. The files are for the version shown in the link address, so some text may differ if your program is a different version.

| Template | File |
| --- | --- |
| Korean | [ko-KR.json](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/download/1.0-dev5/ko-KR.json) |
| English | [en-US.json](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/download/1.0-dev5/en-US.json) |
| Japanese | [ja-JP.json](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/download/1.0-dev5/ja-JP.json) |

The three files have the same structure. Choose the language that is easiest for you to read.

## Add a translation file

This example adds French (`fr-FR`).

1. Copy the template and rename the copy to `fr-FR.json`. The name is a [language code](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/available-language-packs-for-windows) followed by `.json`. Join the language and region with `-`, as in `de-DE` or `zh-CN`. Do not use `_`.

   In File Explorer, turn on **File name extensions** under **View** and make sure the file is named `fr-FR.json`, not `fr-FR.json.txt`.

2. Open the file in Notepad and change `locale` and `displayName` at the top.

   ```json
   {
     "formatVersion": 1,
     "locale": "fr-FR",
     "displayName": "Français",
     "strings": {
       "common.button.ok": "OK",
       "home.app.version": "V{version}"
     }
   }
   ```

   | Item | What to enter |
   | --- | --- |
   | `formatVersion` | The version of the file format. Leave it as `1`. |
   | `locale` | The language code. It must be the same as the file name without `.json`. |
   | `displayName` | The name shown in the language list of the program. It cannot be empty. The list is narrow, so keep the name short. |
   | `strings` | The text to translate |

3. Translate the text in `strings` and save the file. You do not have to translate everything. If you delete an entry or leave its value empty, the program displays the English text.
4. Put the file in the `lang` folder in the program folder.
5. Close the program and run it again, then select the language you added from the language list in the lower-left corner of the main screen.

The program reads translation files only when it starts. If you edit the file, run the program again. If **System language** is selected and you add a file that matches the display language of Windows, the program uses that language the next time you run it.

Do not edit or delete the included `ko-KR.json`, `en-US.json` and `ja-JP.json` files. In particular, `en-US.json` is used to show text that is missing in other languages.

## How to translate

Each line has the form `"name": "text"`. **Translate only the text on the right, and leave the name on the left as it is.**

| Item | Rule |
| --- | --- |
| Names in braces (placeholders), such as `{version}` | A version, device name or other value is inserted here. Do not translate or delete these names. You can change their order in a sentence, but if a name appears once in the template, use it only once. If the names differ from those in the English file, that text is shown in English. |
| `\n` | A line break. Use the same number as in the template. It also separates the status on the first line from the instructions on the second line, so do not move it. Do not press Enter in the middle of the text to break a line. |
| `"`, `\` | To use these in the text, enter `\"` and `\\`. Example: `C:\\SonyVoLTE` |
| Comma at the end of a line | End every entry with a comma except the last one. |
| Comments | You cannot use `//` or `/* */`. |
| Text you do not want to translate | If you delete the line or leave the text empty (`""`), it is shown in English. |
| Words that must stay on one line | Some text contains non-breaking spaces (U+00A0). You can use normal spaces instead. |

Do not translate product and feature names (Xperia, Magisk, VoLTE), file names, commands, or options such as `--serial`. If the name of a button or menu appears in other text, translate it the same way.

There is a lot of text, so start with what you see most often. The first part of the name tells you where the text appears.

| First part of the name | Where it appears |
| --- | --- |
| `home`, `common` | The main screen, and text shared by several screens |
| `deps` | Install required programs |
| `wizard`, `unlock`, `root`, `efs`, `unroot`, `lock`, `done` | VoLTE patch |
| `adv` | Advanced mode |
| `tools`, `history`, `settings` | Other tools, Task history, Settings |
| `cli` | The CLI. You do not need to translate this if you only use the program window. |

## Check the translation file

The program silently omits unreadable translation files from the language list. You do not need to upload your file to an online JSON checker. You can check it on your PC as described below.

First, open PowerShell and go to the program folder. Change the path to where you keep the program.

```powershell
cd "C:\SonyVoLTE"
```

### Check that the file can be read

Run the command below. It only shows the help and does not use the device. Change `fr-FR` to the language code you added.

```powershell
.\cli\sonyvolte.exe --help --lang fr-FR
```

If the help appears, the file can be read. If a message says that `--lang` is invalid, find the mistake as described below.

### Find incorrect or missing text

Paste everything below into the same PowerShell window and press Enter. Change `fr-FR` on the first line to the language code you added. The commands only read the files and do not change them.

```powershell
$locale = 'fr-FR'
& {
    $string = '"((?:[^"\\\x00-\x1F\uFFFD]|\\["\\/bfnrt]|\\u[0-9A-Fa-f]{4})*)"'
    $line = "[{}]|$string\s*:\s*(\{|($string|\d+)\s*(,(?=\s*`")|(?=\s*\})))"
    $files = @{}
    foreach ($name in 'en-US', 'ko-KR', 'ja-JP', $locale) {
        $text = Get-Content "lang\$name.json" -Raw -Encoding UTF8 -ErrorAction Stop
        $files[$name] = New-Object Collections.Hashtable
        foreach ($m in [regex]::Matches($text, "(?m)^\s*$string\s*:\s*$string")) {
            $files[$name][$m.Groups[1].Value] = $m.Groups[2].Value
        }
    }
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path "lang\$locale.json").ProviderPath)
    $start = "^\s*\{\s*`"formatVersion`"\s*:\s*1\s*,\s*`"locale`"\s*:\s*`"$locale`"\s*,\s*`"displayName`"\s*:\s*`"(?=[^`"]*[^\s`"])[^\r\n]*,\s*`"strings`"\s*:\s*\{"
    $isLikeTemplate = $bytes[1] -notin 0, 0xFE, 0xFF -and $text -cmatch $start -and $text -match '\}\s*\}\s*$' -and
        [regex]::Matches($text, '(?m)^\s*\}').Count -eq 2
    $problems = @(if (-not $isLikeTemplate) { "The start, end or encoding of the file differs from the template" }
    foreach ($m in [regex]::Matches($text, "(?m)^(?![ \t]*($line)?[ \t]*\r?$)[^\r\n]+")) {
        $number = $text.Substring(0, $m.Index).Split("`n").Count
        "Invalid format: line ${number}: $($m.Value.Trim())"
    })
    $marks = { param($value) ([regex]::Matches($value, '\{[^{}]*\}|(?<!\\)\\n') | ForEach-Object Value | Sort-Object) -join ' ' }
    foreach ($key in $files['en-US'].Keys | Sort-Object) {
        $mine = $files[$locale][$key]
        $same = @('en-US', 'ko-KR', 'ja-JP' | Where-Object { $files[$_][$key] -ceq $mine })
        if (-not "$mine".Trim()) { $problems += "Missing or empty: $key" }
        elseif ((& $marks $mine) -cne (& $marks $files['en-US'][$key])) { $problems += "Placeholder or \n mismatch: $key" }
        elseif ($same.Count -in 1, 2) { "Same as $($same -join ', '): $key" }
    }
    $problems
    "Check complete. Items to review: $($problems.Count)"
}
```

What you need to check is listed together at the end.

| Result | Meaning |
| --- | --- |
| The start, end or encoding of the file differs from the template | Compare the `formatVersion`, `locale`, `displayName` and `strings` lines at the top and the braces at the start and end of the file with the template. `formatVersion` must be `1`, and `locale` must match the file name without `.json`. If you saved the file in Notepad, open **Save as**, select **UTF-8** as the encoding and save it again. |
| Invalid format | Check the quotation marks, commas, `\` and line breaks on the line shown and on the lines above and below it. A single mistake can make the whole file unreadable, so fix these first. |
| Missing or empty | This text is shown in English. |
| Placeholder or \n mismatch | The placeholders or the number of `\n` differ from those in the English file. |
| Same as en-US | The text is the same as in the English file, so it may not be translated yet. `ko-KR` is the Korean file and `ja-JP` is the Japanese file. If the text is fine as it is, leave it. Text that is the same in all three files, such as `CLI`, is not listed. |

This works only for files that have one string per line, like the template.

Finally, open the screens of the program and check that no text is cut off or reads unnaturally.

## How language affects display

- Dates use the Windows format for the language code.
- Characters that are not in the font of the program are shown in a Windows font. The font of the program does not have Arabic, Hebrew, Thai or Hindi characters, or some Simplified Chinese characters.
- The layout of the screens does not change for languages written from right to left, such as Arabic and Hebrew.
- Long text usually wraps to the next line, but it may be cut off in narrow places such as segmented controls. Keep the names of buttons and menus short.

## When you move to a new version

When you update in the program, the translation files you added are kept. If you edited the included `ko-KR.json`, `en-US.json` or `ja-JP.json`, they are replaced with the files of the new version, and your edited files are kept in `data\replaced` in the program folder. The same applies if the new version includes a file with the same name as a translation file you added.

When you [move to a new version manually](usage.en.md#moving-manually), copy **only the files you added yourself** from the `lang` folder of the previous program folder to the `lang` folder of the new one. Do not copy `ko-KR.json`, `en-US.json` or `ja-JP.json`, because they would replace the text of the new version with the old text.

New text is shown in English until you translate it. Find it [as described above](#find-incorrect-or-missing-text) and translate it. If the meaning of the English text changed, your previous translation is still shown, so check the [changelog](../../CHANGELOG.en.md) and update your translation.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| The language does not appear in the list | Check that you ran the program again, that the file is in the `lang` folder, and that its name is not `fr-FR.json.txt` or `fr-FR (1).json`. Also check that `formatVersion` is `1`, `locale` matches the file name without `.json`, and `displayName` is not empty, and that the file is saved as UTF-8. If all of this is correct, [look for incorrect text](#find-incorrect-or-missing-text). |
| Characters are garbled | In Notepad, open **Save as**, select **UTF-8** as the encoding and save the file again. |
| Some text is shown in English | The text is missing or empty, or its placeholders differ from those in the English file. |
| Another language is shown instead of the one you added | If the translation file is missing or cannot be read, the program uses the system language. Fix the file and run the program again to return to the language you selected. |
