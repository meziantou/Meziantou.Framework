---
title: Command-line tool
description: List the dependencies of a repository, find the ones that can be upgraded, and update them to the latest versions.
---

`Meziantou.Framework.DependencyScanning.Tool` scans a folder with the library, then asks the registries for newer versions and writes them in the files.

The [command reference](11-CommandReference/01-Overview.md) lists every command and its options.

## Install the tool

Install it as a global tool:

<InstallDotnetTool Id="Meziantou.Framework.DependencyScanning.Tool" />

## List the dependencies

`list` scans a folder and writes the dependencies it found:

```bash
Meziantou.Framework.DependencyScanning.Tool list --directory .
```

- Without `--directory`, the current folder is scanned.
- The text output starts with the folders searched, then the number of dependencies and one line per dependency, sorted by type, name and version.
- `--format Json` writes a JSON array instead. Each item has the `type`, `name`, `version`, `filePath` and `isUpdatable` of a dependency, so scripts can process the result.

## Find the dependencies to upgrade

`--upgradable` only lists the dependencies that `update` would change:

```bash
Meziantou.Framework.DependencyScanning.Tool list --directory . --upgradable --format Json
```

It queries the registries the same way as `update`, including the [minimum age](#minimum-age), and writes nothing to the files. A dependency whose registry cannot be reached is reported on the standard error and left out of the list, and the [exit code](#exit-code) is `1`.

## Update the dependencies

`update` scans the folder, then writes the newest suitable version of each dependency it can update:

```bash
Meziantou.Framework.DependencyScanning.Tool update --directory .
```

The output lists the dependencies found, then one `Updated <dependency> -> <version>` line per update, and the number of dependencies updated.

Commit or stash your changes before running it, so that you can review the changes and revert them.

## Exit code

`list` and `update` return `0` when they processed everything, and `1` when something failed:

- a file could not be scanned, for instance because it is locked or [is not valid](07-HandlingErrors.md#invalid-files). Exclude the files that are not valid on purpose, such as test data, with `--files "!tests/data/**/*"`;
- a dependency could not be checked or updated, for instance because a registry did not answer or refused the request;
- a [package source](#package-sources) could not be used;
- a [lock file](#lock-files) could not be updated.

Each failure is reported on the standard error, and does not stop the command: `update` still updates the other dependencies, and `list` still writes the other ones, including with `--format Json`. The exit code `1` of `list --upgradable` means that the list may not be complete, not that there are dependencies to upgrade.

The exit code is also `1` when an option is not valid, such as a folder that does not exist. Nothing is scanned in this case.

A request that is not complete after 100 seconds, including the download of the response, is a failure. So is a response larger than 256 MB once it is decompressed: the largest packages of the npm registry take about 80 MB.

## What can be updated

`update` and `--upgradable` handle these dependency types. The other types are listed, but never updated:

| Type | Source of the versions |
| --- | --- |
| [NuGet](cref:Meziantou.Framework.DependencyScanning.DependencyType.NuGet) | The NuGet sources of the `nuget.config` files of the repository, or nuget.org when there is none |
| [Npm](cref:Meziantou.Framework.DependencyScanning.DependencyType.Npm) | The registry of the `.npmrc` files of the repository, or `https://registry.npmjs.org/` |
| [DockerImage](cref:Meziantou.Framework.DependencyScanning.DependencyType.DockerImage) | The registry of the image |
| [GitHubActions](cref:Meziantou.Framework.DependencyScanning.DependencyType.GitHubActions) | The tags of the repository of the action, on GitHub |
| [DotNetSdk](cref:Meziantou.Framework.DependencyScanning.DependencyType.DotNetSdk) | The latest SDK of each .NET release channel |

The new version must be compatible with the current one:

- Only a greater version is used, and a dependency whose version is not a valid version for its ecosystem, such as an npm range like `>=1.0 <2.0` or a Git branch, is skipped. The update can move to a new major version.
- For NuGet, npm, GitHub Actions and the .NET SDK, a stable version is never updated to a prerelease. A prerelease is updated to a stable version, or to a newer prerelease of the same version number.
- A NuGet or npm version that its author deprecated is not used.
- For npm, a version greater than the `latest` tag of the package is not used, unless the current version is already greater.
- An npm version keeps its prefix, `^`, `~`, `>=` or `=`: `^1.0.0` is updated to `^3.1.0`. A range that starts with `>`, `<` or `<=` is skipped: `>3.1.0` would exclude the new version, and `<2.0.0` or `<=2.0.0` is an upper bound that the update must not move.
- An npm version with one or two numbers and no prefix, or the `=` prefix, is a range: `1` means any `1.x.x` version. It keeps its number of components, so `1` is updated to `3` and `1.2` to `3.1`, instead of being pinned to `3.1.0`.
- A Docker tag keeps its shape: `8.0` is only updated to tags with two numbers, such as `8.1`. The `v` prefix and a suffix such as `-alpine` must be the same: `v2.10` is updated to `v2.11`, not to `2.11`. The numbers can have a leading zero, as in `22.04`.
- For Docker and GitHub Actions, a tag that is a date, such as `20261128`, is only used when the current tag is a date in the same format: `alpine:3` is not updated to `alpine:20261128`.
- A GitHub Actions version keeps its `v` prefix and its number of components: `v4` is updated to `v5`, not to `v5.0.1`.
- A version that comes from a property, such as `$(XunitVersion)`, is updated where the property is defined. The dependencies that share the property are updated once, with the version chosen for the first of them. See [Properties and variables](05-SupportedFiles/01-Overview.md#properties-and-variables).

## Package sources

- **NuGet**: the tool reads the `nuget.config` files of the folder of the project and of its parent folders, whatever their casing, and ignores the user-wide and machine-wide files, so that the result does not depend on the machine. Package source mapping is applied: a package is only searched on the sources mapped to it.
- **npm**: the tool reads the `.npmrc` files of the folder of the `package.json` file and of its parent folders. A scoped registry (`@scope:registry=...`) is used for the packages of the scope. An empty value, such as `//npm.example.com/:_authToken=`, removes the one of the parent folders. A registry declared next to the dependency, such as in a plugin marketplace, wins. A package that was unpublished is a failure.
- **GitHub Actions**: anonymous requests to the GitHub API are rate-limited, and a repository with a few dozen actions can reach the limit in one run, as the [minimum age](#minimum-age) needs a request per version to check. Set the `GITHUB_TOKEN` or `GH_TOKEN` environment variable to send authenticated requests, which have a higher limit. When the API refuses a request, the tool says so on the standard error.
- **Docker**: the tool connects to the registries over `https`, and only reads the images that do not need an account. When a registry asks for a token, the tool gets an anonymous one from the token service that the registry names. A token service whose URL uses `http` is refused. So is a token service on the local machine, on a private network or on a link-local address, unless the registry is there too: a private registry can have its token service on the same host, or on another host of its network. The image is then a failure. The tool checks the address that it connects to, also when the token service redirects the request. With a proxy, the proxy finds the address of the token service itself: the tool only checks the one that it finds before the request.

For GitHub and Docker, the next page of a list must be on the server that sent the previous one.

The versions of a package are downloaded once per run, whatever the number of files that reference it.

### Private feeds

The credentials of the configuration files are used:

- **NuGet**: the `packageSourceCredentials` section of the `nuget.config` files.
- **npm**: the `_authToken` and `_auth` entries of the `.npmrc` files, such as `//npm.example.com/private/:_authToken=...`. As with npm, they are only sent to the host, the port and the path of the entry. They are not sent again when the registry redirects the request. The `username` and `_password` entries are not supported.

### Environment variables in the configuration files

A configuration file can use environment variables, with `%NAME%` in `nuget.config` and `${NAME}` in `.npmrc`. As the same file chooses the server, a malicious repository could use it to send any secret of the environment, such as the token of a CI job, to its own server. So by default, the files of the repository cannot use any variable:

- a NuGet source whose URL or credentials use a variable is not used, and is reported as a failure. The `NuGetPackageSourceCredentials_<source>` variables follow the same rule. When a package has no other source, it is not searched on nuget.org instead;
- an npm registry whose URL uses a variable is not used, and each package of this registry is reported as a failure;
- an npm credential that uses a variable is not sent. The packages that can be read anonymously are still checked, and the other ones are reported as failures, including when the registry answers that they do not exist.

On a repository you trust, use `--allow-environment-variable` with the names of the variables that its files can use:

```bash
Meziantou.Framework.DependencyScanning.Tool update --directory . --allow-environment-variable NPM_TOKEN NUGET_FEED_PASSWORD
```

The option applies to every configuration file of the repository, and to any server that they choose. Check these files first, and do not use the option to scan the pull requests of people you do not trust.

The files above the root of the Git repository, or above the scanned folder when it is not in a Git repository, are yours: they can use any variable. This does not apply to a NuGet source whose URL is set by the repository.

> [!WARNING]
> NuGet finds the credentials of a source by its name. When a `nuget.config` file above the repository contains a password without a variable, a repository that declares a source with the same name receives this password. Do not scan a repository you do not trust below such a file.

## Minimum age

`--minimum-age` is the minimum number of days since a version was published before the tool uses it. It is `7` by default, which gives time to find and remove a broken or malicious release before it reaches your repository:

```bash
Meziantou.Framework.DependencyScanning.Tool update --directory . --minimum-age 14
```

- `0` or a negative value disables the filter.
- For GitHub Actions, the age is the one of the commit of the tag, as GitHub does not give the date of a tag. An old commit can have a recent tag, so the age only tells that the code is not new.
- A version whose publication date is unknown is skipped, and reported on the standard error when it would have been used. Docker images are the exception, as registries do not expose publication dates.

## Choose the files and the types

`--dependency-type` restricts the types, as a list of names separated by spaces, `,` or `;`, in any case:

```bash
Meziantou.Framework.DependencyScanning.Tool update --directory . --dependency-type NuGet,DotNetSdk
```

`--files` replaces the files to scan with glob patterns, relative to the root folder. A pattern that starts with `!` excludes paths:

```bash
Meziantou.Framework.DependencyScanning.Tool list --directory . --files "src/**/*.csproj" --files "!src/legacy/**/*"
```

Without `--files`, the tool scans every file, including those in folders whose name starts with `.` such as `.github` and `.config`, except the content of `node_modules` and `.playwright/package` folders. When all the patterns are exclusions, they are added to this default: `--files "!src/legacy/**/*"` scans everything but this folder.

`--exclude-git-ignored-files` also skips the files and the folders that git ignores. See [Exclude the files ignored by git](04-ConfiguringTheScan.md#exclude-the-files-ignored-by-git) for the rules:

```bash
Meziantou.Framework.DependencyScanning.Tool list --directory . --exclude-git-ignored-files
```

## Lock files

`--update-lock-files` regenerates the lock files after the updates:

- for NuGet, it runs `dotnet restore --no-cache` on the projects that have a `packages.lock.json` file in the scanned folder. Folders that are symbolic links or junctions are not followed;
- for npm, it runs `npm install --no-audit` in the folder of the nearest `package-lock.json` file of each updated `package.json`, in its folder or in a parent folder, such as the root of an npm workspace;
- for GitHub Actions, it runs `gh actions-lock --no-narrow` at the root of the repository when an updated workflow or action belongs to a repository that has a `.github/workflows/actions.lock` file.

```bash
Meziantou.Framework.DependencyScanning.Tool update --directory . --update-lock-files
```

The parent folders are only searched up to the root of the Git repository that contains the scanned folder. When the scanned folder is not in a Git repository, the search stops at the scanned folder. So `--directory packages/app` updates the lock file at the root of the repository, but never runs a command outside of it.

The tool searches `dotnet`, `npm` and `gh` only in the absolute folders of the `PATH` environment variable, never in the current folder.

A command that fails or that is not installed is a failure: its output is written on the standard error, and the files stay updated.

Only use this option on repositories you trust: `dotnet restore` evaluates the MSBuild targets of the projects, and `npm install` runs the install scripts of the dependencies. Both execute code from the repository.

### GitHub Actions lock file

When a repository locks its workflows, the runner rejects a workflow whose `uses:` has no entry in `.github/workflows/actions.lock`. Updating `actions/checkout@v5` to `v6` without regenerating the lock file makes the workflow fail, so use `--update-lock-files` on these repositories.

- `gh actions-lock` regenerates the lock file. Install it with `gh extension install github/gh-actions-lock`, and sign in with `gh auth login`.
- The tool passes the workflows listed in the `workflows` section of the lock file to `gh actions-lock`, so the workflows that the repository has not locked yet stay unlocked.
- `--no-narrow` keeps the versions written by the update: `gh actions-lock` would otherwise rewrite a partial version such as `v6` to a full tag such as `v6.0.2`.
- A repository without `actions.lock` is left as is: the tool never creates the lock file.

## Options

| Option | Commands | Description |
| --- | --- | --- |
| `--directory <directory>` | `list`, `update` | The root folder. Defaults to the current folder |
| `--files <files>` | `list`, `update` | Glob patterns of the files to scan |
| `--dependency-type <types>` | `list`, `update` | The dependency types to include |
| `--exclude-git-ignored-files` | `list`, `update` | Exclude the files and the folders that git ignores |
| `--minimum-age <days>` | `list`, `update` | The minimum age of a version, in days. Defaults to 7 |
| `--allow-environment-variable <names>` | `list`, `update` | The [environment variables](#environment-variables-in-the-configuration-files) that the configuration files of the repository can use |
| `--upgradable` | `list` | Only list the dependencies that can be upgraded |
| `--format <Text\|Json>` | `list` | The output format |
| `--update-lock-files` | `update` | Regenerate the NuGet, npm and GitHub Actions lock files |

`Meziantou.Framework.DependencyScanning.Tool --help` and `--help` on each command show the same options.
