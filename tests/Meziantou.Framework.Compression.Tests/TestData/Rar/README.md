# RAR test files

Only the `rar` tool of RARLAB creates RAR archives. The files of this folder come from it, directly or through the test suites of other RAR readers.

## Generated files

`generated-*` files are created by [`eng/compression/generate-rar-fixtures.cs`](../../../../eng/compression/generate-rar-fixtures.cs), which has the content of the files and the switches of `rar` for each archive:

- `generated-rar2-*`: `rar` 2.90 for Linux.
- `generated-rar4-*`: `rar` 6.24, the last version that creates RAR 4.x archives.
- `generated-rar5-*`: `rar` 7.30.

```shell
dotnet run eng/compression/generate-rar-fixtures.cs -- --accept-rar-license
```

The script runs on macOS on Arm64. It creates the archives that do not exist, and rewrites `expected.json`: to change an archive, delete its file first. `rar` is a trial version, so read [its license](https://www.rarlab.com/license.htm) before you use it. The CI does not run the script.

`rar` 2.90 is a 32-bit program for Linux on x86. For the `generated-rar2-*` files, the script writes a package that has the program, the files to compress and the commands:

```shell
dotnet run eng/compression/generate-rar-fixtures.cs -- --accept-rar-license --rar2-package rar2.tar.gz
```

Extract it on Linux x64 or WSL, and run its `generate.sh`. `LIB32` is the folder of the 32-bit C library: the package `libc6-i386` of Debian and Ubuntu has it, and can be extracted with `dpkg-deb -x` instead of being installed. Then copy the archives of `rar2/output` to this folder, and run the first command to update `expected.json`.

```shell
tar -xpzf rar2.tar.gz
LIB32=/usr/lib32 sh rar2/generate.sh
```

The password of the encrypted archives is `password`. In `generated-rar4-encrypted.rar` and `generated-rar5-encrypted.rar`, `a.txt` is not encrypted, and the password of `d.txt` is `password2`.

## Copied files

These files have something that the versions of `rar` above cannot create. They are copied unchanged (the libarchive files are uudecoded); only their names are changed. None has a password.

- `libarchive-*`: [libarchive](https://github.com/libarchive/libarchive), commit [`e45f868d3da2b2bf104ae85bc1783e1eeb4ac940`](https://github.com/libarchive/libarchive/tree/e45f868d3da2b2bf104ae85bc1783e1eeb4ac940/libarchive/test), file `libarchive/test/test_read_format_<name>.rar.uu` where `<name>` is the name of the file without the prefix, with `-` replaced by `_`. BSD-2-Clause license, see [LICENSE-libarchive.txt](LICENSE-libarchive.txt).
- `rarfile-*`: [rarfile](https://github.com/markokr/rarfile), commit [`d2f7df6fc843dae356fd6b0a85971dc36fd6e757`](https://github.com/markokr/rarfile/tree/d2f7df6fc843dae356fd6b0a85971dc36fd6e757/test/files), file `test/files/<name>.rar` where `<name>` is the name of the file without the prefix. ISC license, see [LICENSE-rarfile.txt](LICENSE-rarfile.txt).

| File | Source | Why it is not generated |
| ---- | ------ | ----------------------- |
| `libarchive-rar-noeof.rar` | [libarchive `test_read_format_rar_noeof.rar.uu`](https://github.com/libarchive/libarchive/blob/e45f868d3da2b2bf104ae85bc1783e1eeb4ac940/libarchive/test/test_read_format_rar_noeof.rar.uu) | No end header: `rar` always writes one |
| `libarchive-rar-unicode.rar` | [libarchive `test_read_format_rar_unicode.rar.uu`](https://github.com/libarchive/libarchive/blob/e45f868d3da2b2bf104ae85bc1783e1eeb4ac940/libarchive/test/test_read_format_rar_unicode.rar.uu) | Entries of Windows and Unix in the same archive, with Japanese names |
| `libarchive-rar-windows.rar` | [libarchive `test_read_format_rar_windows.rar.uu`](https://github.com/libarchive/libarchive/blob/e45f868d3da2b2bf104ae85bc1783e1eeb4ac940/libarchive/test/test_read_format_rar_windows.rar.uu) | Created on Windows |
| `libarchive-rar3-lowdist-reset.rar` | [libarchive `test_read_format_rar3_lowdist_reset.rar.uu`](https://github.com/libarchive/libarchive/blob/e45f868d3da2b2bf104ae85bc1783e1eeb4ac940/libarchive/test/test_read_format_rar3_lowdist_reset.rar.uu) | Data made by the authors of libarchive for a rare state of the decoder |
| `libarchive-rar5-arm.rar` | [libarchive `test_read_format_rar5_arm.rar.uu`](https://github.com/libarchive/libarchive/blob/e45f868d3da2b2bf104ae85bc1783e1eeb4ac940/libarchive/test/test_read_format_rar5_arm.rar.uu) | ARM filter: `rar` 6.24 and 7.30 do not write it anymore, even for the same input file |
| `libarchive-rar5-fileattr.rar` | [libarchive `test_read_format_rar5_fileattr.rar.uu`](https://github.com/libarchive/libarchive/blob/e45f868d3da2b2bf104ae85bc1783e1eeb4ac940/libarchive/test/test_read_format_rar5_fileattr.rar.uu) | Windows attributes |
| `libarchive-rar5-unicode.rar` | [libarchive `test_read_format_rar5_unicode.rar.uu`](https://github.com/libarchive/libarchive/blob/e45f868d3da2b2bf104ae85bc1783e1eeb4ac940/libarchive/test/test_read_format_rar5_unicode.rar.uu) | Hard link and symbolic link of Windows |
| `libarchive-rar5-win32.rar` | [libarchive `test_read_format_rar5_win32.rar.uu`](https://github.com/libarchive/libarchive/blob/e45f868d3da2b2bf104ae85bc1783e1eeb4ac940/libarchive/test/test_read_format_rar5_win32.rar.uu) | Created on Windows |
| `rarfile-rar15-comment.rar` | [rarfile `rar15-comment.rar`](https://github.com/markokr/rarfile/blob/d2f7df6fc843dae356fd6b0a85971dc36fd6e757/test/files/rar15-comment.rar) | RAR 1.5 comment: `rar` 6.24 cannot create this format |
| `rarfile-rar5-symlink-win.rar` | [rarfile `rar5-symlink-win.rar`](https://github.com/markokr/rarfile/blob/d2f7df6fc843dae356fd6b0a85971dc36fd6e757/test/files/rar5-symlink-win.rar) | Symbolic links and junctions of Windows |
| `rarfile-unicode.rar` | [rarfile `unicode.rar`](https://github.com/markokr/rarfile/blob/d2f7df6fc843dae356fd6b0a85971dc36fd6e757/test/files/unicode.rar) | RAR 4.x name with characters outside the Basic Multilingual Plane, which `rar` 6.24 for macOS truncates |

## Expected results

`expected.json` is the output of `unrar lta` (unrar 7.30, `TZ=UTC`) for each archive (the first volume of a multi-volume archive), and the SHA-256 of the files `unrar x -ver` extracts. The script above writes it, for the copied files too.
