# ZPAQ test files

The archives are created by [zpaq](https://github.com/zpaq/zpaq) 7.15, built on macOS on Arm64 with `c++ -O3 -Dunix -DNOJIT zpaq.cpp libzpaq.cpp`. zpaq is in the public domain. The reference decoder of the specification, `unzpaq206.cpp`, decodes all of them but the encrypted ones, which it does not support.

`Files` has generated files: text, something that looks like x86 code, a table with records of 12 bytes, noise, and an empty file. Their last write time in the archives is 2024-01-02 03:04:05 UTC. The commands run in this folder:

| Archive | Command |
| --- | --- |
| `level<n>.zpaq` | `zpaq a ../level<n>.zpaq *.* -m<n>` |
| `method<nn>.zpaq` | `zpaq a ../method<nn>.zpaq *.* -method <method>`, with the methods below |
| `streaming.zpaq` | `zpaq a ../streaming.zpaq *.* -method s0.1.4.0.3.15` |
| `encrypted.zpaq` | `zpaq a ../encrypted.zpaq *.* -m3 -key password` |

- `method00` to `method03`, LZ77 with codes of variable length, with and without the x86 filter: `x0.1.4.0.3.15`, `x0.5.4.0.3.15`, `x6.1.4.0.3.15`, `x6.5.4.0.3.15`.
- `method04` and `method05`, LZ77 aligned on bytes with a context model: `x0.2.5.0.3.15c0.0.511`, `x0.6.12.0.3.15c0.0.511i2`.
- `method06` to `method09`, BWT with a context model, with and without the x86 filter: `x0.3ci1`, `x0.7ci1`, `x5.3ci1`, `x5.7ci1`.
- `method10` and `method11`, context models: `x0.4ci1.1.2amst`, `x0.0w2c0.1010.255c256ci1.1.1a24.1.1mm16ts19t0`.

`components.zpaq` is a streaming archive whose model has the nine components of the specification. It is created by a program that calls `libzpaq::compress` with a configuration for each file.

`versions.zpaq` has three versions, created by three `zpaq a versions.zpaq a.txt b.txt c.txt dir -m1`:

1. `a.txt` (`first version`), `b.txt`, `dir/text.txt` (`Files/text.txt`) and the empty directory `dir/empty`, modified on 2024-01-02.
2. `a.txt` is `second version`, `b.txt` is deleted, `c.txt` is added, and a line is appended to `dir/text.txt`. They are modified on 2024-02-02.
3. `c.txt` is deleted, and the permissions of `a.txt` change from 644 to 600.

`part001.zpaq` to `part003.zpaq` have the same versions, one in each part (`zpaq a 'part???.zpaq' ...`). `encpart001.zpaq` to `encpart003.zpaq` are also encrypted (`-key password`). `index.zpaq` is the index of an archive that has only the first version (`-index index.zpaq`).
