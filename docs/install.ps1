# PatchMate one-line installer for Windows 10 & 11 (x64)
# Usage: irm https://merchanthasan2.github.io/AudoChocolatey/install.ps1 | iex
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$url = 'https://github.com/merchanthasan2/AudoChocolatey/releases/latest/download/PatchMate-Setup.exe'
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("PatchMate-Setup-" + [guid]::NewGuid().ToString('N') + ".exe")

try {
  Write-Host 'Downloading PatchMate Setup from GitHub Releases...' -ForegroundColor Cyan
  Invoke-WebRequest -Uri $url -OutFile $tmp -UseBasicParsing

  $bytes = [System.IO.File]::ReadAllBytes($tmp)
  if ($bytes.Length -lt 1024 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
    throw 'Downloaded file is not a valid Windows executable.'
  }

  Write-Host 'Installing PatchMate (requires administrator)...' -ForegroundColor Cyan
  $proc = Start-Process -FilePath $tmp -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru -Verb RunAs
  if ($proc.ExitCode -ne 0) {
    throw "Installer exited with code $($proc.ExitCode)."
  }

  Write-Host 'PatchMate is installed! Launch PatchMate from Start Menu or Desktop.' -ForegroundColor Green
}
finally {
  if (Test-Path -LiteralPath $tmp) {
    Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
  }
}
