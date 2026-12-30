<# cleanup-legacy.ps1의 시험. 실제 드라이버, 프로그램과 시스템 PATH는 바꾸지 않는다. Windows PowerShell 5.1로 실행한다. #>
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\src\cleanup\cleanup-legacy.ps1') -LoadOnly

$root = Join-Path ([IO.Path]::GetTempPath()) ('cleanup-test-' + [guid]::NewGuid().ToString('N'))
$key = 'HKCU:\Software\SonyVoLTECleanupTest'
$script:calls = @(); $script:mode = ''; $script:count = 0; $script:bad = 0
function Assert($Condition, [string]$Name) {
    $script:count++
    if (!$Condition) { $script:bad++; Write-Host "FAIL $Name" -ForegroundColor Red }
}
function Invoke-Tool([string]$File, [string[]]$Arguments) {
    $script:calls += , (@([IO.Path]::GetFileName($File)) + $Arguments)
    if ($Arguments[0] -eq '/export-driver') {
        if ($script:mode -eq 'export-fails') { return 5 }
        Set-Content -LiteralPath (Join-Path $Arguments[2] 'x.inf') 'x'
    }
    if ($Arguments[0] -eq '/delete-driver') {
        if ($script:mode -eq 'delete-fails') { return 5 }
        Remove-Item -LiteralPath (Join-Path $InfFolder $Arguments[1])
        return 3010
    }
    if ($script:mode -eq 'program-fails') { return 1603 }
    if ($script:mode -eq 'program-missing' -and $File -like '*dotnet.exe') { throw '지정된 파일을 찾을 수 없습니다' }
    0
}
function Get-DriverInUse { @{ 'oem2.inf' = 'Used device' } }
# 실행되면 상위 폴더의 started.txt에 적고 잠시 기다리는 가짜 adb.exe.
$fakeSource = @'
using System; using System.IO; using System.Threading;
class Fake {
    static void Main() {
        string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(exe)), "started.txt"), exe + "\r\n");
        Thread.Sleep(120000);
    }
}
'@
$script:processes = @()
function Get-Started { if (Test-Path "$root\started.txt") { @(Get-Content "$root\started.txt") } }
function Start-Fake([string]$Path) {
    $before = @(Get-Started).Count
    $process = Start-Process -FilePath $Path -WindowStyle Hidden -PassThru
    $script:processes += $process
    for ($i = 0; $i -lt 100 -and @(Get-Started).Count -eq $before; $i++) { Start-Sleep -Milliseconds 100 }
    $process
}

try {
    $InfFolder = Join-Path $root 'INF'; $AdbFolder = Join-Path $root 'adb'; $backup = Join-Path $root 'backup'
    New-Item -ItemType Directory $InfFolder, $AdbFolder, $backup | Out-Null
    function Reset-Inf {
        foreach ($n in 1..4) { Set-Content -LiteralPath (Join-Path $InfFolder "oem$n.inf") "driver $n" }
        Set-Content -LiteralPath (Join-Path $InfFolder 'usb.inf') 'driver 1'
        $script:calls = @()
    }
    Reset-Inf
    foreach ($n in 1..3) { $LegacyInf[(Get-Sha256 (Join-Path $InfFolder "oem$n.inf"))] = "legacy$n.inf" }

    # 찾기: 내용이 같은 oem*.inf만, 사용 중인 것은 표시한다.
    $found = @(Find-LegacyDriver)
    Assert (($found.Name -join ',') -eq 'oem1.inf,oem2.inf,oem3.inf') '이전 도구의 드라이버만 찾음'
    Assert ($found[1].Device -eq 'Used device' -and !$found[0].Device) '사용 중인 드라이버를 구분'
    $targets = @($found | Where-Object { !$_.Device })

    $result = Remove-LegacyDriver $targets $backup
    Assert ($result.Removed -eq 2 -and !$result.Failed -and $result.Reboot) '드라이버 제거와 재부팅 필요'
    Assert ((Test-Path "$InfFolder\oem2.inf") -and (Test-Path "$InfFolder\oem4.inf") -and (Test-Path "$InfFolder\usb.inf")) '대상이 아닌 INF는 남김'
    Assert (($script:calls | ForEach-Object { $_[1] }) -join ',' -eq '/export-driver,/delete-driver,/export-driver,/delete-driver') '백업한 뒤 제거'

    Reset-Inf; $script:mode = 'export-fails'
    $result = Remove-LegacyDriver $targets $backup.Replace('backup', 'backup2')
    Assert ($result.Removed -eq 0 -and $result.Failed.Count -eq 2 -and (Test-Path "$InfFolder\oem1.inf")) '백업하지 못하면 지우지 않음'
    Reset-Inf; $script:mode = 'delete-fails'
    $result = Remove-LegacyDriver $targets $backup
    Assert ($result.Removed -eq 0 -and $result.Failed.Count -eq 2) '지우지 못한 드라이버를 알림'
    Reset-Inf; $script:mode = ''; Set-Content "$InfFolder\oem1.inf" 'another driver'
    $result = Remove-LegacyDriver $targets $backup
    Assert ($result.Removed -eq 1 -and (Test-Path "$InfFolder\oem1.inf")) '번호를 다른 드라이버가 쓰면 지우지 않음'

    # ADB: 내용이 같은 파일만 지우고, 다른 파일이 있으면 폴더를 남긴다.
    Set-Content "$AdbFolder\adb.exe" 'adb'; Set-Content "$AdbFolder\fastboot.exe" 'changed'
    $LegacyAdb['adb.exe'] = Get-Sha256 "$AdbFolder\adb.exe"
    $script:calls = @(); $files = @(Find-LegacyAdb)
    Assert ($files.Count -eq 1 -and !@(Remove-LegacyAdb $files) -and (Test-Path "$AdbFolder\fastboot.exe")) '바뀐 ADB 파일은 남김'
    Assert (!$script:calls) 'adb.exe를 실행하지 않음'
    Remove-Item "$AdbFolder\fastboot.exe"; Set-Content "$AdbFolder\adb.exe" 'adb'
    Remove-LegacyAdb @(Find-LegacyAdb) | Out-Null
    Assert (!(Test-Path $AdbFolder)) '빈 ADB 폴더를 지움'

    # ADB 서버: 이전 도구의 adb.exe로 실행 중인 것만 끝내고, 같은 폴더의 DLL이 바뀌어 있어도 adb.exe를 실행하지 않는다.
    $adbHash = $LegacyAdb['adb.exe']; $other = Join-Path $root 'other'
    New-Item -ItemType Directory $AdbFolder, $other | Out-Null
    Add-Type -TypeDefinition $fakeSource -OutputAssembly "$root\fake.exe" -OutputType ConsoleApplication
    foreach ($path in "$AdbFolder\adb.exe", "$AdbFolder\adb2.exe", "$other\adb.exe") { Copy-Item "$root\fake.exe" $path }
    $LegacyAdb['adb.exe'] = Get-Sha256 "$AdbFolder\adb.exe"
    Set-Content "$AdbFolder\AdbWinApi.dll" 'changed'
    $server = Start-Fake "$AdbFolder\adb.exe"; $sameName = Start-Fake "$other\adb.exe"; $sameFolder = Start-Fake "$AdbFolder\adb2.exe"
    Assert (@(Get-Started).Count -eq 3 -and !$server.HasExited) '가짜 프로세스 3개를 실행함'
    $script:calls = @(); $files = @(Find-LegacyAdb); $failed = @(Remove-LegacyAdb $files)
    Assert (($files -join ',') -eq "$AdbFolder\adb.exe" -and !$failed -and !(Test-Path "$AdbFolder\adb.exe")) '실행 중이던 adb.exe를 끝내고 지움'
    Assert ($server.HasExited -and !$sameName.HasExited -and !$sameFolder.HasExited) '경로와 이름이 모두 같은 프로세스만 끝냄'
    Assert (!$script:calls -and @(Get-Started).Count -eq 3) 'DLL이 바뀌어 있어도 adb.exe를 실행하지 않음'
    Assert ((Get-Content "$AdbFolder\AdbWinApi.dll") -eq 'changed') '바뀐 DLL은 남김'
    foreach ($process in $sameName, $sameFolder) { $process.Kill(); $process.WaitForExit() }

    # 목록을 만든 뒤 바뀌거나 없어진 파일은 지우지 않고 알린다.
    Remove-Item "$AdbFolder\*"; $LegacyAdb['adb.exe'] = $adbHash
    $legacyFiles = 'adb.exe', 'fastboot.exe', 'mke2fs.conf', 'NOTICE.txt'; $hashes = @{}
    foreach ($name in $legacyFiles) { $hashes[$name] = $LegacyAdb[$name]; Set-Content "$AdbFolder\$name" $name; $LegacyAdb[$name] = Get-Sha256 "$AdbFolder\$name" }
    $files = @(Find-LegacyAdb)
    Copy-Item "$root\fake.exe" "$AdbFolder\adb.exe"; Set-Content "$AdbFolder\fastboot.exe" 'changed'; Remove-Item "$AdbFolder\NOTICE.txt"
    $failed = @(Remove-LegacyAdb $files)
    Assert ($files.Count -eq 4 -and ((Get-ChildItem $AdbFolder).Name -join ',') -eq 'adb.exe,fastboot.exe') '목록을 만든 뒤 바뀐 파일만 남김'
    Assert ($failed.Count -eq 3 -and !($failed -notmatch '(adb\.exe|fastboot\.exe|NOTICE\.txt): 목록을 만든 뒤 바뀌었습니다$')) '목록을 만든 뒤 바뀐 파일을 알림'
    Assert (!$script:calls -and @(Get-Started).Count -eq 3) '바뀐 adb.exe도 실행하지 않음'
    foreach ($name in $legacyFiles) { $LegacyAdb[$name] = $hashes[$name] }
    Remove-Item $AdbFolder -Recurse

    # PATH: 해당 항목만 빼고 형식과 나머지 순서를 지킨다.
    New-Item $key -Force | Out-Null; $EnvironmentKey = $key
    $value = "%SystemRoot%\system32;$AdbFolder;C:\adb2;`"$AdbFolder\`";D:\x y"
    Set-ItemProperty -LiteralPath $key -Name Path -Value $value -Type ExpandString
    Remove-AdbFromPath $backup
    Assert ((Get-SystemPath) -eq '%SystemRoot%\system32;C:\adb2;D:\x y') 'PATH에서 ADB만 뺌'
    Assert ((Get-Item $key).GetValueKind('Path') -eq 'ExpandString') 'PATH의 형식 유지'
    Assert ((Get-Content "$backup\시스템 PATH.txt" -Encoding UTF8) -eq $value) '이전 PATH 백업'
    Set-ItemProperty -LiteralPath $key -Name Path -Value $AdbFolder
    $threw = $false; try { Remove-AdbFromPath $backup } catch { $threw = $true }
    Assert ($threw -and (Get-SystemPath) -eq $AdbFolder) 'PATH를 비우지 않음'

    # 프로그램: 정한 버전만 고르고 묶음 설치 프로그램을 먼저 쓴다.
    $guid = '{00000000-0000-0000-0000-00000000000'
    function P($Name, $Quiet, $Id) { [pscustomobject]@{ Name = $Name; Version = ''; Quiet = $Quiet; Id = $Id } }
    $parts = @((P 'Python 3.12.4 Core Interpreter (64-bit)' '' ($guid + '1}')), (P 'Python 3.12.4 pip Bootstrap (64-bit)' '' ($guid + '2}')), (P 'Python 3.12.10 Core Interpreter (64-bit)' '' ($guid + '3}')))
    $picked = @(Select-Program $parts '^Python 3\.12\.4 \(64-bit\)$' '^Python 3\.12\.4 .+ \(64-bit\)$')
    Assert (($picked.Id -join ',') -eq ($guid + '2},' + $guid + '1}')) '3.12.4의 구성 요소만, pip부터'
    $bundle = P 'Python 3.12.4 (64-bit)' '"C:\Package Cache\py.exe" /uninstall /quiet' 'x'
    $picked = @(Select-Program ($parts + $bundle) '^Python 3\.12\.4 \(64-bit\)$' '^Python 3\.12\.4 .+ \(64-bit\)$')
    $script:calls = @(); $result = Remove-Program $picked
    Assert ($script:calls.Count -eq 1 -and ($script:calls[0] -join '|') -eq 'py.exe|/uninstall|/quiet' -and !$result.Failed) '묶음 설치 프로그램으로 제거'
    $script:calls = @(); Remove-Program @($parts[0]) | Out-Null
    Assert (($script:calls[0] -join '|') -eq ('msiexec.exe|/x|' + $guid + '1}|/qn|/norestart')) '구성 요소는 msiexec로 제거'
    $script:mode = 'program-fails'
    Assert ((Remove-Program @($parts[0])).Failed.Count -eq 1) '제거 실패를 알림'

    # 전체 흐름: 고른 항목만 제거한다.
    $script:mode = ''; $script:running = @()
    New-Item -ItemType Directory $AdbFolder | Out-Null
    function Find-RunningPython { $script:running }
    function Get-InstalledProgram {
        P 'Microsoft .NET SDK 5.0.408 (x64)' '"C:\Package Cache\dotnet.exe" /uninstall /quiet' 'a'
        P 'Python 3.12.4 (64-bit)' '"C:\Package Cache\py.exe" /uninstall /quiet' 'b'
    }
    function Read-Host([string]$Prompt) { $script:asked += $Prompt; $script:answers[$script:asked.Count - 1] }
    function Invoke-Flow([string[]]$Answers) {
        Reset-Inf; Set-Content "$AdbFolder\adb.exe" 'adb'
        Set-ItemProperty -LiteralPath $key -Name Path -Value "C:\x;$AdbFolder"
        $script:asked = @(); $script:answers = $Answers
        Start-Cleanup -BackupRoot $root *>&1 | Out-String
    }
    $text = Invoke-Flow 'n', '', 'x', 'N'
    Assert (!$script:calls -and $script:asked.Count -eq 4 -and (Test-Path "$AdbFolder\adb.exe") -and !(Test-Path "$root\정리 백업*")) '모두 거절하면 바꾸지 않음'
    $text = Invoke-Flow 'y', 'n', 'n', 'n'
    Assert (@($script:calls | Where-Object { $_[0] -ne 'pnputil.exe' }).Count -eq 0 -and $script:calls.Count -eq 4 -and (Test-Path "$AdbFolder\adb.exe") -and (Get-SystemPath) -like '*adb') '드라이버만 제거'
    Start-Sleep -Seconds 1
    $text = Invoke-Flow 'Y', 'Y', 'Y', 'ㅛ'
    Assert ((($script:calls | ForEach-Object { $_[0] } | Where-Object { $_ -ne 'pnputil.exe' }) -join ',') -eq 'dotnet.exe,py.exe' -and (Get-SystemPath) -eq 'C:\x' -and !(Test-Path $AdbFolder)) '모두 제거'
    Assert ($text -match '선택한 항목을 모두 제거' -and $text -match '다시 시작해야') '결과와 재부팅 안내'
    New-Item -ItemType Directory $AdbFolder | Out-Null
    Start-Sleep -Seconds 1
    $script:mode = 'program-missing'
    $text = Invoke-Flow 'N', 'N', 'Y', 'Y'
    Assert ((($script:calls | ForEach-Object { $_[0] } | Select-Object -Last 2) -join ',') -eq 'dotnet.exe,py.exe' -and $text -match '제거하지 못한 항목' -and $text -match '제거 프로그램을 실행하지 못했습니다') '제거 프로그램이 없어도 나머지를 계속함'
    Start-Sleep -Seconds 1
    $script:running = @([pscustomobject]@{ Name = 'python.exe'; ProcessId = 1 }); $script:mode = 'delete-fails'
    $text = Invoke-Flow 'Y', 'N', 'N'
    Assert ($script:asked.Count -eq 3 -and $text -match '실행 중이라 제거하지 않습니다' -and $text -match '제거하지 못한 항목') '사용 중인 Python과 실패를 알림'
    $script:calls = @(); $text = Start-Cleanup -List -BackupRoot $root *>&1 | Out-String
    Assert (!$script:calls -and $text -match '바꾼 것은 없습니다') '목록만 보기'
}
finally {
    foreach ($process in $script:processes) { if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() } }
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $key -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host "$($script:count - $script:bad)/$($script:count) 통과"
exit [int]($script:bad -gt 0)
