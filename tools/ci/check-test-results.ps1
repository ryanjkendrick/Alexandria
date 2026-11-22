#!/usr/bin/env pwsh
# Reads the result files that `dotnet test --logger trx` wrote and fails when a test did not run
# for any reason but the pending list.
#
# Why: a test that names a rule or a case counts as covering it. The meta-test rejects every skip
# it can see in the code, but the test framework can also skip at run time, in ways no reading of
# the code finds. The results are the one place every skip shows, whatever caused it.
#
# A test may be not executed only if its reason starts with "Pending: " (the reason the pending
# list gives), or its full name starts with a prefix listed in allowed-skips.txt beside this
# script (prefix | reason). Run from the repository root:  pwsh tools/ci/check-test-results.ps1
[CmdletBinding()]
param(
    [string] $Root = (Get-Location).Path
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$allowed = @()
$allowedFile = Join-Path $PSScriptRoot 'allowed-skips.txt'
if (Test-Path $allowedFile) {
    foreach ($line in Get-Content $allowedFile) {
        $text = $line.Trim()
        if ($text -eq '' -or $text.StartsWith('#')) { continue }
        $parts = $text.Split('|', 2)
        if ($parts.Count -ne 2 -or $parts[0].Trim() -eq '' -or $parts[1].Trim() -eq '') {
            Write-Host "::error::allowed-skips.txt: every line is 'test name prefix | reason'. Got: $text"
            exit 1
        }
        $allowed += $parts[0].Trim()
    }
}

$files = @(Get-ChildItem -Path $Root -Recurse -Filter '*.trx' -File |
    Where-Object { $_.Directory.Name -eq 'TestResults' })
if ($files.Count -eq 0) {
    Write-Host '::error::No test result files were found. The test step must run with --logger trx.'
    exit 1
}

$ran = 0
$pending = 0
$excused = 0
$offences = @()

foreach ($file in $files) {
    [xml] $doc = Get-Content -LiteralPath $file.FullName -Raw
    $results = $doc.SelectNodes("//*[local-name()='UnitTestResult']")
    foreach ($result in $results) {
        $name = $result.GetAttribute('testName')
        $outcome = $result.GetAttribute('outcome')
        if ($outcome -eq 'Passed' -or $outcome -eq 'Failed') { $ran++; continue }

        $messageNode = $result.SelectSingleNode(".//*[local-name()='ErrorInfo']/*[local-name()='Message']")
        $message = if ($null -ne $messageNode) { $messageNode.InnerText.Trim() } else { '' }

        if ($message.StartsWith('Pending: ', [System.StringComparison]::Ordinal)) { $pending++; continue }
        if (@($allowed | Where-Object { $name.StartsWith($_, [System.StringComparison]::Ordinal) }).Count -gt 0) {
            $excused++
            continue
        }
        $reason = if ($message -eq '') { '(no reason given)' } else { $message }
        $offences += "$name [$outcome]: $reason"
    }
}

Write-Host "$($files.Count) result file(s): $ran test(s) ran, $pending pending, $excused excused by allowed-skips.txt."
if ($offences.Count -gt 0) {
    Write-Host "::error::$($offences.Count) test(s) did not run for a reason other than the pending list. A skipped test must not count as coverage; remove the skip, or list the case in tests/pending-cases.txt."
    $offences | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host 'Nothing was skipped outside the pending list.'
