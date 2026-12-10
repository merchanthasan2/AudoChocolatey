#Requires -Version 5.1
<#
.SYNOPSIS
  Hash a PatchMate installer build and write WinGet manifests (1.10.0 schema).

.EXAMPLE
  .\tools\prepare_winget_release.ps1 -ExePath .\dist\release\PatchMate-Setup-3.2.0-x64.exe -Version 3.2.0
#>
param(
  [Parameter(Mandatory = $true)]
  [string]$ExePath,
  [string]$Version = "3.2.0",
  [string]$PackageId = "PatchMate.PatchMate",
  [string]$Repo = "merchanthasan2/AudoChocolatey",
  [string]$AssetName = "",
  [string]$ManifestRoot = ""
)

$ErrorActionPreference = "Stop"
if (-not (Test-Path -LiteralPath $ExePath)) {
  throw "Installer not found: $ExePath"
}
$ExePath = (Resolve-Path -LiteralPath $ExePath).ProviderPath

function Get-Sha256Hex([string]$filePath) {
  $sha = [System.Security.Cryptography.SHA256]::Create()
  $stream = [System.IO.File]::OpenRead($filePath)
  try {
    $bytes = $sha.ComputeHash($stream)
    return [System.BitConverter]::ToString($bytes).Replace("-", "").ToUpperInvariant()
  }
  finally {
    $stream.Dispose()
    $sha.Dispose()
  }
}

$hash = Get-Sha256Hex -filePath $ExePath
$ver = $Version.TrimStart("v")
$tag = "v$ver"
if (-not $PSBoundParameters.ContainsKey("AssetName") -or [string]::IsNullOrWhiteSpace($AssetName)) {
  $AssetName = [System.IO.Path]::GetFileName($ExePath)
}
$url = "https://github.com/$Repo/releases/download/$tag/$AssetName"
$releaseDate = (Get-Date).ToString("yyyy-MM-dd")

$idParts = $PackageId.Split('.', 2)
$publisherPart = $idParts[0]
$packagePart = if ($idParts.Length -gt 1) { $idParts[1] } else { $PackageId }
$bucketLetter = $publisherPart.Substring(0, 1).ToLowerInvariant()

if (-not $ManifestRoot) {
  $ManifestRoot = Join-Path $PSScriptRoot "..\manifests\$bucketLetter\$publisherPart\$packagePart\$ver"
}
$ManifestRoot = [System.IO.Path]::GetFullPath($ManifestRoot)
New-Item -ItemType Directory -Force -Path $ManifestRoot | Out-Null

$installerPath = Join-Path $ManifestRoot "$PackageId.installer.yaml"
$versionPath = Join-Path $ManifestRoot "$PackageId.yaml"
$localePath = Join-Path $ManifestRoot "$PackageId.locale.en-US.yaml"

@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.10.0.schema.json
PackageIdentifier: $PackageId
PackageVersion: $ver
MinimumOSVersion: 10.0.17763.0
InstallerType: inno
Scope: machine
InstallModes:
  - interactive
  - silent
  - silentWithProgress
UpgradeBehavior: install
ProductCode: '{4E32B66C-5B4B-4E7B-9A39-4E6D2543F9A1}_is1'
ReleaseDate: $releaseDate
AppsAndFeaturesEntries:
  - DisplayName: PatchMate
    Publisher: Quantum Step
    ProductCode: '{4E32B66C-5B4B-4E7B-9A39-4E6D2543F9A1}_is1'
    InstallerType: inno
Installers:
  - Architecture: x64
    InstallerUrl: $url
    InstallerSha256: $hash
ManifestType: installer
ManifestVersion: 1.10.0
"@ | Set-Content -LiteralPath $installerPath -Encoding utf8

@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.10.0.schema.json
PackageIdentifier: $PackageId
PackageVersion: $ver
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.10.0
"@ | Set-Content -LiteralPath $versionPath -Encoding utf8

@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.10.0.schema.json
PackageIdentifier: $PackageId
PackageVersion: $ver
PackageLocale: en-US
Publisher: Quantum Step
PublisherUrl: https://quantumstep.in
PublisherSupportUrl: https://github.com/$Repo/issues
Author: Quantum Step
PackageName: PatchMate
PackageUrl: https://merchanthasan2.github.io/AudoChocolatey/
License: MIT
LicenseUrl: https://github.com/$Repo/blob/$tag/LICENSE
Copyright: Copyright (c) 2026 Quantum Step
ShortDescription: PatchMate keeps your Windows apps up to date across WinGet, Store, Scoop, and Chocolatey.
Description: |-
  PatchMate by Quantum Step checks, updates, installs, and removes Windows applications across
  WinGet, Microsoft Store, Scoop, and Chocolatey, and includes disk cleanup, CPU-Z style hardware info,
  and automatic Windows startup updates. Requires administrator on launch.
Moniker: patchmate
Tags:
  - quantum-step
  - patchmate
  - updater
  - package-manager
  - winget
  - chocolatey
  - scoop
  - system-info
ReleaseNotesUrl: https://github.com/$Repo/releases/tag/$tag
ManifestType: defaultLocale
ManifestVersion: 1.10.0
"@ | Set-Content -LiteralPath $localePath -Encoding utf8

Write-Host "Winget manifests ready under $ManifestRoot"
Write-Host "InstallerUrl: $url"
Write-Host "InstallerSha256: $hash"

[PSCustomObject]@{
  Version      = $ver
  Tag          = $tag
  PackageId    = $PackageId
  Url          = $url
  Sha256       = $hash
  ManifestRoot = $ManifestRoot
}
