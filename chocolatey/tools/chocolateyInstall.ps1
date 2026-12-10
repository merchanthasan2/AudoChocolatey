$ErrorActionPreference = 'Stop'

$packageArgs = @{
  packageName    = 'deskverve'
  fileType       = 'exe'
  url64bit       = 'https://github.com/merchanthasan2/AudoChocolatey/releases/download/v3.1.0/DeskVerve-Setup-3.1.0-x64.exe'
  checksum64     = '350709B75C946CB7F1A9769B852B1B21F0F8C8EB525E15424BC737DB273E6D44'
  checksumType64 = 'sha256'
  silentArgs     = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-'
  validExitCodes = @(0, 3010, 1641)
  softwareName   = 'DeskVerve*'
}

Install-ChocolateyPackage @packageArgs
