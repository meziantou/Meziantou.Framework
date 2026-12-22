---
title: Supported file formats
description: The comment styles of the markers, by file type.
---

The tool supports multiple comment styles to work with various file types:

## Double Slash Comments (`//`)

Used in: `.cs`, `.js`, `.ts`, `.json`, `.json5`, `.less`, `.scss`

````csharp
// ref:file.txt
// endref
````

## Slash-Star Comments (`/* */`)

Used in: `.cs`, `.css`, `.js`, `.ts`, `.less`, `.scss`

````css
/* ref:file.txt */
/* endref */
````

## HTML/XML Comments (`<!-- -->`)

Used in: `.htm`, `.html`, `.xml`, `.md`

````html
<!-- ref:file.txt -->
<!-- endref -->
````

## Hash Comments (`#`)

Used in: `.sh`, `.yaml`, `.yml`, `.editorconfig`, `dockerfile`

````bash
# ref:file.txt
# endref
````

## SQL Comments (`--`)

Used in: `.sql`

````sql
-- ref:file.txt
-- endref
````

## Semicolon Comments (`;`)

Used in: `.ini`

````ini
; ref:file.txt
; endref
````

## C# Regions (`#region`/`#endregion`)

Used in: `.cs`

````csharp
#region ref:file.txt
#endregion
````

The referenced file can contain regions, when each `#region` has its `#endregion`.

## C# XML Documentation Comments (`///`)

Used in: `.cs`

````csharp
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="file.cs" />
````

See [C# XML Documentation Comments](05-XmlDocumentation.md).

## Mixed Format Support

For files without a specific extension or generic text files, the tool attempts to match any of the supported comment styles.
