#!/usr/bin/env pwsh
# The fuzzer's long run (docs/implementation/fuzzer.md): random histories drawn from seeds, each run
# against the product and the reference model with every comparison, until the time budget is spent
# or a history fails. It prints every seed it ran and, for a failure, the seed, the finding and the
# history; with -Reduce it also shrinks the history and writes it as a test to paste into the suite.
# Run from the repository root after a build:
#
#   pwsh tools/fuzz/run-long.ps1 [-Seconds 1800] [-Seeds 1000+100000] [-Out <dir>] [-Reduce] [-Weights 'Restore=20,Steps=80']
#
# Exit code 0: nothing found within the budget. 1: a finding (the output directory holds the report,
# failing-history.json and, with -Reduce, reduced-history.json and reduced-test.cs).
[CmdletBinding()]
param(
    [int] $Seconds = 1800,
    [string] $Seeds = '1000+1000000',
    [string] $Out = (Join-Path ([IO.Path]::GetTempPath()) 'alexandria-fuzz'),
    [string] $Comparisons = '',
    [string] $Weights = '',
    [switch] $Reduce,
    [switch] $Build
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($Build) {
    dotnet build tests/Alexandria.Fuzzing --no-restore
    if ($LASTEXITCODE -ne 0) { Write-Host '::error::The fuzzer did not build.'; exit 1 }
}

New-Item -ItemType Directory -Force $Out | Out-Null
$env:ALEXANDRIA_FUZZ_MODE = 'long'
$env:ALEXANDRIA_FUZZ_SEEDS = $Seeds
$env:ALEXANDRIA_FUZZ_SECONDS = "$Seconds"
$env:ALEXANDRIA_FUZZ_OUT = $Out
$env:ALEXANDRIA_FUZZ_COMPARISONS = $Comparisons
$env:ALEXANDRIA_FUZZ_WEIGHTS = $Weights
$env:ALEXANDRIA_FUZZ_REDUCE = if ($Reduce) { '1' } else { '' }

dotnet test tests/Alexandria.Fuzzing --no-build --filter 'FullyQualifiedName~Alexandria.Fuzzing.EntryPoints.Long_run' | Out-Null
$result = $LASTEXITCODE
$report = Join-Path $Out 'fuzz-long.txt'
if (Test-Path $report) { Get-Content $report | Select-Object -First 400 }
if ($result -ne 0) {
    Write-Host "::error::The long run found something; see $Out."
    exit 1
}
Write-Host 'The long run found nothing within its budget.'
