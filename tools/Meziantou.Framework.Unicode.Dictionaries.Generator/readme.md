# Meziantou.Framework.Unicode.Dictionaries.Generator

Generates the word lists embedded in `src/Meziantou.Framework.Unicode.Dictionaries`:

- `Data/*.dict`: the word lists of `data/brkitr/dictionaries/` of the ICU data release (`icu4c-<version>-data.zip` of
  the release of unicode-org/icu): `cjdict.txt` (Chinese and Japanese), `thaidict.txt`, `laodict.txt`,
  `khmerdict.txt` and `burmesedict.txt`, one embedded resource per list.
- `IcuWordDictionary.g.cs`: the version of ICU.
- `THIRD-PARTY-NOTICES.md`: the version line, and the licenses, copied from the sections of the `LICENSE` file of the same
  release that apply to the package (`IcuLicense.cs`). The run fails when a section is missing, or when the file has a
  section for a word list that the generator does not know.

The release is pinned in `data-versions.json` (version, SHA-256 of the archive and of the license). They are downloaded once into
`artifacts/unicode-dictionaries` (ignored by git).

## How the word lists are compiled

A list is read as `gendict` reads it (a word, then optionally white space and its value; `#` starts a comment) and
compiled into a trie (the formats are described by the constructor of `IcuWordDictionary`). As in the build of ICU
(`icu4c/source/data/BUILDRULES.py`), `cjdict.txt` keeps the UTF-16 code units of the words and their values (the costs
of the Chinese and Japanese segmentation), and the other lists have byte letters: a letter is the offset of the
character from the start of the block of the script (`gendict --transform offset-0x0e00` for Thai), U+200C is 0xFE and
U+200D is 0xFF.

The runtime reads a file in place, from the memory of the assembly, so the files are not compressed:

- `cjdict.dict` is a trie in breadth-first order, in arrays: a block of bits per 64 nodes (has children, ends a word)
  with the ranks of the blocks, the first child of each node that has children (16-bit offsets from a 32-bit base per
  64 nodes), the letters, and a value per word.
- The other lists are minimized tries (DAWGs: the nodes that end the same words are merged), written as records in
  depth-first order: a record has its letters and the offsets of its children, and the nodes with one child and one
  parent are chains of letters. This takes a quarter to a third of the size of a trie in arrays for these lists.

The generator prints the size of each file, and its size once compressed with Deflate (as in the package). It reads
every word back through the runtime (`IcuWordDictionary`) with its value; any difference fails the run (exit code 3). A
file is only rewritten when its content changes.

## Usage

```
dotnet run --project tools/Meziantou.Framework.Unicode.Dictionaries.Generator [-- --update]
```

- `--update`: moves the pin to the latest release of ICU before generating.

The exit code is 0 when the files are up to date, 1 when they were updated, and another value on failure. The weekly
workflow `.github/workflows/update-unicode-dictionaries.yml` runs it with `--update` and opens a pull request.

The dictionary break engines (`IcuCjkBreakEngine`, `IcuComplexContextBreakEngine`) are manual ports of
`icu4c/source/common/dictbe.cpp`: a new release of ICU may need their changes to be ported. The corpus of
`tests/Meziantou.Framework.JavaScriptEngine.Tests/Corpus/SegmenterV8.jsonl` (recorded with V8) checks them.
