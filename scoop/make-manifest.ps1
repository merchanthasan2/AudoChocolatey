#Requires -Version 5.1
<#
.SYNOPSIS
  Generates scoop/patchmate.json manifest from the built PatchMate-Windows.zip archive.
#>
param(
  [Parameter(Mandatory = $true)] [string]$Version,
  [Parameter(Mandatory = $true)] [string]$ZipPath,
  [string]$OutFile = '',
  [string]$Repo = 'merchanthasan2/AudoChocolatey'
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
if (-not [System.IO.Path]::IsPathRooted($ZipPath)) { $ZipPath = Join-Path $RepoRoot $ZipPath }
if (-not (Test-Path -LiteralPath $ZipPath)) { throw "Zip archive not found: $ZipPath" }
if ([string]::IsNullOrWhiteSpace($OutFile)) { $OutFile = Join-Path $PSScriptRoot 'patchmate.json' }

$ver = $Version.TrimStart('v')
$shaAlg = [System.Security.Cryptography.SHA256]::Create()
$fs = [System.IO.File]::OpenRead($ZipPath)
try { $sha = [System.BitConverter]::ToString($shaAlg.ComputeHash($fs)).Replace('-', '').ToLowerInvariant() }
finally { $fs.Dispose(); $shaAlg.Dispose() }

  $shortcutsList = New-Object 'System.Collections.Generic.List[object]'
  $shortcutsList.Add(@('PatchMate.exe', 'PatchMate'))
  $manifest = [ordered]@{
  version      = $ver
  description  = 'PatchMate by Quantum Step: keeps Windows apps current across WinGet, Microsoft Store, Scoop, and Chocolatey, plus uninstaller, cleanup, and CPU-Z style hardware telemetry.'
  homepage     = 'https://merchanthasan2.github.io/AudoChocolatey/'
  license      = 'MIT'
  architecture = [ordered]@{
    '64bit' = [ordered]@{
      url  = "https://github.com/$Repo/releases/download/v$ver/PatchMate-Windows.zip"
      hash = $sha
    }
  }
  bin       = 'PatchMate.exe'
  shortcuts = $shortcutsList
  checkver  = [ordered]@{
    github = "https://github.com/$Repo"
  }
  autoupdate = [ordered]@{
    architecture = [ordered]@{
      '64bit' = [ordered]@{
        url = "https://github.com/$Repo/releases/download/v`$version/PatchMate-Windows.zip"
      }
    }
  }
}

$json = $manifest | ConvertTo-Json -Depth 6
Set-Content -LiteralPath $OutFile -Value $json -Encoding utf8
Write-Host "Scoop manifest written to $OutFile (hash $sha)"
