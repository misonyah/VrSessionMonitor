<#
.SYNOPSIS
    Builds VrSessionMonitor once with each optional module switched off, so a module whose "off"
    build no longer compiles is caught right away.

.DESCRIPTION
    Every optional module is an MSBuild property named Include<Module> that defaults to true in
    VrSessionMonitor.csproj. Nothing in a normal build exercises the "off" side of those switches,
    so a field or using left outside its #if guard compiles fine until someone actually builds
    without that module. This script finds every such property in the csproj (so a new module is
    covered without editing this file), builds the app with each one set to false, runs the test
    suite under the same switch (a module's tests are compiled out with it), and exits 1 if any build
    or test run fails.

    Builds and test runs go to temporary output folders, so they never touch bin\Debug or
    bin\Release (a running tray locks bin\Release).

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
$testProject = Join-Path $root 'tests\VrSessionMonitor.Tests'

# Module switches are declared as: <IncludeX Condition="'$(IncludeX)'==''">true</IncludeX>
$switches = Select-String -Path $csproj -Pattern "<(Include\w+) Condition=""'\`$\(\1\)'==''"">true<" |
    ForEach-Object { $_.Matches[0].Groups[1].Value } |
    Sort-Object -Unique

if (-not $switches) { throw "No Include* module switches found in $csproj." }

$failed = @()
foreach ($switch in $switches) {
    $out = Join-Path ([IO.Path]::GetTempPath()) "vrsm-module-matrix\$switch"
    # Start clean: -o never deletes, so files from an earlier run (e.g. content a module used to
    # ship) would otherwise sit in the output and mislead anyone inspecting it.
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    Write-Host "=== -p:$switch=false ===" -ForegroundColor Cyan
    $log = & dotnet build $csproj -c $Configuration "-p:$switch=false" -o $out -nologo 2>&1
    if ($LASTEXITCODE -ne 0) {
        $failed += $switch
        $log | Where-Object { $_ -match ' error ' } | Sort-Object -Unique | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
        continue
    }
    Write-Host '  build ok' -ForegroundColor Green

    # --artifacts-path keeps the module-off test build out of the normal bin/obj folders, so it
    # never leaves a module-less app in bin\Debug.
    $artifacts = Join-Path ([IO.Path]::GetTempPath()) "vrsm-module-matrix\$switch-tests"
    $testLog = & dotnet test $testProject -c $Configuration "-p:$switch=false" --artifacts-path $artifacts -nologo 2>&1
    if ($LASTEXITCODE -ne 0) {
        $failed += "$switch (tests)"
        $testLog | Where-Object { $_ -match ' error |\[FAIL\]|Failed!' } | Sort-Object -Unique | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    }
    else {
        $summary = $testLog | Where-Object { $_ -match 'Passed!' } | Select-Object -Last 1
        Write-Host "  tests ok: $summary" -ForegroundColor Green
    }
}

if ($failed) {
    Write-Host "Module-off builds failing: $($failed -join ', ')" -ForegroundColor Red
    exit 1
}
Write-Host "All $($switches.Count) module-off builds compile and pass their tests." -ForegroundColor Green
