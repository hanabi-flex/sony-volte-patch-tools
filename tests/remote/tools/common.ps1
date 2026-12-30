# 시험 도구와 로그 내보내기가 함께 쓰는 함수. 가리기, 파일 읽기, PC와 장치 조회만 하고 PC와 기기를 바꾸지 않는다.
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$Root = Split-Path -Parent $PSScriptRoot
$App = Join-Path $Root 'SonyVoLTE'
$Results = Join-Path $Root 'results'
$Utf8 = New-Object Text.UTF8Encoding $true

# Xperia가 쓰는 USB 번호: Sony, Google(Fastboot), Qualcomm(진단 포트).
$PhoneVid = 'VID_(?:0FCE|18D1|05C6)'

# ── 가리기

$SecretList = New-Object Collections.ArrayList
$SerialHashes = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
$KnownSerials = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)

$IgnoreCase = [Text.RegularExpressions.RegexOptions]'IgnoreCase, CultureInvariant'
function New-Pattern([string]$Pattern) { New-Object Text.RegularExpressions.Regex $Pattern, $IgnoreCase }

# 가림 표시. 가리고 검사하는 동안에는 한 글자로 바꿔 두어, 이름이 '사용자'나 'PC'여도 표시를 비밀로 보지 않는다.
$MarkPattern = New-Pattern '<(?:사용자|다른 계정|PC|시험 폴더|조직|가림|장치|SID|언락 코드|긴 숫자|연락처|폴더|시리얼 (?:일부|해시|\d{1,3}))>|%USERPROFILE%'
$MarkRange = '\uE000-\uF8FF'
$Marks = New-Object Collections.ArrayList

function Hide-Mark([string]$Text) {
    $MarkPattern.Replace([regex]::Replace($Text, "[$MarkRange]", '?'), [Text.RegularExpressions.MatchEvaluator] {
            param($match)
            $mark = $match.Value.ToUpperInvariant()
            if (!$Marks.Contains($mark)) { $null = $Marks.Add($mark) }
            [string][char](0xE000 + $Marks.IndexOf($mark))
        })
}

function Show-Mark([string]$Text) {
    [regex]::Replace($Text, "[$MarkRange]", [Text.RegularExpressions.MatchEvaluator] { param($match) $Marks[[int]$match.Value[0] - 0xE000] })
}

# 인스턴스 ID의 끝에는 시리얼이 있다. 구분 기호는 \, JSON 안의 \\, #이다.
$InstancePattern = New-Pattern '(VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&[A-Z0-9_]+)*(?:\\+|#))(?![<\uE000-\uF8FF])[^\\#\s"'')\]}<]+'
$PhoneSerialPattern = New-Pattern ($PhoneVid + '&PID_[0-9A-F]{4}(?:&[A-Z0-9_]+)*(?:\\+|#)([A-Z0-9._-]{6,64})(?![A-Z0-9._&-])')
$JsonSerialPattern = New-Pattern '"serial"\s*:\s*"([^"]+)"'
# 도구에 시리얼을 넘긴 명령.
$ArgumentSerialPattern = New-Pattern '(?:^|\s)(?:-s|--serial)[\s=]+([A-Z0-9][A-Z0-9._:-]{5,63})(?![A-Z0-9._:-])'
$JsonHashPattern = New-Pattern '"serialHash"\s*:\s*"([0-9a-f]{64})"'
$UnlockPattern = New-Pattern '(oem\W+unlock\W+|언락 코드\W{1,5})(?:0x)?[0-9A-F]{16}(?![0-9A-F])'
$JsonMaskedPattern = New-Pattern '("(?:serialHash|maskedSerial)"\s*:\s*")(?![<\uE000-\uF8FF])[^"]+'
# 앱이 일부만 가린 시리얼. 여섯 글자가 보인다.
$PartialPattern = New-Pattern '(?<![A-Z0-9])[A-Z0-9]{4}(?:\u2022{4}|(?:\\u2022){4}|xxxx)[A-Z0-9]{2}(?![A-Z0-9])'
# Windows의 이벤트는 드라이브 문자 대신 장치 이름으로 경로를 적기도 한다.
$DrivePattern = '(?:[A-Z]:|\\+Device\\+HarddiskVolume\d+)'
$UserFolderPattern = New-Pattern ($DrivePattern + '(?:\\+|/+)Users(?:\\+|/+)(?!Public\b|Default\b|All Users\b)(?:(?:\\u[0-9A-F]{4}|[^\\/:*?"<>|\r\n\t''])+(?=[\\/])|(?:\\u[0-9A-F]{4}|[^\\/:*?"<>|\s''])+)')
# 회사나 학교의 OneDrive 폴더 이름에는 조직 이름이 있다.
$OneDrivePattern = New-Pattern '(OneDrive - )(?:\\u[0-9A-F]{4}|[^\\/:*?"<>|\r\n\t])+'
# 그 밖의 폴더에도 이름이 들어 있을 수 있어 파일 이름만 남긴다. Windows, 프로그램 폴더와 AppData는 그대로 둔다.
$PathMarks = Hide-Mark '%USERPROFILE%<시험 폴더><폴더>'
# 닫는 작은따옴표에서 끝난다. 공백으로 끝나는 것은 다음 경로와 이어진 글이다.
$FolderName = '(?:\\u[0-9A-F]{4}|(?!''(?:[\s:;,.)\]]|$))[^\\/:*?"<>|\r\n\t' + $PathMarks + '])+(?<!\s)'
# 드라이브 문자의 앞. JSON의 \n과 \uXXXX 뒤에도 올 수 있다.
$DriveStart = '(?:(?<![A-Z0-9])|(?<=\\[nrt])|(?<=\\u[0-9A-F]{4}))'
$KnownFolder = '(?:Windows|Program Files(?: \(x86\))?|ProgramData|Users)[\\/]'
$FolderBases = @(
    $DriveStart + $DrivePattern + '(?![\\/]+' + $KnownFolder + ')'
    '(?<keep>' + $DriveStart + $DrivePattern + '[\\/]+Users[\\/]+(?:Public|Default|All Users))'
    '(?<keep>' + (Hide-Mark '%USERPROFILE%') + '(?![\\/]+AppData[\\/])(?>(?:[\\/]+(?:Desktop|Downloads|Documents)(?=[\\/]))?))'
)
$FolderPattern = New-Pattern ('(?:' + ($FolderBases -join '|') + ')(?:(?:\\+|/+)' + $FolderName + ')+(?<end>\\+|/+)')
# 네트워크 폴더. JSON에서는 \가 두 배이고, \로 시작하는 장치 이름도 \\가 된다.
$SharePattern = New-Pattern ('(?m)(?:(?<=^|[\s"''(\[=])\\\\(?:\\\\)?(?![\\?.]|Device\\)|\\+Device\\+(?:Mup|LanmanRedirector)\\+|\\+[?.]\\+UNC\\+)' + $FolderName + '(?:\\+' + $FolderName + ')*(?<end>\\+)')
# 작업 기록에 폴더만 적은 값. 마지막 이름도 폴더다.
$JsonFolderPattern = New-Pattern ('("folder"\s*:\s*")(?![' + $PathMarks + ']")(?!' + (Hide-Mark '<시험 폴더>') + ')[^"]+')
# 휴대전화 번호와 이메일 주소. 파일 이름이나 직접 입력한 글에 있을 수 있다. 해시 안의 숫자는 번호가 아니다.
$ContactPattern = New-Pattern '(?<hash>(?<![0-9A-F])[0-9A-F]{32,}(?![0-9A-F]))|(?<!\d)(?:\+?82[-. ]?(?:\(0\)|0)?[-. ]?|\(?0)1[016789]\)?[-. ]?\d{3,4}[-. ]?\d{4}(?!\d)|(?<![A-Z0-9._%+-])[A-Z0-9._%+-]+@(?:[A-Z0-9-]+\.)+[A-Z]{2,}(?![A-Z0-9-])'
$SidPattern = New-Pattern 'S-1-(?:5-21|12-1)(?:-\d+){3,4}'
# 64자리 해시 안의 숫자는 IMEI가 아니다. 부팅 이미지의 해시는 남기고 시리얼의 해시만 가린다.
$NumberPattern = New-Pattern '(?<![0-9A-F])[0-9A-F]{64}(?![0-9A-F])|(?<!\d)\d{15,20}(?!\d)'

# 글자 그대로와 JSON에서 \uXXXX나 \\로 바뀐 것을 함께 찾는 정규식.
function ConvertTo-LiteralPattern([string]$Text) {
    $parts = foreach ($character in $Text.ToCharArray()) {
        if ($character -in [char]'\', [char]'/') { '(?:\\+|/+)' }
        elseif ([int]$character -gt 127) { '(?:' + $character + '|\\u' + ([int]$character).ToString('x4') + ')' }
        else { [regex]::Escape([string]$character) }
    }
    -join $parts
}

# 짧은 이름(PC, user 등)은 다른 낱말의 일부일 수 있어 따로 떨어진 것만 가린다. 한글 이름에는 조사가 붙어 이렇게 하지 않는다.
function Test-ShortName([string]$Value) { $Value.Length -lt 6 -and $Value -match '^[\x00-\x7f]+$' }

# Kind는 Path, Name, Serial 가운데 하나다. 이름보다 경로를 먼저 가린다.
function Add-Secret([string]$Value, [string]$Shown, [string]$Kind) {
    $value = (Hide-Mark $Value).Trim().TrimEnd('\', '/')
    if ($value.Length -lt 2 -or @($SecretList | Where-Object { $_.Value -eq $value })) { return }
    $pattern = ConvertTo-LiteralPattern $value
    if ($Kind -eq 'Path' -and $value -match '^[A-Z]:\\') { $pattern = $DrivePattern + (ConvertTo-LiteralPattern $value.Substring(2)) }
    if ($Kind -eq 'Path') { $pattern += '(?![A-Z0-9_-])' }
    elseif (Test-ShortName $value) { $pattern = '(?<![A-Z0-9])' + $pattern + '(?![A-Z0-9])' }
    $null = $SecretList.Add([pscustomobject]@{ Value = $value; Shown = $Shown; Mark = (Hide-Mark $Shown); Kind = $Kind; Regex = (New-Pattern $pattern) })
    $sorted = @($SecretList | Sort-Object { - $_.Value.Length })
    $SecretList.Clear()
    $SecretList.AddRange($sorted)
}

function Get-TextHash([string]$Text) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text)) | ForEach-Object { $_.ToString('x2') }) }
    finally { $sha.Dispose() }
}

function Add-Serial([string]$Serial) {
    if ($Serial -notmatch '^[A-Za-z0-9._:-]{6,64}$' -or !$KnownSerials.Add($Serial)) { return }
    foreach ($form in $Serial, $Serial.ToUpperInvariant(), $Serial.ToLowerInvariant()) { $null = $SerialHashes.Add((Get-TextHash $form)) }
    # 같은 기기인지 알 수 있게 번호를 붙인다. 시험할 때와 내보낼 때의 번호가 같도록 순서 대신 해시로 정한다.
    $number = 100 + [Convert]::ToInt32((Get-TextHash $Serial.ToUpperInvariant()).Substring(0, 6), 16) % 900
    Add-Secret $Serial "<시리얼 $number>" Serial
}

function Find-Serial([string]$Text) {
    foreach ($match in $PhoneSerialPattern.Matches($Text)) { Add-Serial $match.Groups[1].Value }
    foreach ($match in $JsonSerialPattern.Matches($Text)) { Add-Serial $match.Groups[1].Value }
    foreach ($match in $ArgumentSerialPattern.Matches($Text)) { Add-Serial $match.Groups[1].Value }
    foreach ($match in $JsonHashPattern.Matches($Text)) { $null = $SerialHashes.Add($match.Groups[1].Value) }
}

function Initialize-Mask {
    # 드라이브의 맨 위에 풀었으면 가릴 폴더 이름이 없다.
    if ($Root.Length -gt 3) { Add-Secret $Root '<시험 폴더>' Path }
    if ($env:USERPROFILE) {
        $userFolder = $env:USERPROFILE.TrimEnd('\')
        Add-Secret $userFolder '%USERPROFILE%' Path
        # 엔진은 경로의 앞부분을 먼저 바꿔서 기록한다.
        if ($Root.StartsWith("$userFolder\", [StringComparison]::OrdinalIgnoreCase)) { Add-Secret ('%USERPROFILE%' + $Root.Substring($userFolder.Length)) '<시험 폴더>' Path }
        Add-Secret (Split-Path -Leaf $userFolder) '<사용자>' Name
    }
    foreach ($name in $env:USERNAME, [Environment]::UserName) { if ($name) { Add-Secret $name '<사용자>' Name } }
    foreach ($name in $env:COMPUTERNAME, [Net.Dns]::GetHostName(), $env:USERDOMAIN) { if ($name) { Add-Secret $name '<PC>' Name } }
    foreach ($name in Get-AccountName) { if ($name) { Add-Secret $name '<다른 계정>' Name } }
    foreach ($serial in Get-RegisteredSerial) { Add-Serial $serial }
}

# 이 PC에 있는 계정의 이름. 관리자 권한 창에서 다른 계정으로 승인하면 기록에 그 이름이 남는다.
function Get-AccountName {
    foreach ($key in Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList' -ErrorAction SilentlyContinue) {
        if ($key.PSChildName -match '^S-1-(?:5-21|12-1)-') { ([string]$key.GetValue('ProfileImagePath') -split '\\')[-1] }
    }
    # Windows에 처음부터 있는 계정(Administrator, Guest 등)은 뺀다.
    try { Get-LocalUser | Where-Object { "$($_.SID)" -notmatch '-50[0-4]$' } | ForEach-Object { $_.Name } } catch { }
}

# 지금까지 이 PC에 연결한 기기의 시리얼. 화면에 보이지 않고 가리는 데만 쓴다.
function Get-RegisteredSerial {
    foreach ($key in Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Enum\USB' -ErrorAction SilentlyContinue) {
        if ($key.PSChildName -notmatch "^$PhoneVid") { continue }
        foreach ($name in $key.GetSubKeyNames()) { if ($name -notmatch '&') { $name } }
    }
}

function Protect-Text([string]$Text) {
    # UTF-16을 다른 문자 집합으로 읽으면 글자 사이에 NUL이 남아 아래의 비교를 피한다.
    $text = Hide-Mark $Text.Replace([string][char]0, '')
    # 사용자 폴더는 이름보다 먼저 가린다. 이름을 먼저 바꾸면 폴더를 알아보지 못한다.
    foreach ($secret in @($SecretList)) { if ($secret.Kind -eq 'Path') { $text = $secret.Regex.Replace($text, $secret.Mark) } }
    $text = $UserFolderPattern.Replace($text, (Hide-Mark '%USERPROFILE%'))
    $text = $OneDrivePattern.Replace($text, '$1' + (Hide-Mark '<조직>'))
    foreach ($secret in @($SecretList)) { if ($secret.Kind -ne 'Path') { $text = $secret.Regex.Replace($text, $secret.Mark) } }
    # PC 이름 바로 뒤의 이름은 계정이다.
    $text = [regex]::Replace($text, "($(Hide-Mark '<PC>')\\+)(?:\\u[0-9A-Fa-f]{4}|[^\\/:*?`"<>|\s,;()$MarkRange])+", '$1<다른 계정>')
    $text = $JsonMaskedPattern.Replace($text, '$1<가림>')
    # 장치 ID에 일부만 가린 시리얼이 있으면 뒤쪽 글자가 남지 않게 먼저 가린다.
    $text = $PartialPattern.Replace($text, '<시리얼 일부>')
    $text = $InstancePattern.Replace($text, '$1<장치>')
    $folder = Hide-Mark '<폴더>'
    $text = $JsonFolderPattern.Replace($text, '$1' + $folder)
    $text = $FolderPattern.Replace($text, [Text.RegularExpressions.MatchEvaluator] {
            param($match)
            $end = $match.Groups['end'].Value
            if ($match.Groups['keep'].Success) { $match.Groups['keep'].Value + $end + $folder + $end } else { $folder + $end }
        })
    $text = $SharePattern.Replace($text, $folder + '${end}')
    $text = $SidPattern.Replace($text, '<SID>')
    $text = $ContactPattern.Replace($text, [Text.RegularExpressions.MatchEvaluator] { param($match) if ($match.Groups['hash'].Success) { $match.Value } else { '<연락처>' } })
    $text = $UnlockPattern.Replace($text, '$1<언락 코드>')
    $text = $NumberPattern.Replace($text, [Text.RegularExpressions.MatchEvaluator] {
            param($match)
            if ($match.Length -lt 64) { '<긴 숫자>' } elseif ($SerialHashes.Contains($match.Value)) { '<시리얼 해시>' } else { $match.Value }
        })
    Show-Mark $text
}

# 가린 글에 남은 것의 종류. 가릴 때와 다른 방법으로 본다. 찾은 값은 돌려주지 않는다.
# -SkipName  사용자와 PC의 이름은 보지 않는다. 묶음이 정한 파일 이름을 볼 때 쓴다.
function Find-Leak([string]$Text, [switch]$SkipName) {
    $plain = Hide-Mark $Text.Replace([string][char]0, '')
    $plain = [regex]::Replace($plain, '\\u([0-9a-fA-F]{4})', { param($match) [string][char][Convert]::ToInt32($match.Groups[1].Value, 16) })
    $hasFolder = $SharePattern.IsMatch($plain) -or $JsonFolderPattern.IsMatch($plain)
    $plain = [regex]::Replace($plain, '[\\/]+', '\')
    $plain = [regex]::Replace($plain, '(?i)\\Device\\HarddiskVolume\d+', $Root.Substring(0, 2))
    $found = foreach ($secret in @($SecretList)) {
        if ($SkipName -and $secret.Kind -eq 'Name') { continue }
        $value = [regex]::Replace($secret.Value, '[\\/]+', '\')
        $at = $plain.IndexOf($value, [StringComparison]::OrdinalIgnoreCase)
        while ($at -ge 0) {
            $end = $at + $value.Length
            $before = if ($at) { [string]$plain[$at - 1] } else { ' ' }
            $after = if ($end -lt $plain.Length) { [string]$plain[$end] } else { ' ' }
            $isOther = ((Test-ShortName $value) -and ($before + $after) -match '[A-Za-z0-9]') -or ($value.Contains('\') -and $after -match '[A-Za-z0-9_-]')
            if (!$isOther) { $secret.Shown -replace ' \d+>$', '>'; break }
            $at = $plain.IndexOf($value, $end, [StringComparison]::OrdinalIgnoreCase)
        }
    }
    $found = @($found)
    if ($hasFolder) { $found += '폴더' }
    if ($plain -match "(?i)[A-Z]:\\Users\\(?!Public\b|Default\b|All Users\b)[^\\\s$MarkRange]") { $found += '사용자 폴더' }
    if ($plain -match "(?i)OneDrive - [^\\\s$MarkRange]") { $found += '조직 이름' }
    if ($plain -match "$(Hide-Mark '<PC>')\\[^\\/:*?`"<>|\s,;()$MarkRange]") { $found += '계정 이름' }
    if ($plain -match "(?i)$PhoneVid&PID_[0-9A-F]{4}(?:&[A-Z0-9_]+)*[\\#][^<\\#\s""')\]}$MarkRange]") { $found += '장치 ID' }
    $name = $FolderName + '\\'
    if ($plain -match "(?i)$DriveStart[A-Z]:\\(?!$KnownFolder)$name" -or $plain -match "(?i)$DriveStart[A-Z]:\\Users\\(?:Public|Default|All Users)\\$name" -or
        $plain -match "(?i)$(Hide-Mark '%USERPROFILE%')\\(?!AppData\\|(?:Desktop|Downloads|Documents)\\(?!$name))$name") { $found += '폴더' }
    if ($PartialPattern.IsMatch($plain)) { $found += '시리얼 일부' }
    if (@($ContactPattern.Matches($plain) | Where-Object { !$_.Groups['hash'].Success })) { $found += '연락처' }
    if ($UnlockPattern.IsMatch($plain)) { $found += '언락 코드' }
    foreach ($match in $NumberPattern.Matches($plain)) {
        if ($match.Length -lt 64) { $found += '긴 숫자' } elseif ($SerialHashes.Contains($match.Value)) { $found += '시리얼 해시' }
    }
    @($found | Sort-Object -Unique)
}

# ── 파일

# BOM이 없는 UTF-16과 ANSI 파일도 읽는다. 다른 프로그램이 쓰고 있어도 되고, 큰 파일은 끝부분만 읽는다.
function Read-TextFile([string]$Path, [long]$MaxBytes = 60MB) {
    $stream = New-Object IO.FileStream $Path, 'Open', 'Read', ([IO.FileShare]'ReadWrite, Delete')
    try {
        $size = [Math]::Min($stream.Length, $MaxBytes)
        $null = $stream.Seek(-$size, 'End')
        $bytes = New-Object byte[] $size
        $read = 0
        while ($read -lt $size) {
            $count = $stream.Read($bytes, $read, $size - $read)
            if (!$count) { break }
            $read += $count
        }
    }
    finally { $stream.Dispose() }
    if ($read -ge 2 -and $bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) { return [Text.Encoding]::Unicode.GetString($bytes, 2, $read - 2) }
    if ($read -ge 2 -and $bytes[0] -eq 0xFE -and $bytes[1] -eq 0xFF) { return [Text.Encoding]::BigEndianUnicode.GetString($bytes, 2, $read - 2) }
    $zeros = 0
    $sample = [Math]::Min($read, 400)
    for ($i = 1; $i -lt $sample; $i += 2) { if (!$bytes[$i]) { $zeros++ } }
    if ($zeros -gt $sample / 8) { return [Text.Encoding]::Unicode.GetString($bytes, 0, $read) }
    try { $text = (New-Object Text.UTF8Encoding $false, $true).GetString($bytes, 0, $read) }
    catch { $text = [Text.Encoding]::Default.GetString($bytes, 0, $read) }
    $text.TrimStart([char]0xFEFF)
}

function Get-FileSha256([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

# files.txt와 다른 파일. 백신이 지운 파일도 여기에서 알 수 있다.
function Compare-BundleFile {
    $count = 0
    $list = Join-Path $Root 'files.txt'
    if (!(Test-Path -LiteralPath $list)) { return '파일 목록(files.txt)이 없습니다.' }
    foreach ($line in [IO.File]::ReadAllLines($list, [Text.Encoding]::UTF8)) {
        $hash, $name = $line -split ' ', 2
        if (!$name) { continue }
        $count++
        $path = Join-Path $Root $name
        try {
            if (!(Test-Path -LiteralPath $path -PathType Leaf)) { "없음: $name" }
            elseif ((Get-FileSha256 $path) -ne $hash) { "내용이 다름: $name" }
        }
        catch { "읽지 못함: $name ($($_.Exception.Message.Trim()))" }
    }
    "파일 ${count}개를 확인했습니다."
}

# ── PC와 장치

function Get-RegistryValue([string]$Key, [string]$Name) {
    $item = Get-ItemProperty -LiteralPath $Key -ErrorAction SilentlyContinue
    if ($item -and $item.PSObject.Properties[$Name]) { $item.$Name } else { '값 없음' }
}

function Get-PcInfo {
    $version = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $system = 'HKLM:\SYSTEM\CurrentControlSet\Control'
    try { $caption = (Get-CimInstance Win32_OperatingSystem).Caption } catch { $caption = 'Windows' }
    "Windows: $caption $(Get-RegistryValue $version 'DisplayVersion') $(Get-RegistryValue $version 'CurrentBuild').$(Get-RegistryValue $version 'UBR'), $env:PROCESSOR_ARCHITECTURE, 표시 언어 $((Get-UICulture).Name)"
    try { $pc = Get-CimInstance Win32_ComputerSystem; "PC: $($pc.Manufacturer) $($pc.Model)" } catch { 'PC: 읽지 못함' }
    $sac = Get-RegistryValue "$system\CI\Policy" 'VerifiedAndReputablePolicyState'
    $sacName = switch ("$sac") { '0' { '꺼짐' } '1' { '켜짐' } '2' { '평가 중' } default { '알 수 없음' } }
    "스마트 앱 컨트롤: $sacName ($sac)"
    "메모리 무결성(1이면 켜짐): $(Get-RegistryValue "$system\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity" 'Enabled')"
    "보안 부팅(1이면 켜짐): $(Get-RegistryValue "$system\SecureBoot\State" 'UEFISecureBootEnabled')"
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $isAdmin = (New-Object Security.Principal.WindowsPrincipal $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    "관리자 권한으로 실행 중: $(if ($isAdmin) { '예' } else { '아니요' })"
    "UAC(0이면 꺼짐): EnableLUA $(Get-RegistryValue 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' 'EnableLUA')"
    try {
        $defender = Get-MpComputerStatus
        "Windows 보안: $($defender.AMRunningMode), 실시간 보호 $($defender.RealTimeProtectionEnabled), 보안 인텔리전스 $($defender.AntivirusSignatureVersion)"
    }
    catch { 'Windows 보안: 읽지 못함' }
    foreach ($name in 'SonyVoLTE.exe', 'cli\sonyvolte.exe', 'cli\runtime\python312.dll') {
        $path = Join-Path $App $name
        if (!(Test-Path -LiteralPath $path)) { "인터넷 표시: $name 파일이 없음"; continue }
        $mark = Get-Item -LiteralPath $path -Stream Zone.Identifier -ErrorAction SilentlyContinue
        "인터넷 표시: $name $(if ($mark) { '있음' } else { '없음' })"
    }
}

# 연결된 Xperia의 장치와 드라이버. 인스턴스 ID는 시리얼이 없는 앞부분만 돌려준다.
function Get-PhoneDevice([switch]$All) {
    $keys = 'DEVPKEY_Device_DriverInfPath', 'DEVPKEY_Device_DriverProvider', 'DEVPKEY_Device_DriverVersion', 'DEVPKEY_Device_ProblemCode'
    foreach ($device in Get-PnpDevice -PresentOnly:(!$All) -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match $PhoneVid }) {
        $values = @{}
        Get-PnpDeviceProperty -InstanceId $device.InstanceId -KeyName $keys -ErrorAction SilentlyContinue |
            # 값이 없는 속성에는 Data가 없다.
            Where-Object { $_.PSObject.Properties['Data'] } | ForEach-Object { $values[$_.KeyName] = $_.Data }
        [pscustomobject]@{
            Id = ($device.InstanceId -split '\\')[0..1] -join '\'
            Status = [string]$device.Status
            Problem = [string]$values[$keys[3]]
            Class = [string]$device.Class
            # 휴대용 장치의 이름은 사용자가 정한 폰 이름일 수 있다.
            Name = if ($device.Class -eq 'WPD') { '-' } else { [string]$device.FriendlyName }
            Service = [string]$device.Service
            Inf = [string]$values[$keys[0]]
            Provider = [string]$values[$keys[1]]
            Version = [string]$values[$keys[2]]
        }
    }
}

function Format-PhoneDevice($Device) {
    "$($Device.Id) | $($Device.Status) | 문제 코드 $($Device.Problem) | $($Device.Class) | $($Device.Name) | $($Device.Service) | $($Device.Inf) | $($Device.Provider) | $($Device.Version)"
}

# Xperia의 USB 번호를 다루는 추가 드라이버. 이전 도구나 다른 제조사의 드라이버가 먼저 연결되는지 볼 때 쓴다.
function Get-PhoneInf {
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $env:windir 'INF') -Filter 'oem*.inf' -ErrorAction SilentlyContinue) {
        try { $text = Read-TextFile $file.FullName } catch { continue }
        if ($text -notmatch "(?i)$PhoneVid") { continue }
        $catalog = if ($text -match '(?im)^\s*CatalogFile[^=\r\n]*=\s*([^;\r\n]+)') { $Matches[1].Trim() } else { '-' }
        $version = if ($text -match '(?im)^\s*DriverVer\s*=\s*([^;\r\n]+)') { $Matches[1].Trim() } else { '-' }
        "$($file.Name) | $catalog | $version | $((Get-FileSha256 $file.FullName).Substring(0, 16))"
    }
}
