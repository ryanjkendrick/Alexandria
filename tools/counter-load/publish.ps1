<#
.SYNOPSIS
    Publishes the counter load tool as a single file for Linux x64 and Windows x64, to copy to another machine.

.DESCRIPTION
    Each file is self-contained: the machine it runs on needs no .NET installed. Output goes to
    <Output>/linux-x64/counter-load and <Output>/win-x64/counter-load.exe.

    Publishing needs the .NET SDK named by global.json, and a package source that has the runtime
    pack of each target (Microsoft.NETCore.App.Runtime.<rid>) and its apphost pack; the packages the
    tool itself uses are the product's own.

    A restore for a runtime identifier adds that runtime to the lock files of the projects it
    restores, which would change files under src/ in the repository. So the projects the tool
    needs are published from a temporary copy of them, and the repository is left as it was.

.PARAMETER Output
    Where the published files go. Defaults to tools/counter-load/publish, which git ignores.

.PARAMETER Runtimes
    The runtime identifiers to publish for. Defaults to linux-x64 and win-x64.

.PARAMETER FrameworkDependent
    Publishes a single file that needs the .NET 11 runtime on the machine, instead of a self-contained one.

.PARAMETER Configuration
    The build configuration. Defaults to Release.

.EXAMPLE
    ./tools/counter-load/publish.ps1
#>
[CmdletBinding()]
param(
    [string] $Output = (Join-Path $PSScriptRoot 'publish'),
    [string[]] $Runtimes = @('linux-x64', 'win-x64'),
    [switch] $FrameworkDependent,
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
$Output = [System.IO.Path]::GetFullPath($Output)

$work = Join-Path ([System.IO.Path]::GetTempPath()) ('counter-load-publish-' + [guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    foreach ($file in 'global.json', 'Directory.Build.props', 'Directory.Packages.props', '.editorconfig') {
        Copy-Item (Join-Path $repository $file) (Join-Path $work $file)
    }

    $projects = 'src/Alexandria.Core', 'src/Alexandria.Infrastructure', 'src/Alexandria.Replication', 'tools/counter-load/Alexandria.CounterLoad'
    foreach ($project in $projects) {
        $destination = Join-Path $work $project
        New-Item -ItemType Directory -Path (Split-Path $destination) -Force | Out-Null
        Copy-Item (Join-Path $repository $project) $destination -Recurse
        Get-ChildItem $destination -Recurse -Directory -Include bin, obj | Remove-Item -Recurse -Force
    }

    $copy = Join-Path $work 'tools/counter-load/Alexandria.CounterLoad/Alexandria.CounterLoad.csproj'
    foreach ($runtime in $Runtimes) {
        $target = Join-Path $Output $runtime
        Write-Host "Publishing for $runtime to $target"
        dotnet publish $copy `
            --configuration $Configuration `
            --runtime $runtime `
            --self-contained $selfContained `
            --output $target `
            -p:PublishSingleFile=true `
            -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:DebugType=None `
            -p:DebugSymbols=false
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed for $runtime (exit code $LASTEXITCODE)."
        }
    }

    Write-Host "Done. Copy the file for the other machine's platform from $Output."
}
finally {
    if (Test-Path $work) {
        Remove-Item $work -Recurse -Force
    }
}
