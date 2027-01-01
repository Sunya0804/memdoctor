# 메모리 닥터 빌드: dist\MemDoctor.exe (관리자 권한 요청) 생성
# -Test 를 주면 권한 상승 없이 실행되는 build\MemDoctor-test.exe 도 만든다.
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Get-ChildItem "C:\Program Files*\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
if (-not $csc) { $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" }

New-Item -ItemType Directory -Force "$root\build", "$root\dist" | Out-Null

# 아이콘 생성 (도넛 차트 모양, PNG 내장 ICO)
Add-Type -AssemblyName System.Drawing
$ico = "$root\build\app.ico"
$sizes = 256, 48, 32, 16
$pngs = foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $m = [single]($s * 0.06); $d = [single]($s - 2 * $m); $w = [single]($s * 0.2)
    $rect = New-Object System.Drawing.RectangleF ($m + $w / 2), ($m + $w / 2), ($d - $w), ($d - $w)
    $segs = @(@(-90, 150, '#4E79A7'), @(60, 90, '#59A14F'), @(150, 70, '#E8743B'), @(220, 50, '#D62728'))
    foreach ($seg in $segs) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.ColorTranslator]::FromHtml($seg[2])), $w
        $g.DrawArc($pen, $rect, $seg[0], $seg[1]); $pen.Dispose()
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    , $ms.ToArray()
}
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
[System.IO.File]::WriteAllBytes($ico, $out.ToArray())

$common = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001', "/win32icon:$ico",
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Management.dll')
$sources = Get-ChildItem "$root\src\*.cs" | ForEach-Object FullName

& $csc @common "/win32manifest:$root\app.manifest" "/out:$root\dist\MemDoctor.exe" @sources
if ($LASTEXITCODE -ne 0) { throw "빌드 실패" }

if ($Test) {
    (Get-Content "$root\app.manifest" -Raw) -replace 'requireAdministrator', 'asInvoker' | Set-Content "$root\build\test.manifest" -Encoding UTF8
    & $csc @common "/win32manifest:$root\build\test.manifest" "/out:$root\build\MemDoctor-test.exe" @sources
    if ($LASTEXITCODE -ne 0) { throw "테스트 빌드 실패" }
}
Get-Item "$root\dist\MemDoctor.exe" | Select-Object FullName, Length
