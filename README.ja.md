# SONY VoLTE Patch Tools

[한국어](README.md) | [English](README.en.md) | **日本語**

Sony Xperiaにパッチを適用し、韓国の通信事業者(SKT、KT、LG U+)のVoLTEを使用できるようにするWindows向けプログラムです。ブートローダーのアンロックからルート化、EFSパッチ、ルート解除、ブートローダーのロックまで、画面の案内に従って進めることができます。

![メイン画面](docs/images/ja/home.png)

画像に表示されているバージョンは例です。

> [!WARNING]
> - VoLTEパッチを行うには、ルート化する必要があります。一時的なルート化を利用する場合を除き、先にブートローダーをアンロックする必要があります。ブートローダーをアンロックまたは再ロックすると、Xperiaのデータがすべて消去されます。
> - Sonyは、ブートローダーをアンロックすると、デバイスと通信事業者の保証が無効になる可能性があること、公式のソフトウェアアップデートを受け取れなくなること、カメラの高度な機能など一部の機能に影響が出る可能性があることを案内しています。アンロックする前に[Sonyの案内](https://developer.sony.com/open-source/aosp-on-xperia-open-devices/get-started/unlock-bootloader)(英語)を読んでください。
> - このプログラムは完全ではありません。使用中にデバイスが損傷したり、データが破損したりする可能性があり、発生した問題について開発者は責任を負いません。

## 主な機能

| メニュー | できること |
| --- | --- |
| 必須プログラムのインストール | パッチに必要なドライバーとADBのインストール、削除 |
| VoLTEパッチ | ブートローダーのアンロック → ルート化 → EFSパッチ → ルート解除 → ブートローダーのロックを順番に実行 |
| 詳細モード | 再起動、イメージのフラッシュ、EFSのアップロード、sin → img変換など、必要な作業だけを実行 |
| その他のツール | アップデート後の最適化、APKのインストール、Shizukuの有効化、Pixel IMSの設定、手動アップデートの準備、純正状態に戻す手順の案内 |
| 作業履歴 | 作業結果の確認とサポート用ログのエクスポート |
| 設定 | ツールのパスと保存場所の確認、プログラム情報の確認と更新 |

同じ作業をコマンド(CLI)で実行したり、同梱のスキルを使用してAIエージェントに任せたりすることもできます。

## 対応環境

- **PC**: IntelまたはAMDのプロセッサを搭載したWindows 10(22H2)またはWindows 11のPC。ARM搭載PCには対応していません。
- **言語**: 韓国語、英語、日本語。[翻訳ファイル](docs/guide/translate.ja.md)を追加すると、ほかの言語でも表示できます。
- **機種**: ブートローダーをアンロックできるSony Xperia。機種によっては追加で必要な作業があるため、先に[機種ごとの違い](docs/guide/usage.ja.md#機種ごとの違い)を確認してください。

ルート化、EFSパッチ、ルート解除を行い、2つのSIMでのVoLTE通話まで実際に確認した機種はXperia 1 VIIIです。**このプログラムによるブートローダーのアンロックとロックは、まだどの機種でも実機で確認していません。** その他の機種ではコミュニティで知られている方法を使用しており、動作の確認はまだ進めている段階です。

## ダウンロードと使用ガイド

- [ダウンロードページ](https://cafe.naver.com/x1smart/618260)(Sonyユーザーコミュニティ、韓国語)
- [GitHub Releases](https://github.com/hanabi-flex/sony-volte-patch-tools/releases): リリースしたバージョンごとのプログラムファイル。バージョンに`-dev`が付いているものはテスト用です。
- [変更履歴](CHANGELOG.ja.md): バージョンごとの変更点
- [使用ガイド](docs/guide/usage.ja.md): 準備、インストール、VoLTEパッチの方法、困ったときの対処方法
- [サポートの依頼](docs/guide/usage.ja.md#サポートを依頼する): 問い合わせ先と添付するファイル
- [CLIの使用ガイド](docs/guide/cli.ja.md)
- [スキルの使用ガイド](docs/guide/skill.ja.md)
- [翻訳ファイルの作成](docs/guide/translate.ja.md): ほかの言語で表示する方法と翻訳用のテンプレート

## ビルド

### 準備

- 64ビット版のWindows 10(22H2)またはWindows 11。コマンドはPowerShellで実行します。
- [Git](https://git-scm.com)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 10.0.405、またはそれ以降の10.0.4xxバージョン。Visual Studioは必要ありません。
- 64ビット版のPython 3.12.16、またはそれ以降の3.12バージョン。python-build-standaloneの[cpython-3.12.16+20261215-x86_64-pc-windows-msvc-install_only_stripped.tar.gz](https://github.com/astral-sh/python-build-standalone/releases/tag/20261215)を使用します。ファイルのSHA-256は`51ce1061f62891598a63d3adefd55d4e6381ac82f2d2dbc7fe352511789831da`です。

### 1. ソースコードの取得

```powershell
git clone https://github.com/hanabi-flex/sony-volte-patch-tools.git
cd sony-volte-patch-tools
```

`main`には、まだリリースされていない変更が含まれている場合があります。配布版のソースコードからビルドするには、`git checkout`でそのバージョンのタグを選択してください。

Pythonの圧縮ファイルに含まれる`python`フォルダーの中身を、リポジトリの`build\python\3.12.16`フォルダーに展開します。`build\python\3.12.16\python.exe`があれば準備は完了です。3.12.16より新しい3.12バージョンを使用する場合も、フォルダー名は`3.12.16`のままにしてください。以下のコマンドと自動テストがこのパスを使用します。

### 2. アプリとCLIのビルド

```powershell
dotnet publish src/app/SonyVoLTE.App -c Release -o build/app
build\python\3.12.16\python.exe -B src/cli/build.py build/app
```

ビルドすると、アプリの実行ファイルが`build\app\SonyVoLTE.exe`に、CLIの実行ファイルが`build\app\cli\sonyvolte.exe`に生成されます。アプリのビルドに必要なパッケージは、nuget.orgから自動的にダウンロードされます。

### 3. 一緒に使用するプログラムの配置

EfsTools、Magisk、ADB、ドライバーはこのプログラムとは別に配布されているため、リポジトリには含まれていません。配布版のプログラムがある場合は、そのフォルダーにある`util`フォルダーと`필수 프로그램`フォルダーを`build\app`にコピーしてください。自分で用意する場合は、次の手順で行います。

EfsToolsは、[改変したバージョン](https://github.com/hanabi-flex/EfsTools)をビルドします。リポジトリのフォルダーで実行してください。

```powershell
git clone https://github.com/hanabi-flex/EfsTools.git ..\EfsTools
git -C ..\EfsTools checkout v0.15
$out = "$PWD\build\app\util\EfsTools"
dotnet publish ..\EfsTools\EfsTools\EfsTools.csproj -c Release -r win-x64 --self-contained true -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=none -o $out
(Get-Content "$out\EfsTools.dll.config" -Raw).Replace('port="COM7"', 'port="auto"') | Set-Content "$out\EfsTools.dll.config" -NoNewline
Copy-Item ..\EfsTools\License.md $out
```

自分でビルドしない場合は、[EfsTools 0.15のリリース](https://github.com/hanabi-flex/EfsTools/releases/tag/v0.15)にあるZIPを展開し、`EfsTools-0.15`フォルダーの中身を`build\app\util\EfsTools`にコピーして、`EfsTools.dll.config`の`port`を`auto`に変更してください。ただし、`README`で始まる3つのファイル、`THIRD-PARTY-NOTICES.txt`、`licenses`フォルダーはコピーしないでください。これらがあると、`tools/release.py`は配布用のZIPを作成しません。

残りはダウンロードして、`build\app`の下のフォルダーに入れます。

| ダウンロードするファイル | 入れる場所 | 入れるもの |
| --- | --- | --- |
| [Magisk 30.7](https://github.com/topjohnwu/Magisk/releases/tag/v30.7)の`Magisk-v30.7.apk` | `util` | APKファイル。名前を`Magisk-30.7(30700).apk`に変更します。 |
| [Platform-Tools 35.0.2](https://dl.google.com/android/repository/platform-tools_r35.0.2-win.zip) | `필수 프로그램\platform-tools` | `adb.exe`、`fastboot.exe`、`AdbWinApi.dll`、`AdbWinUsbApi.dll`、`libwinpthread-1.dll`、`NOTICE.txt`、`source.properties` |
| [Qualcomm USBドライバー1.00.95.10](https://github.com/qualcomm/qcom-usb-kernel-drivers/releases/tag/release-win-v1.00.95.10)の`qud-win-v1.00.95.10_64bit_signed.zip` | `필수 프로그램\Driver\qud-win-v1.00.95.10` | `qcfilter.inf`、`qcwdfser.inf`、`qcwdfmdm.inf`、`qcwwan.inf`、`qdbusb.inf`、`qcfilter.cat`、`qcwdfserial.cat`、`qcwwan.cat`、`qdbusb.cat`、`filter\amd64\qcusbfilter.sys`、`wdfserial\amd64\qcwdfserial.sys`、`ndis\amd64\qcusbwwan.sys`、`qdss\amd64\qdbusb.sys`。サブフォルダーの構成はそのままにします。 |

### テスト

```powershell
dotnet run --project tests/app/SonyVoLTE.Core.Tests
build\python\3.12.16\python.exe -B -X utf8 -m unittest discover -s tests/engine
build\python\3.12.16\python.exe -B -X utf8 -m unittest discover -s tests/cli
```

テストでは実際のデバイスの代わりに出力例を使用するため、Xperiaを接続する必要はありません。

## ソースコードの構成

| フォルダー | 内容 |
| --- | --- |
| `src/app` | WinUI 3アプリ(C#) |
| `src/engine` | アプリとCLIが共通で使用する作業エンジン(Python) |
| `src/cli` | 作業エンジンを`sonyvolte.exe`にまとめるツール |
| `src/lang`、`src/skills` | アプリの言語ファイル、AIエージェント用のスキル |
| `tests` | 自動テスト |
| `docs`、`design` | 使用ガイド、設計と実装の資料。詳しくは[開発ガイド](docs/개발%20안내.md)(韓国語)を参照してください。 |

## ライセンス

Copyright (C) 2026 hanabi-flex

このプログラムは、[GNU GPLバージョン3](LICENSE)に基づいて使用、改変、配布することができます。追加条項は[NOTICE.txt](NOTICE.txt)に記載しています。このプログラムには、いかなる保証もありません。

オリジナルまたは改変したバージョンを配布するときは、次の事項を守ってください。これは理解を助けるための要約であり、効力を持つのはLICENSEとNOTICE.txtの原文です。

- 有償・無償を問わず、配布した実行ファイルに対応するソースコード全体を、配布先にGPLバージョン3の条件で提供する必要があります。NOTICE.txtに記載されているMicrosoftのライブラリのソースコードは提供する必要がありません。
- LICENSE、NOTICE.txt、著作権表示を一緒に配布する必要があります。
- 改変したバージョンには、改変した事実と日付を表示し、オリジナルとは異なることが分かるようにする必要があります。このプログラムの名前を改変したバージョンに使用する商標権は付与しないため、別の名前を付けてください。
- プログラムアイコンはGPLの対象ではありません。改変したソースコードからビルドしたプログラムを配布するときは、自分で用意したアイコンに変更する必要があります。

同梱しているソフトウェアにはそれぞれのライセンスが適用され、一部のMicrosoftのファイルはオープンソースではありません。一覧とライセンスは[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)に記載しています。ビルドしたプログラムを配布するときは、このファイルと`licenses`フォルダーも一緒に配布し、それぞれのライセンスの条件を守る必要があります。

EFSプロファイルはこのプログラムには含まれておらず、[hellojo011/Xperia_KR_EFS_REPO](https://github.com/hellojo011/Xperia_KR_EFS_REPO)からダウンロードします。

これは非公式のプログラムです。Sony、Qualcomm、Google、Microsoft、および各通信事業者は、このプログラムの開発、承認、サポートを行っていません。
