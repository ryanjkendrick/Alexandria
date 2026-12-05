#!/usr/bin/env pwsh
# The seeded faults of the fuzzer (deliverable 4 of P0-17; docs/implementation/fuzzer.md). For each
# line of tools/fuzz/faults/faults.txt: the patch is applied to a scratch copy of the committed tree
# (HEAD), the fuzzer is built there and run over the stated seeds with only the stated comparisons,
# and the fault must be found. Nothing in src carries a hook: the fault exists only in the copy. A
# patch that no longer applies fails the run loudly, as does a fault not found. The fixed seeds are
# first run in the copy without any fault, and must find nothing, so that what a fault run finds is
# the fault's. Run from the repository root:
#
#   pwsh tools/fuzz/run-seeded-faults.ps1 [-Only <name>[,<name>...]] [-Out <dir>]
#
# It prints, per fault, whether it was found, the seed that found it and the time it took.
[CmdletBinding()]
param(
    [string] $Only = '',
    [string] $Out = (Join-Path ([IO.Path]::GetTempPath()) 'alexandria-faults')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$faults = Join-Path $PSScriptRoot 'faults'
$tree = Join-Path $Out 'tree'
if (Test-Path $tree) { Remove-Item -Recurse -Force $tree }
New-Item -ItemType Directory -Force $tree | Out-Null

# The committed tree, without the repository: the copy is built and patched, never committed.
$archive = Join-Path $Out 'tree.zip'
git -C $root archive --format=zip -o $archive HEAD
Expand-Archive -Path $archive -DestinationPath $tree
Remove-Item $archive

function Invoke-Fuzzer([string] $name, [string] $comparisons, [string] $seeds) {
    $dir = Join-Path $Out $name
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
    $env:ALEXANDRIA_FUZZ_MODE = 'fault'
    $env:ALEXANDRIA_FUZZ_SEEDS = $seeds
    $env:ALEXANDRIA_FUZZ_SECONDS = '1200'
    $env:ALEXANDRIA_FUZZ_COMPARISONS = $comparisons
    $env:ALEXANDRIA_FUZZ_OUT = $dir
    $env:ALEXANDRIA_FUZZ_WEIGHTS = ''
    $env:ALEXANDRIA_FUZZ_REDUCE = ''
    $clock = [Diagnostics.Stopwatch]::StartNew()
    dotnet test tests/Alexandria.Fuzzing --no-build --filter 'FullyQualifiedName~Alexandria.Fuzzing.EntryPoints.Long_run' | Out-Null
    $code = $LASTEXITCODE
    $seconds = [Math]::Round($clock.Elapsed.TotalSeconds)
    $report = Join-Path $dir 'fuzz-fault.txt'
    $text = if (Test-Path $report) { Get-Content $report -Raw } else { '' }
    $seed = if ($text -match 'FAILED at seed (\d+)') { $Matches[1] } else { '' }
    $finding = if ($text -match '(?m)^\[(\S+)\] step \d+: (.*)$') { "[$($Matches[1])] $($Matches[2])" } else { '' }
    $ran = if ($text -match '(?m)^(\d+) histories') { $Matches[1] } else { '?' }
    return [pscustomobject]@{ Code = $code; Seed = $seed; Seconds = $seconds; Finding = $finding; Histories = $ran; Text = $text }
}

Push-Location $tree
try {
    dotnet restore --locked-mode tests/Alexandria.Fuzzing | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The scratch copy did not restore.' }
    dotnet build tests/Alexandria.Fuzzing --no-restore | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The scratch copy did not build.' }

    $baseline = Invoke-Fuzzer 'baseline' 'All' 'fixed'
    if ($baseline.Code -ne 0) {
        Write-Host "::error::Without any fault the fixed seeds found something: $($baseline.Finding) (seed $($baseline.Seed))."
        exit 1
    }
    Write-Host "Baseline: the fixed seeds find nothing ($($baseline.Histories) histories, $($baseline.Seconds) s)."

    $failed = 0
    $results = @()
    foreach ($line in Get-Content (Join-Path $faults 'faults.txt')) {
        $text = $line.Trim()
        if ($text -eq '' -or $text.StartsWith('#')) { continue }
        $parts = $text.Split('|') | ForEach-Object { $_.Trim() }
        $name, $comparisons, $seeds, $what = $parts
        if ($Only -ne '' -and ($Only.Split(',') -notcontains $name)) { continue }
        $patch = Join-Path $faults "$name.patch"

        # Inside another repository's working tree (an -Out under a checkout) git apply skips every path
        # outside the current directory and still succeeds, so every fault would run unseeded: a skip fails.
        $check = git apply --check -v $patch 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0 -or $check -match 'Skipped patch') {
            Write-Host "::error::The fault $name does not apply to the tree (an -Out inside a repository skips it); update its patch or move -Out."
            $failed++
            continue
        }

        git apply $patch
        try {
            dotnet build tests/Alexandria.Fuzzing --no-restore | Out-Null
            if ($LASTEXITCODE -ne 0) {
                Write-Host "::error::The tree with the fault $name does not build."
                $failed++
                continue
            }

            $run = Invoke-Fuzzer $name $comparisons $seeds
            $found = $run.Code -ne 0 -and $run.Seed -ne ''
            if (-not $found) { $failed++ }
            $results += [pscustomobject]@{
                Fault = $name; Breaks = $what; Comparisons = $comparisons; Found = $found
                Seed = $run.Seed; Histories = $run.Histories; Seconds = $run.Seconds; Finding = $run.Finding
            }
        }
        finally {
            git apply -R $patch
        }
    }

    $results | Format-Table -AutoSize -Wrap Fault, Found, Seed, Histories, Seconds, Comparisons, Finding | Out-String -Width 220 | Write-Host
    if ($failed -gt 0) {
        Write-Host "::error::$failed seeded fault(s) not found or not applied."
        exit 1
    }
    Write-Host 'Every seeded fault was found within its budget.'
}
finally {
    Pop-Location
}
