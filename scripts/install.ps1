<#
.SYNOPSIS
  Installs UPS Monitor on this PC (run as Administrator from the folder created by publish.ps1).
  - copies the application to "C:\Program Files\UPS Monitor"
  - registers and starts the Windows service "UpsMonitor" (automatic start, restart on failure)
  - starts the tray icon at logon for every user
  No driver is installed: UPS devices are accessed through the HID driver included in Windows.
#>
#Requires -RunAsAdministrator
param([string]$Target = "$env:ProgramFiles\UPS Monitor")
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'app'
if (-not (Test-Path (Join-Path $source 'UpsMonitor.Service.exe'))) { throw "Nu găsesc aplicația în $source. Rulează întâi scripts\publish.ps1." }

$svc = Get-Service -Name UpsMonitor -ErrorAction SilentlyContinue
if ($svc) { Stop-Service UpsMonitor -Force -ErrorAction SilentlyContinue }
Get-Process UpsMonitor -ErrorAction SilentlyContinue | Stop-Process -Force

New-Item -ItemType Directory -Force $Target | Out-Null
Copy-Item (Join-Path $source '*') $Target -Recurse -Force
New-Item -ItemType Directory -Force (Join-Path $env:ProgramData 'UpsMonitor') | Out-Null

$exe = Join-Path $Target 'UpsMonitor.Service.exe'
if (-not $svc) {
    New-Service -Name UpsMonitor -BinaryPathName "`"$exe`"" -DisplayName 'UPS Monitor' `
        -Description 'Monitorizează UPS-urile conectate prin USB și oprește PC-ul în siguranță la căderea curentului.' `
        -StartupType Automatic | Out-Null
}
sc.exe failure UpsMonitor reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
Start-Service UpsMonitor

# Tray icon at logon for all users
New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'UpsMonitor' `
    -Value "`"$(Join-Path $Target 'UpsMonitor.exe')`" --minimized" -PropertyType String -Force | Out-Null

Write-Host "Instalat în $Target. Serviciul UpsMonitor rulează. Date și setări: $env:ProgramData\UpsMonitor"
Write-Host "Setări: $env:ProgramData\UpsMonitor\settings.json (se creează la prima pornire a serviciului)."
