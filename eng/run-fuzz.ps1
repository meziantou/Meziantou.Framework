<#
.SYNOPSIS
Runs a coverage-guided campaign on the targets of a fuzz project (fuzz/*.Fuzz), with dotnet fuzz.

.DESCRIPTION
Builds the project (a checked build: the libraries keep their Debug.Assert, see fuzz/README.md), then runs dotnet fuzz
(Meziantou.FuzzTesting, a local tool of the repository) on each target for a fixed time, on any OS. dotnet fuzz
instruments the libraries, and starts from the seeds and the regressions of the target.

Every target gets a directory under OutputDirectory/results/<target>: the log of the fuzzer, the failing inputs and their
stack traces (crashes), result.json, and failure.md, the body of the issue that eng/report-fuzz-failures.ps1 opens. The
corpus each target reaches is kept under CorpusDirectory/<target>, minimized, so that the next campaign starts from it
(the weekly workflow uploads it as an artifact).

A failed target is a finding, not an error of the script: it is reported by its result, and the script still exits
with code 0, so that the campaign succeeds once eng/report-fuzz-failures.ps1 opened its issues. The script fails only
when it cannot run the campaign (build, or an error of dotnet fuzz on a target, after it ran the other ones).
#>
param(
    # The fuzz project, for instance fuzz/Meziantou.Framework.Yaml.Fuzz
    [Parameter(Mandatory)]
    [string]$Project,

    # The targets to fuzz (default: every target of the project)
    [string[]]$Targets,

    # 'index/count': the targets whose position modulo count is index, to split a project across jobs
    [string]$Shard,

    # Time budget of each target
    [int]$DurationSeconds = 300,

    # An input running longer than this is reported as a hang
    [int]$TimeoutSeconds = 30,

    # Number of processes that fuzz the target in parallel (0: one per core). Each one can use 2 GB of memory
    [int]$Jobs = 0,

    [string]$Framework = 'net10.0',

    [string]$OutputDirectory = 'artifacts/fuzz',

    [string]$CorpusDirectory = 'artifacts/fuzz-corpus'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# The fuzzer writes to stderr, which PowerShell would color in the logs
$PSStyle.OutputRendering = 'PlainText'

# The inputs larger than this are not included in the issues
$MaxIssueInputLength = 16384

# The state of the fuzzer (maximum length, dictionaries) that the next campaign starts from. It is saved with the corpus,
# as a hidden file, which is not an input
$StateFileName = '.fuzzer-state.json'

$projectName = Split-Path -Leaf $Project
# x64 or arm64: the libraries take other hardware intrinsics paths on each
$architecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$resultsDirectory = Join-Path $OutputDirectory 'results'

dotnet tool restore
if ($LASTEXITCODE -ne 0) {
    throw "dotnet tool restore failed with exit code $LASTEXITCODE"
}

dotnet build (Join-Path $Project "$projectName.csproj") --configuration Release --framework $Framework
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE"
}

$projectArguments = @('--project', $Project, '--framework', $Framework, '--no-build')
$list = @(dotnet fuzz list @projectArguments)
$list | Out-Host
if ($LASTEXITCODE -ne 0) {
    throw "dotnet fuzz list failed on $projectName with exit code $LASTEXITCODE"
}

# <target>: <namespace>.<type>.<method>(<parameters>). The regressions of the target are in the folder <type>.<method>
$regressionFolders = [ordered]@{}
foreach ($line in $list) {
    if ($line -cmatch '^(?<name>[^\s:]+): (?:[^\s(]+\.)?(?<folder>[^\s.(]+\.[^\s.(]+)\(') {
        $regressionFolders[$Matches['name']] = $Matches['folder']
    }
}

$allTargets = @($regressionFolders.Keys)
if ($allTargets.Count -eq 0) {
    throw "$projectName has no target"
}

# 'a,b' arrives as a single value through pwsh -File
$Targets = @($Targets | ForEach-Object { $_ -split ',' } | ForEach-Object Trim | Where-Object { $_ })
if ($Targets.Count -eq 0) {
    $Targets = $allTargets
}

foreach ($target in $Targets | Where-Object { $_ -cnotin $allTargets }) {
    throw "$projectName has no target '$target' (targets: $($allTargets -join ', '))"
}

if ($Shard) {
    if ($Shard -notmatch '^(\d+)/(\d+)$' -or [int]$Matches[2] -lt 1 -or [int]$Matches[1] -ge [int]$Matches[2]) {
        throw "-Shard must be 'index/count' with 0 <= index < count, not '$Shard'"
    }

    $shardIndex = [int]$Matches[1]
    $shardCount = [int]$Matches[2]
    $Targets = @(for ($i = $shardIndex; $i -lt $Targets.Count; $i += $shardCount) { $Targets[$i] })
    if ($Targets.Count -eq 0) {
        throw "The shard $Shard of $projectName has no target"
    }
}

# The limits of an execution. The stack has the size of a main thread on Linux: the instrumented code uses more stack than
# the library, which would overflow the default stack of dotnet fuzz (1 MB) on recursions that are fine otherwise
$limits = @('--timeout', "${TimeoutSeconds}s", '--memory-limit', '2GB', '--stack-size', '8MB')
# The helpers of the fuzz projects: their code is not interesting to cover
$instrumentation = @('--exclude', 'Meziantou.Framework.Fuzzing')
$errors = [System.Collections.Generic.List[string]]::new()

foreach ($target in $Targets) {
    $targetDirectory = Join-Path $resultsDirectory $target
    if (Test-Path $targetDirectory) {
        Remove-Item -Recurse -Force $targetDirectory
    }

    New-Item -ItemType Directory -Path $targetDirectory | Out-Null
    $targetDirectory = (Resolve-Path $targetDirectory).Path
    $corpus = Join-Path $CorpusDirectory $target
    New-Item -ItemType Directory -Path $corpus -Force | Out-Null
    $corpus = (Resolve-Path $corpus).Path
    $log = Join-Path $targetDirectory 'fuzz.log'
    $crashes = Join-Path $targetDirectory 'crashes'
    # The working files of the fuzzer, which are not kept
    $workDirectory = Join-Path $targetDirectory 'work'
    New-Item -ItemType Directory -Path $workDirectory | Out-Null
    $state = Join-Path $workDirectory 'fuzzer-state.json'
    $savedState = Join-Path $corpus $StateFileName
    if (Test-Path -LiteralPath $savedState) {
        Copy-Item -LiteralPath $savedState -Destination $state
    }

    $targetArguments = $projectArguments + @('--target', $target) + $instrumentation + $limits
    if ($target.EndsWith('-cpu-time', [System.StringComparison]::Ordinal)) {
        # The target compares the time of two sizes of a text. The hooks of the comparisons take a time that depends on the length
        # of the text that is compared, so that a linear search looks quadratic
        $targetArguments += @('--no-cmplog', '--no-solver')
    }

    Write-Host "::group::Fuzzing $target for $DurationSeconds s"
    $started = Get-Date
    # The regressions that still fail are not new findings: the replay tests of the project report them. The concolic execution
    # is off: on a target with a string parameter, dotnet fuzz 1.0.4 can spend the rest of the job on one of its steps, which
    # does not stop after --max-time (it formats the conditions of the path, whose size can be exponential)
    dotnet fuzz run @targetArguments --no-auto-concolic --output $workDirectory --corpus $corpus --crashes $crashes --max-time "${DurationSeconds}s" --jobs $Jobs --keep-going --ignore-known-crashes 2>&1 | Tee-Object -FilePath $log | Out-Host
    $exitCode = $LASTEXITCODE
    $elapsed = [int]((Get-Date) - $started).TotalSeconds
    Write-Host '::endgroup::'

    # 0: no failure, 1: a failure of the target, 2: an error of the fuzzer
    if ($exitCode -notin @(0, 1)) {
        $errors.Add("$target (exit code $exitCode)")
        Write-Host "::error::dotnet fuzz could not fuzz $target (exit code $exitCode)"
    }

    if (Test-Path -LiteralPath $state) {
        Copy-Item -LiteralPath $state -Destination $savedState -Force
    }

    # <kind>-<hash>, and its report in <kind>-<hash>.txt
    $inputs = @(Get-ChildItem $crashes -File -ErrorAction Ignore | Where-Object { $_.Extension -cne '.txt' } | Sort-Object -Property Length, Name)
    $result = [ordered]@{
        project      = $projectName
        target       = $target
        architecture = $architecture
        exitCode     = $exitCode
        seconds      = $elapsed
        failed       = $exitCode -ne 0 -or $inputs.Count -gt 0
        inputs       = @($inputs | ForEach-Object Name)
    }

    if ($result.failed) {
        Write-Host "::warning::$target failed ($($inputs.Count) failure(s), exit code $exitCode)"
        $body = [System.Text.StringBuilder]::new()
        [void]$body.AppendLine("$($inputs.Count) failure(s), after $elapsed s on $architecture")
        if ($inputs.Count -eq 0) {
            # An error of the fuzzer
            [void]$body.AppendLine()
            [void]$body.AppendLine("dotnet fuzz exit code: $exitCode")
            [void]$body.AppendLine()
            [void]$body.AppendLine('~~~~text')
            [void]$body.AppendLine(((Get-Content $log -Tail 150) -join "`n"))
            [void]$body.AppendLine('~~~~')
        }

        foreach ($file in $inputs) {
            [void]$body.AppendLine()
            [void]$body.AppendLine("### ``$($file.Name)`` ($($file.Length) bytes)")
            [void]$body.AppendLine()
            $report = "$($file.FullName).txt"
            if (Test-Path -LiteralPath $report) {
                # A stack overflow prints thousands of frames
                [void]$body.AppendLine('~~~~text')
                [void]$body.AppendLine(((Get-Content -LiteralPath $report -TotalCount 80) -join "`n"))
                [void]$body.AppendLine('~~~~')
                [void]$body.AppendLine()
            }

            if ($file.Length -le $MaxIssueInputLength) {
                [void]$body.AppendLine('Input, in base64:')
                [void]$body.AppendLine()
                [void]$body.AppendLine('```text')
                [void]$body.AppendLine([Convert]::ToBase64String([System.IO.File]::ReadAllBytes($file.FullName)))
                [void]$body.AppendLine('```')
            }
            else {
                [void]$body.AppendLine('The input is too large to include, see the artifacts of the run.')
            }
        }

        if ($inputs.Count -gt 0) {
            $first = $inputs[0]
            [void]$body.AppendLine()
            [void]$body.AppendLine('### Reproduce')
            [void]$body.AppendLine()
            [void]$body.AppendLine("Run the target on the input, on any OS (found on $architecture, a failure of a hardware intrinsics path only reproduces there):")
            [void]$body.AppendLine()
            # PowerShell, so that the commands run on Windows too, without a Unix shell
            [void]$body.AppendLine('```powershell')
            [void]$body.AppendLine('dotnet tool restore')
            if ($first.Length -le $MaxIssueInputLength) {
                [void]$body.AppendLine("[System.IO.File]::WriteAllBytes(""`$PWD/$($first.Name)"", [Convert]::FromBase64String('$([Convert]::ToBase64String([System.IO.File]::ReadAllBytes($first.FullName)))'))")
            }

            [void]$body.AppendLine("dotnet fuzz repro --project $Project --framework $Framework --target $target $($limits -join ' ') $($first.Name)")
            [void]$body.AppendLine('```')
            [void]$body.AppendLine()
            [void]$body.AppendLine("Once fixed, add the input to ``$Project/Regressions/$($regressionFolders[$target])``, so that the tests of the project keep checking it:")
            [void]$body.AppendLine()
            [void]$body.AppendLine('```powershell')
            [void]$body.AppendLine("dotnet fuzz promote --project $Project --target $target $($first.Name)")
            [void]$body.AppendLine("dotnet test --project $Project")
            [void]$body.AppendLine('```')
        }

        Set-Content -LiteralPath (Join-Path $targetDirectory 'failure.md') -Value $body.ToString()
    }

    # Keep only the inputs that add coverage, so that the saved corpus does not grow without bound. The inputs that fail are
    # skipped
    $minimized = Join-Path $targetDirectory 'minimized-corpus'
    dotnet fuzz cmin $corpus @targetArguments --output $minimized 2>&1 | Out-File -LiteralPath (Join-Path $targetDirectory 'cmin.log')
    if ($LASTEXITCODE -eq 0 -and (Get-ChildItem $minimized -File -ErrorAction Ignore | Select-Object -First 1)) {
        if (Test-Path -LiteralPath $savedState) {
            Copy-Item -LiteralPath $savedState -Destination (Join-Path $minimized $StateFileName)
        }

        Remove-Item -Recurse -Force $corpus
        Move-Item $minimized $corpus
    }
    else {
        Write-Host "::warning::The corpus of $target could not be minimized (exit code $LASTEXITCODE), see cmin.log"
        Remove-Item -Recurse -Force $minimized -ErrorAction Ignore
    }

    Remove-Item -Recurse -Force $workDirectory
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $targetDirectory 'result.json')
    if ($env:GITHUB_STEP_SUMMARY) {
        $status = if ($result.failed) { 'failed' } else { 'passed' }
        "- ``$target``: $status in $elapsed s, $(@(Get-ChildItem $corpus -File).Count) corpus inputs" >> $env:GITHUB_STEP_SUMMARY
    }
}

if ($errors.Count -gt 0) {
    throw "dotnet fuzz failed on $($errors.Count) target(s) of ${projectName}: $($errors -join ', ')"
}

# The exit code of dotnet fuzz on a failed target would otherwise be the exit code of the step (GitHub Actions ends a pwsh
# step with exit $LASTEXITCODE)
exit 0
