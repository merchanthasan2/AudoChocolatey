#Requires -Version 5.1
<#
.SYNOPSIS
  Packs the self-contained DeskVerve WinUI folder into an x64 .msix and .msixbundle
  ready for Microsoft Store / Partner Center upload or sideloading.
#>
param(
  [Parameter(Mandatory = $true)] [string]$Version,
  [string]$PublishDir = 'dist\QuantumUpdater-WinUI',
  [string]$OutDir = 'dist\release',
  [string]$IdentityName = 'QuantumStep.DeskVerve',
  [string]$Publisher = 'CN=56509922-8909-48B3-8A7E-09F363321E6A',
  [string]$PublisherDisplayName = 'Quantum Step',
  [string]$MakeAppx = ''
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
if (-not [System.IO.Path]::IsPathRooted($PublishDir)) { $PublishDir = Join-Path $root $PublishDir }
if (-not [System.IO.Path]::IsPathRooted($OutDir)) { $OutDir = Join-Path $root $OutDir }
$exe = Join-Path $PublishDir 'DeskVerve.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Published DeskVerve.exe not found: $exe" }

if (-not $MakeAppx) {
  $searchRoots = @(
    "${env:ProgramFiles(x86)}\Windows Kits\10\bin",
    (Join-Path $env:USERPROFILE '.nuget\packages\microsoft.windows.sdk.buildtools')
  )
  foreach ($sr in $searchRoots) {
    if (Test-Path $sr) {
      $found = Get-ChildItem $sr -Filter 'makeappx.exe' -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } |
        Sort-Object FullName -Descending |
        Select-Object -First 1
      if ($found) {
        $MakeAppx = $found.FullName
        break
      }
    }
  }
}

if (-not $MakeAppx -or -not (Test-Path -LiteralPath $MakeAppx)) {
  throw "makeappx.exe not found. Pass -MakeAppx or restore Microsoft.Windows.SDK.BuildTools."
}
Write-Host "Using makeappx: $MakeAppx"

$iconSrc = Join-Path $root 'brand\png\desk-verve-emblem-256.png'
if (-not (Test-Path -LiteralPath $iconSrc)) { throw "Icon not found: $iconSrc" }

$ver = $Version.TrimStart('v')
$v4 = "$ver.0"
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("deskverve-msix-" + [guid]::NewGuid().ToString('N'))
$pkgPool = Join-Path $work 'pool'
$stage = Join-Path $work 'stage-x64'
$tiles = Join-Path $stage 'Assets\StoreTiles'
New-Item -ItemType Directory -Force $pkgPool, $stage, $tiles, $OutDir | Out-Null

Add-Type -AssemblyName System.Drawing
$srcImg = [System.Drawing.Image]::FromFile($iconSrc)
function Save-StoreTile([int]$w, [int]$h, [string]$outPath) {
  $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.Clear([System.Drawing.Color]::Transparent)
  $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
  $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
  $sz = [Math]::Min($w, $h)
  $g.DrawImage($srcImg, [int](($w - $sz) / 2), [int](($h - $sz) / 2), $sz, $sz)
  $g.Dispose()
  $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
}

try {
  Copy-Item -Path (Join-Path $PublishDir '*') -Destination $stage -Recurse -Force
  Save-StoreTile 50 50 (Join-Path $tiles 'StoreLogo.png')
  Save-StoreTile 44 44 (Join-Path $tiles 'Square44x44Logo.png')
  Save-StoreTile 150 150 (Join-Path $tiles 'Square150x150Logo.png')
  Save-StoreTile 310 150 (Join-Path $tiles 'Wide310x150Logo.png')

  @"
<?xml version="1.0" encoding="utf-8"?>
<Package
  xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
  xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
  xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
  IgnorableNamespaces="uap rescap">
  <Identity
    Name="$IdentityName"
    Publisher="$Publisher"
    Version="$v4"
    ProcessorArchitecture="x64" />
  <Properties>
    <DisplayName>DeskVerve</DisplayName>
    <PublisherDisplayName>$PublisherDisplayName</PublisherDisplayName>
    <Logo>Assets\StoreTiles\StoreLogo.png</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.17763.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>
  <Resources>
    <Resource Language="en-us" />
  </Resources>
  <Applications>
    <Application Id="DeskVerve"
      Executable="DeskVerve.exe"
      EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements
        DisplayName="DeskVerve"
        Description="DeskVerve keeps your Windows apps current across WinGet, Microsoft Store, Scoop, and Chocolatey, plus safe app uninstaller, disk cleanup, and CPU-Z style hardware telemetry."
        BackgroundColor="transparent"
        Square150x150Logo="Assets\StoreTiles\Square150x150Logo.png"
        Square44x44Logo="Assets\StoreTiles\Square44x44Logo.png">
        <uap:DefaultTile Wide310x150Logo="Assets\StoreTiles\Wide310x150Logo.png" />
      </uap:VisualElements>
    </Application>
  </Applications>
  <Capabilities>
    <rescap:Capability Name="runFullTrust" />
    <rescap:Capability Name="allowElevation" />
  </Capabilities>
</Package>
"@ | Set-Content -LiteralPath (Join-Path $stage 'AppxManifest.xml') -Encoding utf8

  $msixPath = Join-Path $pkgPool "DeskVerve_${v4}_x64.msix"
  & $MakeAppx pack /d "$stage" /p "$msixPath" /o
  if ($LASTEXITCODE -ne 0) { throw "makeappx pack failed with exit code $LASTEXITCODE" }

  $bundlePath = Join-Path $OutDir "DeskVerve-$ver.msixbundle"
  & $MakeAppx bundle /d "$pkgPool" /p "$bundlePath" /o
  if ($LASTEXITCODE -ne 0) { throw "makeappx bundle failed with exit code $LASTEXITCODE" }

  $shaAlg = [System.Security.Cryptography.SHA256]::Create()
  $fs = [System.IO.File]::OpenRead($bundlePath)
  try { $bundleHash = [System.BitConverter]::ToString($shaAlg.ComputeHash($fs)).Replace('-', '').ToUpperInvariant() }
  finally { $fs.Dispose(); $shaAlg.Dispose() }
  Set-Content -LiteralPath "$bundlePath.sha256" -Value $bundleHash -Encoding ascii
  Write-Host "MSIX bundle written to $bundlePath (SHA256 $bundleHash)"
}
finally {
  $srcImg.Dispose()
  Remove-Item -Path $work -Recurse -Force -ErrorAction SilentlyContinue
}
