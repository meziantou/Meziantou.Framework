<#
.SYNOPSIS
Fuzzes the fuzz projects (fuzz/*.Fuzz) for a fixed time on this machine, and opens an issue for each failure, as the
weekly campaigns of .github/workflows/fuzz-coverage-guided.yml do.

.DESCRIPTION
Runs eng/run-fuzz.ps1 on batches of targets until the time is up. It picks the targets fuzzed the longest ago first (the
ones never fuzzed by a local campaign before the others), and fuzzes the targets of a project together, so that each
project builds once per batch. The time each target was last fuzzed is kept in WorkDirectory/state.json, so the next
campaign continues with the targets this one did not reach.

The projects and the component label of their issues are those of fuzz/fuzz-projects.json, as in the workflow. Before fuzzing a
target, the corpus the weekly campaigns reached (the fuzz-corpus artifact, see eng/restore-fuzz-corpus.ps1) is added to
its local corpus, WorkDirectory/corpus/<project>/<target>, which persists between campaigns.

Every failed target gets an issue, through eng/report-fuzz-failures.ps1, labeled fuzzing and component:<component>: an
open issue with the same title gets a comment instead. A target is reported once per campaign. A batch that cannot run
(a build error, an error of dotnet fuzz) opens no issue: it is listed in the summary, WorkDirectory/campaigns/<id>/summary.md.

The default WorkDirectory is artifacts/fuzz-campaign of the main checkout of the repository, shared by its worktrees.
Two campaigns cannot use the same WorkDirectory at once: a campaign keeps WorkDirectory/campaign.lock open, and writes
its process id in it (the file is empty when no campaign runs).
#>
param(
    # The time budget of the campaign: a TimeSpan (07:00:00), or a number of hours, minutes or seconds (7h, 90m, 1h30m)
    [string]$Duration = '7h',

    # The projects to fuzz, by project name (Meziantou.Framework.Yaml.Fuzz) or component (yaml). Default: every project
    [string[]]$Projects,

    # The time budget of each target
    [int]$TargetSeconds = 300,

    # A target is not fuzzed for less than this: the campaign stops when less time remains
    [int]$MinTargetSeconds = 60,

    # Number of processes that fuzz a target in parallel (0: one per core). Each one can use 2 GB of memory
    [int]$Jobs = 0,

    [string]$WorkDirectory,

    [string]$Repository = 'meziantou/Meziantou.Framework',

    # Does not add the corpus of the weekly campaigns (which needs an authenticated GitHub CLI)
    [switch]$NoRestoreCorpus,

    # Writes the issues to WorkDirectory/campaigns/<id>/issues instead of opening them
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# The time a batch needs besides fuzzing (build, minimization of the corpus), so that the campaign ends near its deadline
$BatchOverheadSeconds = 90
$TargetOverheadSeconds = 20

function ConvertTo-TimeSpan([string]$Value) {
    if ($Value -match '^\s*(?:(?<h>\d+(?:\.\d+)?)h)?\s*(?:(?<m>\d+)m)?\s*(?:(?<s>\d+)s)?\s*$' -and $Value.Trim()) {
        $hours = if ($Matches['h']) { [double]::Parse($Matches['h'], [cultureinfo]::InvariantCulture) } else { 0 }
        $minutes = if ($Matches['m']) { [int]$Matches['m'] } else { 0 }
        $seconds = if ($Matches['s']) { [int]$Matches['s'] } else { 0 }
        return [timespan]::FromHours($hours) + [timespan]::FromMinutes($minutes) + [timespan]::FromSeconds($seconds)
    }

    return [timespan]::Parse($Value, [cultureinfo]::InvariantCulture)
}

function Write-Summary([string]$Line) {
    Write-Host $Line
    Add-Content -LiteralPath $summaryFile -Value $Line
}

function Save-State {
    $temporary = "$stateFile.tmp"
    $state | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $temporary
    Move-Item -LiteralPath $temporary -Destination $stateFile -Force
}

# Adds the inputs of the archive of the weekly campaigns to the corpus of the target
function Add-CICorpus([string]$Project, [string]$Target, [string]$Destination) {
    if (-not $ciCorpus) {
        return
    }

    $architectures = @(Get-ChildItem (Join-Path $ciCorpus $Project) -Directory -ErrorAction Ignore | Sort-Object { $_.Name -cne $architecture }, Name)
    foreach ($directory in $architectures) {
        $archive = Join-Path $directory.FullName "$Target.tar.gz"
        if (-not (Test-Path -LiteralPath $archive)) {
            continue
        }

        New-Item -ItemType Directory -Path $Destination -Force | Out-Null
        $file = [System.IO.File]::OpenRead($archive)
        try {
            $gzip = [System.IO.Compression.GZipStream]::new($file, [System.IO.Compression.CompressionMode]::Decompress)
            # The inputs are named after their content: the same name is the same input
            [System.Formats.Tar.TarFile]::ExtractToDirectory($gzip, $Destination, $true)
        }
        finally {
            $file.Dispose()
        }

        return
    }
}

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$campaignDuration = ConvertTo-TimeSpan $Duration
if ($campaignDuration -le [timespan]::Zero) {
    throw "-Duration must be positive, not '$Duration'"
}

$started = Get-Date

if (-not $WorkDirectory) {
    # The main checkout, whose artifacts outlive the worktrees
    $commonDirectory = git -C $root rev-parse --path-format=absolute --git-common-dir
    if ($LASTEXITCODE -ne 0) {
        throw "git rev-parse failed with exit code $LASTEXITCODE"
    }

    $WorkDirectory = Join-Path (Split-Path -Parent $commonDirectory) 'artifacts/fuzz-campaign'
}

New-Item -ItemType Directory -Path $WorkDirectory -Force | Out-Null
$WorkDirectory = (Resolve-Path $WorkDirectory).Path

# Held open for writing until the campaign ends: another campaign cannot open it, and it can still read the process id
# in it. The file of a campaign that crashed is not open anymore, so it does not block the next one
$lockFile = Join-Path $WorkDirectory 'campaign.lock'
try {
    $lock = [System.IO.File]::Open($lockFile, [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::Write, [System.IO.FileShare]::Read)
}
catch [System.IO.IOException] {
    $owner = Get-Content -LiteralPath $lockFile -Raw -ErrorAction Ignore
    throw "Another campaign (process $owner) uses $WorkDirectory"
}

try {
    $lock.SetLength(0)
    $lockContent = [System.Text.Encoding]::UTF8.GetBytes("$PID")
    $lock.Write($lockContent, 0, $lockContent.Length)
    $lock.Flush()

    $campaignId = $started.ToString('yyyyMMdd-HHmmss', [cultureinfo]::InvariantCulture)
    $campaignDirectory = Join-Path $WorkDirectory 'campaigns' $campaignId
    New-Item -ItemType Directory -Path $campaignDirectory -Force | Out-Null
    $summaryFile = Join-Path $campaignDirectory 'summary.md'
    $architecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()

    $commit = git -C $root rev-parse HEAD
    if ($LASTEXITCODE -ne 0) {
        throw "git rev-parse failed with exit code $LASTEXITCODE"
    }

    Write-Summary "# Fuzzing campaign $campaignId"
    Write-Summary ''
    Write-Summary "- Commit: $commit"
    Write-Summary "- Directory: $campaignDirectory"
    $remoteBranches = @(git -C $root branch --remotes --contains $commit)
    if ($remoteBranches.Count -eq 0) {
        Write-Summary "- Warning: the commit is not pushed, the issues refer to a commit that GitHub does not have"
    }

    # The projects of the weekly campaigns, and the component label of their issues
    $allProjects = @(Get-Content -LiteralPath (Join-Path $root 'fuzz/fuzz-projects.json') -Raw | ConvertFrom-Json)
    $Projects = @($Projects | ForEach-Object { $_ -split ',' } | ForEach-Object Trim | Where-Object { $_ })
    $selectedProjects = @($allProjects | Where-Object { $Projects.Count -eq 0 -or $_.project -cin $Projects -or $_.component -cin $Projects })
    foreach ($name in $Projects | Where-Object { $_ -cnotin $allProjects.project -and $_ -cnotin $allProjects.component }) {
        throw "No fuzz project '$name' in fuzz/fuzz-projects.json"
    }

    # The targets, from their attribute: [FuzzTarget("name", ...)]
    $targets = [System.Collections.Generic.List[object]]::new()
    foreach ($project in $selectedProjects) {
        $directory = Join-Path $root 'fuzz' $project.project
        $files = Get-ChildItem $directory -Recurse -File -Filter '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
        $names = @($files | Select-String -Pattern '\[FuzzTarget\("([^"]+)"' -AllMatches | ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
        foreach ($name in $names) {
            $targets.Add([pscustomobject]@{ Project = $project.project; Component = $project.component; Target = $name; Key = "$($project.project)/$name" })
        }
    }

    if ($targets.Count -eq 0) {
        throw 'No target to fuzz'
    }

    Write-Summary "- Targets: $($targets.Count) in $($selectedProjects.Count) project(s)"

    # When each target was last fuzzed by a local campaign
    $stateFile = Join-Path $WorkDirectory 'state.json'
    $state = @{}
    if (Test-Path -LiteralPath $stateFile) {
        foreach ($property in (Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json).PSObject.Properties) {
            $state[$property.Name] = $property.Value
        }
    }

    $ciCorpus = $null
    if (-not $NoRestoreCorpus) {
        $ciCorpus = Join-Path $WorkDirectory 'ci-corpus'
        if (Test-Path -LiteralPath $ciCorpus) {
            Remove-Item -LiteralPath $ciCorpus -Recurse -Force
        }

        try {
            & (Join-Path $PSScriptRoot 'restore-fuzz-corpus.ps1') -Path $ciCorpus -Repository $Repository -Branch main
        }
        catch {
            Write-Summary "- Warning: the corpus of the weekly campaigns could not be restored, the targets start from their local corpus: $_"
            $ciCorpus = $null
        }
    }

    # The duration is the time spent fuzzing: it starts once the corpus is restored
    $deadline = (Get-Date) + $campaignDuration
    Write-Summary "- Duration: $campaignDuration (until $($deadline.ToString('u', [cultureinfo]::InvariantCulture))), $TargetSeconds s per target, on $architecture"
    Write-Summary ''

    $environment = @{ GITHUB_SHA = $env:GITHUB_SHA; RUN_URL = $env:RUN_URL; FUZZ_JOB_RESULT = $env:FUZZ_JOB_RESULT }
    $env:GITHUB_SHA = $commit
    $env:RUN_URL = $null
    $env:FUZZ_JOB_RESULT = $null

    $random = [System.Random]::new()
    $ordered = @($targets | Sort-Object { if ($state.ContainsKey($_.Key)) { [datetimeoffset]$state[$_.Key] } else { [datetimeoffset]::MinValue } }, { $random.Next() })
    $fuzzed = [System.Collections.Generic.HashSet[string]]::new()
    $reported = [System.Collections.Generic.HashSet[string]]::new()
    $failures = [System.Collections.Generic.List[string]]::new()
    $errors = [System.Collections.Generic.List[string]]::new()
    $batchIndex = 0
    $fuzzedCount = 0

    while ($true) {
        $remaining = [int]($deadline - (Get-Date)).TotalSeconds - $BatchOverheadSeconds
        if ($remaining -lt $MinTargetSeconds) {
            break
        }

        # The targets fuzzed the longest ago, and the other targets of their project not fuzzed yet by this campaign
        $pending = @($ordered | Where-Object { -not $fuzzed.Contains($_.Key) })
        if ($pending.Count -eq 0) {
            # Every target was fuzzed: another round, in the same order
            $fuzzed.Clear()
            $pending = $ordered
        }

        $project = $pending[0].Project
        $candidates = @($pending | Where-Object Project -ceq $project)
        $count = [int][math]::Min($candidates.Count, [math]::Max(1, [math]::Floor($remaining / ($TargetSeconds + $TargetOverheadSeconds))))
        $batch = @($candidates | Select-Object -First $count)
        $seconds = [int][math]::Min($TargetSeconds, [math]::Floor($remaining / $batch.Count) - $TargetOverheadSeconds)
        if ($seconds -lt $MinTargetSeconds) {
            $batch = @($batch[0])
            $seconds = [int][math]::Min($TargetSeconds, $remaining - $TargetOverheadSeconds)
            if ($seconds -lt $MinTargetSeconds) {
                break
            }
        }

        $batchIndex++
        $batchDirectory = Join-Path $campaignDirectory "$batchIndex-$project"
        $corpusDirectory = Join-Path $WorkDirectory 'corpus' $project
        foreach ($item in $batch) {
            Add-CICorpus -Project $project -Target $item.Target -Destination (Join-Path $corpusDirectory $item.Target)
        }

        $names = @($batch | ForEach-Object Target)
        Write-Host "[$((Get-Date).ToString('HH:mm:ss', [cultureinfo]::InvariantCulture))] Batch ${batchIndex}: $project, $($names.Count) target(s) for $seconds s each ($($names -join ', '))"
        $log = Join-Path $campaignDirectory "$batchIndex-$project.log"
        # A separate process, as run-fuzz.ps1 ends with exit. It runs from the root of this checkout, so that dotnet uses
        # the tools and the SDK of the commit being fuzzed, and with a relative project path, which run-fuzz.ps1 writes in
        # the commands of the issues
        Push-Location -LiteralPath $root
        try {
            & pwsh -NoLogo -NoProfile -File (Join-Path $PSScriptRoot 'run-fuzz.ps1') -Project "fuzz/$project" -Targets ($names -join ',') -DurationSeconds $seconds -Jobs $Jobs -OutputDirectory $batchDirectory -CorpusDirectory $corpusDirectory *>&1 | Out-File -LiteralPath $log
            $exitCode = $LASTEXITCODE
        }
        finally {
            Pop-Location
        }

        # The targets that ran have a result. The others (a build error...) are not tried again by this campaign, but
        # keep their place for the next one
        $resultsDirectory = Join-Path $batchDirectory 'results'
        $results = @(Get-ChildItem $resultsDirectory -Recurse -Filter 'result.json' -ErrorAction Ignore | ForEach-Object {
            [pscustomobject]@{ Directory = $_.Directory; Result = Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json }
        })

        $now = (Get-Date).ToString('o', [cultureinfo]::InvariantCulture)
        foreach ($item in $batch) {
            [void]$fuzzed.Add($item.Key)
        }

        foreach ($result in $results) {
            $state["$project/$($result.Result.target)"] = $now
        }

        $fuzzedCount += $results.Count
        Save-State

        # A failed target with failing inputs is a defect of the library. A failed target without any (an error of
        # dotnet fuzz) is an error of the campaign, which run-fuzz.ps1 reports by its exit code
        $failed = @($results | Where-Object { $_.Result.failed -and @($_.Result.inputs).Count -gt 0 })
        $newFailures = @($failed | Where-Object { -not $reported.Contains("$project/$($_.Result.target)") })
        $passed = @($results | Where-Object { -not $_.Result.failed }).Count
        $status = "- ``$project``: $passed of $($batch.Count) target(s) passed"
        if ($failed.Count -gt $newFailures.Count) {
            $status += ", $($failed.Count - $newFailures.Count) failed again (already reported)"
        }

        if ($newFailures.Count -gt 0) {
            $status += ", $($newFailures.Count) failed ($(($newFailures | ForEach-Object { $_.Result.target }) -join ', '))"
            $staging = Join-Path $batchDirectory 'report'
            foreach ($failure in $newFailures) {
                # The report reads result.json and failure.md
                $destination = New-Item -ItemType Directory -Path (Join-Path $staging $failure.Directory.Name) -Force
                Get-ChildItem $failure.Directory.FullName -File | Where-Object Name -cin 'result.json', 'failure.md' | Copy-Item -Destination $destination.FullName
                [void]$reported.Add("$project/$($failure.Result.target)")
                $failures.Add("$project/$($failure.Result.target)")
            }

            $reportArguments = @{
                Project          = $project
                ResultsDirectory = $staging
                Labels           = @('fuzzing', "component:$($batch[0].Component)")
                Campaign         = 'A local fuzzing campaign'
            }

            if ($DryRun) {
                # The report names its files issue-1.md, issue-2.md...: a directory per batch
                $reportArguments.DryRunDirectory = Join-Path $campaignDirectory 'issues' "$batchIndex-$project"
            }

            try {
                & (Join-Path $PSScriptRoot 'report-fuzz-failures.ps1') @reportArguments *>&1 | Tee-Object -FilePath $summaryFile -Append | Out-Host
            }
            catch {
                $errors.Add("$project (report: $_)")
                $status += ", the issues could not be opened: $_"
            }
        }

        if ($exitCode -ne 0) {
            $errors.Add("$project (exit code $exitCode, see $log)")
            $status += ", error (exit code $exitCode, see $log)"
        }

        Write-Summary $status
    }

    Write-Summary ''
    Write-Summary "Fuzzed $fuzzedCount target(s) in $batchIndex batch(es): $($failures.Count) failure(s), $($errors.Count) error(s). Local campaigns have fuzzed $($state.Keys.Count) of the $($targets.Count) target(s)."
    foreach ($failure in $failures) {
        Write-Summary "- Failure: $failure"
    }

    foreach ($campaignError in $errors) {
        Write-Summary "- Error: $campaignError"
    }

    foreach ($name in $environment.Keys) {
        [System.Environment]::SetEnvironmentVariable($name, $environment[$name])
    }
}
finally {
    # Emptied but not deleted: another campaign may open it as soon as it is closed, and must not lose it
    $lock.SetLength(0)
    $lock.Dispose()
}
