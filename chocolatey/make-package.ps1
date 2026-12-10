#Requires -Version 5.1
<#
.SYNOPSIS
  Packs the Chocolatey patchmate.<version>.nupkg using the built PatchMate Setup EXE hash.
#>
param(
  [Parameter(Mandatory = $true)] [string]$Version,
  [Parameter(Mandatory = $true)] [string]$SetupExe,
  [string]$OutDir = '',
  [string]$Repo = 'merchanthasan2/AudoChocolatey'
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
if (-not [System.IO.Path]::IsPathRooted($SetupExe)) { $SetupExe = Join-Path $RepoRoot $SetupExe }
if (-not (Test-Path -LiteralPath $SetupExe)) { throw "Setup EXE not found: $SetupExe" }
if ([string]::IsNullOrWhiteSpace($OutDir)) { $OutDir = Join-Path $RepoRoot 'dist\release' }
elseif (-not [System.IO.Path]::IsPathRooted($OutDir)) { $OutDir = Join-Path $RepoRoot $OutDir }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$chocoCmd = Get-Command choco -ErrorAction SilentlyContinue
if (-not $chocoCmd) { throw "choco.exe not found on PATH." }

$ver = $Version.TrimStart('v')
$tag = "v$ver"
$exeName = Split-Path $SetupExe -Leaf
function Get-Sha256Hex([string]$p) {
  $shaAlg = [System.Security.Cryptography.SHA256]::Create()
  $fs = [System.IO.File]::OpenRead($p)
  try { return [System.BitConverter]::ToString($shaAlg.ComputeHash($fs)).Replace('-', '').ToUpperInvariant() }
  finally { $fs.Dispose(); $shaAlg.Dispose() }
}
$sha = Get-Sha256Hex $SetupExe
$url = "https://github.com/$Repo/releases/download/$tag/$exeName"

$stage = Join-Path ([System.IO.Path]::GetTempPath()) ("patchmate-choco-" + [guid]::NewGuid().ToString('N'))
$stageTools = Join-Path $stage 'tools'
New-Item -ItemType Directory -Force -Path $stageTools | Out-Null

try {
  $nuspecSrc = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'patchmate.nuspec') -Raw
  $nuspecOut = $nuspecSrc `
    -replace '<version>[^<]+</version>', "<version>$ver</version>" `
    -replace '@v[^/]+/brand/', "@$tag/brand/" `
    -replace '/blob/v[^/]+/LICENSE', "/blob/$tag/LICENSE" `
    -replace 'releases/tag/v[^<"]+', "releases/tag/$tag"
  Set-Content -LiteralPath (Join-Path $stage 'patchmate.nuspec') -Value $nuspecOut -Encoding utf8

  Copy-Item -LiteralPath (Join-Path $RepoRoot 'LICENSE') -Destination (Join-Path $stageTools 'LICENSE.txt') -Force
  Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'tools\chocolateyUninstall.ps1') -Destination $stageTools -Force

  $installScript = @"
`$ErrorActionPreference = 'Stop'

`$packageArgs = @{
  packageName    = 'patchmate'
  fileType       = 'exe'
  url64bit       = '$url'
  checksum64     = '$sha'
  checksumType64 = 'sha256'
  silentArgs     = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-'
  validExitCodes = @(0, 3010, 1641)
  softwareName   = 'PatchMate*'
}

Install-ChocolateyPackage @packageArgs
"@
  Set-Content -LiteralPath (Join-Path $stageTools 'chocolateyInstall.ps1') -Value $installScript -Encoding utf8
  # Also keep workspace copy synced with latest hash/url
  Set-Content -LiteralPath (Join-Path $PSScriptRoot 'tools\chocolateyInstall.ps1') -Value $installScript -Encoding utf8

  @"
VERIFICATION
Verification is intended to assist the Chocolatey moderators and community in verifying that this package's contents are trustworthy.

The installer executable downloaded by this package is hosted on the official GitHub Releases page for PatchMate:
URL    : $url
SHA256 : $sha
"@ | Set-Content -LiteralPath (Join-Path $stageTools 'VERIFICATION.txt') -Encoding utf8

  Push-Location $stage
  try {
    & $chocoCmd.Source pack (Join-Path $stage 'patchmate.nuspec') --outputdirectory "$OutDir"
    if ($LASTEXITCODE -ne 0) { throw "choco pack failed with exit code $LASTEXITCODE" }
  }
  finally {
    Pop-Location
  }

  $nupkg = Join-Path $OutDir "patchmate.$ver.nupkg"
  if (-not (Test-Path -LiteralPath $nupkg)) { throw "Expected nupkg missing: $nupkg" }
  $nupkgHash = Get-Sha256Hex $nupkg
  Set-Content -LiteralPath "$nupkg.sha256" -Value $nupkgHash -Encoding ascii
  Write-Host "Chocolatey package written to $nupkg (SHA256 $nupkgHash)"
}
finally {
  Remove-Item -Path $stage -Recurse -Force -ErrorAction SilentlyContinue
}
