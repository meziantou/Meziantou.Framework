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

Every comment that starts with `ref:` or `reference:` is a start marker, even when you did not write it for this tool, such as `# ref: https://example.com/docs`. The tool reports an error when such a comment has no end marker before the next start marker, and does not change the lines that follow it. Reword the comment, or [exclude the file](08-CheckingInCI.md#exclude-files).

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

## References between updated files

A referenced file can contain references too. The tool updates it first, so one run is enough to update all the files. The tool reports an error when the content of a reference depends on itself, directly or through other files.

The inserted content cannot contain a marker that uses the comment style of the file it is inserted in, because the tool could not find the end of the reference the next time. For instance, you cannot insert a whole YAML file that contains references into another YAML file. The tool reports an error in this case. Use the [`lines` or `region` options](03-ReferenceOptions.md) to insert the lines between the markers.

## Files the tool can read and write

The markers and the `FileReferences.json` files choose the files that the tool reads and writes. To run the tool on a repository that you do not control, or on a pull request, you must know what they can do:

- **Write**: the tool only writes files in the Git repository that contains the file with the reference. Outside a Git repository, it only writes files in the folder given on the command line, or in the folder of the file given on the command line.
- **Read**: the references can only read the files of the same Git repository. Outside a Git repository, they can read any file that you can read.
- **Links**: the tool checks the target of the symbolic links, so a link cannot give access to another folder. When it lists the files of a folder, it does not follow the links to other folders.
- **Git**: the tool never reads or writes the files of a `.git` folder.
- **Network**: the tool downloads any HTTP or HTTPS URL that a reference contains, including the URLs of your local network.

The tool reports an error when a reference needs another file. Use `--root` to choose the folder that contains the files the tool can read and write:

````bash
# The files of ./repo can use the files of the other folders of the current directory
Meziantou.FileReferencer ./repo --root .
````

## Encoding

The tool reads a file as UTF-8, unless it starts with a UTF-16 or UTF-32 byte order mark, and keeps its encoding. When a file to update contains bytes that are not valid in this encoding, such as a Windows-1252 file with accented characters, the tool reports an error and does not modify the file. Convert the file to UTF-8 to update it.

## Errors

When a reference is invalid, for instance when the file does not exist or cannot be downloaded, or when an option is unknown or has an invalid value, the tool reports an error, leaves the existing content of this reference unchanged, and exits with a non-zero exit code.

The tool also reports an error for a path of the command line that does not exist, a file that cannot be read or written, and a folder that cannot be listed. It still processes the other files.

## Files on GitHub

The tool authenticates the HTTPS downloads from `github.com` and `raw.githubusercontent.com`, so it can read private repositories. It uses the token of the `GH_TOKEN` environment variable, or the one of the GitHub CLI (`gh auth token`) when the variable is not set. It searches `gh` only in the absolute folders of the `PATH` environment variable. It downloads public files without a token.

## Next steps

- [Reference options](03-ReferenceOptions.md): select lines, change the indentation or the line endings.
- [Checking references in CI](08-CheckingInCI.md): fail the build when a reference is not up to date.
