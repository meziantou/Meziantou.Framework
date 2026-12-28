---
title: Repository files
description: The Git submodules, Renovate presets and agent plugins declared in the configuration files of a repository.
---

## Git submodules

[GitSubmoduleDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.GitSubmoduleDependencyScanner) reads `.gitmodules`, and reports each submodule as [GitReference](cref:Meziantou.Framework.DependencyScanning.DependencyType.GitReference):

- The name is the `url` as written in `.gitmodules`, and the version is the commit recorded in the Git index.
- When the index cannot be read, for example in a source archive or a clone made with `--no-checkout`, the submodule is reported with a `null` version.
- On Windows, when the `.git` file of a worktree or of a submodule names a folder on a network share, the index is only read when the repository is on the same share. Otherwise, the version is `null`: scanning a folder does not connect to another server.
- The submodule `name`, `path` and `branch` are in [Dependency.Metadata](cref:Meziantou.Framework.DependencyScanning.Dependency.Metadata), as well as the `url`, which is resolved against `remote.origin.url` when it is relative (`../other.git`), and is `null` when a relative URL cannot be resolved.
- Updating the version checks out the commit in the submodule, whatever the `submodule.<name>.update` setting is, and adds it to the index of the repository. The new version cannot start with `-`, which git would read as an option. The update throws a [DependencyScannerException](cref:Meziantou.Framework.DependencyScanning.DependencyScannerException) when the folder of the submodule is not its own repository, for instance because the submodule could not be cloned.

## Renovate configuration

[RenovateExtendsDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.RenovateExtendsDependencyScanner) reads `renovate.json`, `renovate.jsonc`, `renovate.json5`, `.renovaterc`, `.renovaterc.json`, `.renovaterc.jsonc`, `.renovaterc.json5`, `renovaterc`, `renovaterc.json` and `renovaterc.json5`, at the root of the repository or in the `.github` or `.gitlab` folder.

- The presets of `extends`, at the root and in `packageRules`, are reported as [RenovateConfiguration](cref:Meziantou.Framework.DependencyScanning.DependencyType.RenovateConfiguration).
- A preset written `name#ref` is reported with the ref as its version; a preset without `#` has no version. The parameters of a preset are not part of the version: `github>owner/repo#v1(a, b)` has the version `v1`.
- `.json5` and `.jsonc` files are read as JSON with comments and trailing commas. JSON5-only syntax, such as unquoted property names or single-quoted strings, is not supported: such a file is [reported as invalid](../07-HandlingErrors.md#invalid-files).

## Agent plugins

[AgentPluginDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.AgentPluginDependencyScanner) reads the plugin marketplaces of Claude Code and GitHub Copilot, and their settings files:

- **Marketplaces** (`.claude-plugin/marketplace.json`, `.github/plugin/marketplace.json`): the plugins hosted in a Git repository (`github`, `url` and `git-subdir` sources, and `owner/repo#ref` or Git URL strings) are reported as [AgentPlugin](cref:Meziantou.Framework.DependencyScanning.DependencyType.AgentPlugin), and the plugins published to npm as [Npm](cref:Meziantou.Framework.DependencyScanning.DependencyType.Npm). The version of a Git source is its `sha` when there is one, and its `ref` otherwise.
- **Settings** (`.claude/settings.json`, `.github/copilot/settings.json` and their `settings.local.json` counterparts): the Git and URL marketplaces declared in `extraKnownMarketplaces` are reported as [AgentPluginMarketplace](cref:Meziantou.Framework.DependencyScanning.DependencyType.AgentPluginMarketplace).
- The plugins stored next to the marketplace and the local marketplaces are not reported.
- The plugin or marketplace name, the `ref`, the `path` and the npm `registry` are in [Dependency.Metadata](cref:Meziantou.Framework.DependencyScanning.Dependency.Metadata) under the `plugin`, `marketplace`, `ref`, `path` and `registry` keys.
