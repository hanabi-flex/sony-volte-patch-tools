# 배포할 ZIP을 새 폴더에 풀어 앱이 창을 띄우는지 본다. 앱이 시작하지 못해도 자동 시험과 release.py는 알지 못한다.
# 화면의 모양은 보지 않는다. 자동 빌드(.github/workflows/build.yml)에서 쓴다.
param([Parameter(Mandatory)][string]$Archive, [int]$Limit = 90)
$ErrorActionPreference = 'Stop'

$folder = Join-Path ([IO.Path]::GetTempPath()) ('start-app-' + [guid]::NewGuid().ToString('N'))
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $Archive).Path, $folder)
$app = Start-Process "$folder\SonyVoLTE\SonyVoLTE.exe" -PassThru
# 끝난 뒤에도 종료 코드를 읽을 수 있게 핸들을 열어 둔다.
$null = $app.Handle
try {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (!$app.HasExited -and $app.MainWindowHandle -eq 0 -and $clock.Elapsed.TotalSeconds -lt $Limit) { Start-Sleep -Milliseconds 500; $app.Refresh() }
    if (!$app.HasExited -and $app.MainWindowHandle -eq 0) { throw "${Limit}초 안에 창이 뜨지 않았습니다." }
    # 창을 만든 뒤 첫 화면을 그리다가 끝날 수도 있다.
    if ($app.WaitForExit(10000)) { throw ('앱이 바로 끝났습니다. 종료 코드 0x{0:X8}' -f $app.ExitCode) }
    $app.Refresh()
    "창이 떴습니다: $($app.MainWindowTitle) ($([int]$clock.Elapsed.TotalSeconds)초)"
    $null = $app.CloseMainWindow()
    if (!$app.WaitForExit(30000)) { throw '창을 닫아도 앱이 끝나지 않습니다.' }
    if ($app.ExitCode) { throw ('앱이 오류로 끝났습니다. 종료 코드 0x{0:X8}' -f $app.ExitCode) }
}
finally {
    if (!$app.HasExited) { $app.Kill() }
}
