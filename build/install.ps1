<#
  Winfin installer.
  - Trusts Winfin's self-signed package certificate (one time, needs admin)
  - Installs Winfin through its .appinstaller feed so Windows keeps it updated automatically

  Run from PowerShell:
    irm https://winfin.mcquenji.dev/install.ps1 | iex
#>
$ErrorActionPreference = 'Stop'
$site = 'https://winfin.mcquenji.dev'
$cer = Join-Path $env:TEMP 'Winfin.cer'

Write-Host 'Downloading Winfin certificate...'
Invoke-WebRequest "$site/Winfin.cer" -OutFile $cer -UseBasicParsing

$thumb = (New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $cer).Thumbprint
$trusted = Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Thumbprint -eq $thumb
if (-not $trusted) {
  Write-Host 'Trusting the Winfin certificate (you will see an admin prompt)...'
  $cmd = "Import-Certificate -FilePath '$cer' -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null"
  Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-Command', $cmd
}

Write-Host 'Installing Winfin...'
Add-AppxPackage -AppInstallerFile "$site/Winfin.appinstaller"
Write-Host 'Done. Start Winfin from the Start menu. Updates install automatically.'
