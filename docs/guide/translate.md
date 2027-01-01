# 번역 파일 만들기

**한국어** | [English](translate.en.md) | [日本語](translate.ja.md)

SONY VoLTE Patch Tools를 다른 언어로 표시하는 번역 파일을 만들고 추가하는 방법입니다. 한국어, 영어, 일본어는 프로그램에 들어 있으므로 따로 추가하지 않아도 됩니다. 프로그램을 사용하는 방법은 [사용 안내](usage.md)를 참고하세요.

번역 파일은 문구를 적은 JSON 파일 하나입니다. 메모장으로 고칠 수 있고, 프로그램을 다시 빌드하지 않아도 됩니다.

> [!WARNING]
> 데이터 삭제, 부팅 불가, 부트로더 락과 관련된 문구는 뜻이 달라지지 않게 번역하세요. 잘못 번역하면 사용하는 사람의 기기나 데이터가 손상될 수 있습니다. 다른 사람이 만든 번역 파일을 사용할 때도 이 문구가 맞는지 확인하세요.

## 목차

- [템플릿 받기](#템플릿-받기)
- [번역 파일 추가하기](#번역-파일-추가하기)
- [번역하는 방법](#번역하는-방법)
- [번역 파일 확인하기](#번역-파일-확인하기)
- [언어별로 다르게 보이는 것](#언어별로-다르게-보이는-것)
- [새 버전으로 바꿀 때](#새-버전으로-바꿀-때)
- [문제가 생겼을 때](#문제가-생겼을-때)

## 템플릿 받기

이미 프로그램을 받았으면 프로그램 폴더의 `lang` 폴더에 있는 파일을 복사해 사용하세요. 사용 중인 버전과 문구가 정확히 맞습니다.

프로그램이 없으면 아래에서 받을 수 있습니다. 클릭하면 바로 저장됩니다. 링크의 주소에 적힌 버전의 파일이므로, 프로그램의 버전이 다르면 일부 문구가 다를 수 있습니다.

| 템플릿 | 파일 |
| --- | --- |
| 한국어 | [ko-KR.json](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/download/1.0-dev5/ko-KR.json) |
| 영어 | [en-US.json](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/download/1.0-dev5/en-US.json) |
| 일본어 | [ja-JP.json](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/download/1.0-dev5/ja-JP.json) |

세 파일의 구성은 같습니다. 읽기 편한 언어의 파일을 고르세요.

## 번역 파일 추가하기

프랑스어(`fr-FR`)를 추가하는 예입니다.

1. 템플릿을 복사하고 이름을 `fr-FR.json`으로 바꿉니다. 이름은 [언어 코드](https://learn.microsoft.com/ko-kr/windows-hardware/manufacture/desktop/available-language-packs-for-windows)에 `.json`을 붙인 것입니다. `de-DE`, `zh-CN`처럼 언어와 지역을 `-`로 연결하고, `_`는 사용하지 마세요.

   탐색기의 **보기**에서 **파일 확장명**을 켜고 이름이 `fr-FR.json.txt`가 되지 않았는지 확인하세요.

2. 파일을 메모장으로 열고 맨 위의 `locale`과 `displayName`을 바꿉니다.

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

   | 항목 | 넣을 내용 |
   | --- | --- |
   | `formatVersion` | 파일 형식의 버전. `1`을 그대로 두세요. |
   | `locale` | 언어 코드. 파일 이름에서 `.json`을 뺀 것과 같아야 합니다. |
   | `displayName` | 프로그램의 언어 목록에 표시할 이름. 비워 둘 수 없습니다. 목록의 폭이 좁으니 짧게 적으세요. |
   | `strings` | 번역할 문구 |

3. `strings`의 문구를 번역하고 저장합니다. 전부 번역하지 않아도 됩니다. 줄을 지우거나 비워 둔 문구는 영어로 표시됩니다.
4. 파일을 프로그램 폴더의 `lang` 폴더에 넣습니다.
5. 프로그램을 종료했다가 다시 실행하고, 메인 왼쪽 아래의 언어 목록에서 추가한 언어를 선택합니다.

프로그램은 시작할 때만 번역 파일을 읽습니다. 파일을 고쳤으면 프로그램을 다시 실행하세요. **시스템 언어**를 선택한 상태에서 Windows의 표시 언어에 맞는 파일을 추가하면 다음에 실행할 때 그 언어로 표시됩니다.

기본으로 들어 있는 `ko-KR.json`, `en-US.json`, `ja-JP.json`은 고치거나 지우지 마세요. 특히 `en-US.json`은 다른 언어에 없는 문구를 표시할 때 사용합니다.

## 번역하는 방법

한 줄은 `"이름": "문구"`로 되어 있습니다. **오른쪽의 문구만 번역하고 왼쪽의 이름은 그대로 두세요.**

| 항목 | 규칙 |
| --- | --- |
| `{version}`처럼 중괄호로 묶은 이름 | 버전이나 기기 이름이 들어가는 자리입니다. 번역하거나 지우지 마세요. 문장 안에서 순서는 바꿀 수 있지만, 템플릿에 한 번 나온 이름은 한 번만 사용하세요. 이름이 영어 파일과 다르면 그 문구만 영어로 표시됩니다. |
| `\n` | 줄바꿈입니다. 같은 수만큼 넣으세요. 첫 줄의 상태 문장과 둘째 줄의 안내를 나누는 데도 사용하므로 위치를 옮기지 마세요. 문구 중간에서 Enter를 눌러 줄을 바꾸면 안 됩니다. |
| `"`, `\` | 문구 안에 넣으려면 `\"`, `\\`로 적으세요. 예: `C:\\SonyVoLTE` |
| 줄 끝의 쉼표 | 마지막 문구를 뺀 모든 줄 끝에 필요합니다. 마지막 문구 뒤에는 넣지 마세요. |
| 주석 | `//`나 `/* */`를 사용할 수 없습니다. |
| 번역하지 않을 문구 | 줄을 지우거나 `""`로 비워 두면 영어로 표시됩니다. |
| 한 줄로 붙어 있어야 하는 말 | 일부 문구에는 줄이 나뉘지 않는 공백(U+00A0)이 들어 있습니다. 보통 공백을 사용해도 됩니다. |

제품과 기능의 이름(Xperia, Magisk, VoLTE), 파일 이름, 명령어와 `--serial` 같은 옵션은 번역하지 마세요. 버튼이나 메뉴의 이름이 다른 문구에도 나오면 같은 말로 번역하세요.

문구가 많으므로 자주 보는 것부터 번역하면 좋습니다. 이름의 앞부분으로 표시되는 곳을 알 수 있습니다.

| 이름의 앞부분 | 표시되는 곳 |
| --- | --- |
| `home`, `common` | 메인, 여러 화면에서 함께 사용하는 문구 |
| `deps` | 필수 프로그램 설치 |
| `wizard`, `unlock`, `root`, `efs`, `unroot`, `lock`, `done` | VoLTE 패치 |
| `adv` | 고급 모드 |
| `tools`, `history`, `settings` | 기타 도구, 작업 기록, 설정 |
| `cli` | CLI. 화면에만 사용하면 번역하지 않아도 됩니다. |

## 번역 파일 확인하기

프로그램은 읽을 수 없는 번역 파일을 언어 목록에서 빼고 따로 알리지 않습니다. 번역 파일을 온라인 JSON 검사기에 올리지 않아도 아래 방법으로 PC에서 확인할 수 있습니다.

먼저 PowerShell을 열고 프로그램 폴더로 이동합니다. 경로는 프로그램을 둔 곳에 맞게 바꾸세요.

```powershell
cd "C:\SonyVoLTE"
```

### 파일을 읽을 수 있는지 확인하기

아래 명령어를 실행합니다. 도움말만 표시하며 기기는 사용하지 않습니다. `fr-FR`은 추가한 언어 코드로 바꾸세요.

```powershell
.\cli\sonyvolte.exe --help --lang fr-FR
```

도움말이 나오면 읽을 수 있는 파일입니다. `--lang`을 사용할 수 없다는 메시지가 나오면 아래 방법으로 틀린 곳을 찾으세요.

### 틀리거나 빠진 문구 찾기

같은 PowerShell 창에 아래 내용을 모두 붙여 넣고 Enter를 누릅니다. 첫 줄의 `fr-FR`은 추가한 언어 코드로 바꾸세요. 파일을 읽기만 하고 고치지는 않습니다.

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
    $problems = @(if (-not $isLikeTemplate) { "파일의 처음이나 끝, 인코딩이 템플릿과 다름" }
    foreach ($m in [regex]::Matches($text, "(?m)^(?![ \t]*($line)?[ \t]*\r?$)[^\r\n]+")) {
        $number = $text.Substring(0, $m.Index).Split("`n").Count
        "형식이 틀림: ${number}번째 줄 $($m.Value.Trim())"
    })
    $marks = { param($value) ([regex]::Matches($value, '\{[^{}]*\}|(?<!\\)\\n') | ForEach-Object Value | Sort-Object) -join ' ' }
    foreach ($key in $files['en-US'].Keys | Sort-Object) {
        $mine = $files[$locale][$key]
        $same = @('en-US', 'ko-KR', 'ja-JP' | Where-Object { $files[$_][$key] -ceq $mine })
        if (-not "$mine".Trim()) { $problems += "없거나 비어 있음: $key" }
        elseif ((& $marks $mine) -cne (& $marks $files['en-US'][$key])) { $problems += "중괄호나 \n이 다름: $key" }
        elseif ($same.Count -in 1, 2) { "$($same -join ', ')와 같음: $key" }
    }
    $problems
    "확인을 마쳤습니다. 확인할 곳: $($problems.Count)개"
}
```

확인할 곳은 마지막에 모아서 표시합니다.

| 결과 | 뜻 |
| --- | --- |
| 파일의 처음이나 끝, 인코딩이 템플릿과 다름 | 맨 위의 `formatVersion`, `locale`, `displayName`, `strings` 줄과 파일의 처음과 끝에 있는 중괄호를 템플릿과 비교하세요. `formatVersion`은 `1`, `locale`은 파일 이름에서 `.json`을 뺀 것과 같아야 합니다. 메모장에서 저장했다면 **다른 이름으로 저장**에서 인코딩을 **UTF-8**로 선택해 다시 저장하세요. |
| 형식이 틀림 | 표시된 줄과 그 위아래 줄에서 따옴표, 쉼표, `\`와 줄바꿈을 확인하세요. 한 곳만 틀려도 프로그램이 파일을 읽지 못할 수 있으니 먼저 고치세요. |
| 없거나 비어 있음 | 영어로 표시되는 문구입니다. |
| 중괄호나 \n이 다름 | 중괄호로 묶은 이름이나 `\n`의 수가 영어 파일과 다릅니다. |
| en-US와 같음 | 영어 파일과 같으므로 아직 번역하지 않았을 수 있습니다. `ko-KR`은 한국어, `ja-JP`는 일본어 파일입니다. 그대로 써도 되는 문구이면 두세요. `CLI`처럼 세 파일이 모두 같은 문구는 표시하지 않습니다. |

템플릿처럼 한 줄에 문구가 하나씩 있는 파일만 확인할 수 있습니다.

마지막으로 프로그램의 화면을 열어 잘리거나 어색한 문구가 없는지 확인하세요.

## 언어별로 다르게 보이는 것

- 날짜는 언어 코드에 맞는 Windows의 형식을 사용합니다.
- 프로그램의 글꼴에 없는 글자는 Windows의 글꼴로 표시합니다. 아랍어, 히브리어, 태국어와 힌디어의 글자, 중국어 간체의 일부 글자는 프로그램의 글꼴에 없습니다.
- 아랍어와 히브리어처럼 오른쪽에서 왼쪽으로 쓰는 언어도 화면의 배치는 바뀌지 않습니다.
- 문구가 길면 대부분 줄을 바꿔 표시하지만, 선택 막대처럼 폭이 좁은 곳에서는 잘릴 수 있습니다. 버튼과 메뉴의 이름은 짧게 번역하세요.

## 새 버전으로 바꿀 때

프로그램에서 업데이트하면 추가한 번역 파일은 그대로 남습니다. 기본으로 들어 있는 `ko-KR.json`, `en-US.json`, `ja-JP.json`을 직접 고쳤다면 새 버전의 파일로 바뀌며, 고친 파일은 프로그램 폴더의 `data\replaced`에 보관됩니다. 추가한 번역 파일과 이름이 같은 파일이 새 버전에 들어 있을 때도 마찬가지입니다.

[새 버전으로 직접 바꿀](usage.md#직접-바꾸기) 때는 이전 프로그램 폴더의 `lang`에서 **직접 추가한 파일만** 새 폴더의 `lang`으로 복사하세요. `ko-KR.json`, `en-US.json`, `ja-JP.json`은 복사하지 마세요. 새 버전의 문구가 이전 것으로 바뀝니다.

새로 생긴 문구는 번역할 때까지 영어로 표시됩니다. [위의 방법](#틀리거나-빠진-문구-찾기)으로 찾아 번역하세요. 영어 문구의 내용이 바뀐 경우에는 이전 번역이 그대로 표시되므로 [변경 사항](../../CHANGELOG.md)을 보고 번역도 고치세요.

## 문제가 생겼을 때

| 증상 | 확인할 것 |
| --- | --- |
| 언어 목록에 나오지 않음 | 프로그램을 다시 실행했는지, 파일이 `lang` 폴더에 있는지, 이름이 `fr-FR.json.txt`나 `fr-FR (1).json`이 아닌지 확인하세요. `formatVersion`이 `1`이고 `locale`이 파일 이름에서 `.json`을 뺀 것과 같으며 `displayName`이 비어 있지 않은지, 파일을 UTF-8로 저장했는지도 확인하세요. 모두 맞으면 [틀린 문구](#틀리거나-빠진-문구-찾기)를 찾으세요. |
| 글자가 깨짐 | 메모장의 **다른 이름으로 저장**에서 인코딩을 **UTF-8**로 선택해 다시 저장하세요. |
| 일부 문구가 영어로 표시됨 | 빠지거나 비어 있는 문구이거나, 중괄호로 묶은 이름이 영어 파일과 다릅니다. |
| 추가한 언어 대신 다른 언어로 표시됨 | 번역 파일이 없거나 읽을 수 없으면 시스템 언어로 표시합니다. 파일을 고치고 다시 실행하면 선택했던 언어로 돌아갑니다. |
