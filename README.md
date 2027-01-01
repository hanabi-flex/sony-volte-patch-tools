# SONY VoLTE Patch Tools

**한국어** | [English](README.en.md) | [日本語](README.ja.md)

Sony Xperia에서 SKT, KT, LG U+의 VoLTE를 사용할 수 있도록 패치하는 Windows 프로그램입니다. 부트로더 언락부터 루팅, EFS 패치, 언루팅과 부트로더 락까지 화면의 안내에 따라 진행할 수 있습니다.

![메인 화면](docs/images/ko/home.png)

그림에 나오는 버전은 예시입니다.

> [!WARNING]
> - VoLTE 패치를 하려면 루팅해야 합니다. 임시 루팅을 사용하는 경우가 아니면 먼저 부트로더를 언락해야 합니다. 부트로더를 언락하거나 다시 락하면 Xperia의 데이터가 모두 지워집니다.
> - Sony는 부트로더를 언락하면 기기와 통신사의 보증이 무효가 될 수 있고, 공식 소프트웨어 업데이트를 받을 수 없으며, 카메라의 고급 기능 등 일부 기능에 영향이 있을 수 있다고 안내합니다. 언락하기 전에 [Sony의 안내](https://developer.sony.com/open-source/aosp-on-xperia-open-devices/get-started/unlock-bootloader)(영어)를 읽어 보세요.
> - 이 프로그램은 완벽하지 않습니다. 사용 중 기기나 데이터가 손상될 수 있으며, 발생한 문제에 대해 개발자는 책임지지 못합니다.

## 주요 기능

| 메뉴 | 할 수 있는 일 |
| --- | --- |
| 필수 프로그램 설치 | 패치에 필요한 드라이버와 ADB 설치, 제거 |
| VoLTE 패치 | 부트로더 언락 → 루팅 → EFS 패치 → 언루팅 → 부트로더 락을 순서대로 진행 |
| 고급 모드 | 재부팅, 이미지 플래싱, EFS 업로드, sin → img 변환 등 필요한 과정만 실행 |
| 기타 도구 | 업데이트 후 최적화, APK 설치, Shizuku 활성화, Pixel IMS 설정, 수동 업데이트 준비, 순정 복구 안내 |
| 작업 기록 | 실행한 작업의 결과 확인과 지원용 로그 내보내기 |
| 설정 | 도구 경로와 저장 위치 확인, 프로그램 정보 확인과 업데이트 |

같은 작업을 명령어(CLI)로 실행하거나, 함께 들어 있는 스킬을 이용해 AI 에이전트에 맡길 수도 있습니다.

## 지원 환경

- **PC**: 인텔이나 AMD 프로세서를 사용하는 Windows 10(22H2) 또는 Windows 11. ARM PC는 지원하지 않습니다.
- **언어**: 한국어, 영어, 일본어. [번역 파일](docs/guide/translate.md)을 추가하면 다른 언어로도 표시할 수 있습니다.
- **기종**: 부트로더를 언락할 수 있는 Sony Xperia. 기종에 따라 추가로 해야 할 일이 있으므로 [기종별로 다른 점](docs/guide/usage.md#기종별로-다른-점)을 먼저 확인하세요.

루팅과 EFS 패치, 언루팅 후 두 SIM의 VoLTE 통화까지 실제로 확인한 기종은 Xperia 1 VIII입니다. **이 프로그램의 부트로더 언락과 락은 아직 어느 기종에서도 실제로 확인하지 않았습니다.** 다른 기종은 커뮤니티에 알려진 방법을 따르며 아직 확인하는 중입니다.

## 다운로드와 사용 안내

- [다운로드 페이지](https://cafe.naver.com/x1smart/618260)(소니 사용자모임 카페)
- [GitHub Releases](https://github.com/hanabi-flex/sony-volte-patch-tools/releases): 배포한 버전별 프로그램 파일. 버전에 `-dev`가 붙은 것은 시험용입니다.
- [변경 사항](CHANGELOG.md): 버전별로 달라진 점
- [사용 안내](docs/guide/usage.md): 준비, 설치, VoLTE 패치 방법과 문제 해결
- [도움 요청](docs/guide/usage.md#도움-요청하기): 문의할 곳과 첨부할 파일
- [CLI 사용 안내](docs/guide/cli.md)
- [스킬 사용 안내](docs/guide/skill.md)
- [번역 파일 만들기](docs/guide/translate.md): 다른 언어로 표시하는 방법과 번역 템플릿

## 빌드

### 준비

- 64비트 Windows 10(22H2) 또는 Windows 11. 명령어는 PowerShell에서 실행합니다.
- [Git](https://git-scm.com)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 10.0.405 또는 그 이후의 10.0.4xx 버전. Visual Studio는 필요하지 않습니다.
- 64비트 Python 3.12.16 또는 그 이후의 3.12 버전. python-build-standalone의 [cpython-3.12.16+20261215-x86_64-pc-windows-msvc-install_only_stripped.tar.gz](https://github.com/astral-sh/python-build-standalone/releases/tag/20261215)를 사용합니다. 파일의 SHA-256은 `51ce1061f62891598a63d3adefd55d4e6381ac82f2d2dbc7fe352511789831da`입니다.

### 1. 소스 받기

```powershell
git clone https://github.com/hanabi-flex/sony-volte-patch-tools.git
cd sony-volte-patch-tools
```

`main`에는 아직 배포하지 않은 변경이 있을 수 있습니다. 배포된 버전의 소스로 빌드하려면 `git checkout`으로 그 버전의 태그를 선택하세요.

Python 압축 파일 안의 `python` 폴더에 있는 내용을 저장소의 `build\python\3.12.16` 폴더에 풉니다. `build\python\3.12.16\python.exe`가 있으면 됩니다. 그 이후의 3.12 버전을 사용해도 폴더 이름은 `3.12.16`으로 두세요. 아래 명령어와 자동 시험이 이 경로를 사용합니다.

### 2. 앱과 CLI 빌드

```powershell
dotnet publish src/app/SonyVoLTE.App -c Release -o build/app
build\python\3.12.16\python.exe -B src/cli/build.py build/app
```

앱은 `build\app\SonyVoLTE.exe`, CLI는 `build\app\cli\sonyvolte.exe`에 만들어집니다. 앱의 빌드에 필요한 패키지는 nuget.org에서 자동으로 내려받습니다.

### 3. 함께 사용하는 프로그램 넣기

EfsTools, Magisk, ADB와 드라이버는 이 프로그램과 별개의 프로그램이므로 저장소에 들어 있지 않습니다. 배포된 프로그램이 있으면 그 폴더의 `util`과 `필수 프로그램` 폴더를 `build\app`에 복사하세요. 직접 준비하려면 아래와 같이 합니다.

EfsTools는 [수정한 버전](https://github.com/hanabi-flex/EfsTools)을 빌드합니다. 저장소 폴더에서 실행하세요.

```powershell
git clone https://github.com/hanabi-flex/EfsTools.git ..\EfsTools
git -C ..\EfsTools checkout v0.15
$out = "$PWD\build\app\util\EfsTools"
dotnet publish ..\EfsTools\EfsTools\EfsTools.csproj -c Release -r win-x64 --self-contained true -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=none -o $out
(Get-Content "$out\EfsTools.dll.config" -Raw).Replace('port="COM7"', 'port="auto"') | Set-Content "$out\EfsTools.dll.config" -NoNewline
Copy-Item ..\EfsTools\License.md $out
```

직접 빌드하지 않으려면 [EfsTools 0.15 릴리스](https://github.com/hanabi-flex/EfsTools/releases/tag/v0.15)의 ZIP을 풀어 `EfsTools-0.15` 폴더에 든 것을 `build\app\util\EfsTools`에 넣고, `EfsTools.dll.config`의 `port`를 `auto`로 바꿔도 됩니다. `README`로 시작하는 파일 3개, `THIRD-PARTY-NOTICES.txt`와 `licenses` 폴더는 넣지 마세요. 들어 있으면 `tools/release.py`가 배포용 ZIP을 만들지 않습니다.

나머지는 내려받아 `build\app` 아래의 폴더에 넣습니다.

| 받을 파일 | 넣을 곳 | 넣을 내용 |
| --- | --- | --- |
| [Magisk 30.7](https://github.com/topjohnwu/Magisk/releases/tag/v30.7)의 `Magisk-v30.7.apk` | `util` | APK 파일. 이름을 `Magisk-30.7(30700).apk`로 바꿉니다. |
| [Platform-Tools 35.0.2](https://dl.google.com/android/repository/platform-tools_r35.0.2-win.zip) | `필수 프로그램\platform-tools` | `adb.exe`, `fastboot.exe`, `AdbWinApi.dll`, `AdbWinUsbApi.dll`, `libwinpthread-1.dll`, `NOTICE.txt`, `source.properties` |
| [Qualcomm USB 드라이버 1.00.95.10](https://github.com/qualcomm/qcom-usb-kernel-drivers/releases/tag/release-win-v1.00.95.10)의 `qud-win-v1.00.95.10_64bit_signed.zip` | `필수 프로그램\Driver\qud-win-v1.00.95.10` | `qcfilter.inf`, `qcwdfser.inf`, `qcwdfmdm.inf`, `qcwwan.inf`, `qdbusb.inf`, `qcfilter.cat`, `qcwdfserial.cat`, `qcwwan.cat`, `qdbusb.cat`, `filter\amd64\qcusbfilter.sys`, `wdfserial\amd64\qcwdfserial.sys`, `ndis\amd64\qcusbwwan.sys`, `qdss\amd64\qdbusb.sys`. 하위 폴더 구조는 그대로 둡니다. |

### 시험

```powershell
dotnet run --project tests/app/SonyVoLTE.Core.Tests
build\python\3.12.16\python.exe -B -X utf8 -m unittest discover -s tests/engine
build\python\3.12.16\python.exe -B -X utf8 -m unittest discover -s tests/cli
```

시험은 실제 기기 대신 예시 출력을 사용하므로 Xperia를 연결하지 않아도 됩니다.

## 소스 구성

| 폴더 | 내용 |
| --- | --- |
| `src/app` | WinUI 3 앱(C#) |
| `src/engine` | 앱과 CLI가 함께 사용하는 작업 엔진(Python) |
| `src/cli` | 작업 엔진을 `sonyvolte.exe`로 묶는 도구 |
| `src/lang`, `src/skills` | 앱의 언어 파일, AI 에이전트용 스킬 |
| `tests` | 자동 시험 |
| `docs`, `design` | 사용 안내, 설계와 구현 자료. 자세한 내용은 [개발 안내](docs/개발%20안내.md)를 참고하세요. |

## 라이선스

Copyright (C) 2026 hanabi-flex

이 프로그램은 [GNU GPL 버전 3](LICENSE)에 따라 사용하고, 수정하고, 배포할 수 있습니다. 추가 조항은 [NOTICE.txt](NOTICE.txt)에 있습니다. 이 프로그램에는 어떠한 보증도 없습니다.

원본이나 수정한 버전을 배포할 때는 다음을 지켜 주세요. 이해를 돕기 위한 요약이며, 효력은 LICENSE와 NOTICE.txt의 원문에 있습니다.

- 유료든 무료든, 배포한 실행 파일에 해당하는 전체 소스를 받는 사람에게 GPL 버전 3으로 제공해야 합니다. NOTICE.txt에 적은 Microsoft 라이브러리의 소스는 제공하지 않아도 됩니다.
- LICENSE, NOTICE.txt와 저작권 표시를 함께 배포해야 합니다.
- 수정한 버전에는 수정했다는 사실과 날짜를 표시하고, 원본과 다르다는 것을 알 수 있게 해야 합니다. 이 프로그램의 이름을 수정한 버전에 사용할 상표권은 부여하지 않으므로 이름도 다르게 정해 주세요.
- 프로그램 아이콘은 GPL의 대상이 아닙니다. 수정한 소스로 빌드한 프로그램을 배포할 때는 자신의 아이콘으로 바꿔야 합니다.

함께 배포하는 소프트웨어에는 각각의 라이선스가 적용되며, 일부 Microsoft 파일은 오픈 소스가 아닙니다. 목록과 라이선스는 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)에 있습니다. 빌드한 프로그램을 배포할 때는 이 파일과 `licenses` 폴더도 함께 배포하고, 각 라이선스의 조건을 지켜야 합니다.

EFS 프로필은 이 프로그램에 들어 있지 않으며 [hellojo011/Xperia_KR_EFS_REPO](https://github.com/hellojo011/Xperia_KR_EFS_REPO)에서 내려받습니다.

이 프로그램은 Sony, Qualcomm, Google, Microsoft와 이동통신사가 만들거나 승인하거나 지원하지 않는 비공식 프로그램입니다.
