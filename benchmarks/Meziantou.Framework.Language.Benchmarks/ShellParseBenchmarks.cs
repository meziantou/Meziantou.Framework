using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Benchmarks;

/// <summary>
/// Parses a PowerShell build script of about 40 KB: functions with parameter blocks, pipelines, hash tables, splatting,
/// here-strings, comments, and commands with many parameters, as found in the scripts of a repository.
/// </summary>
[MemoryDiagnoser]
public class ShellParseBenchmarks
{
    private readonly string _powerShell = CreatePowerShellScript(40 * 1024);

    [GlobalSetup]
    public void Setup()
    {
        // The script is valid, so the benchmark measures the common path rather than error recovery
        if (!ShellSyntaxTree.ParseText(_powerShell, ShellDialect.PowerShellCore).GetDiagnostics().IsEmpty)
            throw new InvalidOperationException("The PowerShell script has diagnostics");
    }

    [Benchmark]
    public int PowerShell() => ShellSyntaxTree.ParseText(_powerShell, ShellDialect.PowerShellCore).GetRoot().FullSpan.Length;

    internal static string CreatePowerShellScript(int minimumLength)
    {
        var builder = new StringBuilder(minimumLength + 2048);
        builder.Append("""
            #Requires -Version 7.0
            <#
            .SYNOPSIS
                Builds, tests, and packs the projects of the repository.
            #>
            [CmdletBinding()]
            param(
                [Parameter(Mandatory = $false)]
                [ValidateSet('Debug', 'Release')]
                [string]$Configuration = 'Release',
                [switch]$SkipTests,
                [string[]]$Projects = @()
            )

            Set-StrictMode -Version Latest
            $ErrorActionPreference = 'Stop'
            $root = Split-Path -Parent $PSScriptRoot

            """);

        for (var index = 0; builder.Length < minimumLength; index++)
        {
            var i = index.ToString(CultureInfo.InvariantCulture);
            builder.Append($$"""

                # Step {{i}}: restores, builds, and tests one group of projects.
                function Invoke-Step{{i}} {
                    [CmdletBinding()]
                    param(
                        [Parameter(Mandatory)][string]$Path,
                        [int]$Retry = 3,
                        [switch]$Force
                    )

                    $settings = @{
                        Name    = 'step-{{i}}'
                        Path    = Join-Path -Path $root -ChildPath "artifacts/step{{i}}"
                        Retries = $Retry
                        Enabled = $true
                    }

                    if (-not (Test-Path -LiteralPath $settings.Path)) {
                        New-Item -ItemType Directory -Path $settings.Path -Force | Out-Null
                    }

                    $files = Get-ChildItem -Path $Path -Filter '*.csproj' -Recurse -ErrorAction SilentlyContinue |
                        Where-Object { $_.Name -notlike '*.Tests.csproj' -and $_.Length -gt 0 } |
                        Sort-Object -Property FullName
                    foreach ($file in $files) {
                        Write-Verbose "Building $($file.FullName) in $Configuration"
                        $arguments = @('build', $file.FullName, '--configuration', $Configuration, '--nologo')
                        & dotnet @arguments
                        if ($LASTEXITCODE -ne 0) {
                            throw "dotnet build failed with exit code $LASTEXITCODE for $($file.Name)"
                        }
                    }

                    $count = 0
                    for ($attempt = 1; $attempt -le $Retry; $attempt++) {
                        try {
                            Invoke-RestMethod -Uri "https://localhost:{{i}}/health" -Method Get -TimeoutSec 5 | Out-Null
                            break
                        }
                        catch {
                            $count += 1
                            Start-Sleep -Milliseconds (100 * $attempt)
                        }
                    }

                    $summary = @"
                Step {{i}} built $($files.Count) projects after $count failed attempts.
                "@
                    Write-Host $summary -ForegroundColor Green
                    switch ($Configuration) {
                        'Debug' { $optimize = $false }
                        'Release' { $optimize = $true }
                        default { $optimize = $null }
                    }

                    $parameters = @{ Path = $settings.Path; Recurse = $true; Force = $Force.IsPresent }
                    Remove-Item @parameters -Confirm:$false -WhatIf:$false
                    return [pscustomobject]@{ Step = {{i}}; Optimize = $optimize; Files = $files.Count }
                }

                $result{{i}} = Invoke-Step{{i}} -Path $root -Retry:2 -Verbose:$VerbosePreference
                if (-not $SkipTests -and $result{{i}}.Files -gt 0) {
                    dotnet test --configuration $Configuration --no-build --logger "trx;LogFileName=step{{i}}.trx" -- RunConfiguration.TreatNoTestsAsError=true
                }

                """);
        }

        return builder.ToString();
    }
}
