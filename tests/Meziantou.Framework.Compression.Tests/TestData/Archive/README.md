# Archive test data

Files for the format detection of `ArchiveFile` and `ArchiveReader`, and for the tar support. They were made on macOS
with the tools listed below, from a directory with `hello.txt` (16 bytes), `docs/lines.txt` (400 lines),
`docs/sub/nested.txt` and the symbolic link `link-to-hello` to `hello.txt`, the files dated 2024-01-02 03:04:05 local time.

| File | Command |
| --- | --- |
| `sample.tar` | `COPYFILE_DISABLE=1 bsdtar --no-mac-metadata --no-xattrs --no-fflags --format pax -cf sample.tar hello.txt docs link-to-hello` (libarchive 3.7) |
| `sample.tar.gz` | `gzip -9` |
| `sample.tar.bz2` | `bzip2 -9` |
| `sample.tar.xz` | `xz -6` (xz 5.8) |
| `sample.tar.lzma` | `xz --format=lzma` |
| `sample.tar.lz` | the same `bsdtar` command with `--lzip` |
| `sample.tar.zst` | `zstd -19` |
| `sample.tar.Z` | `compress` (macOS) |
| `traversal.tar` | Python `tarfile`: `ok.txt`, then `../evil.txt` |
| `symlink-escape.tar` | Python `tarfile`: a symbolic link to `../../etc/passwd` |
| `symlink-chain.tar` | Python `tarfile`: the links `b` to `.` and `a` to `b/..`, then the file `a/evil.txt`, which `a` would put next to the destination directory |
| `hardlink.tar` | Python `tarfile`, GNU format: `original.txt` and the hard link `copy.txt` |
| `hello.txt.gz` | Python `gzip.compress`: a gzip file that is not a tar archive |
| `empty.tar` | `tar --format=gnu -cf empty.tar -T /dev/null` (GNU tar 1.35): an archive without entries, 10,240 zeros |
| `sparse-gnu.tar` | GNU tar 1.35, `--format=gnu`: see below |
| `sparse-pax-0.0.tar`, `sparse-pax-0.1.tar`, `sparse-pax-1.0.tar` | GNU tar 1.35, `--format=posix --sparse-version=0.0` (`0.1`, `1.0`) `--pax-option=delete=atime,delete=ctime`: see below |

## Sparse files

The `sparse-*.tar` files were made in a `debian:stable-slim` container with the options of the table and
`--sparse --hole-detection=raw --owner=user:1000 --group=group:1000 --mode=644 -b1`, from these files, dated
2024-01-02 03:04:05 UTC. The bytes that are not listed are zeros:

| File | Length | Content |
| --- | --- | --- |
| `sparse.bin` | 200,000 | `first segment` at 65,536 and `second segment` at 131,072 |
| `hole.bin` | 65,536 | no data |
| `many.bin` | 100,000 | 26 segments, `segment 00` to `segment 25`, each 1,024 bytes after the start of the previous one: the map needs an extension record in the GNU format |
| `after.txt` | 23 | text, not sparse |
