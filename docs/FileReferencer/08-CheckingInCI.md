---
title: Checking references in CI
description: Check that the references are up to date without modifying the files, and select the files to process.
---

Use `--check` to verify that all references are up to date without modifying any file:

````bash
Meziantou.FileReferencer . --check
````

Each file that would be modified is reported on the standard error, including the files defined in `FileReferences.json` that are missing or have a different content. The tool exits with a non-zero exit code if a file is not up to date, if a reference is invalid, or if a path of the command line does not exist.

A file that references an outdated file is reported too, because its content will change once the referenced file is updated.

Before you run the tool on the pull requests of other people, see [Files the tool can read and write](02-GettingStarted.md#files-the-tool-can-read-and-write).

## Process only the files tracked by Git

Use `--git-tracked-only` to only process the files tracked by Git (committed or staged). Untracked and ignored files, such as build outputs or `node_modules`, are skipped:

````bash
Meziantou.FileReferencer . --git-tracked-only
````

The files are listed using `git ls-files`, so `git` must be in a folder of the `PATH` environment variable. The relative folders of `PATH` and the current folder are not searched. If a path is not in a Git repository, the tool reports an error and exits with a non-zero exit code. Files inside submodules are not processed, unless the path is inside the submodule.

## Exclude files

Use `--exclude` to skip files and folders. The option can be specified multiple times. Patterns use the `.gitignore` syntax and are matched against the path relative to the current directory:

````bash
# Skip a file whose comments look like references
Meziantou.FileReferencer . --check --exclude tests/data/public_suffix_list.dat

# Skip a file name or a folder at any depth
Meziantou.FileReferencer . --exclude "*.dat" --exclude node_modules/
````

- A pattern without a `/` (or with only a trailing `/`) matches at any depth, e.g. `*.dat` or `node_modules/`.
- A pattern containing a `/` is anchored to the current directory, e.g. `tests/data/list.dat` or `/build`.
- Excluding a folder excludes all its content. Excluded folders are not enumerated.
- A pattern starting with `!` includes again the paths excluded by a previous pattern.
- Exclusions also apply to the files given explicitly on the command line and to `--git-tracked-only`, e.g. `Meziantou.FileReferencer . --check --git-tracked-only --exclude public_suffix_list.dat`.

## Large repositories

Use `--git-tracked-only` and `--exclude` to avoid scanning build outputs and other irrelevant files.
