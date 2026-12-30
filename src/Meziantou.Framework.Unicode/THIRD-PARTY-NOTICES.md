# Third-Party Notices

This project includes data derived from third-party sources. The original copyright
notices and the licenses under which the respective authors made such data
available are reproduced below.

---

## Unicode Character Database

- Project: Unicode Character Database 18.0.0
- Source: <https://www.unicode.org/Public/18.0.0/>
- License: <https://www.unicode.org/license.txt>

The tables of this package (`*.g.cs`) are generated from the data files of
the Unicode Character Database, of the Unicode security mechanisms and of Unicode IDNA Compatibility
Processing by `tools/Meziantou.Framework.Unicode.Generator`. The algorithms are written from the Unicode
Standard Annexes #9, #14, #15, #24 and #29 and the Unicode Technical Standards #39 and #46.

```
UNICODE LICENSE V3

COPYRIGHT AND PERMISSION NOTICE

Copyright © 1991-2026 Unicode, Inc.

NOTICE TO USER: Carefully read the following legal agreement. BY
DOWNLOADING, INSTALLING, COPYING OR OTHERWISE USING DATA FILES, AND/OR
SOFTWARE, YOU UNEQUIVOCALLY ACCEPT, AND AGREE TO BE BOUND BY, ALL OF THE
TERMS AND CONDITIONS OF THIS AGREEMENT. IF YOU DO NOT AGREE, DO NOT
DOWNLOAD, INSTALL, COPY, DISTRIBUTE OR USE THE DATA FILES OR SOFTWARE.

Permission is hereby granted, free of charge, to any person obtaining a
copy of data files and any associated documentation (the "Data Files") or
software and any associated documentation (the "Software") to deal in the
Data Files or Software without restriction, including without limitation
the rights to use, copy, modify, merge, publish, distribute, and/or sell
copies of the Data Files or Software, and to permit persons to whom the
Data Files or Software are furnished to do so, provided that either (a)
this copyright and permission notice appear with all copies of the Data
Files or Software, or (b) this copyright and permission notice appear in
associated Documentation.

THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF
THIRD PARTY RIGHTS.

IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS NOTICE
BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR CONSEQUENTIAL DAMAGES,
OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS,
WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION,
ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THE DATA
FILES OR SOFTWARE.

Except as contained in this notice, the name of a copyright holder shall
not be used in advertising or otherwise to promote the sale, use or other
dealings in these Data Files or Software without prior written
authorization of the copyright holder.
```

---

## Android hyphenation (Minikin)

- Project: Minikin, the text layout library of the Android Open Source Project, as used by Chromium
- Source: <https://android.googlesource.com/platform/frameworks/minikin/> (`libs/minikin/Hyphenator.cpp`), and
  `third_party/blink/renderer/platform/text/hyphenation/hyphenator_aosp.cc` of <https://chromium.googlesource.com/chromium/src/>
- License: Apache License, Version 2.0 (<http://www.apache.org/licenses/LICENSE-2.0>)
- Used for: the lookup of the patterns in a compiled hyphenation dictionary (`CompiledHyphenator.cs`). It has been rewritten
  in C#, with another format of the dictionaries, and does not break a word before a character that extends a grapheme cluster.

```
Copyright (C) 2015 The Android Open Source Project

Licensed under the Apache License, Version 2.0 (the "License");
you may not use this file except in compliance with the License.
You may obtain a copy of the License at

     http://www.apache.org/licenses/LICENSE-2.0

Unless required by applicable law or agreed to in writing, software
distributed under the License is distributed on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
See the License for the specific language governing permissions and
limitations under the License.
```
