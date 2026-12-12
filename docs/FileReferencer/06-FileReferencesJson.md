---
title: FileReferences.json
description: Create or update entire files from local or remote files.
---

You can also define references in a `FileReferences.json` file to automatically create or update entire files:

````json
{
  "references": {
    "LICENSE.txt": {
      "ref": "https://raw.githubusercontent.com/user/repo/main/LICENSE.txt"
    },
    "local-copy.txt": {
      "ref": "./source/file.txt"
    }
  }
}
````

The paths are relative to the folder of the `FileReferences.json` file. The files are copied as-is: the
[options of the markers](03-ReferenceOptions.md) do not apply.

When a file cannot be read, downloaded or written, the tool reports an error, keeps the existing file, processes the other
references, and exits with a non-zero exit code. It also reports an error when `FileReferences.json` is not valid.
