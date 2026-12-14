<#
.SYNOPSIS
Archives the corpus of the targets a coverage-guided campaign fuzzed (.github/workflows/fuzz-coverage-guided.yml).

.DESCRIPTION
Writes the corpus of each target to OutputDirectory/<project>/<architecture>/<target>.tar.gz. A corpus has thousands of
small files, which are slow to upload one by one. eng/restore-fuzz-corpus.ps1 extracts the archives.

With -ResultsDirectory, only the targets that have results are archived: the jobs of a project whose targets are split
across several jobs all restore the corpus of every target, and each one saves the corpus of the targets it fuzzed.
#>
param(
    # The corpus of a project (CorpusDirectory/<target>)
    [Parameter(Mandatory)]
    [string]$CorpusDirectory,

    [Parameter(Mandatory)]
    [string]$Project,

    [Parameter(Mandatory)]
    [string]$Architecture,

    # The results eng/run-fuzz.ps1 writes (ResultsDirectory/<target>)
    [string]$ResultsDirectory,

    [Parameter(Mandatory)]
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$targets = @(Get-ChildItem -LiteralPath $CorpusDirectory -Directory -ErrorAction Ignore)
if ($ResultsDirectory) {
    $targets = @($targets | Where-Object { Test-Path -LiteralPath (Join-Path $ResultsDirectory $_.Name) })
}

$output = Join-Path $OutputDirectory $Project $Architecture
New-Item -ItemType Directory -Path $output -Force | Out-Null
$output = (Resolve-Path -LiteralPath $output).Path
foreach ($target in $targets) {
    # The archive holds the inputs, without the directory of the target
    $file = [System.IO.File]::Create((Join-Path $output "$($target.Name).tar.gz"))
    try {
        $gzip = [System.IO.Compression.GZipStream]::new($file, [System.IO.Compression.CompressionLevel]::Optimal)
        try {
            [System.Formats.Tar.TarFile]::CreateFromDirectory($target.FullName, $gzip, $false)
        }
        finally {
            $gzip.Dispose()
        }
    }
    finally {
        $file.Dispose()
    }
}

Write-Host "Archived the $Architecture corpus of $($targets.Count) target(s) of $Project"
