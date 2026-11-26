<#
.SYNOPSIS
  Construiește programul de instalare UPS Monitor: teste → publicare autonomă (dist\app) → setup.exe (dist\).
.DESCRIPTION
  Necesită Inno Setup 6 (ISCC.exe). Rezultatul: dist\UpsMonitor-Instalare-<versiune>.exe
.EXAMPLE
  .\scripts\build-installer.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

# versiunea din Directory.Build.props
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { $version = '1.0.0' }

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Nu găsesc Inno Setup 6 (ISCC.exe). Instalează-l: winget install JRSoftware.InnoSetup' }

# 1) teste + publicare (scripts\publish.ps1)
& (Join-Path $PSScriptRoot 'publish.ps1')

# 2) fișierul de limbă trebuie citit ca UTF-8 de Inno Setup: îl salvăm cu BOM
$isl = Join-Path $root 'installer\Romanian.isl'
$text = [IO.File]::ReadAllText($isl, [Text.Encoding]::UTF8)
[IO.File]::WriteAllText($isl, $text, (New-Object Text.UTF8Encoding $true))

# 3) programul de instalare
& $iscc "/DAppVersion=$version" (Join-Path $root 'installer\UpsMonitor.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup a raportat o eroare' }
Write-Host "Gata: $(Join-Path $root "dist\UpsMonitor-Instalare-$version.exe")"
