# Third-Party Notices

This project includes third-party software components. The original copyright
notices and the licenses under which the respective authors made such components
available are reproduced below.

---

## DiffEngine

- Project: DiffEngine
- Source: <https://github.com/VerifyTests/DiffEngine>
- License: <https://github.com/VerifyTests/DiffEngine/blob/main/license.txt>
- Commit: 7a2d20ccbae2582fb6b42d234ce723bf838b4370 (the last one the definitions were compared with)
- Files: `DiffTool.cs` and `DiffTools.cs`, based on the definitions of the diff tools of DiffEngine: their
  resolution order, executable names, install paths, launch arguments and binary extensions
- Differences kept on purpose: the tools that only DiffEngine supports are not included (Code Compare, Diffoniq,
  VisualDiffer and DiffEngineViewer); the options that only change the preferences of a tool are not used (read-only
  side, new window, editor settings); the text tools that do not compare images do not declare
  `.svg` or `.bin`; on macOS, Guiffy is started with `guiffy`, Vim with `vim` and Beyond Compare with `bcompare`;
  DeltaWalker does not declare `.html`, which is text; the image formats of Araxis Merge are the ones of its
  documentation, and its `compare` command is not searched for in `PATH`; and `TortoiseGitIDiff` gets `/left:` and
  `/right:`, as `TortoiseIDiff` does

```
MIT License

Copyright (c) .NET Foundation and Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
