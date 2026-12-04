<#
.SYNOPSIS
  Publishes a built installer: GitHub release (gh CLI) and the website (Vercel CLI).
  Run scripts\build-release.ps1 first. Requires `gh auth login` and `vercel login`.
#>
param([string]$Version = "1.0.0")

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$installer = Join-Path $root "dist\installer\Luma-Setup-$Version-x64.exe"
if (-not (Test-Path -LiteralPath $installer)) { throw "Build the installer first: scripts\build-release.ps1" }

gh auth status | Out-Null
if ($LASTEXITCODE -ne 0) { throw "GitHub CLI is not signed in. Run: gh auth login -h github.com" }

$hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
$notes = "Per-user Windows installer for Luma $Version. Not code-signed: Windows SmartScreen may ask you to confirm.`n`nSHA-256: $hash"
gh release view "v$Version" --repo UnknownGod2011/luma 2>$null | Out-Null
if ($LASTEXITCODE -eq 0) {
    gh release upload "v$Version" $installer --clobber --repo UnknownGod2011/luma
} else {
    gh release create "v$Version" $installer --repo UnknownGod2011/luma --title "Luma $Version" --notes $notes
}
if ($LASTEXITCODE -ne 0) { throw "GitHub release failed." }

Push-Location (Join-Path $root "website")
try { vercel deploy --prod --yes } finally { Pop-Location }
Write-Host "Published Luma $Version (SHA-256 $hash)"
