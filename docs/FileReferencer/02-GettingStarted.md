---
title: Getting started
description: Install the tool, add a reference to a file, and update it.
---

## Install the tool

Install it as a global tool:

<InstallDotnetTool Id="Meziantou.FileReferencer" />

## Add a reference

Write a start marker and an end marker in comments. The reference is a path relative to the file that contains it:

````csharp
// ref:./shared/config.json
// endref
````

or an HTTP or HTTPS URL:

````csharp
// ref:https://example.com/LICENSE.txt
// endref
````

The long forms `reference:` and `endreference` work too.

## Run the tool

Run the tool on a file or on a folder:

````bash
# Update a single file
Meziantou.FileReferencer myfile.cs

# Update all the files of a folder and of its subfolders
Meziantou.FileReferencer ./src

# Do not update the subfolders
Meziantou.FileReferencer ./src --recurse false
````

The tool inserts the content of the file between the markers:

````csharp
// ref:https://example.com/LICENSE.txt
MIT License
...
// endref
````

## Errors

When a reference is invalid, for instance when the file does not exist or cannot be downloaded, or when an option has an
invalid value, the tool reports an error, leaves the existing content of this reference unchanged, and exits with a
non-zero exit code.

## Files on GitHub

The tool authenticates the HTTPS downloads from `github.com` and `raw.githubusercontent.com`, so it can read private
repositories. It uses the token of the `GH_TOKEN` environment variable, or the one of the GitHub CLI (`gh auth token`)
when the variable is not set. It downloads public files without a token.

## Next steps

- [Reference options](03-ReferenceOptions.md): select lines, change the indentation or the line endings.
- [Checking references in CI](08-CheckingInCI.md): fail the build when a reference is not up to date.
