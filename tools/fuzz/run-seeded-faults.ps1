#!/usr/bin/env pwsh
# The seeded faults of the fuzzer (deliverable 4 of P0-17; docs/implementation/fuzzer.md). For each
# line of tools/fuzz/faults/faults.txt: the patch is applied to a scratch copy of the committed tree
# (HEAD), the fuzzer is built there and run over the stated seeds with only the stated comparisons,
# and the fault must be found. Nothing in src carries a hook: the fault exists only in the copy. A
# patch that no longer applies fails the run loudly, as does a fault not found. The fixed seeds are
# first run in the copy without any fault, and must find nothing, so that what a fault run finds is
# the fault's. Run from the repository root:
#
#   pwsh tools/fuzz/run-seeded-faults.ps1 [-Only <name>[,<name>...]] [-Out <dir>] [-Limit <seconds>] [-Budget <seconds>]
#
# It prints, per fault, whether it was found, by what, the seed that found it and the time it took. A
# fault counts as caught only when the first finding is the one its line names: the comparison and the
# start of the signature (R3 of the review). Every run of the fuzzer is killed after -Limit seconds,
# 2,100 by default: the 1,800 of the budget and 300 for the start and the history under way when the budget is spent.
# The fuzzer starts no history once -Budget seconds have passed, and says so. A baseline cut short that way has shown nothing
# of the histories it did not reach, so it fails the script; a fault's run cut short is not found, and is named as not finished.
[CmdletBinding()]
param(
    [string] $Only = '',
    [string] $Out = (Join-Path ([IO.Path]::GetTempPath()) 'alexandria-faults'),
    [int] $Limit = 2100,
    [int] $Budget = 1800
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# A run must not replay a saved history, trace or excuse anything: each would change what a fault run finds.
foreach ($name in 'ALEXANDRIA_FUZZ_EXCUSES', 'ALEXANDRIA_FUZZ_HISTORY', 'ALEXANDRIA_FUZZ_TRACE') {
    if ([Environment]::GetEnvironmentVariable($name)) {
        Write-Host "$name was set; it is cleared for this run."
        [Environment]::SetEnvironmentVariable($name, $null)
    }
}

if ($Limit -lt $Budget + 300) {
    Write-Host "::warning::-Limit $Limit leaves less than 300 s over -Budget ${Budget}: a run still inside its budget may be killed by the limit, and is then said to be. Pass -Limit $($Budget + 300) or more."
}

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
    $env:ALEXANDRIA_FUZZ_SECONDS = "$Budget"
    $env:ALEXANDRIA_FUZZ_COMPARISONS = $comparisons
    $env:ALEXANDRIA_FUZZ_OUT = $dir
    $env:ALEXANDRIA_FUZZ_WEIGHTS = ''
    $env:ALEXANDRIA_FUZZ_REDUCE = ''
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process dotnet -ArgumentList 'test', 'tests/Alexandria.Fuzzing', '--no-build', '--filter', 'FullyQualifiedName~Alexandria.Fuzzing.EntryPoints.Long_run' `
        -WorkingDirectory (Get-Location).Path -NoNewWindow -PassThru -RedirectStandardOutput (Join-Path $Out "$name.out.txt")
    $code = $null
    if (-not $process.WaitForExit($Limit * 1000)) {
        # Stopped at the limit: the whole tree, the test host with it.
        if ($IsWindows) { taskkill /T /F /PID $process.Id | Out-Null } else { pkill -KILL -P $process.Id; $process.Kill() }
        $code = -1
        Write-Host "::error::The run $name was killed by -Limit, after $Limit s."
    }
    else {
        $code = $process.ExitCode
    }
    $seconds = [Math]::Round($clock.Elapsed.TotalSeconds)
    $report = Join-Path $dir 'fuzz-fault.txt'
    $text = if (Test-Path $report) { Get-Content $report -Raw } else { '' }
    $seed = if ($text -match 'FAILED at seed (\d+)') { $Matches[1] } else { '' }
    $finding = if ($text -match '(?m)^\[(\S+)\] step \d+: (.*)$') { "[$($Matches[1])] $($Matches[2])" } else { '' }
    $ran = if ($text -match '(?m)^(\d+) histories') { $Matches[1] } else { '?' }
    # Why the run did not reach the end of what it was given, or empty: a finding ends a run too, and is not a run cut short.
    $cut = if ($code -eq -1) { "killed by -Limit after $Limit s, before the fuzzer reported that its -Budget of $Budget s was spent" }
        elseif ($text -match '(?m)^\[stopped at its budget\] (.*?)\r?$') { "stopped by its -Budget $($Matches[1])" }
        elseif ($ran -eq '?') { 'it wrote no report' }
        else { '' }
    return [pscustomobject]@{ Code = $code; Seed = $seed; Seconds = $seconds; Finding = $finding; Histories = $ran; Cut = $cut; Text = $text }
}

Push-Location $tree
try {
    dotnet restore --locked-mode tests/Alexandria.Fuzzing | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The scratch copy did not restore.' }
    dotnet build tests/Alexandria.Fuzzing --no-restore | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The scratch copy did not build.' }

    $baseline = Invoke-Fuzzer 'baseline' 'All' 'fixed'
    if ($baseline.Seed -eq '' -and $baseline.Cut -ne '') {
        Write-Host "::error::The baseline did not finish: $($baseline.Cut). What it did not reach is not known to be clean, so no fault was run; a slower machine needs a larger -Budget and -Limit."
        exit 1
    }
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
        $name, $comparisons, $seeds, $expected, $what = $parts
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
        if ($LASTEXITCODE -ne 0) { throw "The fault $name did not apply." }
        try {
            dotnet build tests/Alexandria.Fuzzing --no-restore | Out-Null
            if ($LASTEXITCODE -ne 0) {
                Write-Host "::error::The tree with the fault $name does not build."
                $failed++
                continue
            }

            $run = Invoke-Fuzzer $name $comparisons $seeds
            $found = $run.Code -gt 0 -and $run.Seed -ne ''
            $named = $found -and $run.Finding.StartsWith($expected, [StringComparison]::Ordinal)
            if (-not $named) { $failed++ }
            if (-not $found -and $run.Cut -ne '') {
                Write-Host "::error::The run with the fault $name did not finish, so whether the fault is found is not known: $($run.Cut)."
            }
            $results += [pscustomobject]@{
                Fault = $name; Breaks = $what; Comparisons = $comparisons; Found = $found; ByWhatItNames = $named
                Seed = $run.Seed; Histories = $run.Histories; Seconds = $run.Seconds; Finding = $run.Finding
            }
        }
        finally {
            git apply -R $patch
            if ($LASTEXITCODE -ne 0) { throw "The fault $name could not be taken out of the tree; the copy is no longer the committed tree." }
        }
    }

    $results | Format-Table -AutoSize -Wrap Fault, Found, ByWhatItNames, Seed, Histories, Seconds, Comparisons, Finding | Out-String -Width 220 | Write-Host
    if ($failed -gt 0) {
        Write-Host "::error::$failed seeded fault(s) not found, found by another comparison than the one named, or not applied."
        exit 1
    }
    Write-Host 'Every seeded fault was found within its budget.'
}
finally {
    Pop-Location
}
