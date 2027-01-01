# 메모리 닥터 릴리스: 버전 올리기 → main에 올리기 → GitHub가 시험하고 빌드 → 받은 exe를 이 PC에서 서명 → GitHub Releases(Sunya0804/memdoctor)에 올리기.
# 예: .\release.ps1 -Version 1.1.0 -Notes "시작 속도 개선"
# -Prerelease: 시험판. 설치된 앱의 자동 업데이트에는 나가지 않는다. 정식으로 바꾸기: gh release edit v1.1.0 -R Sunya0804/memdoctor --prerelease=false --latest
# -DryRun: 이 PC에서만 시험하고 빌드하고 서명한다. 아무것도 올리지 않는다.
# 서명 개인 키: %USERPROFILE%\.memdoctor\update-signing-key.xml (저장소·프로젝트 밖. 잃어버리면 기존 설치본이 새 버전을 받지 못한다)
# 공개 키는 src\AppUpdate.cs 의 PublicKeyXml 에 박혀 있다.
param([Parameter(Mandatory)][string]$Version, [string]$Notes = "", [switch]$Prerelease, [switch]$DryRun)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$repo = 'Sunya0804/memdoctor'
$key = Join-Path $env:USERPROFILE '.memdoctor\update-signing-key.xml'
if (-not (Test-Path $key)) { throw "서명 키 없음: $key" }
if (-not $DryRun) {
    if ((git -C $root branch --show-current) -ne 'main') { throw "main 브랜치에서 실행해야 함" }
    if (git -C $root status --porcelain) { throw "커밋하지 않은 변경이 있음" }
}

$v = [Version]$Version
$full = "{0}.{1}.{2}.0" -f $v.Major, $v.Minor, [Math]::Max(0, $v.Build)
$tag = "v{0}.{1}.{2}" -f $v.Major, $v.Minor, [Math]::Max(0, $v.Build)

# 버전 반영 (Program.cs 어셈블리 특성, app.manifest)
$utf8 = New-Object System.Text.UTF8Encoding $false
$program = "$root\src\Program.cs"
$text = [IO.File]::ReadAllText($program) -replace 'Assembly(File)?Version\("[\d.]+"\)', "Assembly`$1Version(""$full"")"
[IO.File]::WriteAllText($program, $text, $utf8)
$manifest = "$root\app.manifest"
$text = [IO.File]::ReadAllText($manifest) -replace '(<assemblyIdentity version=")[\d.]+(")', "`${1}$full`$2"
[IO.File]::WriteAllText($manifest, $text, $utf8)

$out = "$root\build\release\$tag"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null
$exe = "$out\MemDoctor.exe"
if ($DryRun) {
    & "$root\tests\backend\run-tests.ps1" -Parts 3
    if ($LASTEXITCODE -ne 0) { throw "테스트 실패" }
    & "$root\build.ps1"
    Copy-Item "$root\dist\MemDoctor.exe" $exe
} else {
    if (git -C $root status --porcelain) { git -C $root commit -qam "버전 $tag"; if ($LASTEXITCODE -ne 0) { throw "커밋 실패" } }
    git -C $root push -q origin main
    if ($LASTEXITCODE -ne 0) { throw "push 실패" }
    $sha = git -C $root rev-parse HEAD
    for ($i = 0; $i -lt 20 -and -not $run; $i++) { Start-Sleep 3; $run = gh run list -R $repo --workflow build.yml --commit $sha --limit 1 --json databaseId --jq '.[0].databaseId' }
    if (-not $run) { throw "GitHub 빌드를 찾지 못함: $sha" }
    gh run watch $run -R $repo --exit-status --interval 10 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "GitHub 빌드 실패: https://github.com/$repo/actions/runs/$run" }
    gh run download $run -R $repo -n MemDoctor -D $out
    if ($LASTEXITCODE -ne 0) { throw "빌드 결과 받기 실패" }
}
$built = (Get-Item $exe).VersionInfo.FileVersion
if ($built -ne $full) { throw "빌드된 버전 $built 이 $full 과 다름" }

# 서명 (AppUpdater.Verify와 같은 RSA-SHA256)
$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$rsa.FromXmlString([IO.File]::ReadAllText($key))
[IO.File]::WriteAllBytes("$out\MemDoctor.exe.sig", $rsa.SignData([IO.File]::ReadAllBytes("$out\MemDoctor.exe"), 'SHA256'))
[IO.File]::WriteAllText("$out\version.txt", $full, $utf8)
"서명 완료: $out"

if ($DryRun) { "DryRun: 업로드 생략"; return }
$kind = if ($Prerelease) { '--prerelease' } else { '--latest' }
gh release create $tag "$out\MemDoctor.exe" "$out\MemDoctor.exe.sig" "$out\version.txt" -R $repo --target $sha $kind --title "메모리 닥터 $tag" --notes $(if ($Notes) { $Notes } else { "메모리 닥터 $tag" })
if ($LASTEXITCODE -ne 0) { throw "릴리스 업로드 실패" }
"릴리스 완료: https://github.com/$repo/releases/tag/$tag"
