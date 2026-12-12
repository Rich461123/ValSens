<#
  Downloads a portable .NET 10 SDK into .tools\dotnet (no admin rights, no system PATH or registry changes).
  Uses Microsoft's official dotnet-install script. Remove everything later by deleting the .tools\ folder.
  Usage:  .\setup.ps1
#>
$ErrorActionPreference = 'Stop'
$T = Join-Path $PSScriptRoot '.tools'
New-Item -ItemType Directory -Force $T | Out-Null
$script = Join-Path $T 'dotnet-install.ps1'
Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script -UseBasicParsing
& $script -Channel 10.0 -InstallDir (Join-Path $T 'dotnet') -NoPath
Write-Host 'Done. Build with: .\dev.ps1 dotnet build ValSens.sln'
