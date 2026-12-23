---
title: CI pipelines
description: The actions, images, tasks, templates and resources found in GitHub Actions workflows and Azure Pipelines.
---

## GitHub Actions

[GitHubActionsScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.GitHubActionsScanner) reads the workflows of `.github/workflows`, and the action metadata files (`action.yml`, `action.yaml`) anywhere in the repository.

- `uses: owner/repo@ref` is reported as [GitHubActions](cref:Meziantou.Framework.DependencyScanning.DependencyType.GitHubActions): the name is the part before `@`, and the version the ref.
- `uses: docker://image:tag`, the job `container` and `services`, and the `image` of a Docker container action are reported as [DockerImage](cref:Meziantou.Framework.DependencyScanning.DependencyType.DockerImage). See [Containers](04-Containers.md#image-names-and-versions).
- Local actions and reusable workflows (`uses: ./...`, and `uses: $/...`, which is resolved at the running commit) are not reported.

## GitHub Actions lock file

[GitHubActionsLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.GitHubActionsLockFileDependencyScanner) reads `.github/workflows/actions.lock`, the lock file written by `gh actions-lock` (schema versions 0.0.1 to 0.0.3). It reports the entries of its `dependencies` section, which are the actions used by the workflows and the actions these actions use:

- The key of an entry, `owner/repo@ref`, gives the name and the version. The version is the ref as written in `uses:`, so it can be a tag, a branch or a commit.
- The `commit`, `ref`, `hostname`, `owner_id` and `repo_id` values of the entry are in [Dependency.Metadata](cref:Meziantou.Framework.DependencyScanning.Dependency.Metadata) under the `commit`, `ref`, `hostname`, `ownerId` and `repoId` keys. `commit` is the resolved commit as written (`sha1-...` or `sha256-...`), and `ref` is the tag or the branch this commit was resolved from.
- The entries are not updatable, as they record the commit and the identity of the repository. The command-line tool regenerates the lock file with `gh actions-lock` after it updates the workflows. See [GitHub Actions lock file](../09-CommandLineTool.md#github-actions-lock-file).

## Azure Pipelines

[AzureDevOpsScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.AzureDevOpsScanner) reads the `.yml` and `.yaml` files:

| Written as | Reported as |
| --- | --- |
| `pool.vmImage` | [AzureDevOpsVMPool](cref:Meziantou.Framework.DependencyScanning.DependencyType.AzureDevOpsVMPool), with the image as the version |
| `task: Name@Version` | [AzureDevOpsTask](cref:Meziantou.Framework.DependencyScanning.DependencyType.AzureDevOpsTask) |
| `template: path@repository`, from steps, jobs, stages, `extends` and `variables` | [AzureDevOpsTemplate](cref:Meziantou.Framework.DependencyScanning.DependencyType.AzureDevOpsTemplate) |
| `git`, `github`, `githubenterprise` and `bitbucket` repository resources | [GitReference](cref:Meziantou.Framework.DependencyScanning.DependencyType.GitReference) |
| `npm` and [NuGet](cref:Meziantou.Framework.DependencyScanning.DependencyType.NuGet) package resources | [Npm](cref:Meziantou.Framework.DependencyScanning.DependencyType.Npm), [NuGet](cref:Meziantou.Framework.DependencyScanning.DependencyType.NuGet) |
| Container resources, and the job `container` and `services` | [DockerImage](cref:Meziantou.Framework.DependencyScanning.DependencyType.DockerImage) |

- Deployment job lifecycle hooks are scanned too.
- The name of a package resource is reported as written (`<repository>/<package>` on GitHub Packages), and its `package` alias, `connection` and `type` are in [Dependency.Metadata](cref:Meziantou.Framework.DependencyScanning.Dependency.Metadata).
- A job `container` or `services` entry that names a container resource is not reported again. As the resource may be declared in another file, for example the pipeline that includes a template, a job `container` or `services` value is only reported when it is certainly an image: it has a tag, a digest or a `/`.
- The elements and the properties inserted by a template expression (`- ${{ if ... }}:`, `${{ else }}:`, `- ${{ each ... }}:`) are scanned, whatever the condition is. When each branch sets another version, one dependency is reported per version. The values of a branch stay together: when the branches of a repository or a package resource set both the name and the version, each name is reported with the version of its branch.
- The stages, jobs, steps and pool given to a template in its `parameters` are scanned, as are the default values of the parameters whose type is `step`, `stepList`, `job`, `jobList`, `deployment`, `deploymentList`, `stage` or `stageList`.
- A name that is only an expression, such as `template: ${{ parameters.template }}`, is not reported. A version that contains an expression, such as `vmImage: $(image)` or `task: Name@${{ parameters.version }}`, is reported as written, with a `null` [ResolvedVersion](cref:Meziantou.Framework.DependencyScanning.Dependency.ResolvedVersion) and a location that is not updatable.
- Pipeline resources (`resources.pipelines`) are not reported.
