---
title: Introduction
description: A command-line tool that copies files and code snippets into your files, and keeps the copies up to date.
---

`Meziantou.FileReferencer` is a .NET tool that inserts the content of other files into your files. You write a marker with the path or the URL of a file, and the tool inserts the content after it. Run it again when the file changes to refresh the copy.

## What you can do with it

- **Share files between repositories**: reference a license, an `.editorconfig` or a script by URL. See [Getting started](02-GettingStarted.md).
- **Publish tested code examples**: copy a region of a test or of a sample project into a Markdown file. See [Markdown code snippets](04-MarkdownSnippets.md).
- **Document your API with tested code**: do the same in the `///` comments of C# files. See [C# XML documentation comments](05-XmlDocumentation.md).
- **Copy entire files**: list them in a `FileReferences.json` file. See [FileReferences.json](06-FileReferencesJson.md).
- **Check in CI that everything is up to date**: see [Checking references in CI](08-CheckingInCI.md).
- **Update versioned references**: see [Updating references with Renovate](09-Renovate.md).

## How it works

The markers are comments of the file that contains them, so the file stays valid. The tool replaces everything between the start marker and the end marker, and changes nothing else. It does not write a file whose content does not change.

The tool handles most comment styles. See [Supported file formats](07-SupportedFileFormats.md).

## Next steps

- [Getting started](02-GettingStarted.md): install the tool and insert your first file.
- [Files the tool can read and write](02-GettingStarted.md#files-the-tool-can-read-and-write): what to know before you run the tool on a repository that you do not control.
- [Command reference](10-CommandReference.md): the arguments and the options of the tool.
