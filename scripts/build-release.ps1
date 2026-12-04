<#
.SYNOPSIS
  Builds the Luma installer: tests -> self-contained single-file publish -> Inno Setup -> SHA-256,
  then records the result in website/release.json (the site's /download button reads it).
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1
#>
param(
    [string]$Version = "1.0.0",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\Luma\Luma.csproj"
$tests = Join-Path $root "tests\Luma.Tests\Luma.Tests.csproj"
$publishDir = Join-Path $root "dist\publish\Luma-win-x64"
$installerScript = Join-Path $root "installer\luma.iss"
$installerDir = Join-Path $root "dist\installer"
$releaseJson = Join-Path $root "website\release.json"
$iscc = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"
if (-not (Test-Path -LiteralPath $iscc)) { $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" }
if (-not (Test-Path -LiteralPath $iscc)) { throw "Inno Setup 6 (ISCC.exe) was not found." }

if (-not $SkipTests -and (Test-Path -LiteralPath $tests)) {
    dotnet test $tests --configuration Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "Tests failed; no release was built." }
}

if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null
New-Item -ItemType Directory -Path $installerDir -Force | Out-Null

dotnet publish $project `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output $publishDir `
    -p:Version=$Version `
    -p:PublishSingleFile=true `
    -p:PublishTrimmed=false `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

& $iscc "/DMyAppVersion=$Version" $installerScript
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE" }

$name = "Luma-Setup-$Version-x64.exe"
$installer = Join-Path $installerDir $name
$hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item -LiteralPath $installer).Length

$release = [ordered]@{
    version   = $Version
    file      = $name
    url       = "https://github.com/UnknownGod2011/luma/releases/download/v$Version/$name"
    sizeBytes = $size
    sha256    = $hash
    published = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd")
    os        = "Windows 10 (1809+) / Windows 11"
    arch      = "x64"
    signed    = $false
    notes     = "Per-user installer. Not code-signed: Windows SmartScreen may ask you to confirm."
}
[IO.File]::WriteAllText($releaseJson, ($release | ConvertTo-Json) + "`n", (New-Object Text.UTF8Encoding($false)))

Write-Host "Built:  $installer"
Write-Host ("Size:   {0:N1} MB" -f ($size / 1MB))
Write-Host "SHA256: $hash"
