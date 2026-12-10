$ErrorActionPreference = 'Stop'

$packageName = 'patchmate'
$uninstalled = $false

[array]$keys = Get-UninstallRegistryKey -SoftwareName 'PatchMate*'
if ($keys.Count -eq 1) {
  $keys | ForEach-Object {
    $file = $_.UninstallString -replace '^"|"$', ''
    $silentArgs = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
    Uninstall-ChocolateyPackage -PackageName $packageName `
                                -FileType 'EXE' `
                                -SilentArgs $silentArgs `
                                -ValidExitCodes @(0, 3010, 1641) `
                                -File $file
    $uninstalled = $true
  }
}

if (-not $uninstalled) {
  Write-Warning "PatchMate uninstaller registry entry was not found; skipping."
}
