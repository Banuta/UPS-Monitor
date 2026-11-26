<#
.SYNOPSIS
  Removes UPS Monitor (service, tray autostart, program files). Data in %ProgramData%\UpsMonitor is kept unless -RemoveData.
#>
#Requires -RunAsAdministrator
param([string]$Target = "$env:ProgramFiles\UPS Monitor", [switch]$RemoveData)
$ErrorActionPreference = 'Continue'
if (Get-Service -Name UpsMonitor -ErrorAction SilentlyContinue) {
    Stop-Service UpsMonitor -Force
    sc.exe delete UpsMonitor | Out-Null
}
Get-Process UpsMonitor -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'UpsMonitor' -ErrorAction SilentlyContinue
if (Test-Path $Target) { Remove-Item -Recurse -Force $Target }
if ($RemoveData) { Remove-Item -Recurse -Force (Join-Path $env:ProgramData 'UpsMonitor') -ErrorAction SilentlyContinue }
Write-Host 'UPS Monitor a fost dezinstalat.'
