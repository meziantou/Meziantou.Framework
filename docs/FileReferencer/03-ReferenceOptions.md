---
title: Reference options
description: Select the lines to insert, and set their indentation and line endings.
---

You can customize how references are inserted using options after the reference path:

````csharp
// ref:https://example.com/file.txt;indent=false;eol=lf
// endref
````

Available options:
- `indent=false` - Disable automatic indentation matching
- `eol=lf|crlf|cr|auto|as-is` - Control line ending format
  - `lf` - Line Feed (Unix/Linux)
  - `crlf` - Carriage Return + Line Feed (Windows)
  - `cr` - Carriage Return
  - `auto` - Match the line endings of the current file (default)
  - `as-is` - Keep the line endings of the referenced file
- `trim-final-lines=false` - Keep the empty lines at the end of the referenced content
- `lines=12-14` or `lines=12` - Only include the specified lines (inclusive, 1-based)
- `region=Name` - Only include the content of the named region (see [Markdown code snippets](04-MarkdownSnippets.md))
- `dedent=true` - Remove the leading whitespace common to all the included lines, while preserving relative indentation
- `format=md-fenced-code-block` - Wrap the content in a Markdown fenced code block (see [Markdown code snippets](04-MarkdownSnippets.md))
- `language=csharp` - Set the language of the fenced code block (default: inferred from the file extension; `none` to omit it)
- `source-link=auto|<url>` - Add a `[source code](...)` link after the content (see [Markdown code snippets](04-MarkdownSnippets.md))

If a reference is invalid (e.g. missing local file, download failure, unknown option, invalid option value, out-of-bounds line range, missing or ambiguous region, unresolvable source link), the tool reports an error, leaves the existing content of this reference unchanged, and exits with a non-zero exit code.
