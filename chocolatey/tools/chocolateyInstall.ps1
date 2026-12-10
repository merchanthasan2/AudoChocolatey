$ErrorActionPreference = 'Stop'

$packageArgs = @{
  packageName    = 'patchmate'
  fileType       = 'exe'
  url64bit       = 'https://github.com/merchanthasan2/AudoChocolatey/releases/download/v3.2.0/PatchMate-Setup-3.2.0-x64.exe'
  checksum64     = '75F8F7E03D0FFDC5EC9DC41038AA896CE21BA23EAEE05E1F1D50AE1F3EB91F90'
  checksumType64 = 'sha256'
  silentArgs     = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-'
  validExitCodes = @(0, 3010, 1641)
  softwareName   = 'PatchMate*'
}

Install-ChocolateyPackage @packageArgs
