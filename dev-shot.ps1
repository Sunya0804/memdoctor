# 개발용: 시험 exe만 빌드하고 화면을 찍는다 (창은 화면 밖에 뜬다). 결과는 shots\
# 예: pwsh -File dev-shot.ps1 -Only home,pool -Themes light,dark -Sizes 1264x900,980x660
param([string[]]$Only = @(), [string[]]$Themes = @('light'), [string[]]$Sizes = @('1264x900'), [switch]$BuildOnly, [string]$Out = 'shots')
$ErrorActionPreference = 'Stop'; $root = $PSScriptRoot
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$mutex = New-Object Threading.Mutex $false, 'MemDoctorUiBuild'   # 작업 사본이 여러 개여도 빌드·촬영은 한 번에 하나
try { [void]$mutex.WaitOne() } catch [Threading.AbandonedMutexException] { }
try {
    $csc = Get-ChildItem "C:\Program Files*\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe" | Select-Object -First 1 -ExpandProperty FullName
    New-Item -ItemType Directory -Force "$root\build" | Out-Null
    (Get-Content "$root\app.manifest" -Raw) -replace 'requireAdministrator', 'asInvoker' | Set-Content "$root\build\test.manifest" -Encoding UTF8
    & $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /utf8output /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll "/win32manifest:$root\build\test.manifest" "/out:$root\build\MemDoctor-test.exe" "$root\src\*.cs"
    if ($LASTEXITCODE -ne 0) { exit 1 }
    if ($BuildOnly) { 'build ok'; exit 0 }
    $dir = Join-Path $root $Out; New-Item -ItemType Directory -Force $dir | Out-Null
    if (Test-Path "$dir\error.txt") { Remove-Item "$dir\error.txt" }
    $env:MEMDOCTOR_SHOT_ONLY = $Only -join ','; $env:MEMDOCTOR_SHOT_THEMES = $Themes -join ','; $env:MEMDOCTOR_SHOT_SIZES = $Sizes -join ','
    $start = Get-Date
    $p = Start-Process "$root\build\MemDoctor-test.exe" -ArgumentList '--screenshot', "`"$dir`"" -PassThru
    if (-not $p.WaitForExit(420000)) { $p.Kill(); 'timeout'; exit 1 }
    if (Test-Path "$dir\error.txt") { Get-Content "$dir\error.txt" -Encoding UTF8; exit 1 }
    Get-ChildItem $dir -Filter *.png | Where-Object LastWriteTime -ge $start | ForEach-Object FullName
    'elapsed {0:0}s' -f ((Get-Date) - $start).TotalSeconds
} finally { $mutex.ReleaseMutex() }
