<#
.SYNOPSIS
    Builds VrSessionMonitor once with each optional module switched off, so a module whose "off"
    build no longer compiles is caught right away.

.DESCRIPTION
    Every optional module is an MSBuild property named Include<Module> that defaults to true in
    VrSessionMonitor.csproj. Nothing in a normal build exercises the "off" side of those switches,
    so a field or using left outside its #if guard compiles fine until someone actually builds
    without that module. This script finds every such property in the csproj (so a new module is
    covered without editing this file), builds the app with each one set to false, and exits 1 if
    any build fails.

    Builds go to a temporary output folder, so they never touch bin\Debug or bin\Release (a
    running tray locks bin\Release).

.EXAMPLE
    pwsh scripts/build-module-matrix.ps1
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $root 'VrSessionMonitor.csproj'

# Module switches are declared as: <IncludeX Condition="'$(IncludeX)'==''">true</IncludeX>
$switches = Select-String -Path $csproj -Pattern "<(Include\w+) Condition=""'\`$\(\1\)'==''"">true<" |
    ForEach-Object { $_.Matches[0].Groups[1].Value } |
    Sort-Object -Unique

if (-not $switches) { throw "No Include* module switches found in $csproj." }

$failed = @()
foreach ($switch in $switches) {
    $out = Join-Path ([IO.Path]::GetTempPath()) "vrsm-module-matrix\$switch"
    Write-Host "=== -p:$switch=false ===" -ForegroundColor Cyan
    $log = & dotnet build $csproj -c $Configuration "-p:$switch=false" -o $out -nologo 2>&1
    if ($LASTEXITCODE -ne 0) {
        $failed += $switch
        $log | Where-Object { $_ -match ' error ' } | Sort-Object -Unique | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    }
    else {
        Write-Host '  ok' -ForegroundColor Green
    }
}

if ($failed) {
    Write-Host "Module-off builds failing: $($failed -join ', ')" -ForegroundColor Red
    exit 1
}
Write-Host "All $($switches.Count) module-off builds compile." -ForegroundColor Green
