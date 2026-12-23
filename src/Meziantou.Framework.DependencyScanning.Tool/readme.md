# Meziantou.Framework.DependencyScanning.Tool

`Meziantou.Framework.DependencyScanning.Tool` is a .NET tool to update dependencies detected by `Meziantou.Framework.DependencyScanning`.

# How to use it

1. Install the tool

    ````bash
    dotnet tool update Meziantou.Framework.DependencyScanning.Tool --global
    ````

2. Run the tool

    ````bash
    Meziantou.Framework.DependencyScanning.Tool update --directory .
    ````

> [!WARNING]
> `--update-lock-files` runs `dotnet restore` and `npm install` on the scanned repository. Both execute
> code from that repository: `dotnet restore` evaluates MSBuild targets in the projects it restores, and
> `npm install` runs the `preinstall`/`postinstall` scripts of the resolved dependency tree. Only use this
> option on repositories you trust. It also runs `gh actions-lock` to regenerate `.github/workflows/actions.lock`
> when the repository has one; this requires the `github/gh-actions-lock` extension of the GitHub CLI.

> [!WARNING]
> The `nuget.config` and `.npmrc` files of the scanned repository choose the servers that the tool calls. By default,
> they cannot use the environment variables, so that they cannot send your secrets to these servers. Use
> `--allow-environment-variable <names>` to allow some of them, only on repositories you trust.

The exit code is `1` when a file could not be scanned, or when a dependency or a lock file could not be checked or updated.
The other dependencies are still processed.

You can show available options using:

````bash
Meziantou.Framework.DependencyScanning.Tool --help
````

<!-- help -->
## Help

```
Description:
  List and update dependencies detected in a folder.

Usage:
  Meziantou.Framework.DependencyScanning.Tool [command] [options]

Options:
  -?, -h, --help  Show help and usage information
  --version       Show version information

Commands:
  update  Update dependencies
  list    List dependencies
```

### list

```
Description:
  List dependencies

Usage:
  Meziantou.Framework.DependencyScanning.Tool list [options]

Options:
  --directory <directory>                                    Root directory
  --files <files>                                            Glob patterns to find files to scan. When all the patterns are exclusions, they apply to the default files
  --dependency-type <dependency-type>                        Dependency types to include. Available values: Unknown, NuGet, Npm, PyPi, DockerImage, GitReference, DotNetSdk, DotNetTargetFramework, GitHubActions, AzureDevOpsVMPool, AzureDevOpsTask, AzureDevOpsTemplate, HelmChart, RubyGem, RenovateConfiguration, SwiftPackage, MSBuildProjectReference, DotNetAssemblyReference, AgentPlugin, AgentPluginMarketplace, RustCrate, GoModule, JavaPackage, PhpPackage
  --exclude-git-ignored-files                                Exclude the files and the folders ignored by the .gitignore files and the .git/info/exclude file of the repository
  --upgradable                                               Only list dependencies that can be upgraded
  --minimum-age <minimum-age>                                Minimum age in days for package versions to consider for update (default: 7). Use 0 or negative to disable filtering. Versions whose publication date is unknown are skipped, except for Docker images as registries don't expose publication dates at all. [default: 7]
  --allow-environment-variable <allow-environment-variable>  Names of the environment variables that the nuget.config and .npmrc files of the repository can use, such as the token of a private feed. These files also choose the servers that receive the values, so only use it on repositories you trust. By default, they cannot use any variable.
  --format <Json|Text>                                       Output format. Available values: Text, Json
  -?, -h, --help                                             Show help and usage information
```

### update

```
Description:
  Update dependencies

Usage:
  Meziantou.Framework.DependencyScanning.Tool update [options]

Options:
  --directory <directory>                                    Root directory
  --files <files>                                            Glob patterns to find files to scan. When all the patterns are exclusions, they apply to the default files
  --dependency-type <dependency-type>                        Dependency types to include. Available values: Unknown, NuGet, Npm, PyPi, DockerImage, GitReference, DotNetSdk, DotNetTargetFramework, GitHubActions, AzureDevOpsVMPool, AzureDevOpsTask, AzureDevOpsTemplate, HelmChart, RubyGem, RenovateConfiguration, SwiftPackage, MSBuildProjectReference, DotNetAssemblyReference, AgentPlugin, AgentPluginMarketplace, RustCrate, GoModule, JavaPackage, PhpPackage
  --exclude-git-ignored-files                                Exclude the files and the folders ignored by the .gitignore files and the .git/info/exclude file of the repository
  --update-lock-files                                        Update lock files when dependencies are updated. Runs 'dotnet restore' and 'npm install', which execute MSBuild targets and npm install scripts from the scanned repository, and 'gh actions-lock' for the GitHub Actions lock file. Only use it on repositories you trust.
  --minimum-age <minimum-age>                                Minimum age in days for package versions to consider for update (default: 7). Use 0 or negative to disable filtering. Versions whose publication date is unknown are skipped, except for Docker images as registries don't expose publication dates at all. [default: 7]
  --allow-environment-variable <allow-environment-variable>  Names of the environment variables that the nuget.config and .npmrc files of the repository can use, such as the token of a private feed. These files also choose the servers that receive the values, so only use it on repositories you trust. By default, they cannot use any variable.
  -?, -h, --help                                             Show help and usage information
```
<!-- help -->