# CLI 사용 안내

**한국어** | [English](cli.en.md) | [日本語](cli.ja.md)

SONY VoLTE Patch Tools의 기능을 명령어로 실행하는 방법입니다. VoLTE 패치만 할 때는 CLI를 사용하지 않아도 됩니다. 프로그램의 **VoLTE 패치** 메뉴에서 같은 작업을 할 수 있습니다.

AI 에이전트로 CLI를 사용하는 방법은 [스킬 사용 안내](skill.md)를 참고하세요.

## 목차

- [시작하기 전에](#시작하기-전에)
- [실행 방법](#실행-방법)
- [기본 사용법](#기본-사용법)
- [자주 쓰는 명령어](#자주-쓰는-명령어)
- [EFS 업로드와 VoLTE 활성화](#efs-업로드와-volte-활성화)
- [언루팅 후와 락 전에 순정 이미지로 부팅되었는지 확인하기](#언루팅-후와-락-전에-순정-이미지로-부팅되었는지-확인하기)
- [문제가 생겼을 때](#문제가-생겼을-때)

## 시작하기 전에

- 프로그램 폴더는 `D:\SonyVoLTE`처럼 폴더 이름이 영문과 숫자로만 된 경로에 두세요.
- 프로그램의 **필수 프로그램 설치** 메뉴에서 드라이버와 ADB를 먼저 설치하세요.
- Xperia에서 USB 디버깅을 켜고 PC에 연결한 후 권한을 허용하세요.
- EFS 업로드와 VoLTE 활성화에는 루트 권한이 필요합니다.

> [!WARNING]
> - 부트로더 언락과 락은 Xperia의 데이터를 모두 지웁니다. 이 프로그램의 언락과 락은 아직 실제 기기에서 확인하지 않았습니다.
> - 이미지 플래싱과 EFS 업로드도 잘못 사용하면 부팅이나 통신에 문제가 생길 수 있으니 실행 계획을 꼭 확인하세요.
> - 루팅된 상태에서 부트로더를 락하면 부팅되지 않을 수 있습니다. 반드시 언루팅을 먼저 하세요.

## 실행 방법

1. 프로그램의 **설정 > CLI**에서 **경로 복사**를 클릭합니다.

   ![설정의 CLI 화면](../images/ko/settings-cli.png)

2. PowerShell을 열고 아래처럼 입력합니다. 따옴표 안에는 복사한 경로를 넣으세요.

   ```powershell
   Set-Alias sonyvolte "D:\SonyVoLTE\cli\sonyvolte.exe"
   ```

3. 버전과 전체 명령어를 확인합니다.

   ```powershell
   sonyvolte version
   sonyvolte --help
   ```

`Set-Alias`는 PowerShell을 새로 열 때마다 다시 입력해야 합니다. 매번 입력하지 않으려면 `cli` 폴더를 PATH에 추가하세요.

1. Windows 시작 메뉴에서 **환경 변수**를 검색해 **계정의 환경 변수 편집**을 엽니다.
2. 사용자 변수의 **Path**를 편집해 `D:\SonyVoLTE\cli`처럼 `cli` 폴더의 경로를 추가합니다.
3. PowerShell과 AI 에이전트를 다시 실행합니다.

## 기본 사용법

### 실행하기 전에 계획 확인하기

기기나 PC를 바꾸는 명령어는 `sonyvolte` 바로 뒤에 `plan`을 넣으면 실행하지 않고 계획만 보여 줍니다.

```powershell
sonyvolte plan device reboot --to bootloader
```

`plan` 없이 실행해도 계획을 먼저 보여 주고 계속할지 묻습니다. `y`를 입력해야 진행합니다. 단, sin → img 변환이나 설정 변경처럼 기기를 바꾸지 않는 일부 명령어는 묻지 않고 바로 실행합니다.

### 같이 쓰는 옵션

| 옵션 | 설명 |
| --- | --- |
| `--serial 시리얼` | 기기를 다루는 명령어에서 작업할 기기 지정 |
| `--json` | 결과를 JSON 한 줄로 출력 |
| `--events` | 진행 상황과 결과를 JSON Lines로 출력 |
| `--timeout 초` | 제한 시간 지정. `0`은 제한 없음. `run`으로 시작하는 명령어에는 사용할 수 없음 |
| `--lang 언어` | 출력 언어 지정. `ko-KR`, `en-US`, `ja-JP`나 [추가한 번역 파일](translate.md)의 언어 코드 |
| `--yes` | 실행 여부를 묻는 명령어를 묻지 않고 바로 실행. 계획을 먼저 확인한 경우에만 사용 |

실행 여부를 묻는 명령어에 `--yes` 없이 `--json`이나 `--events`를 사용하면 묻지도 실행하지도 않고 종료 코드 3으로 끝납니다. 계획을 확인한 후 `--yes`를 붙여 다시 실행하세요.

### 종료 코드

| 코드 | 의미 |
| --- | --- |
| 0 | 완료 |
| 1 | 실패 |
| 2 | 일부만 적용 |
| 3 | 사용자 확인이나 조작 필요 |
| 4 | 취소 |
| 5 | 명령어나 값이 잘못됨 |

PowerShell에서는 명령어를 실행한 직후 `$LASTEXITCODE`로 확인할 수 있습니다.

## 자주 쓰는 명령어

| 작업 | 명령어 |
| --- | --- |
| 연결된 기기 목록 | `sonyvolte devices list` |
| 기기 정보 | `sonyvolte devices info` |
| 필수 프로그램 점검 | `sonyvolte dependencies check` |
| 루트 권한 확인 | `sonyvolte root check` |
| 언루팅하기 전에 순정이 아닌 파티션 확인 | `sonyvolte boot inspect` |
| 순정 이미지로 부팅되었는지 확인 | `sonyvolte boot check` |
| Android로 재부팅 | `sonyvolte device reboot --to system` |
| APK 설치 | `sonyvolte apk install --file "D:\Files\app.apk"` |
| sin → img 변환 | `sonyvolte firmware convert-sin --input "D:\FW\init_boot.sin" --output "D:\FW"` |
| 업데이트 후 앱 최적화 | `sonyvolte tools optimize-apps` |
| Pixel IMS 설치와 활성화 | `sonyvolte tools pixelims-setup` |
| 작업 기록 목록 | `sonyvolte history list` |
| 프로그램의 새 버전 확인 | `sonyvolte update check` |
| 프로그램 업데이트 | `sonyvolte update install` |

파일 경로는 예시이므로 실제 경로로 바꿔 입력하세요. 나머지 명령어는 `sonyvolte --help`에서 확인할 수 있습니다.

부트로더 언락은 CLI에서 언락 코드를 정해진 JSON 형식으로 넣어야 합니다. 언락과 락은 프로그램에서 진행하는 것을 권장합니다.

`sonyvolte devices list --json`의 `slot`은 기기의 부팅 슬롯(`a` 또는 `b`)이며, 읽지 못하면 `null`입니다. `--no-slot`을 붙이면 Bootloader나 Fastboot 모드의 기기에서 슬롯을 읽지 않습니다. 슬롯을 바꾸는 명령어는 없습니다.

### Magisk로 패치한 파일 가져오기

Xperia의 Magisk 앱에서 이미지를 패치한 후 실행합니다. Xperia의 `Download` 폴더에서 `magisk*.img` 파일을 찾아 `--to`에 지정한 폴더에 저장합니다. `--stock`에는 패치하기 전의 순정 이미지를 지정하세요.

```powershell
sonyvolte files pull-patched --stock "D:\FW\init_boot.img" --to "D:\FW"
```

- USB 연결 모드는 바꾸지 않아도 되며, Xperia에 있는 파일은 지우지 않습니다. PC의 폴더에 같은 이름의 파일이 있으면 묻지 않고 덮어씁니다.
- 파일이 여러 개이면 `--stock`에 지정한 이미지를 패치한 파일 가운데 가장 최근 파일을 가져옵니다. 모두 다른 이미지를 패치한 파일이면 가져오지 않습니다. 맞는 파일이 없고 어느 이미지를 패치했는지 확인할 수 없는 파일이 하나뿐이면 그 파일을 가져옵니다.
- 어느 파일인지 정할 수 없으면 저장하지 않고 파일 목록을 보여 준 후 종료 코드 5로 끝납니다. 목록에서 Xperia의 현재 펌웨어 버전에 맞게 패치한 파일을 `--name`으로 지정하세요.

  ```powershell
  sonyvolte files pull-patched --name "magisk_patched-30700_ab12C.img" --to "D:\FW"
  ```

`--stock`과 `--json`을 함께 사용하면 결과의 `stockMatch`로 그 이미지를 패치한 파일인지 알 수 있습니다. `true`이면 그 이미지를, `false`이면 다른 이미지를 패치한 파일입니다. `null`이면 확인하지 못한 것이므로 플래싱하기 전에 파일이 맞는지 직접 확인하세요. PC에 있는 파일은 아래 명령어로 확인할 수 있습니다.

```powershell
sonyvolte image inspect --file "D:\FW\magisk_patched-30700_ab12C.img" --stock "D:\FW\init_boot.img" --json
```

## EFS 업로드와 VoLTE 활성화

루팅까지 마친 Xperia에서 SIM 슬롯 1에 SKT, SIM 슬롯 2에 KT를 사용하는 경우의 예시입니다.

> [!IMPORTANT]
> Xperia 1 IV와 5 IV는 EFS를 업로드하기 전에 소프트뱅크 모뎀을 플래싱하고, 3번과 4번의 명령어에 고정 패치 옵션 `--fixed 1,2`를 붙여야 합니다. SIM을 하나만 사용하면 `--fixed 1`처럼 사용하는 슬롯만 적으세요. 고정 패치를 적용하면 해외 로밍을 사용할 수 없게 됩니다. 아직 두 기종에서 확인하지 않은 방법입니다. 준비 방법은 [사용 안내](usage.md#xperia-1-iv-5-iv의-소프트뱅크-모뎀-준비)를 참고하세요.
>
> Xperia 1 II, 5 II, PRO는 EFS 파일이 맞는 모뎀에 업로드되는지 확인하지 못했습니다. 확인될 때까지 EFS 업로드를 권장하지 않습니다.

1. 최신 EFS 프로필을 내려받고 커밋을 확인합니다.

   ```powershell
   sonyvolte patches update
   sonyvolte patches status
   ```

2. 작업할 Xperia 한 대만 PC에 연결하고 기기 연결과 루트 권한을 확인합니다. 다른 기기가 함께 연결되어 있으면 업로드가 실패합니다. Magisk에서 **Shell** 권한을 허용해야 하며, 요청 창이 나오지 않으면 Magisk 앱의 **슈퍼유저**에서 **+** 를 눌러 **Shell**을 추가하세요.

   ```powershell
   sonyvolte devices list
   sonyvolte root check
   ```

3. 실행 계획을 확인합니다. `커밋` 자리에는 1번에서 확인한 커밋 값 40자를 모두 넣으세요.

   ```powershell
   sonyvolte plan run efs --sim1 SKT --sim2 KT --commit 커밋
   ```

   통신사는 `SKT`, `KT`, `LGU`(U+) 중에서 입력합니다. SIM을 하나만 사용하면 사용하는 슬롯의 옵션만 넣으세요.

4. EFS를 업로드합니다. 모뎀 데이터 백업, 진단 포트 개방, 업로드와 진단 포트 설정 되돌리기를 이어서 실행합니다. 끝날 때까지 USB 케이블을 분리하지 마세요.

   ```powershell
   sonyvolte run efs --sim1 SKT --sim2 KT --commit 커밋
   ```

5. 완료로 끝나면 VoLTE 활성화 설정을 적용하고 재부팅합니다.

   ```powershell
   sonyvolte run volte --close-diag --reboot-after
   ```

6. Xperia 1 III, 5 III, 10 III 세대와 그 이전 기종, PRO-I는 아래 명령어를 실행합니다. Shizuku와 Pixel IMS를 설치하고, Shizuku 서비스를 시작한 후 Xperia에서 Pixel IMS를 엽니다. 그런 다음 Pixel IMS에서 Shizuku 사용 권한을 허용하고(권한을 묻는 창이 나오지 않으면 [Pixel IMS 설정](usage.md#pixel-ims-설정)의 2번 참고), 사용하는 SIM의 **SIM Config** 화면에서 **Enable VoLTE**를 켜세요. 다른 기종은 이 과정을 건너뜁니다.

   ```powershell
   sonyvolte tools pixelims-setup
   ```

7. Xperia의 **설정 > 네트워크 및 인터넷 > SIM**에서 **VoLTE 통화**를 켜고, VoLTE로 통화되는지 확인하세요. VoLTE를 사용하려면 패치와 별도로 통신사에 OMD 등록을 해야 합니다. [통신사별 OMD 등록 가이드](https://cafe.naver.com/x1smart/612037)를 참고하세요.

> [!CAUTION]
> 모뎀 데이터 백업은 프로그램 폴더의 `data\backup`에 저장됩니다. 기기 고유 정보가 들어 있으니 다른 사람에게 보내거나 인터넷에 올리지 마세요. 프로그램 폴더를 지우면 백업도 함께 지워지므로, 폴더를 지우거나 새 버전으로 바꾸기 전에 다른 곳에 복사해 두세요.
>
> 이 프로그램에는 백업을 복원하는 기능이 없고, 복원하는 방법도 확인하지 않았습니다. 다른 기기의 백업은 절대 기록하지 마세요.

## 언루팅 후와 락 전에 순정 이미지로 부팅되었는지 확인하기

1. 언루팅하기 전에 아래 명령어를 실행합니다. 순정이 아닌 파티션을 보여 주고, 언루팅한 후 비교할 순정 이미지의 기준값(해시)을 PC에 저장합니다. 루트 권한이 필요하므로 언루팅한 후에는 실행할 수 없습니다.

   ```powershell
   sonyvolte boot inspect
   ```

2. 언루팅하고 재부팅한 후 순정 이미지로 부팅되었는지 확인합니다. 기기가 부팅될 때까지 최대 180초 동안 기다립니다.

   ```powershell
   sonyvolte boot check --wait 180
   ```

3. CLI에서 락하려면 Android로 부팅한 상태에서 아래 명령어를 사용하세요. 락하기 전에 순정 이미지로 부팅되었는지 다시 확인하며, 순정이 아니거나 확인하지 못하면 락하지 않습니다.

   ```powershell
   sonyvolte run lock --reboot-first --reboot-after
   ```

> [!WARNING]
> 기종에 따라 순정 이미지로 부팅되었는지 확인할 수 없는 경우도 있습니다. `--allow-unverified`를 붙이면 확인하지 못해도 락을 진행합니다. 순정이 아닌 상태에서 락하면 부팅되지 않을 수 있으니, 언루팅을 완료한 것이 확실할 때만 사용하세요. 순정이 아닌 것으로 확인된 기기는 이 옵션을 붙여도 락하지 않습니다.

## 문제가 생겼을 때

| 증상 | 해결 방법 |
| --- | --- |
| 연결된 기기를 확인하지 못함 | USB 케이블과 USB 디버깅을 확인하고 케이블을 다시 연결하세요. |
| 기기가 여러 대 연결되어 있음 | `sonyvolte devices list`에서 시리얼을 확인하고 `--serial`로 지정하세요. EFS 업로드는 시리얼을 지정해도 진행되지 않으므로 다른 기기를 분리하세요. |
| 진단 포트가 인식되지 않음 | Xperia의 USB 연결 모드를 **파일 전송(MTP)** 으로 바꾼 후 다시 **데이터 전송 안함**으로 바꾸세요. 계속 인식되지 않으면 드라이버를 확인하세요. |
| 확인이 필요해 실행하지 않음 | `--json`이나 `--events`를 사용했거나 입력을 받을 수 없는 환경입니다. 계획을 확인한 후 `--yes`를 붙이세요. |
| 순정 이미지가 아니어서 락하지 않음 | 언루팅을 먼저 진행하세요. 언루팅한 후에도 같으면 프로그램의 **기타 도구 > 순정 복구**를 참고하여 펌웨어를 복구하세요. |
| 순정 이미지로 부팅되었는지 확인하지 못해 락하지 않음 | 기기를 Android로 부팅해 연결하고 [순정 이미지로 부팅되었는지 확인하기](#언루팅-후와-락-전에-순정-이미지로-부팅되었는지-확인하기)의 3번을 다시 실행하세요. |
| EFS 업로드가 일부만 완료됨 | 언루팅하기 전에 [남은 SIM 슬롯에 EFS 다시 업로드하기](#남은-sim-슬롯에-efs-다시-업로드하기)를 따라 하세요. |

### 남은 SIM 슬롯에 EFS 다시 업로드하기

1. Xperia의 USB 연결 모드를 **파일 전송(MTP)** 으로 바꾼 후 다시 **데이터 전송 안함**으로 바꿉니다.
2. 작업 기록 목록에서 일부만 적용된 업로드의 기록 ID를 확인합니다. 각 줄의 맨 앞에 있는 값입니다.

   ```powershell
   sonyvolte history list
   ```

3. 업로드가 완료되지 않은 SIM 슬롯만 지정해 EFS를 다시 업로드합니다. SIM 슬롯 2(KT)만 실패했을 때의 예시입니다. `기록ID` 자리에는 2번에서 확인한 ID를, `커밋` 자리에는 `sonyvolte patches status`에서 확인한 커밋 값 40자를 넣으세요. 처음에 `--bandset`이나 `--fixed`를 사용했으면 다시 업로드하는 슬롯에 맞춰 붙이세요.

   ```powershell
   sonyvolte run efs --sim2 KT --commit 커밋 --history 기록ID
   ```

4. 완료로 끝나면 [EFS 업로드와 VoLTE 활성화](#efs-업로드와-volte-활성화)의 5번부터 이어서 진행합니다.

### 지원용 로그 저장하기

작업 기록 목록에서 해당 작업의 ID를 확인한 후 파일로 저장합니다. `기록ID` 자리에는 확인한 ID를 넣으세요.

```powershell
sonyvolte history list
sonyvolte history export 기록ID --output "$HOME\sonyvolte-log.txt"
```

파일은 사용자 폴더(`$HOME`, 예: `C:\Users\사용자 이름`)에 저장되며, 같은 이름의 파일이 있으면 덮어씁니다.

언락 코드는 저장하지 않으며 시리얼 번호, IMEI와 PC 사용자 이름은 가려서 저장합니다. 도움을 요청하며 첨부하기 전에 내용을 한 번 확인하세요. PowerShell 화면을 캡처하거나 복사해 올릴 때는 시리얼 번호를 직접 가려 주세요. 문의할 곳은 사용 안내의 [도움 요청하기](usage.md#도움-요청하기)에 있습니다.
