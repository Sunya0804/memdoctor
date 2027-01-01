# 백엔드 테스트: 백엔드 소스 + 테스트 파일만 임시 폴더에 컴파일해서 실행한다.
# build\, dist\ 산출물은 건드리지 않는다. -FullCompile 을 주면 src 전체(프론트엔드 포함) 컴파일 가능 여부도 확인한다.
# -Parts N 은 테스트를 N묶음으로 나눠 동시에 실행한다 (묶음마다 결과 폴더가 다르다).
param([switch]$FullCompile, [ValidateRange(1,8)][int]$Parts = 1)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$csc = Get-ChildItem "C:\Program Files*\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
if (-not $csc) { $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" }

$out = Join-Path $env:TEMP ("memdoctor-backend-tests\" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force $out | Out-Null

$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Management.dll'
# 백엔드 파일: 메모리 진단 4개 + 설정·권한·홈 진단·테마·알림·기록·시작 프로그램·누수 추적·스냅샷·보고서·프리셋, 기록 요약, 네모 지도 13개 + 하드웨어 모니터(Hw*.cs)
$backend = @('Data.cs', 'Native.cs', 'Zombies.cs', 'Program.cs', 'AppSettings.cs', 'AppElevation.cs', 'Diagnosis.cs', 'AppTheme.cs', 'AppPalettes.cs', 'AppPeaks.cs', 'AppAlerts.cs', 'AppHistory.cs', 'AppHistoryStats.cs', 'AppTreemap.cs', 'AppStartup.cs', 'AppTracking.cs', 'AppSnapshots.cs', 'AppReport.cs', 'AppPresets.cs', 'AppUpdate.cs' | ForEach-Object { Join-Path $root "src\$_" }) + @(Get-ChildItem "$root\src\Hw*.cs" | ForEach-Object FullName)
$tests = Get-ChildItem "$PSScriptRoot\*.cs" | ForEach-Object FullName

& $csc /nologo /target:exe /platform:x64 /codepage:65001 /main:MemDoctor.Tests.BackendTests @refs "/out:$out\BackendTests.exe" @backend @tests
if ($LASTEXITCODE -ne 0) { throw "테스트 컴파일 실패" }

if ($FullCompile) {
    & $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 @refs "/out:$out\MemDoctor-fullcheck.exe" (Get-ChildItem "$root\src\*.cs" | ForEach-Object FullName)
    if ($LASTEXITCODE -ne 0) { Write-Warning "src 전체 컴파일 실패 (프론트엔드 작업 중일 수 있음)" } else { "src 전체 컴파일 성공" }
}

[Console]::OutputEncoding = [Text.Encoding]::UTF8
$procs = foreach ($k in 0..($Parts - 1)) {
    New-Item -ItemType Directory -Force "$out\part$k" | Out-Null
    Start-Process "$out\BackendTests.exe" -ArgumentList "`"$out\part$k`"", "$k/$Parts" -WindowStyle Hidden -PassThru -RedirectStandardOutput "$out\part$k.txt" -RedirectStandardError "$out\part$k.err.txt"
}
$procs | ForEach-Object { $null = $_.Handle }   # ExitCode를 읽으려면 핸들을 먼저 잡아 둬야 한다
$procs | Wait-Process
foreach ($k in 0..($Parts - 1)) { Get-Content "$out\part$k.txt"; Get-Content "$out\part$k.err.txt" }
$code = if ($procs | Where-Object { $_.ExitCode -ne 0 }) { 1 } else { 0 }
"결과 폴더: $out"
exit $code
