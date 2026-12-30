<#
시험 도구와 로그 내보내기의 시험. Windows PowerShell 5.1로 실행한다.
가짜 CLI, 가짜 ADB와 가짜 Fastboot만 실행하므로 기기, ADB 서버와 드라이버를 건드리지 않는다. 시리얼과 IMEI는 지어낸 값이다.
#>
$ErrorActionPreference = 'Stop'
$source = $PSScriptRoot
$base = Join-Path ([IO.Path]::GetTempPath()) ('remote-test-' + [guid]::NewGuid().ToString('N'))
# 공백과 한글이 있는 경로에서 시험한다.
$bundle = Join-Path $base '내려받은 파일 (1)\SonyVoLTE-Test'
$fake = Join-Path $base 'fake'
$script:count = 0; $script:bad = 0
$shown = New-Object Collections.ArrayList
$allCalls = New-Object Collections.ArrayList
$serial = 'QX99ZZTEST'
$otherSerial = 'QY88WWTEST'
$imei = '123456789012345'

function Assert($Condition, [string]$Name) {
    $script:count++
    if (!$Condition) { $script:bad++; [Console]::WriteLine("FAIL $Name") }
}

$fakeSource = @'
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

static class Fake
{
    static string folder = Environment.GetEnvironmentVariable("REMOTE_TEST_FAKE");
    static string serial = "QX99ZZTEST";
    static string Read(string name) { var p = Path.Combine(folder, name); return File.Exists(p) ? File.ReadAllText(p).Trim() : ""; }
    static void Line(string text) { Console.Out.Write(text + "\n"); Console.Out.Flush(); }

    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var tool = Path.GetFileNameWithoutExtension(Environment.GetCommandLineArgs()[0]).ToLowerInvariant();
        var all = string.Join(" ", args);
        File.AppendAllText(Path.Combine(folder, "calls.txt"), tool + " " + all + "\n");
        var scenario = Read("scenario.txt");
        // 받은 시리얼이 연결된 기기의 것이 아니면 실제 도구처럼 실패한다.
        for (var i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] != "-s" && args[i] != "--serial" || args[i + 1] == serial) continue;
            if (tool == "sonyvolte") return Result(args[0], 1, "\"device-other-serial\"", "{}");
            Console.Error.Write("error: device '" + args[i + 1] + "' not found\n");
            return 1;
        }
        var isAndroid = Read("mode.txt") == "adb";
        if (tool != "sonyvolte" && isAndroid != (tool == "adb")) { Console.Error.Write("error: no devices found\n"); return 1; }
        if (tool == "adb") { Line(all.Contains("getprop |") ? "[ro.boot.vbmeta.boot.digest]: [" + new string('a', 64) + "]" : "value of " + serial); return 0; }
        if (tool == "fastboot")
        {
            Console.Error.Write("(bootloader) " + args.Last() + ": yes\nOKAY\n");
            if (scenario == "getvar-hang") Thread.Sleep(60000);
            return 0;
        }
        if (args.Last() != "--events") return 5;
        var name = args[0] + " " + (args.Length > 2 ? args[1] : "");
        if (scenario == "no-result:" + name.Trim()) { Console.Error.Write("Traceback C:\\Users\\someone\\x.py\n"); return 1; }
        if (scenario == "fail:" + name.Trim()) return Result(name, 1, "\"failed\"", "{}");
        switch (name.Trim())
        {
            case "devices list": return Devices(scenario);
            case "devices info": return Result(name, 0, "null", "{\"serial\":\"" + serial + "\",\"modelCode\":\"XQ-TEST\",\"modelName\":null,\"build\":\"1.2.3\"}");
            case "boot check": return Result(name, 0, "null", "{\"state\":\"unknown\",\"cause\":\"no-reference\"}");
            case "boot inspect": return Result(name, 0, "null", "{\"partitions\":[{\"partition\":\"boot\",\"state\":\"stock\"}]}");
            case "root check":
                Line("{\"type\":\"action\",\"action\":\"root-consent\",\"args\":{}}");
                return scenario == "no-root" ? Result(name, 1, "\"root-denied\"", "{\"denial\":\"denied\"}") : Result(name, 0, "null", "{}");
            case "dependencies check":
                var isReady = File.Exists(Path.Combine(folder, "adb-ready"));
                Console.Out.Write("{\"type\":\"result\",\"exitCode\":0,\"reason\":null,\"items\":[{\"id\":\"driver\",\"state\":\"missing\"},{\"id\":\"adb\",\"state\":\"" + (isReady ? "installed" : "missing") + "\"}],\"data\":{}}\n");
                return 0;
            case "dependencies install": File.WriteAllText(Path.Combine(folder, "adb-ready"), ""); return Result(name, 0, "null", "{}");
            case "device reboot":
                var to = args[Array.IndexOf(args, "--to") + 1];
                if (to != "system") Line("{\"type\":\"action\",\"action\":\"admin-consent\",\"args\":{}}");
                Line("{\"type\":\"log\",\"kind\":\"output\",\"key\":null,\"text\":\"USB\\\\VID_0FCE&PID_0DDE\\\\" + serial + "\"}");
                if (scenario.StartsWith("list-fails:")) File.WriteAllText(Path.Combine(folder, "list-fails"), "");
                if (scenario == "list-fails:4") return Result(name, 4, "\"timeout\"", "{}");
                if (scenario == "list-fails:none") return 1;
                if (scenario == "back:" + to) { File.WriteAllText(Path.Combine(folder, "mode.txt"), "adb"); return Result(name, 2, "\"device-other-mode\"", "{}"); }
                if (scenario == "driver:" + to) { File.WriteAllText(Path.Combine(folder, "mode.txt"), to); return Result(name, 2, "\"driver-failed\"", "{}"); }
                if (scenario != "stay:" + to) File.WriteAllText(Path.Combine(folder, "mode.txt"), to == "system" ? "adb" : to == "fastboot" ? "fastbootd" : to);
                return Result(name, 0, "null", "{}");
            default: return Result(name, 0, "null", "{\"text\":\"한글 확인\"}");
        }
    }

    static int Devices(string scenario)
    {
        if (File.Exists(Path.Combine(folder, "list-fails"))) return Result("devices list", 1, "\"command-failed\"", "{}");
        var one = "{\"serial\":\"" + serial + "\",\"maskedSerial\":\"QX99••••ST\",\"mode\":\"" + (Read("mode.txt") == "" ? "adb" : Read("mode.txt")) + "\",\"state\":\"";
        var list = scenario == "none" ? "" : scenario == "unauthorized" ? one + "unauthorized\"}" : one + "device\"}";
        if (scenario == "two") list += "," + one.Replace(serial, "QY88WWTEST") + "device\"}";
        return Result("devices list", 0, "null", "{\"devices\":[" + list + "]}");
    }

    static int Result(string command, int code, string reason, string data)
    {
        Line("{\"type\":\"result\",\"command\":\"" + command.Trim() + "\",\"exitCode\":" + code + ",\"reason\":" + reason + ",\"items\":[],\"data\":" + data + "}");
        return code;
    }
}
'@

function Set-Fake([string]$Scenario = '', [string]$Mode = 'adb') {
    [IO.File]::WriteAllText("$fake\scenario.txt", $Scenario)
    [IO.File]::WriteAllText("$fake\mode.txt", $Mode)
    if (Test-Path "$fake\calls.txt") { $allCalls.AddRange(@(Get-Call)) }
    [IO.File]::WriteAllText("$fake\calls.txt", '')
    [IO.File]::Delete("$fake\list-fails")
    $shown.Clear()
}
function Get-Call { @([IO.File]::ReadAllLines("$fake\calls.txt") | Where-Object { $_ }) }
function Get-Reboot { @(Get-Call | Where-Object { $_ -match '--to (\w+)' } | ForEach-Object { $_ -replace '.*--to (\w+).*', '$1' }) -join ',' }
function Get-LastLog { Read-TextFile ((Get-ChildItem -LiteralPath $Results -Filter 'test-*.txt' | Sort-Object LastWriteTime | Select-Object -Last 1).FullName) }

$environment = @{}
foreach ($name in 'USERPROFILE', 'USERNAME', 'COMPUTERNAME', 'USERDOMAIN', 'REMOTE_TEST_FAKE') { $environment[$name] = [Environment]::GetEnvironmentVariable($name) }

try {
    $null = New-Item -ItemType Directory "$bundle\tools", "$bundle\SonyVoLTE\cli", "$bundle\SonyVoLTE\data\tools\platform-tools", $fake
    Copy-Item "$source\tools\*.ps1" "$bundle\tools"
    Copy-Item "$source\*.bat" $bundle
    $legacySource = "param([switch]`$List)`r`nif (!`$List) { throw 'not a list' }`r`nMicrosoft.PowerShell.Utility\Write-Host 'legacy list'`r`n" +
        "Microsoft.PowerShell.Utility\Write-Host ([IO.File]::ReadAllText(`"`$env:REMOTE_TEST_FAKE\legacy.txt`"))"
    [IO.File]::WriteAllText("$bundle\cleanup-legacy.ps1", $legacySource)
    [IO.File]::WriteAllText("$fake\legacy.txt", '드라이버: 0개 (제거할 수 있음 0개, 지금 사용 중 0개)')
    Add-Type -TypeDefinition $fakeSource -OutputAssembly "$fake\fake.exe" -OutputType ConsoleApplication
    foreach ($path in 'cli\sonyvolte.exe', 'data\tools\platform-tools\adb.exe', 'data\tools\platform-tools\fastboot.exe') { Copy-Item "$fake\fake.exe" "$bundle\SonyVoLTE\$path" }
    [IO.File]::WriteAllText("$bundle\files.txt", "$((Get-FileHash "$bundle\cleanup-legacy.ps1").Hash.ToLower()) cleanup-legacy.ps1`n$('0' * 64) SonyVoLTE\gone.dll`n")
    $env:REMOTE_TEST_FAKE = $fake
    $env:USERPROFILE = 'C:\Users\홍길동'; $env:USERNAME = '홍길동'; $env:COMPUTERNAME = 'TESTDESK-7'; $env:USERDOMAIN = 'TESTDESK-7'

    # ── 파일 모양

    foreach ($file in Get-ChildItem "$source\tools\*.ps1", "$source\*.ps1") {
        $bytes = [IO.File]::ReadAllBytes($file.FullName)
        Assert ($bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) "BOM: $($file.Name)"
        $errors = $null
        $null = [Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$null, [ref]$errors)
        Assert (!$errors) "문법: $($file.Name)"
    }
    foreach ($file in Get-ChildItem "$source\*.bat") {
        $text = [IO.File]::ReadAllText($file.FullName)
        Assert ($text -notmatch '[^\x00-\x7f]' -and $text -notmatch '(?<!\r)\n') "ASCII와 CRLF: $($file.Name)"
        Assert ($text -match 'tools\\([a-z-]+\.ps1)' -and (Test-Path "$source\tools\$($Matches[1])")) "부르는 스크립트가 있음: $($file.Name)"
    }

    # zip 안에서 누르면 탐색기가 bat 하나만 임시 폴더에 푼다.
    $alone = "$base\Temp1_SonyVoLTE-Test (1).zip"
    $null = New-Item -ItemType Directory $alone
    foreach ($file in Get-ChildItem "$source\*.bat") {
        Copy-Item -LiteralPath $file.FullName $alone
        $output = cmd /d /c "echo. | `"$alone\$($file.Name)`" 2>&1" | Out-String
        Assert ($LASTEXITCODE -eq 1 -and $output -match 'Extract the whole zip first' -and $output -notmatch '-File') "압축을 풀지 않으면 안내함: $output"
    }

    # 정리 도구의 bat은 관리자 권한을 묻기 전에 확인한다. 확인이 빠져도 제거하지 않게 /list로 부른다.
    Copy-Item -LiteralPath (Join-Path $source '..\..\src\cleanup\이전 도구 정리.bat') "$alone\1. cleanup.bat"
    $output = cmd /d /c "echo. | `"$alone\1. cleanup.bat`" /list 2>&1" | Out-String
    Assert ($output -match 'Extract the whole zip first' -and $output -notmatch '-File') "압축을 풀지 않으면 정리 도구도 안내함: $output"

    # 안내문에 적은 문구가 스크립트에도 있다. bat이 보이는 문구와 정리 도구의 문구도 본다.
    $guide = [Net.WebUtility]::HtmlDecode([IO.File]::ReadAllText("$source\시험 절차.html"))
    $legacyPath = Join-Path (Split-Path -Parent (Split-Path -Parent $source)) 'src\cleanup\cleanup-legacy.ps1'
    $sources = @(Get-ChildItem "$source\tools\*.ps1", "$source\*.bat" | ForEach-Object { [IO.File]::ReadAllText($_.FullName) }) + [IO.File]::ReadAllText($legacyPath) -join "`n"
    foreach ($phrase in @(
            'Extract the whole zip first, then run this file again.', '이전 도구의 드라이버가 남아 있습니다.', '들어가지 않고 Android로 켜져 있습니다.', '제거할 항목이 없습니다.'
            "필수 드라이버가 '없음'으로 기록되는 것은 정상입니다.", '프로그램의 기종 표에 없는 모델입니다.', '시작하지 않았습니다.', '루트 권한을 확인하지 못했습니다.'
            '이 PC의 보안 설정 때문에 시험 도구를 실행할 수 없습니다.', '폴더의 파일이 모자랍니다.', '결과를 저장할 수 없습니다.', 'PC 점검과 ADB 준비', 'Android에서 읽기'
            '루트로 읽기 (루팅한 폰만)', '재부팅 시험 1 (Bootloader와 Fastboot)', '재부팅 시험 2 (Fastboot로 바로)', '전원 버튼과 볼륨 위 버튼을 함께 10초쯤 길게 누르세요.')) {
        Assert ($guide.Contains($phrase) -and $sources.Contains($phrase)) "안내문과 스크립트의 문구가 같음: $phrase"
    }

    # 패치 시험의 안내문은 앱과 스크립트의 문구를 <code>에, 나머지(Windows와 폰의 문구, 파일 이름)를 <kbd>에 적는다.
    $patchGuide = [IO.File]::ReadAllText("$source\패치 시험 절차.html")
    $words = [IO.File]::ReadAllText((Join-Path $source '..\..\src\lang\ko-KR.json')).Replace('\n', ' ') + $sources
    $phrases = @([regex]::Matches($patchGuide, '<code>(.*?)</code>') | ForEach-Object { [Net.WebUtility]::HtmlDecode($_.Groups[1].Value) } | Sort-Object -Unique)
    Assert ($phrases.Count -gt 50) '안내문에서 앱의 문구를 읽음'
    foreach ($phrase in $phrases) { Assert ($words.Contains($phrase)) "안내문의 문구가 앱에 있음: $phrase" }
    foreach ($match in [regex]::Matches($patchGuide, 'href="#([^"]+)"')) { Assert ($patchGuide.Contains("id=`"$($match.Groups[1].Value)`"")) "안내문의 링크: $($match.Value)" }
    Assert ([IO.File]::ReadAllText($legacyPath).Contains('"드라이버: $($drivers.Count)개 (')) '정리 도구가 드라이버의 수를 알리는 형식'

    # ── 시험 도구

    . "$bundle\tools\device-test.ps1" -LoadOnly
    function Get-RegisteredSerial { $otherSerial }
    function Get-AccountName { 'familyadmin' }
    function Read-Host { if ($script:answers.Count) { $script:answers[0]; $script:answers = @($script:answers | Select-Object -Skip 1) } else { 'n' } }
    function Write-Host { param($Object, $ForegroundColor, [switch]$NoNewline) $null = $shown.Add("$Object") }
    function Get-PcInfo { 'Windows: fake' }
    function Get-PhoneInf { 'oem1.inf | fake.cat | 1 | 0' }
    function Get-PhoneDevice {
        $mode = [IO.File]::ReadAllText("$fake\mode.txt")
        $id = switch ($mode) { 'bootloader' { 'USB\VID_0FCE&PID_0DDE' } 'fastbootd' { 'USB\VID_18D1&PID_4EE0' } default { 'USB\VID_0FCE&PID_0000' } }
        [pscustomobject]@{ Id = $id; Status = 'OK'; Problem = '0'; Class = 'USBDevice'; Name = 'fake'; Service = 'WINUSB'; Inf = 'winusb.inf'; Provider = 'Microsoft'; Version = '10' }
    }
    $DeviceLimit = 0
    $script:answers = @()

    # 허용 목록
    $refused = @(
        , @('engine', 'bootloader unlock --serial QX99ZZTEST --yes'), @('engine', 'bootloader lock --serial QX99ZZTEST --yes')
        @('engine', 'flash partition --serial QX99ZZTEST --yes'), @('engine', 'efs upload --serial QX99ZZTEST'), @('engine', 'efs diag-open --serial QX99ZZTEST')
        @('engine', 'config set language ko-KR'), @('engine', 'dependencies install driver --yes'), @('engine', 'dependencies install adb driver --yes')
        @('engine', 'dependencies install --yes'), @('engine', 'dependencies remove adb --yes'), @('engine', 'apk install --serial QX99ZZTEST')
        @('engine', 'device reboot --to recovery --wait 60 --serial QX99ZZTEST --yes'), @('engine', 'device reboot --to bootloader --wait 60 --yes')
        @('engine', 'device reboot --to bootloader --wait 60 --serial QX99ZZTEST --yes --yes'), @('engine', 'version --source app'), @('engine', 'VERSION')
        @('engine', 'boot check --serial --yes'), @('engine', ''), @('powershell', 'version')
        @('adb', '-s QX99ZZTEST reboot'), @('adb', '-s QX99ZZTEST shell setprop persist.usb.eng 1'), @('adb', '-s QX99ZZTEST shell getprop ro.serialno')
        @('adb', '-s QX99ZZTEST push a b'), @('adb', 'kill-server'), @('adb', 'devices'), @('adb', 'shell getprop ro.product.model')
        @('fastboot', '-s QX99ZZTEST flash boot_a x.img'), @('fastboot', '-s QX99ZZTEST oem unlock 0x0'), @('fastboot', '-s QX99ZZTEST getvar all')
        @('fastboot', '-s QX99ZZTEST getvar serialno'), @('fastboot', '-s QX99ZZTEST reboot'), @('fastboot', '-s QX99ZZTEST erase userdata')
    )
    Set-Fake
    foreach ($item in $refused) {
        $isRefused = $false
        try { $null = Invoke-Allowed $item[0] @($item[1] -split ' ') 5 { } } catch { $isRefused = $_.Exception.Message -match '허용하지 않은' }
        Assert $isRefused "거부: $($item -join ' ')"
    }
    foreach ($arguments in @(
            , @('-s', 'QX99ZZTEST', 'shell', 'getprop ro.product.model; reboot'), @('-s', "QX99ZZTEST`nreboot", 'shell', 'getprop', 'ro.product.model')
            @('-s', 'QX99ZZTEST;reboot', 'shell', 'getprop', 'ro.product.model'), @('-s', 'QX99ZZTEST', 'shell getprop', 'ro.product.model')
            @('-s', 'QX99ZZTEST', 'shell', 'getprop', "ro.product.model`n"), @('-s', 'QX99ZZTEST', 'shell', 'getprop | grep ro.boot.vbmeta; reboot'))) {
        Assert (!(Test-Allowed adb $arguments)) "나눈 인수나 섞은 명령을 거부: $($arguments -join '|')"
    }
    Assert (!(Get-Call)) '거부한 명령은 실행하지 않음'
    # 5.1에서는 배열을 넘겨받은 함수가 원래 배열을 바꿀 수 있다.
    $arguments = [string[]]@('-s', $serial, 'shell', 'getprop', 'ro.product.model')
    Assert ((Test-Allowed adb $arguments) -and $arguments[1] -ceq $serial) '검사한 인수를 바꾸지 않음'
    $lines = New-Object Collections.ArrayList
    $ended = Invoke-Allowed adb $arguments 5 { param($line) $lines.Add($line) }
    Assert ($ended -is [hashtable] -and $ended.Code -eq 0 -and @(Get-Call) -contains "adb -s $serial shell getprop ro.product.model") '시리얼을 그대로 넘기고 결과 하나만 돌려줌'
    $isKnown = @($Allowed.engine | Where-Object { $_ -match 'unlock|bootloader lock|flash|upload|config set|open|remove|uninstall|recovery|apk install' })
    Assert (!$isKnown) '허용 목록에 기록하는 명령이 없음'
    $starts = @(Select-String -Path "$source\tools\*.ps1" -Pattern 'Diagnostics\.Process\]::Start|Start-Process|Invoke-Expression|&\s+\$ToolPaths|\badb\.exe\s')
    Assert (@($starts | Where-Object { $_.Line -notmatch 'explorer\.exe' }).Count -eq 1) '프로그램을 실행하는 곳은 하나'

    # 단계
    Initialize-Mask
    Open-Log
    Set-Fake; $script:answers = @('n')
    Assert (!(Invoke-Step 4) -and !(Get-Call)) 'y가 아니면 아무것도 실행하지 않음'
    $script:answers = @('y')
    Assert (Invoke-Step 1) 'PC 점검을 마침'
    Assert ((Get-Call) -contains 'sonyvolte dependencies install adb --yes --events') 'ADB만 준비'
    Assert (($shown -join "`n") -notmatch '드라이버가 남아') '이전 드라이버가 없으면 정리를 권하지 않음'
    Assert (($shown -join "`n") -match 'legacy list' -and ($shown -join "`n") -match '없음: SonyVoLTE\\gone\.dll') '이전 도구의 흔적과 없어진 파일을 알림'
    Set-Fake; $script:answers = @('y')
    Assert ((Invoke-Step 1) -and !(@(Get-Call) -match 'install')) '이미 준비한 ADB는 다시 설치하지 않음'
    [IO.File]::WriteAllText("$fake\legacy.txt", '드라이버: 12개 (제거할 수 있음 0개, 지금 사용 중 12개)')
    Set-Fake; $script:answers = @('y')
    Assert ((Invoke-Step 1) -and ($shown -join "`n") -match "드라이버가 남아 있습니다.*'1\. 이전 도구 정리\.bat'") '이전 드라이버가 남았으면 먼저 정리하라고 알림'
    foreach ($case in 'no-result:dependencies check', 'fail:dependencies check') {
        Set-Fake $case; $script:answers = @('y')
        Assert ((Invoke-Step 1) -and ($shown -join "`n") -notmatch '시험 도구 오류') "점검 결과가 없어도 도구 오류가 아님: $case"
    }
    Set-Fake 'no-result:version'; $script:answers = @('y')
    Assert (!(Invoke-Step 1) -and ($shown -join "`n") -match '결과를 받지 못했습니다') '프로그램이 실행되지 않으면 멈춤'

    Set-Fake; $script:answers = @('ㅛ', '모름')
    $isDone = Invoke-Step 2
    Assert ($isDone -is [bool] -and $isDone -and ($shown -join "`n") -notmatch '실패') 'Android에서 읽기를 마침'
    Assert (!(Get-Reboot) -and @(Get-Call | Where-Object { $_ -like 'adb *' }).Count -eq $Properties.Count + 1) '읽기만 함'
    Assert ((Get-LastLog) -match '한글 확인' -and (Get-LastLog) -match ('a' * 64)) '한글 출력과 부팅 해시를 기록'
    Set-Fake 'fail:boot check'; $script:answers = @('y')
    Assert ((Invoke-Step 2) -and ($shown -join "`n") -match '실패한 항목 1개') '한 항목이 실패해도 나머지를 읽음'
    foreach ($case in @('none', '폰을 찾지 못했습니다'), @('unauthorized', '항상 허용'), @('two', '둘 이상')) {
        Set-Fake $case[0]; $script:answers = @('y')
        Assert (!(Invoke-Step 4) -and ($shown -join "`n") -match $case[1] -and !(Get-Reboot)) "기기 상태: $($case[0])"
    }

    Set-Fake; $script:answers = @('y')
    Assert ((Invoke-Step 3) -and @(Get-Call | Where-Object { $_ -match 'boot (inspect|check)' }).Count -eq 2) '루트로 읽고 다시 확인'
    Set-Fake 'no-root'; $script:answers = @('y')
    Assert (!(Invoke-Step 3) -and !(@(Get-Call) -match 'inspect')) '루트를 얻지 못하면 파티션을 읽지 않음'

    Set-Fake; $script:answers = @('y')
    Assert ((Invoke-Step 4) -and (Get-Reboot) -eq 'bootloader,fastboot,system') '재부팅 시험 1의 순서'
    Assert (($shown -join "`n") -notmatch '실패|볼륨 위') '모두 성공하면 다시 켜는 방법을 보이지 않음'
    Assert (($shown -join "`n") -match 'Bootloader: .*관리자 권한 물음, 드라이버 winusb\.inf, 문제 코드 0') '모드마다 드라이버와 결과를 보임'
    Assert (@(Get-Call | Where-Object { $_ -like 'fastboot *' }).Count -eq 2 * $Variables.Count) '두 모드에서 값을 읽음'
    Set-Fake; $script:answers = @('y')
    Assert ((Invoke-Step 5) -and (Get-Reboot) -eq 'fastboot,system') '재부팅 시험 2의 순서'
    foreach ($case in @('driver:bootloader', 'bootloader'), @('stay:fastboot', 'bootloader,fastboot'), @('no-result:device reboot', 'bootloader'), @('fail:device reboot', 'bootloader'),
        @('list-fails:0', 'bootloader'), @('list-fails:4', 'bootloader'), @('list-fails:none', 'bootloader'), @('back:system', 'bootloader,fastboot,system')) {
        Set-Fake $case[0]; $script:answers = @('y')
        Assert (!(Invoke-Step 4) -and (Get-Reboot) -eq $case[1] -and ($shown -join "`n") -match '볼륨 위') "실패하면 다음 재부팅을 하지 않음: $($case[0])"
    }
    foreach ($case in @('back:bootloader', 4, $true), @('stay:bootloader', 4, $true), @('back:fastboot', 4, $false), @('back:fastboot', 5, $false)) {
        Set-Fake $case[0]; $script:answers = @('y')
        $isDone = Invoke-Step $case[1]
        $text = $shown -join "`n"
        Assert (!$isDone -and $text -match '들어가지 않고 Android로 켜져 있습니다' -and $text -notmatch '볼륨 위' -and ($text -match '메뉴에서 5를') -eq $case[2]) "Android로 돌아온 폰: $case"
    }
    & {
        function Show-PhoneDevice { if (Get-Reboot) { throw 'unexpected' } }
        Set-Fake; $script:answers = @('y')
        Assert (!(Invoke-Step 4) -and (Get-Reboot) -eq 'bootloader' -and ($shown -join "`n") -match '볼륨 위[\s\S]*시험 도구 오류') '예상하지 못한 오류에도 다시 켜는 방법을 알림'
    }
    # 단계가 끝난 뒤 Enter로 권하는 번호가 안내와 같다.
    & {
        $opened = $LogFile
        function Open-Log { $script:LogFile = New-Object IO.StringWriter }
        foreach ($case in @('back:bootloader', '4', 0, '5번을 합니다'), @('back:fastboot', '4', 0, '끝냅니다'), @('fail:device reboot', '4', 0, '끝냅니다'), @('', '4', 0, '5번을 합니다'),
            @('', '5', 0, '끝냅니다'), @('none', '4', 0, '4번을 합니다'), @('', '1', 0, '2번을 합니다'), @('', '1', 1, '끝냅니다')) {
            [IO.File]::WriteAllText("$fake\legacy.txt", "드라이버: $($case[2])개 (")
            Set-Fake $case[0]; $script:answers = @($case[1], 'y', '0')
            Start-Test
            $asked = @($shown | Where-Object { $_ -match 'Enter만 누르면' })
            Assert ($asked.Count -eq 2 -and $asked[1] -match $case[3]) "다음에 권하는 번호: $case, $asked"
            Assert ($shown[-1] -match $(if ($case[2]) { "이어서 '1\." } else { "이어서 '3\." })) "끝낼 때의 안내: $case, $($shown[-1])"
        }
        [IO.File]::WriteAllText("$fake\legacy.txt", '드라이버: 3개 (')
        Set-Fake; $script:answers = @('', 'y', '')
        Start-Test
        Assert (!$script:answers.Count -and ($shown -join "`n") -match '결과를 results 폴더에') '끝내기를 권할 때 Enter를 누르면 끝남'
        $script:LogFile = $opened
    }
    Set-Fake 'getvar-hang' 'bootloader'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $ended = Invoke-Allowed fastboot @('-s', $serial, 'getvar', 'product') 1 { }
    Assert ($ended.TimedOut -and $clock.Elapsed.TotalSeconds -lt 10) '끝나지 않는 명령을 멈춤'
    $allCalls.AddRange(@(Get-Call))
    $withSerial = @($allCalls | Where-Object { $_ -match ' (-s|--serial) ' })
    Assert (!(@($allCalls) -match '[<>]') -and $withSerial.Count -gt 100 -and !($withSerial -notmatch " (-s|--serial) $serial( |$)")) '모든 명령에 기기의 시리얼을 그대로 넘김'
    $LogFile.Dispose()
    $written = Get-LastLog
    Assert ($written -notmatch $serial -and $written -match '<시리얼 \d{3}>' -and $written -notmatch 'QX99' -and $written -notmatch 'someone') '결과 파일에 시리얼과 사용자 폴더가 없음'
    Assert (!(($shown -join "`n") -match $serial)) '화면에 시리얼이 없음'

    # ── 가리기

    Add-Serial $serial
    $hash = Get-TextHash $serial
    $cases = @(
        "USB\VID_0FCE&PID_320D\$serial", "usb#vid_0fce&pid_320d#$($serial.ToLower())#{a5dcbf10}", "USB\\VID_0FCE&PID_320D&MI_01\\7&abc&0&0001", "serial=$($serial.ToLower())!"
        "USB\VID_18D1&PID_4EE0\UNKNOWN123", "`"serialHash`": `"$hash`"", "stock\$($hash.ToUpper()).json", "IMEI:$imei,", "89000000000000000001"
        "C:\Users\홍길동\Desktop", 'C:\\Users\\홍길동\\Desktop', 'C:/users/홍길동/x', '"C:\\Users\\\ud64d\uae38\ub3d9\\x"', 'D:\Users\someone else\x', '홍길동의 PC', 'testdesk-7\x'
        'D:\Users\홍길동\Documents\a', 'C:\Users\홍길동-old\x', '"D:\\Users\\\ud64d\uae38\ub3d9\\x"', 'TESTDESK-7\neighbor', 'by familyadmin.', 'C:\Users\someone\OneDrive - 한빛상사\a'
        '"C:\\Users\\someone\\OneDrive - \ud55c\ube5b\uc0c1\uc0ac\\a"', '%USERPROFILE%\OneDrive - 한빛 상사', 'S-1-12-1-1-2-3-4'
        '\Device\HarddiskVolume3\Users\someone\Downloads\adb.exe', '"\\Device\\HarddiskVolume3\\Users\\someone\\x"'
        ('USB\\VID_0FCE&PID_0DDE\\QX99' + '\u2022' * 4 + 'WQ'), ('USB\VID_0FCE&PID_0DDE\QX99' + ([string][char]0x2022 * 4) + 'WQ')
        '"maskedSerial":"QX99' + ([string][char]0x2022 * 4) + 'ST"', 'XQ-TEST_QX99xxxxST_20261228', 'S-1-5-21-1-2-3-1001', 'fastboot oem unlock 0x0123456789ABCDEF'
        'D:\한빛상사 자료\someone\init_boot.sin', '"tools.adb":"E:\\한빛상사\\adb.exe"', 'E:/someone/x.img', 'E:\자료\홍길동\한빛상사\x.img', '\Device\HarddiskVolume5\한빛상사 자료\x.exe', '"D:\\\ud55c\ube5b\\x"'
        'C:\Users\홍길동\Downloads\한빛상사\patched.img', '"C:\\Users\\someone\\자료\\한빛상사\\x.img"', 'C:\Users\Public\한빛상사\x.img', '%USERPROFILE%/한빛상사/x.img'
        '\\nas\한빛상사\x.img', '"\\\\nas\\한빛상사\\x.img"', '\\192.168.0.2\share\한빛상사\x.img', "pull`n\\nas\한빛상사\x"
        '"folder": "D:\\한빛상사"', '"folder":"C:\\Users\\someone\\Downloads\\한빛상사"', '{"m":"line\nD:\\한빛상사\\x.img"}', '{"m":"line\nC:\\Users\\Public\\한빛상사\\x.img"}'
        '(\Device\Mup\nas\한빛상사\x.exe)', '\\?\UNC\nas\한빛상사\x.img', '[\\nas\한빛상사\x.img]'
        '["oem","unlock","0x0123456789ABCDEF"]', 'oem unlock "0123456789ABCDEF"', '언락 코드: 0x0123456789ABCDEF'
        'boot_01012345678.img', 'boot-010-1234-5678.img', '01012345678_boot.img', '010.1234.5678', '(010) 1234-5678', '+82(0)10-1234-5678'
        '010-1234-5678', 'tel 01012345678.', '+82 10 1234 5678', 'someone@example.com'
        -join ("$serial C:\Users\홍길동".ToCharArray() | ForEach-Object { "$_" + [char]0 })
    )
    $forbidden = "(?i)QX99|WQ|UNKNOWN123|7&abc|$hash|$imei|89000000|홍길동|ud64d|someone|testdesk|neighbor|familyadmin|한빛|상사|ud55c|-old|S-1-(5-21|12)|0123456789ABCDEF|1234[-. ]?5678|@example"
    foreach ($case in $cases) {
        $safe = Protect-Text $case
        Assert ($safe -notmatch $forbidden -and !(Find-Leak $safe)) "가림: $($case.Replace([string][char]0, ''))"
        Assert ((Protect-Text $safe) -eq $safe) "다시 가려도 같음: $safe"
    }
    foreach ($case in "USB\VID_0FCE&PID_320D\$serial", "x $hash", $imei, 'C:\\Users\\someone\\x', "QX99xxxxST", 'a \ud64d\uae38\ub3d9', 'D:\Users\someone', '%USERPROFILE%\OneDrive - 한빛', '<PC>\neighbor', 'familyadmin', '\Device\HarddiskVolume3\Users\김\x', 'D:\자료\x', '"D:\\자료\\x"', '%USERPROFILE%\자료\x', '%USERPROFILE%\Downloads\자료\x', 'C:\Users\Public\자료\x', '\\nas\자료\x', 'x_01012345678', '010-1234-5678', 'a@b.co', 'fastboot oem unlock 0x0123456789ABCDEF') { Assert (Find-Leak $case) "남은 것을 찾음: $case" }
    foreach ($case in ('b' * 60 + '1234'), "$('1' * 20)$('b' * 44)", '2026-12-28T01:09:08.970+09:00', 'winusb.inf 10.0.26100.1', 'C:\Users\Public\x', 'C:\Windows\INF\oem1.inf', 'C:\Program Files (x86)\x\y.exe', 'C:\x.img', 'https://example.com/a/b', 'android.hardware.radio@1.6-service', '261111-1425', '20261228T010203Z-8a2017', '<PC>\<다른 계정> <사용자>', 'OneDrive - <조직>\x') {
        Assert ((Protect-Text $case) -eq $case -and !(Find-Leak $case)) "그대로 둠: $case"
    }

    foreach ($case in @(
            @('adb push E:\fw\x.img /data/local/tmp/x.img', 'adb push <폴더>\x.img /data/local/tmp/x.img'),
            @('\Device\HarddiskVolume5\Tools\adb.exe attempted to load \Device\HarddiskVolume3\Windows\System32\b.dll that', '<폴더>\adb.exe attempted to load \Device\HarddiskVolume3\Windows\System32\b.dll that'),
            @("failed to copy 'C:\Users\someone\Downloads\x.img' to '/sdcard/Download/x.img': remote", "failed to copy '%USERPROFILE%\Downloads\x.img' to '/sdcard/Download/x.img': remote"),
            @("'C:\fw\x.img' to '/sdcard/Download/x.img'", "'<폴더>\x.img' to '/sdcard/Download/x.img'"), @("'C:\x.img' to '/sdcard/Download/x.img'", "'C:\x.img' to '/sdcard/Download/x.img'"),
            @('"folder": "<시험 폴더>\\data\\x"', '"folder": "<시험 폴더>\\data\\x"'),
            @('C:\Users\someone\Downloads\x.img', '%USERPROFILE%\Downloads\x.img'), @('C:\Users\someone\AppData\Local\Temp\x', '%USERPROFILE%\AppData\Local\Temp\x'),
            @('"\\Device\\HarddiskVolume3\\Windows\\x.exe"', '"\\Device\\HarddiskVolume3\\Windows\\x.exe"'), @('\\?\USB#VID_1234', '\\?\USB#VID_1234'))) {
        $safe = Protect-Text $case[0]
        Assert ($safe -ceq $case[1] -and !(Find-Leak $safe)) "폴더만 가림: $safe"
    }
    Assert (!(Find-Leak 'D:\Users\<사용자>\x')) '가린 사용자 폴더는 남은 것으로 보지 않음'

    # 가림 표시의 낱말과 같은 이름, OneDrive 안의 시험 폴더.
    $oneDrive = '한빛상사\바탕 화면\SonyVoLTE-Test'
    foreach ($case in @('사용자', 'PC'), @('profile', '시리얼'), @('test', 'TEST-1'), @('hong', '장치')) {
        & {
            . "$bundle\tools\common.ps1"
            function Get-RegisteredSerial { $serial }
            function Get-AccountName { $case[0]; 'familyadmin' }
            $env:USERPROFILE = "C:\Users\$($case[0])"; $env:USERNAME = $case[0]; $env:COMPUTERNAME = $env:USERDOMAIN = $case[1]
            $Root = "$env:USERPROFILE\OneDrive - $oneDrive"
            Initialize-Mask
            $safe = Protect-Text ('\Device\HarddiskVolume12' + $Root.Substring(2) + '\x "\\Device\\HarddiskVolume3' + $Root.Substring(2).Replace('\', '\\') + '\\y"')
            Assert ($safe -ceq '<시험 폴더>\x "<시험 폴더>\\y"') "장치 이름으로 적은 시험 폴더: $safe"
            $text = "$($case[1]) 점검`r`n$($case[0]) $serial $env:USERPROFILE\x D:\Users\$($case[0])\y familyadmin`r`n$Root\a`r`n%USERPROFILE%\OneDrive - $oneDrive\b"
            $safe = Protect-Text $text
            $expected = "<PC> 점검`r`n<사용자> $((Protect-Text $serial)) %USERPROFILE%\x %USERPROFILE%\y <다른 계정>`r`n<시험 폴더>\a`r`n<시험 폴더>\b"
            Assert ($safe -ceq $expected -and (Protect-Text $safe) -ceq $safe -and !(Find-Leak $safe)) "이름이 $($case -join ', ')일 때: $safe"
            Assert (@(Find-Leak $text).Count -ge 4) "이름이 $($case -join ', ')일 때 남은 것을 찾음: $(Find-Leak $text)"
        }
    }
    $env:USERPROFILE = 'C:\Users\홍길동'; $env:USERNAME = '홍길동'; $env:COMPUTERNAME = $env:USERDOMAIN = 'TESTDESK-7'

    # 사용자 폴더 밖에 푼 시험 폴더.
    & {
        . "$bundle\tools\common.ps1"
        function Get-RegisteredSerial { }
        function Get-AccountName { }
        $Root = 'D:\한빛상사 자료\SonyVoLTE-Test'
        Initialize-Mask
        $text = '\Device\HarddiskVolume3\한빛상사 자료\SonyVoLTE-Test\adb.exe'
        $safe = Protect-Text $text
        Assert ($safe -ceq '<시험 폴더>\adb.exe' -and !(Find-Leak $safe) -and (Find-Leak $text)) "사용자 폴더 밖의 시험 폴더: $safe"
    }

    # 시리얼의 번호는 찾은 순서에 달리지 않는다.
    & {
        . "$bundle\tools\common.ps1"
        Add-Serial $otherSerial; Add-Serial $serial
        $first = "$(Protect-Text $serial) $(Protect-Text $otherSerial)"
        . "$bundle\tools\common.ps1"
        Add-Serial $serial.ToLower(); Add-Serial $otherSerial
        Assert ($first -match '^(<시리얼 \d{3}>) (?!\1)<시리얼 \d{3}>$' -and "$(Protect-Text $serial) $(Protect-Text $otherSerial)" -eq $first) "시리얼의 번호가 같음: $first"
    }

    # 장치 조회. 값이 없는 속성에는 Data가 없다.
    & {
        . "$bundle\tools\common.ps1"
        function Get-PnpDevice([switch]$PresentOnly) {
            [pscustomobject]@{ InstanceId = "USB\VID_0FCE&PID_320D\$serial"; Status = 'OK'; Class = 'WPD'; FriendlyName = '홍길동의 폰'; Service = 'x' }
            [pscustomobject]@{ InstanceId = 'USB\VID_1234&PID_0001\1'; Status = 'OK'; Class = 'Mouse'; FriendlyName = 'mouse'; Service = 'x' }
        }
        function Get-PnpDeviceProperty($InstanceId, $KeyName) {
            [pscustomobject]@{ KeyName = $KeyName[0]; Data = 'winusb.inf' }
            [pscustomobject]@{ KeyName = $KeyName[3] }
        }
        $lines = @(Get-PhoneDevice | ForEach-Object { Format-PhoneDevice $_ })
        Assert ($lines.Count -eq 1 -and $lines[0] -match 'winusb\.inf' -and $lines[0] -notmatch "$serial|홍길동") "장치 조회: $lines"
    }

    # ── 로그 내보내기

    $loadExport = {
        . "$bundle\tools\export-logs.ps1" -LoadOnly
        function Get-RegisteredSerial { }
        function Get-AccountName { }
        function Get-PcInfo { "PC 이름 $env:COMPUTERNAME" }
        function Get-PhoneInf { }
        function Get-PhoneDevice([switch]$All) { }
        function Get-BlockEvent { '없음' }
        function Show-Zip([string]$Path) { $script:zip = $Path }
        $SetupLogs = "$base\INF"
    }
    . $loadExport
    $null = New-Item -ItemType Directory $SetupLogs
    $setup = ">>>  [Device Install - USB\VID_0FCE&PID_0DDE\$otherSerial]`r`n     dvi: {Core}`r`n<<<  [Exit status: SUCCESS]`r`n`r`n" +
        ">>>  [Device Install - USB\VID_1234&PID_0001\PRIVATEMOUSE]`r`n     inf: mouse.inf`r`n<<<  [Exit status: SUCCESS]`r`n"
    [IO.File]::WriteAllText("$SetupLogs\setupapi.dev.log", $setup)

    function Export-Test {
        $script:zip = $null; $shown.Clear()
        Start-Sleep -Milliseconds 1100
        Start-Export
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($script:zip)
        $files = @{}
        try {
            foreach ($entry in $archive.Entries) {
                $reader = New-Object IO.StreamReader $entry.Open()
                $files[$entry.FullName] = $reader.ReadToEnd()
                $reader.Dispose()
            }
        }
        finally { $archive.Dispose() }
        $files
    }

    # data 폴더와 시험 결과가 없을 때
    Remove-Item -LiteralPath "$bundle\SonyVoLTE\data", "$bundle\results" -Recurse
    $files = Export-Test
    Assert ($files.ContainsKey('summary.txt') -and $files['summary.txt'] -match 'data 폴더가 없습니다' -and $files.ContainsKey('pc.txt')) 'data 폴더가 없어도 만듦'

    $data = "$bundle\SonyVoLTE\data"
    $folders = 'history', 'logs', 'stock', 'backup\XQ-TEST_QX99xxxxST_20261228', 'work', 'output', 'cache', 'tools'
    foreach ($folder in $folders) { $null = New-Item -ItemType Directory "$data\$folder" -Force }
    $null = New-Item -ItemType Directory "$bundle\results", "$bundle\정리 백업 20261228-010203\Driver"
    $files = @{
        "$bundle\results\test-20261228-010203.txt" = 'result'
        "$bundle\results\photo.jpg" = 'image'
        "$bundle\정리 백업 20261228-010203\정리 기록.txt" = @(
            '**********************', 'Windows PowerShell 기록 시작', '사용자 이름: TESTDESK-7\familyadmin', 'RunAs 사용자: OTHER\familyadmin', '**********************', ''
            '드라이버를 백업하고 제거합니다.', '  oem2.inf (C:\Users\홍길동\x)', '**********************', 'Windows PowerShell 기록 끝', '**********************') -join "`r`n"
        "$bundle\정리 백업 20261228-010203\시스템 PATH.txt" = 'path'
        "$data\settings.json" = '{"tools.adb":"C:\\Users\\홍길동\\adb.exe"}'
        "$data\dependencies.json" = '{}'
        "$data\history\20261228T010203Z-aaaaaa.json" = "{`"device`":{`"serialHash`":`"$hash`"},`"log`":[`"USB\\VID_0FCE&PID_320D\\$serial`"]}"
        "$data\history\20261228T010204Z-bbbbbb.json" = "{`"log`":[`"$($serial.ToLower()) $imei`"]}"
        "$data\logs\engine-20261228.log" = 'log'
        "$data\logs\modem.img" = 'image'
        "$data\stock\$hash.json" = '{"reference":null}'
        "$data\backup\XQ-TEST_QX99xxxxST_20261228\modem.img" = 'modem'
        "$data\work\init_boot.img" = 'image'
        "$data\output\log.txt" = 'user file'
    }
    foreach ($path in $files.Keys) { [IO.File]::WriteAllText($path, $files[$path]) }
    # UTF-16으로 쓴 기록
    [IO.File]::WriteAllText("$data\logs\helper-20261228.log", "$serial 홍길동", [Text.Encoding]::Unicode)
    $files = Export-Test
    $expected = 'app/dependencies.json,app/settings.json,cleanup/1.txt,data.txt,devices.txt,events.txt,files.txt,history/20261228T010203Z-aaaaaa.json,history/20261228T010204Z-bbbbbb.json,' +
        'legacy.txt,logs/engine-20261228.log,logs/helper-20261228.log,pc.txt,results/test-20261228-010203.txt,setupapi.txt,stock/1.json,summary.txt'
    Assert ((@($files.Keys | Sort-Object) -join ',') -eq $expected) "넣는 파일: $(@($files.Keys | Sort-Object) -join ',')"
    $joined = ($files.Keys + $files.Values) -join "`n"
    Assert ($joined -notmatch "$forbidden|QY88|PRIVATEMOUSE") '내보낸 글에 가릴 것이 없음'
    Assert ($files['cleanup/1.txt'] -match '\A\s*드라이버를 백업하고 제거합니다\.[\s\S]*oem2\.inf \(%USERPROFILE%[\s\S]*기록 끝') "정리 기록은 본문만: $($files['cleanup/1.txt'])"

    Assert ($files['data.txt'] -ceq "backup\XQ-TEST_<시리얼 일부>_20261228\modem.img | 5`r`nwork\init_boot.img | 5") "백업과 변환한 이미지는 이름과 크기만: $($files['data.txt'])"

    # 가림 표시나 파일 이름과 같은 이름을 쓰는 PC에서도 결과가 빠지지 않는다.
    foreach ($case in @('사용자', 'DESKTOP-1'), @('test', 'PC')) {
        & {
            . $loadExport
            $env:USERPROFILE = "C:\Users\$($case[0])"; $env:USERNAME = $case[0]; $env:COMPUTERNAME = $env:USERDOMAIN = $case[1]
            [IO.File]::WriteAllText("$bundle\results\test-20261228-010203.txt", "$($case[1]) 점검 $env:USERPROFILE\x D:\Users\$($case[0])\y")
            $files = Export-Test
            Assert ((@($files.Keys | Sort-Object) -join ',') -eq $expected -and $files['summary.txt'] -notmatch '뺌') "이름이 $($case -join ', ')일 때 넣는 파일: $($files['summary.txt'])"
            Assert ($files['results/test-20261228-010203.txt'] -ceq '<PC> 점검 %USERPROFILE%\x %USERPROFILE%\y') '가림 표시를 두 번 바꾸지 않음'
        }
    }
    $env:USERPROFILE = 'C:\Users\홍길동'; $env:USERNAME = '홍길동'; $env:COMPUTERNAME = $env:USERDOMAIN = 'TESTDESK-7'
    Assert ($files['setupapi.txt'] -match 'VID_0FCE' -and $files['setupapi.txt'] -notmatch '1234') '설치 기록은 Xperia의 구간만'
    Assert ($files['legacy.txt'] -match 'legacy list' -and $files['files.txt'] -match 'gone\.dll') '이전 도구와 파일 확인'
    Assert (!(Test-Path "$bundle\SonyVoLTE\data\stock\1.json") -and (Test-Path "$data\stock\$hash.json")) '원본을 바꾸지 않음'

    # 가리지 못한 것이 남으면 그 파일을 뺀다.
    & {
        function Protect-Text([string]$Text) { $Text }
        function Get-PcInfo { throw "$serial" }
        $files = Export-Test
        Assert ($files['summary.txt'] -match '알림 하나를 뺌' -and $files['summary.txt'] -notmatch $serial) '가리지 못한 알림만 뺌'
        Assert (!($files.Keys -match 'aaaaaa|bbbbbb') -and $files.ContainsKey('stock/1.json')) '가리지 못한 파일을 뺌'
        Assert ($files['summary.txt'] -match '뺌: history/20261228T010203Z-aaaaaa\.json' -and ($shown -join "`n") -match '뺌') '뺀 파일을 알림'
        Assert ((($files.Keys + $files.Values) -join "`n") -notmatch $forbidden) '뺀 뒤에도 가릴 것이 없음'
    }

    # ── 제한된 PowerShell과 bat으로 실행

    foreach ($name in 'device-test.ps1', 'export-logs.ps1') {
        $command = "`$ExecutionContext.SessionState.LanguageMode = 'ConstrainedLanguage'; & '$bundle\tools\$name'"
        $output = powershell.exe -NoProfile -ExecutionPolicy Bypass -Command $command | Out-String
        Assert ($output -match 'ConstrainedLanguage\)' -and $output -notmatch 'CategoryInfo') "제한된 PowerShell에서 안내하고 끝남: $output"
    }

    Set-Fake
    $output = cmd /d /c "(echo 0& echo.) | `"$bundle\2. 읽기와 재부팅 시험.bat`" 2>&1" | Out-String
    Assert ($LASTEXITCODE -eq 0 -and @(Get-ChildItem -LiteralPath "$bundle\results" -Filter 'test-*.txt').Count -eq 2) "공백과 한글이 있는 경로에서 bat 실행: $output"
    Assert (!(Get-Call)) '메뉴만 열면 아무것도 실행하지 않음'
}
finally {
    foreach ($name in $environment.Keys) { [Environment]::SetEnvironmentVariable($name, $environment[$name]) }
    Remove-Item -LiteralPath $base -Recurse -Force -ErrorAction SilentlyContinue
}
Remove-Item Function:Write-Host -ErrorAction SilentlyContinue
Write-Host "$($script:count - $script:bad)/$($script:count) 통과"
exit [int]($script:bad -gt 0)
