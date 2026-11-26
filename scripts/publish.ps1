<#
.SYNOPSIS
  Builds UPS Monitor for Windows 11 x64 into .\dist (self-contained: .NET does not need to be installed on the target PC).
.EXAMPLE
  .\scripts\publish.ps1
#>
param(
    [string]$Runtime = 'win-x64',
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }

dotnet test (Join-Path $root 'tests\UpsMonitor.Core.Tests') -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed' }

$projects = @(
    @{ Path = 'src\UpsMonitor.Tray\UpsMonitor.Tray.csproj';       Out = 'app' },
    @{ Path = 'src\UpsMonitor.Service\UpsMonitor.Service.csproj'; Out = 'app' },
    @{ Path = 'src\UpsMonitor.Cli\UpsMonitor.Cli.csproj';         Out = 'app' }
)
foreach ($p in $projects) {
    dotnet publish (Join-Path $root $p.Path) -c $Configuration -r $Runtime --self-contained true `
        -p:PublishSingleFile=false -o (Join-Path $dist $p.Out) --nologo
    if ($LASTEXITCODE -ne 0) { throw "Publish failed: $($p.Path)" }
}
Copy-Item (Join-Path $PSScriptRoot 'install.ps1'), (Join-Path $PSScriptRoot 'uninstall.ps1') $dist
Copy-Item (Join-Path $root 'docs') (Join-Path $dist 'docs') -Recurse -Exclude 'evidence'
Write-Host "Gata: $dist"
