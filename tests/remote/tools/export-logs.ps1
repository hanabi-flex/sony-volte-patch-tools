<#
시험 결과와 앱의 기록을 가려서 묶음 폴더에 zip 하나로 만든다. "3. 로그 내보내기.bat"이 부른다.
PC와 기기를 바꾸지 않고 인터넷으로 보내지 않는다. 시험을 하지 않고 앱만 썼어도 된다.
-LoadOnly  함수만 읽는다(시험용).
#>
param([switch]$LoadOnly)

# 스마트 앱 컨트롤 등이 켜져 있으면 PowerShell이 제한된 상태로 실행되어 아래의 함수를 쓸 수 없다.
if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') {
    Write-Host "이 PC의 보안 설정 때문에 시험 도구를 실행할 수 없습니다. 이 화면을 찍어서 알려 주세요. ($($ExecutionContext.SessionState.LanguageMode))"
    exit 1
}

. (Join-Path $PSScriptRoot 'common.ps1')

$Data = Join-Path $App 'data'
$SetupLogs = Join-Path $env:windir 'INF'
$EventDays = 7
$SetupDays = 30
$SetupSections = 200

# zip에 넣을 글. 가리기 전의 내용이며 파일로 쓰지 않는다.
$Entries = New-Object Collections.ArrayList
$Notes = New-Object Collections.ArrayList

function Add-Entry([string]$Name, [string]$Text) { $null = $Entries.Add([pscustomobject]@{ Name = $Name; Text = $Text }) }

# 하나를 읽지 못해도 나머지는 모은다.
function Add-Part([string]$Name, [scriptblock]$Read) {
    Write-Host "  $Name"
    try {
        $text = @(& $Read | ForEach-Object { "$_" }) -join "`r`n"
        if ($text) { Add-Entry $Name $text }
    }
    catch { $null = $Notes.Add("읽지 못함: $Name ($($_.Exception.Message.Trim()))") }
}

function Add-File([string]$Name, [string]$Path, [scriptblock]$Select = { param($text) $text }) {
    try { Add-Entry $Name (& $Select (Read-TextFile $Path 5MB)) }
    catch { $null = $Notes.Add("읽지 못함: $Name ($($_.Exception.Message.Trim()))") }
}

function Get-DataFile([string]$Folder, [string]$Pattern) {
    if (!(Test-Path -LiteralPath $Folder)) { return }
    Get-ChildItem -LiteralPath $Folder -File | Where-Object { $_.Name -cmatch $Pattern } | Sort-Object Name
}

# 이전 판의 정리 도구가 남긴 기록에는 PowerShell의 머리글이 있다. 머리글에는 실행하고 승인한 계정의 이름이 있어 본문만 넣는다.
function Select-RecordBody([string]$Text) { [regex]::Replace($Text, '\A\s*\*{20,}\r?\n(?s:.*?)\r?\n\*{20,}\r?\n', '') }

# 폴더와 이름을 정해 둔 글 파일만 넣는다. data\backup과 data\work는 파일의 이름과 크기만 적고, data\output은 보지 않는다.
function Add-AppFile {
    foreach ($file in Get-DataFile $Results '^test-[0-9-]+\.txt$') { Add-File "results/$($file.Name)" $file.FullName }
    foreach ($file in Get-DataFile (Join-Path $Data 'history') '^[0-9A-Za-z-]+\.json$') { Add-File "history/$($file.Name)" $file.FullName }
    foreach ($file in Get-DataFile (Join-Path $Data 'logs') '^[a-z]+-[0-9]+\.log$') { Add-File "logs/$($file.Name)" $file.FullName }
    foreach ($file in Get-DataFile $Data '^(settings|dependencies)\.json$') { Add-File "app/$($file.Name)" $file.FullName }
    # 파일 이름이 시리얼의 해시이므로 번호로 바꾼다.
    $number = 0
    foreach ($file in Get-DataFile (Join-Path $Data 'stock') '^[0-9a-f]{64}\.json$') {
        $null = $SerialHashes.Add($file.BaseName)
        Add-File "stock/$((++$number)).json" $file.FullName
    }
    $number = 0
    foreach ($folder in Get-ChildItem -LiteralPath $Root -Directory | Where-Object { $_.Name -match '^(정리 백업|Cleanup backup) ' } | Sort-Object Name) {
        foreach ($record in Get-DataFile $folder.FullName '^(정리 기록|Cleanup log)\.txt$') { Add-File "cleanup/$((++$number)).txt" $record.FullName { param($text) Select-RecordBody $text } }
    }
    if (!(Test-Path -LiteralPath $Data)) { $null = $Notes.Add('앱의 data 폴더가 없습니다. 앱을 실행한 적이 없거나 다른 폴더에서 실행했습니다.') }
    $bundle = Join-Path $Root 'bundle.json'
    if (Test-Path -LiteralPath $bundle) { Add-File 'bundle.json' $bundle }
}

# 모뎀 백업과 변환한 이미지가 남아 있는지 볼 목록. 내용은 읽지 않는다.
function Get-DataList {
    foreach ($name in 'backup', 'work') {
        $folder = Join-Path $Data $name
        if (!(Test-Path -LiteralPath $folder)) { continue }
        Get-ChildItem -LiteralPath $folder -Recurse -File | Sort-Object FullName | ForEach-Object { "$($_.FullName.Substring($Data.Length + 1)) | $($_.Length)" }
    }
}

# 드라이버 설치 기록에서 Xperia와 이 앱에 관련된 구간. 다른 장치의 기록은 넣지 않는다.
function Select-SetupSection([string]$Text) {
    $kept = New-Object Collections.ArrayList
    $isRelated = $PhoneVid + '|SonyVoLTE|sony-volte|android_winusb|ggsomc|ggsemc|qcfilter|qcmdm|qcser|qcwdf|qcwwan|qdbusb'
    foreach ($section in [regex]::Split($Text, '(?m)^(?=>>>  \[)')) {
        if ($section -notmatch '^>>>  \[' -or $section -notmatch "(?i)$isRelated") { continue }
        # 구간이 끝난 뒤 다음 구간 전까지의 줄은 이 구간의 것이 아니다.
        $end = [regex]::Match($section, '(?m)^<<<  \[Exit status.*$')
        $null = $kept.Add($(if ($end.Success) { $section.Substring(0, $end.Index + $end.Length).TrimEnd() } else { $section.TrimEnd() }))
    }
    if ($kept.Count -gt $SetupSections) { $kept.RemoveRange(0, $kept.Count - $SetupSections) }
    $kept
}

function Get-SetupLog {
    $since = (Get-Date).AddDays(-$SetupDays)
    foreach ($file in Get-ChildItem -LiteralPath $SetupLogs -Filter 'setupapi.dev*.log' | Where-Object { $_.LastWriteTime -gt $since } | Sort-Object LastWriteTime) {
        "== $($file.Name)"
        Select-SetupSection (Read-TextFile $file.FullName) | ForEach-Object { $_; '' }
    }
}

# 비정상 종료, 실행이 막힌 것과 Windows 보안이 막은 것.
function Get-BlockEvent {
    $since = (Get-Date).AddDays(-$EventDays)
    $sources = @(
        @{ LogName = 'Application'; Id = 1000, 1002, 1026 }
        @{ LogName = 'Microsoft-Windows-CodeIntegrity/Operational'; Id = 3033, 3034, 3076, 3077 }
        @{ LogName = 'Microsoft-Windows-Windows Defender/Operational'; Id = 1006, 1007, 1008, 1015, 1116, 1117, 1118, 1119, 1121, 1123, 1125, 1127 }
    )
    foreach ($source in $sources) {
        "== $($source.LogName)"
        try { $events = @(Get-WinEvent -FilterHashtable ($source + @{ StartTime = $since }) -ErrorAction Stop) }
        catch {
            if ($_.FullyQualifiedErrorId -match 'NoMatchingEventsFound') { '없음' } else { "읽지 못함: $($_.Exception.Message.Trim())" }
            continue
        }
        $related = @($events | Where-Object { "$($_.Message)" -match '(?i)SonyVoLTE|EfsTools|newflasher|unsin|platform-tools|\\adb\.exe|\\fastboot\.exe|cleanup-legacy|device-test' } | Select-Object -First 50)
        if (!$related) { '없음' }
        foreach ($event in $related) { "$($event.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss')) ID $($event.Id)"; "$($event.Message)".Trim(); '' }
    }
}

function Add-PcPart {
    Add-Part 'pc.txt' { Get-PcInfo }
    Add-Part 'files.txt' { Compare-BundleFile }
    Add-Part 'data.txt' { Get-DataList }
    Add-Part 'devices.txt' {
        '장치 | 상태 | 문제 코드 | 종류 | 이름 | 서비스 | INF | 제공자 | 버전'
        '[지금 연결됨]'
        Get-PhoneDevice | ForEach-Object { Format-PhoneDevice $_ }
        '[연결한 적 있음]'
        Get-PhoneDevice -All | ForEach-Object { Format-PhoneDevice $_ }
        '[Xperia의 USB 번호를 다루는 추가 드라이버: 파일 | 카탈로그 | 버전 | SHA-256 앞부분]'
        Get-PhoneInf
    }
    Add-Part 'setupapi.txt' { Get-SetupLog }
    Add-Part 'events.txt' { Get-BlockEvent }
    Add-Part 'legacy.txt' {
        $legacy = Join-Path $Root 'cleanup-legacy.ps1'
        if (Test-Path -LiteralPath $legacy) { & $legacy -List *>&1 }
    }
}

# 가린 뒤 다시 검사해 남은 것이 있는 파일은 뺀다.
function Get-SafeEntry {
    foreach ($entry in $Entries) { Find-Serial $entry.Text }
    foreach ($entry in $Entries) {
        $text = Protect-Text $entry.Text
        $leaks = @(Find-Leak $text) + @(Find-Leak $entry.Name -SkipName)
        if ($leaks) { $null = $Notes.Add("가리지 못한 것이 있어 뺌: $($entry.Name) ($($leaks -join ', '))"); continue }
        [pscustomobject]@{ Name = $entry.Name; Text = $text }
    }
}

function Write-Zip([string]$Path, $Items) {
    Add-Type -AssemblyName System.IO.Compression
    $stream = New-Object IO.FileStream $Path, 'CreateNew', 'ReadWrite'
    try {
        $zip = New-Object IO.Compression.ZipArchive $stream, 'Create', $true, ([Text.Encoding]::UTF8)
        try {
            foreach ($item in $Items) {
                $writer = New-Object IO.StreamWriter ($zip.CreateEntry($item.Name).Open()), $Utf8
                try { $writer.Write($item.Text) } finally { $writer.Dispose() }
            }
        }
        finally { $zip.Dispose() }
    }
    finally { $stream.Dispose() }
}

function Show-Zip([string]$Path) { Start-Process explorer.exe "/select,`"$Path`"" }

function Start-Export {
    Write-Host '시험 결과와 앱의 기록을 모읍니다. PC와 폰을 바꾸지 않고, 인터넷으로 보내지 않습니다.'
    Initialize-Mask
    $Entries.Clear()
    $Notes.Clear()
    Add-AppFile
    Add-PcPart
    Write-Host '시리얼, IMEI, 사용자 이름과 PC 이름을 가립니다.'
    $safe = @(Get-SafeEntry)
    $summary = @("만든 때: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')", "넣은 파일: $($safe.Count)개")
    foreach ($note in $Notes) {
        $line = Protect-Text $note
        $summary += if (Find-Leak $line) { '알림 하나를 뺌: 가리지 못한 것이 있음' } else { $line }
    }
    $text = $summary -join "`r`n"
    $path = Join-Path $Root "SonyVoLTE-결과-$(Get-Date -Format 'yyyyMMdd-HHmmss').zip"
    try { Write-Zip $path (@([pscustomobject]@{ Name = 'summary.txt'; Text = $text }) + $safe) }
    catch {
        Write-Host "압축 파일을 만들지 못했습니다. 폴더 전체를 C:\ 바로 아래로 옮긴 뒤 실행하세요. ($(Protect-Text $_.Exception.GetBaseException().Message))" -ForegroundColor Red
        return
    }
    Write-Host ''
    foreach ($line in $text -split "`r`n" | Select-Object -Skip 1) { Write-Host $line }
    Write-Host "만들었습니다: $(Split-Path -Leaf $path)" -ForegroundColor Green
    Write-Host '이 파일 하나만 보내 주세요. 보내기 전에 압축을 풀어 내용을 볼 수 있습니다.'
    Show-Zip $path
}

if (!$LoadOnly) { Start-Export }
