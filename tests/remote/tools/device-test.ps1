<#
다른 PC와 다른 기종에서 읽기와 재부팅만 시험한다. "2. 읽기와 재부팅 시험.bat"이 부른다.
기기에는 아래 허용 목록의 명령만 보낸다. 출력은 가린 뒤에만 화면과 results 폴더에 쓴다.
-LoadOnly  함수만 읽는다(시험용).
#>
param([switch]$LoadOnly)

# 스마트 앱 컨트롤 등이 켜져 있으면 PowerShell이 제한된 상태로 실행되어 아래의 함수를 쓸 수 없다.
if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') {
    Write-Host "이 PC의 보안 설정 때문에 시험 도구를 실행할 수 없습니다. 이 화면을 찍어서 알려 주세요. ($($ExecutionContext.SessionState.LanguageMode))"
    exit 1
}

. (Join-Path $PSScriptRoot 'common.ps1')

$PlatformTools = Join-Path $App 'data\tools\platform-tools'
$ToolPaths = @{
    engine = Join-Path $App 'cli\sonyvolte.exe'
    adb = Join-Path $PlatformTools 'adb.exe'
    fastboot = Join-Path $PlatformTools 'fastboot.exe'
}

$Properties = @(
    'ro.product.model', 'ro.product.device', 'ro.board.platform', 'ro.build.display.id', 'ro.build.version.release'
    'ro.build.version.sdk', 'ro.build.version.security_patch', 'ro.build.type', 'ro.build.tags', 'ro.boot.slot_suffix'
    'ro.boot.veritymode', 'ro.boot.verifiedbootstate', 'ro.boot.flash.locked', 'sys.oem_unlock_allowed'
    'persist.usb.eng', 'persist.sys.usb.config', 'sys.usb.config', 'sys.usb.state'
)
# 기종마다 해시가 있는 파티션이 달라 이름을 정해 두지 않고 모두 읽는다.
$DigestQuery = 'getprop | grep ro.boot.vbmeta'
$Variables = @(
    'is-userspace', 'unlocked', 'secure', 'product', 'current-slot', 'slot-count'
    'partition-size:init_boot_a', 'partition-size:init_boot_b', 'partition-size:boot_a', 'partition-size:boot_b'
)

# ── 실행할 수 있는 명령. 시리얼 자리만 바뀌고 나머지는 글자까지 같아야 한다.

$Allowed = @{
    engine = @(
        'version'
        'dependencies check'
        'dependencies install adb --yes'
        'devices list'
        'devices info --serial <S>'
        'boot check --serial <S>'
        'boot inspect --serial <S>'
        'root check --serial <S>'
        'efs diag-setting --serial <S>'
        'efs diag-status'
        'apk status --package com.topjohnwu.magisk --serial <S>'
        'tools shizuku-status --serial <S>'
        'device reboot --to bootloader --wait 60 --serial <S> --yes'
        'device reboot --to fastboot --wait 60 --serial <S> --yes'
        'device reboot --to system --wait 180 --serial <S> --yes'
    )
    adb = @($Properties | ForEach-Object { "-s <S> shell getprop $_" }) + "-s <S> shell $DigestQuery"
    fastboot = @($Variables | ForEach-Object { "-s <S> getvar $_" })
}

function Test-Allowed([string]$Tool, [string[]]$Arguments) {
    if (!$Allowed.ContainsKey($Tool) -or !$Arguments) { return $false }
    # PowerShell 5.1의 @()는 배열을 복사하지 않는다. 그대로 바꾸면 실행할 인수까지 바뀐다.
    $shape = [string[]]$Arguments.Clone()
    for ($i = 0; $i -lt $shape.Count; $i++) {
        if ($i -and $shape[$i - 1] -cin '-s', '--serial') {
            if ($shape[$i] -cnotmatch '\A[A-Za-z0-9][A-Za-z0-9._:-]{3,63}\z') { return $false }
            $shape[$i] = '<S>'
        }
        elseif ($shape[$i] -match '[\s"<>]' -and $shape[$i] -cne $DigestQuery) { return $false }
    }
    $Allowed[$Tool] -ccontains ($shape -join ' ')
}

# 프로그램을 실행하는 곳은 여기 하나다. 출력은 한 줄씩 OnLine에 넘긴다.
function Invoke-Allowed([string]$Tool, [string[]]$Arguments, [double]$Timeout, [scriptblock]$OnLine) {
    if (!(Test-Allowed $Tool $Arguments)) { throw "허용하지 않은 명령입니다: $Tool" }
    if ($Tool -eq 'engine') { $Arguments += '--events' }
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $ToolPaths[$Tool]
    $start.Arguments = ($Arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
    $start.WorkingDirectory = $Root
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = New-Object Text.UTF8Encoding $false
    $start.StandardErrorEncoding = New-Object Text.UTF8Encoding $false
    $result = @{ Code = $null; TimedOut = $false; Problem = $null; Seconds = 0 }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    try { $process = [Diagnostics.Process]::Start($start) }
    catch {
        $result.Problem = $_.Exception.GetBaseException().Message
        return $result
    }
    try {
        $process.StandardInput.Close()
        $readers = @(foreach ($reader in $process.StandardOutput, $process.StandardError) { @{ Reader = $reader; Task = $null; IsOpen = $true } })
        $ended = $null
        while ($true) {
            $hasLine = $false
            foreach ($item in $readers) {
                if (!$item.IsOpen) { continue }
                if (!$item.Task) { $item.Task = $item.Reader.ReadLineAsync() }
                if (!$item.Task.Wait(20)) { continue }
                $line = $item.Task.Result
                $item.Task = $null
                if ($null -eq $line) { $item.IsOpen = $false } else { $hasLine = $true; $null = & $OnLine $line }
            }
            if ($process.HasExited) {
                # adb가 띄운 서버가 출력을 붙잡고 있어도 adb가 끝나면 넘어간다.
                if (!($readers | Where-Object { $_.IsOpen })) { break }
                if ($hasLine -or $null -eq $ended) { $ended = $clock.Elapsed.TotalSeconds }
                elseif ($clock.Elapsed.TotalSeconds - $ended -gt 1) { break }
            }
            elseif ($clock.Elapsed.TotalSeconds -gt $Timeout) {
                $process.Kill()
                $result.TimedOut = $true
                $null = $process.WaitForExit(5000)
                break
            }
            elseif (!($readers | Where-Object { $_.IsOpen })) { Start-Sleep -Milliseconds 20 }
        }
        if (!$result.TimedOut) { $result.Code = $process.ExitCode }
    }
    finally {
        $process.Dispose()
        $result.Seconds = [Math]::Round($clock.Elapsed.TotalSeconds, 1)
    }
    $result
}

# ── 화면과 결과 파일

$LogFile = $null
$LogClock = [Diagnostics.Stopwatch]::StartNew()

function Open-Log {
    $null = New-Item -ItemType Directory -Path $Results -Force
    $path = Join-Path $Results ('test-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.txt')
    $stream = New-Object IO.FileStream $path, 'CreateNew', 'Write', 'Read'
    $script:LogFile = New-Object IO.StreamWriter $stream, $Utf8
    $LogFile.AutoFlush = $true
}

function Write-File([string]$Text) {
    if ($LogFile) { $LogFile.WriteLine(('[{0,7:0.0}] ' -f $LogClock.Elapsed.TotalSeconds) + (Protect-Text $Text)) }
}

function Write-Line([string]$Text = '', [string]$Color) {
    $safe = Protect-Text $Text
    if ($Color) { Write-Host $safe -ForegroundColor $Color } else { Write-Host $safe }
    if ($Text) { Write-File $safe }
}

function Read-Answer([string]$Question) {
    Write-Host "$Question " -NoNewline
    $answer = [string](Read-Host)
    Write-File "질문: $Question 답: $answer"
    $answer.Trim()
}

# 이 단계를 더 진행하지 않는다.
function Stop-Step([string]$Message) { throw (New-Object OperationCanceledException $Message) }

# ㅛ는 한글 입력 상태에서 누른 y다.
function Confirm-Step {
    if ((Read-Answer '시작하려면 y를 입력하고 Enter를 누르세요:') -notin 'y', 'yes', 'ㅛ') { Stop-Step '시작하지 않았습니다.' }
}

# ── 엔진과 기기

$ActionTexts = @{
    'admin-consent' = "관리자 권한 창이 나오면 '예'를 누르세요. 창이 보이지 않으면 작업 표시줄에서 깜박이는 방패 아이콘을 누르세요."
    'usb-debugging-consent' = "폰의 잠금을 풀고 USB 디버깅 허용 창에서 '이 컴퓨터에서 항상 허용'을 선택한 뒤 '허용'을 누르세요."
    'root-consent' = "폰에 루트 권한 요청이 나오면 허용하세요. 나오지 않으면 Magisk의 슈퍼유저에서 Shell을 허용하세요."
}
$LastRun = $null

# 엔진 명령을 실행하고 마지막 result를 돌려준다. 결과를 받지 못했으면 null이다.
function Invoke-Engine([string[]]$Arguments, [double]$Timeout = 60, [switch]$Quiet) {
    $run = @{ Result = $null; Actions = @(); Logs = @() }
    if (!$Quiet) { Write-File "> sonyvolte $($Arguments -join ' ')" }
    $ended = Invoke-Allowed engine $Arguments $Timeout {
        param($line)
        Find-Serial $line
        if (!$Quiet) { Write-File "  $line" }
        if (!$line.StartsWith('{')) { return }
        try { $message = $line | ConvertFrom-Json } catch { return }
        if (!$message.PSObject.Properties['type']) { return }
        switch ($message.type) {
            'result' { $run.Result = $message }
            'action' {
                $run.Actions += $message.action
                if ($ActionTexts.ContainsKey($message.action)) { Write-Line "  $($ActionTexts[$message.action])" Yellow }
            }
            'log' { if ($message.PSObject.Properties['key'] -and $message.key) { $run.Logs += $message.key } }
        }
    }
    $script:LastRun = @{ Seconds = $ended.Seconds; Actions = $run.Actions; Logs = $run.Logs }
    if ($ended.Problem) { Write-Line "  실행하지 못함: $($ended.Problem)" Red }
    elseif ($ended.TimedOut) { Write-Line "  ${Timeout}초 안에 끝나지 않아 멈췄습니다." Red }
    elseif (!$run.Result) { Write-Line "  결과를 받지 못했습니다(종료 코드 $($ended.Code))." Red }
    elseif (!$Quiet) { Write-File "  종료 코드 $($ended.Code), $($ended.Seconds)초" }
    $run.Result
}

$Problems = 0
# 단계가 다음에 권할 번호. 정하지 않으면 순서대로 권하고, 0은 끝내기다.
$Suggested = $null
# 방금 한 단계에서 이전 도구의 드라이버를 찾았는지.
$HasLegacyDriver = $false

# 화면에는 이름과 결과만 보이고 자세한 출력은 결과 파일에 남긴다.
function Test-Engine([string]$Title, [string[]]$Arguments, [double]$Timeout = 60) {
    Write-Line "- $Title"
    $result = Invoke-Engine $Arguments $Timeout
    if ($result -and $result.exitCode -eq 0) { Write-Line "  완료 ($($LastRun.Seconds)초)" }
    else {
        $script:Problems++
        if ($result) { Write-Line "  실패: 종료 코드 $($result.exitCode), 이유 $($result.reason)" Yellow }
    }
    $result
}

function Get-Field($Item, [string]$Name) {
    if ($Item -and $Item.PSObject.Properties[$Name]) { $Item.$Name } else { $null }
}

function Get-Device([switch]$Quiet) {
    $result = Invoke-Engine @('devices', 'list') 60 -Quiet:$Quiet
    if (!$result) { Stop-Step '기기 목록을 읽지 못했습니다.' }
    if ($result.exitCode -ne 0) {
        if ($result.reason -eq 'tool-missing') { Stop-Step 'ADB가 준비되지 않았습니다. 1번을 먼저 하세요.' }
        Stop-Step "기기 목록을 읽지 못했습니다. 이유: $($result.reason)"
    }
    @($result.data.devices)
}

$DeviceLimit = 180

# Android로 켜진 기기 한 대를 기다려 시리얼을 돌려준다.
function Wait-Android {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $last = $told = ''
    while ($true) {
        $devices = @(Get-Device -Quiet)
        $state = ($devices | ForEach-Object { "$($_.mode) $($_.state)" }) -join ', '
        if ($state -ne $last) { Write-File "보이는 기기: $(if ($state) { $state } else { '없음' })"; $last = $state }
        if ($devices.Count -gt 1) { Stop-Step '기기가 둘 이상 보입니다. 시험할 Xperia 하나만 연결하세요. 에뮬레이터도 끄세요.' }
        if ($state -eq 'adb device') { return [string]$devices[0].serial }
        $guide = switch ($state) {
            '' { '폰을 찾고 있습니다. 케이블을 연결하고 폰에서 USB 디버깅을 켰는지 확인하세요.' }
            'adb unauthorized' { $ActionTexts['usb-debugging-consent'] }
            'adb offline' { '폰이 응답하지 않습니다. 케이블을 뽑았다 다시 꽂으세요.' }
            default { '폰이 Android로 켜져 있지 않습니다. 전원 버튼과 볼륨 위 버튼을 함께 길게 눌러 다시 켜세요.' }
        }
        if ($guide -ne $told) { Write-Line $guide Yellow }
        $told = $guide
        if ($clock.Elapsed.TotalSeconds -gt $DeviceLimit) { Stop-Step '폰을 찾지 못했습니다.' }
        Start-Sleep -Seconds 1
    }
}

function Show-PhoneDevice {
    $devices = @()
    Write-File '장치 | 상태 | 문제 코드 | 종류 | 이름 | 서비스 | INF | 제공자 | 버전'
    try { $devices = @(Get-PhoneDevice) } catch { Write-File "  장치를 읽지 못함: $($_.Exception.Message)" }
    if (!$devices) { Write-File '  Xperia의 장치가 없음' }
    foreach ($device in $devices) { Write-File "  $(Format-PhoneDevice $device)" }
    $devices
}

# ── 단계

function Test-Pc {
    Write-Line 'PC의 상태를 읽고, 프로그램 폴더 안에 ADB를 복사합니다.'
    Write-Line '폰에는 아무것도 하지 않습니다. PC에 드라이버나 프로그램을 설치하지 않습니다.'
    Confirm-Step
    foreach ($line in Get-PcInfo) { Write-Line "  $line" }
    if ($Root -notmatch '^[A-Za-z0-9\\:._-]+$') { Write-Line '  폴더 경로에 한글이나 공백이 있습니다. 시험은 할 수 있지만 C:\SonyVoLTE-Test에 푸는 것이 좋습니다.' Yellow }

    Write-Line '- 프로그램 파일 확인 (잠시 걸립니다)'
    foreach ($line in Compare-BundleFile) {
        if ($line -match '^(없음|내용이 다름|읽지 못함):') { $script:Problems++; Write-Line "  $line" Yellow } else { Write-Line "  $line" }
    }

    if (!(Test-Engine '프로그램 버전' @('version'))) { Stop-Step '프로그램이 실행되지 않습니다. Windows 보안이 막았을 수 있습니다. 3. 로그 내보내기.bat을 실행해 알려 주세요.' }
    $check = Test-Engine '필수 프로그램 점검' @('dependencies', 'check')
    $adb = Get-Field $check 'items' | Where-Object { $_ -and $_.id -eq 'adb' }
    if ((Get-Field $adb 'state') -ne 'installed' -or !(Test-Path -LiteralPath $ToolPaths.adb)) {
        $done = Test-Engine 'ADB 준비 (프로그램 폴더 안에 복사)' @('dependencies', 'install', 'adb', '--yes') 180
        if (!$done -or $done.exitCode -ne 0) { Stop-Step 'ADB를 준비하지 못했습니다.' }
        $null = Test-Engine '필수 프로그램 다시 점검' @('dependencies', 'check')
    }
    Write-Line "  필수 드라이버가 '없음'으로 기록되는 것은 정상입니다."

    # 남은 드라이버가 있으면 메뉴로 돌아가기 바로 전에 알린다.
    Write-File 'Xperia의 USB 번호를 다루는 추가 드라이버(파일 | 카탈로그 | 버전 | SHA-256 앞부분)'
    foreach ($line in Get-PhoneInf) { Write-File "  $line" }
    Write-Line '- 이전 도구가 설치한 것 찾기 (지우지 않음)'
    try {
        foreach ($line in & (Join-Path $Root 'cleanup-legacy.ps1') -List *>&1) {
            $line = "$line".Trim()
            if ($line) { Write-Line "  $line" }
            if ($line -match '^(드라이버|Drivers): [1-9]') { $script:HasLegacyDriver = $true }
        }
    }
    catch { $script:Problems++; Write-Line "  찾지 못함: $($_.Exception.Message)" Yellow }
    if ($HasLegacyDriver) {
        $script:Suggested = 0
        Write-Line "이전 도구의 드라이버가 남아 있습니다. 0을 입력해 끝내고, 폰을 분리한 뒤 '1. 이전 도구 정리.bat'을 먼저 실행하세요." Yellow
        Write-Line '다른 곳에 쓰고 있어 일부러 남긴 드라이버면 메뉴에서 2를 입력해 계속하세요.' Yellow
    }
}

function Test-Reading {
    Write-Line '폰의 기종, 버전, 부팅 상태를 읽습니다. 폰의 설정을 바꾸거나 재부팅하지 않습니다.'
    Write-Line '폰을 켜고 USB 디버깅을 켠 뒤 케이블로 연결하세요.'
    Confirm-Step
    $serial = Wait-Android
    $null = Test-Engine '기기 목록' @('devices', 'list')
    $info = Test-Engine '기기 정보' @('devices', 'info', '--serial', $serial)
    if ($info -and $info.exitCode -eq 0) {
        Write-Line "  기종 $(Get-Field $info.data 'modelCode') ($(Get-Field $info.data 'modelName')), 빌드 $(Get-Field $info.data 'build')"
        if (!(Get-Field $info.data 'modelName')) { Write-Line '  프로그램의 기종 표에 없는 모델입니다.' Yellow }
    }
    $boot = Test-Engine '부팅 이미지 확인' @('boot', 'check', '--serial', $serial)
    if ($boot -and $boot.exitCode -eq 0) { Write-Line "  결과 $(Get-Field $boot.data 'state'), 이유 $(Get-Field $boot.data 'cause')" }
    $null = Test-Engine '진단 포트 설정 읽기' @('efs', 'diag-setting', '--serial', $serial)
    $null = Test-Engine '진단 포트 상태 읽기' @('efs', 'diag-status')
    $null = Test-Engine 'Magisk 설치 여부' @('apk', 'status', '--package', 'com.topjohnwu.magisk', '--serial', $serial)
    $null = Test-Engine 'Shizuku 상태' @('tools', 'shizuku-status', '--serial', $serial)

    Write-Line '- 기기 속성 읽기'
    foreach ($name in $Properties) { Read-Phone adb @('-s', $serial, 'shell', 'getprop', $name) $name | Out-Null }
    Read-Phone adb @('-s', $serial, 'shell', $DigestQuery) '부팅 해시' | Out-Null
    Write-Line '- 연결된 장치와 드라이버 읽기'
    foreach ($device in @(Show-PhoneDevice)) { Write-Line "  $($device.Id): 드라이버 $($device.Inf), 문제 코드 $($device.Problem)" }
    $null = Read-Answer '이 폰을 언락했거나 루팅했나요? 아는 대로 적으세요(예: 언락만 함, 루팅함, 안 함, 모름):'
}

# 읽는 명령 하나의 출력을 결과 파일에 남긴다. 제한 시간을 넘기면 거짓이다.
function Read-Phone([string]$Tool, [string[]]$Arguments, [string]$Name) {
    $lines = New-Object Collections.ArrayList
    $ended = Invoke-Allowed $Tool $Arguments 10 { param($line) if ($line.Trim()) { $null = $lines.Add($line.Trim()) } }
    $isDone = !$ended.TimedOut -and !$ended.Problem
    if (!$isDone -or ($Tool -eq 'adb' -and $ended.Code -ne 0)) { $script:Problems++; Write-Line "  $Name 읽기 실패" Yellow }
    Write-File "  ${Name}: $($lines -join ' / ')$(if ($ended.Problem) { " ($($ended.Problem))" } elseif ($ended.TimedOut) { ' (제한 시간을 넘김)' } elseif ($ended.Code) { " (종료 코드 $($ended.Code))" })"
    $isDone
}

function Test-Root {
    Write-Line '루팅한 폰에서만 하세요. 루팅하지 않았으면 y를 입력하지 말고 Enter를 누르세요.'
    Write-Line '루트 권한으로 부팅 파티션을 읽기만 합니다. 폰에는 아무것도 기록하지 않습니다.'
    Write-Line '먼저 Magisk의 슈퍼유저에서 Shell(com.android.shell)을 허용해 두세요.'
    Confirm-Step
    $serial = Wait-Android
    $permission = Test-Engine '루트 권한 확인' @('root', 'check', '--serial', $serial) 120
    if (!$permission -or $permission.exitCode -ne 0) { Stop-Step "루트 권한을 확인하지 못했습니다. 이유: $(Get-Field (Get-Field $permission 'data') 'denial')" }
    $inspect = Test-Engine '부팅 파티션 읽기 (1분쯤 걸릴 수 있음)' @('boot', 'inspect', '--serial', $serial) 240
    if ($inspect -and $inspect.exitCode -eq 0) {
        foreach ($item in @(Get-Field $inspect.data 'partitions')) { if ($item) { Write-Line "  $($item.partition): $($item.state)" } }
    }
    $boot = Test-Engine '부팅 이미지 다시 확인' @('boot', 'check', '--serial', $serial)
    if ($boot -and $boot.exitCode -eq 0) { Write-Line "  결과 $(Get-Field $boot.data 'state'), 이유 $(Get-Field $boot.data 'cause')" }
}

$Modes = @{
    bootloader = @{ Name = 'Bootloader'; Mode = 'bootloader'; Wait = 60; Usb = 'VID_0FCE&PID_0DDE' }
    fastboot = @{ Name = 'Fastboot'; Mode = 'fastbootd'; Wait = 60; Usb = 'VID_18D1&PID_4EE0' }
    system = @{ Name = 'Android'; Mode = 'adb'; Wait = 180; Usb = '' }
}
# 관리자 권한 승인(120초)과 드라이버 연결까지 기다리는 시간.
$RebootExtra = 300

function Test-Reboot([string[]]$Route) {
    $names = @('Android') + @($Route | ForEach-Object { $Modes[$_].Name })
    Write-Line "폰을 $($names -join ' → ') 순서로 재부팅합니다. 폰의 데이터는 지워지지 않습니다."
    Write-Line '하던 작업을 저장하고 배터리가 30% 이상인지 확인하세요. 시험하는 동안 케이블을 뽑거나 폰의 버튼을 누르지 마세요.'
    Write-Line "처음 연결하는 모드에서는 관리자 권한 창이 나옵니다. '예'를 누르면 Windows에 들어 있는 드라이버를 연결합니다."
    Confirm-Step
    $serial = Wait-Android
    $null = Show-PhoneDevice
    $rows = @()
    $isDone = $false
    try {
        foreach ($to in $Route) {
            $mode = $Modes[$to]
            $result = $phone = $null
            $result = Test-Engine "$($mode.Name)(으)로 재부팅" @('device', 'reboot', '--to', $to, '--wait', "$($mode.Wait)", '--serial', $serial, '--yes') ($mode.Wait + $RebootExtra)
            $run = $LastRun
            $devices = @(Show-PhoneDevice)
            $target = if ($mode.Usb) { $devices | Where-Object { $_.Id -like "*$($mode.Usb)*" } | Select-Object -First 1 }
            $consent = if ($run.Actions -contains 'admin-consent') { '관리자 권한 물음' } else { '관리자 권한 묻지 않음' }
            $rows += "$($mode.Name): $($run.Seconds)초, $(if ($result) { "종료 코드 $($result.exitCode) $($result.reason)".Trim() } else { '결과 없음' }), $consent, " +
                $(if ($target) { "드라이버 $($target.Inf), 문제 코드 $($target.Problem)" } elseif ($mode.Usb) { '예상한 USB 번호의 장치 없음' } else { "장치 $($devices.Count)개" })
            $phone = Find-Phone $serial
            $isReached = $result -and $result.exitCode -eq 0
            if ($isReached -and (Get-Field $phone 'mode') -ne $mode.Mode) {
                $isReached = $false
                $script:Problems++
                Write-Line "  재부팅은 끝났지만 $($mode.Name) 모드의 같은 폰을 찾지 못했습니다." Yellow
            }
            if (!$isReached) { Stop-Step "$($mode.Name)(으)로 재부팅하는 단계에서 멈췄습니다. 남은 재부팅은 하지 않습니다." }
            if ($mode.Usb) {
                Write-Line "  드라이버: $(if ($target) { "$($target.Inf), 문제 코드 $($target.Problem)" } else { '읽지 못함' })"
                if ($target -and $target.Inf -and $target.Inf -ne 'winusb.inf') { Write-Line '  다른 프로그램이 설치한 드라이버로 연결되었습니다. 자동 연결은 확인하지 못했습니다.' Yellow }
                Write-Line '- 폰의 상태 읽기'
                foreach ($name in $Variables) {
                    # 답하지 않은 폰에 이어서 물으면 연결이 어긋날 수 있다.
                    if (!(Read-Phone fastboot @('-s', $serial, 'getvar', $name) $name)) { break }
                }
            }
        }
        $isDone = $true
    }
    finally {
        Write-Line '재부팅 결과:'
        foreach ($row in $rows) { Write-Line "  $row" }
        # 어떤 까닭으로 멈췄든 폰을 다시 켜는 방법을 알린다.
        if (!$isDone) { Show-Recovery $to $result $phone }
    }
}

# 재부팅한 뒤의 같은 폰. 목록을 읽지 못해도 멈추지 않는다.
function Find-Phone([string]$Serial) {
    try { $devices = @(Get-Device) }
    catch [OperationCanceledException] {
        $script:Problems++
        Write-Line "  $($_.Exception.Message)" Yellow
        return
    }
    $devices | Where-Object { $_.serial -eq $Serial } | Select-Object -First 1
}

function Show-Recovery([string]$To, $Result, $Phone) {
    $name = $Modes[$To].Name
    $script:Suggested = 0
    # 다른 까닭으로 실패했으면 아직 재부팅하기 전의 Android가 보인 것일 수 있다.
    $isSettled = $Result -and ($Result.exitCode -eq 0 -or $Result.reason -eq 'device-other-mode')
    if ($To -ne 'system' -and $isSettled -and (Get-Field $Phone 'mode') -eq 'adb') {
        Write-Line "폰이 ${name}로 들어가지 않고 Android로 켜져 있습니다. 버튼을 누르지 않아도 됩니다." Yellow
        if ($To -eq 'bootloader') {
            $script:Suggested = 5
            Write-Line '이 폰으로 재부팅 시험 2는 할 수 있습니다. 메뉴에서 5를 입력하세요.' Yellow
        }
    }
    else {
        if ($To -eq 'system') { Write-Line '폰이 Android로 켜졌으면 잠금을 풀고 케이블을 뽑았다 다시 꽂으세요.' Yellow }
        Write-Line '폰이 Android로 켜지지 않았으면 전원 버튼과 볼륨 위 버튼을 함께 10초쯤 길게 누르세요. 꺼졌으면 전원 버튼을 눌러 켜세요.' Yellow
    }
    Write-Line '이 시험은 폰의 데이터와 시스템을 바꾸지 않았습니다.'
}

$Steps = @(
    @{ Name = 'PC 점검과 ADB 준비'; Run = { Test-Pc } }
    @{ Name = 'Android에서 읽기'; Run = { Test-Reading } }
    @{ Name = '루트로 읽기 (루팅한 폰만)'; Run = { Test-Root } }
    @{ Name = '재부팅 시험 1 (Bootloader와 Fastboot)'; Run = { Test-Reboot @('bootloader', 'fastboot', 'system') } }
    @{ Name = '재부팅 시험 2 (Fastboot로 바로)'; Run = { Test-Reboot @('fastboot', 'system') } }
)

function Invoke-Step([int]$Number) {
    $step = $Steps[$Number - 1]
    $script:Problems = 0
    $script:Suggested = $null
    $script:HasLegacyDriver = $false
    Write-Host ''
    Write-Line "== $Number. $($step.Name)"
    $isDone = $false
    try {
        $null = & $step.Run
        $isDone = $true
        if ($Problems) { Write-Line "== ${Number}번을 마쳤습니다. 실패한 항목 ${Problems}개는 결과 파일에 적었습니다." Yellow }
        else { Write-Line "== ${Number}번을 마쳤습니다." Green }
    }
    catch [OperationCanceledException] { Write-Line "== ${Number}번을 멈췄습니다. $($_.Exception.Message)" Yellow }
    # 한 단계의 오류로 나머지 결과를 잃지 않는다.
    catch { Write-Line "== ${Number}번을 멈췄습니다. 시험 도구 오류: $($_.Exception.Message) ($($_.InvocationInfo.ScriptLineNumber)행)" Red }
    $isDone
}

function Find-PlaceProblem {
    foreach ($path in $ToolPaths.engine, (Join-Path $Root 'cleanup-legacy.ps1')) {
        if (!(Test-Path -LiteralPath $path)) { return '폴더의 파일이 모자랍니다. 압축을 모두 푼 폴더에서 실행하세요. 백신이 파일을 지웠을 수도 있습니다.' }
    }
    $isNetwork = $Root.StartsWith('\\') -or (New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($Root))).DriveType -eq 'Network'
    if ($isNetwork) { return '네트워크 폴더에서는 시험할 수 없습니다. 폴더를 C:\SonyVoLTE-Test에 복사한 뒤 실행하세요.' }
}

function Start-Test {
    $problem = Find-PlaceProblem
    if ($problem) { Write-Host $problem -ForegroundColor Red; return }
    Initialize-Mask
    try { Open-Log } catch { Write-Host "결과를 저장할 수 없습니다. 폴더를 C:\SonyVoLTE-Test로 옮긴 뒤 실행하세요. ($(Protect-Text $_.Exception.Message))" -ForegroundColor Red; return }
    try {
        $bundle = Join-Path $Root 'bundle.json'
        if (Test-Path -LiteralPath $bundle) { Write-File "묶음: $((Read-TextFile $bundle) -replace '\s+', ' ')" }
        Write-Host 'Sony VoLTE 읽기와 재부팅 시험'
        Write-Host '폰에서는 읽기와 재부팅만 합니다. 폰을 언락하거나 플래싱하지 않고, 설정을 바꾸거나 파일을 넣지 않습니다.'
        $next = 1
        while ($true) {
            Write-Host ''
            for ($i = 1; $i -le $Steps.Count; $i++) { Write-Host "  $i. $($Steps[$i - 1].Name)" }
            Write-Host '  0. 끝내기'
            $choice = Read-Answer "번호를 입력하세요. Enter만 누르면 $(if ($next) { "${next}번을 합니다" } else { '끝냅니다' }):"
            if ($choice -eq '') { $choice = "$next" }
            if ($choice -eq '0') { break }
            if ($choice -notmatch '^[1-9]$' -or [int]$choice -gt $Steps.Count) { continue }
            # 루트 단계는 하지 않고 넘어갈 수 있다.
            if ((Invoke-Step ([int]$choice)) -or $choice -eq '3') { $next = [int]$choice + 1 } else { $next = [int]$choice }
            if ($null -ne $Suggested) { $next = $Suggested } elseif ($next -gt $Steps.Count) { $next = 0 }
        }
        Write-Host "`n결과를 results 폴더에 저장했습니다."
        if ($HasLegacyDriver) { Write-Host "이어서 '1. 이전 도구 정리.bat'을 실행하고, PC를 다시 시작한 뒤 메뉴 1부터 다시 하세요." }
        else { Write-Host "이어서 '3. 로그 내보내기.bat'을 실행하세요." }
    }
    finally { $LogFile.Dispose(); $script:LogFile = $null }
}

if (!$LoadOnly) { Start-Test }
