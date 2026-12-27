# Meziantou.Framework.Fonts

The OpenType font reader and the text shaper shared by `Meziantou.Framework.Imaging` (which draws text),
`Meziantou.Framework.WebPlatform` (which lays out HTML, SVG and MathML text) and `Meziantou.Framework.Pdf` (which embeds
fonts): TrueType, CFF and CFF2 outlines, WOFF and WOFF2, PostScript Type 1 fonts, variable fonts, color fonts (COLR, CPAL, sbix, CBDT, SVG), BASE
baselines, the shaping of complex scripts and of the fonts of Apple Advanced Typography, and the subsetting of TrueType
and CFF outlines (`FontSubsetter`), which turns the instances of variable fonts into static fonts (`GlyfInstanceWriter`, `Cff2InstanceWriter`).

These instructions complete the repository-level `AGENTS.md`.

## Hard constraints

- **The public API is what the packages that use the code need.** A type is `public` when `Meziantou.Framework.Imaging`,
  `Meziantou.Framework.WebPlatform`, `Meziantou.Framework.WebPlatform.Imaging` or `Meziantou.Framework.Pdf` uses it
  (`FontSubsetter` for the font subsets of PDF, `CffFont` and `TrueTypeGlyphOutlines` for the font programs its renderer
  draws), and everything else stays `internal` (the tests, the fuzzing and the benchmarks see it through
  `InternalsVisibleTo`). The packages that use internal types are released together with this package;
  `Meziantou.Framework.Pdf` uses the public API only and has a normal dependency, so do not give it access to the
  internals again. Every public member is documented (`DisableDocumentationWarnings` is
  `false`), and the public API is recorded in `ref/` by the build. The one exception is the AFM reader
  (`AfmFontMetrics` and the `Afm*` types it returns): it is a standalone reader of font metrics, public so that
  applications (PDF writers, text measurement) can read AFM files; `Meziantou.Framework.Pdf` reads the metrics of the
  standard fonts with `AfmFontMetrics.GetStandardFont`. `FontLoader.LoadType1` is public for the same reason: it is
  how an application gives the AFM file of a Type 1 font (its kerning and metrics), which `FontLoader.Load` has no
  room for.
- `DeterministicAngle` (`Infrastructure/`) and `FontTags` are compiled into `Meziantou.Framework.Imaging`
  too, in its namespace (`MEZIANTOU_FRAMEWORK_IMAGING`): they are helpers, not font API, and stay internal to both
  assemblies. WebPlatform has its own tag constants (`OpenTypeTag`).
- **The code depends on nothing of the packages that use it.** Its dependencies are `Meziantou.Framework.Unicode` and
  `Meziantou.Framework.Hashing` (the Adler-32 checksum of WOFF tables).
  What it needs from its caller is a `FontEnvironment`: the `FontResourceLimits`, and a `FontAllocator` for the
  temporary buffers (the allocation scopes of Imaging). It throws its own exceptions
  (`InvalidFontException`, `UnsupportedFontFeatureException`, `UnknownFontFormatException`,
  `FontResourceLimitException`, raised by `FontErrors`); each caller converts them at its public boundary (Imaging:
  `FontExceptionTranslation`). Decoding the image of a bitmap glyph needs image codecs: the reader gives the bytes and a
  `BitmapGlyphFormat`, the caller decodes them.
- **The callers.** Imaging wraps a face in its public `Font` (see its AGENTS.md). WebPlatform reads fonts through
  `Css/Fonts/FontFile.cs` and `OpenTypeFont.cs`, which add the rules of CSS (the metrics of the browsers, the family names
  of every language, the style) and catch the exceptions of the reader: a malformed glyph gives no value there. WebPlatform
  and its test and fuzz projects set `DisableTransitiveProjectReferences`: the types of `Meziantou.Framework.Unicode`
  (`UnicodeScript`, `UnicodeProperties`, `UnicodeBidi`, `Hyphenator`, in the `Meziantou.Framework` namespace) would hide
  the types of the same names of WebPlatform. A change of behavior of the reader is checked with the tests of both
  libraries, and with the web-platform-tests of WebPlatform (`css/WOFF2`, `css/css-fonts`).
- Write the code from the specifications (OpenType, WOFF 1.0 and 2.0, Adobe Technical Notes #5176 and #5177, Adobe
  Technical Note #5004 for AFM files, the script development specifications of Microsoft, the Apple TrueType Reference
  Manual, Unicode) first. The specification stays the reference: where a library and the specification disagree,
  follow the specification (or document the divergence and why).
- The source of another font library may be read, and its code ported, only when its license is compatible with the
  MIT license of this repository: a permissive license such as MIT, BSD-2-Clause, BSD-3-Clause, Apache-2.0, ISC,
  Zlib, BSL-1.0, CC0-1.0, Unlicense, or public domain. HarfBuzz, fontTools and the woff2 reference code are MIT;
  FreeType is dual FTL (usable) or GPL-2.0. Check the license of the exact version you read (the `LICENSE` file of
  that tag or commit, and the header of the file: some projects mix licenses), not the project's reputation.
  - Never read the source of code under a copyleft license (GPL, LGPL, AGPL, MPL, EPL, CDDL, ...), a non-commercial
    or "research only" license, a proprietary license, or no license at all (for example a GitHub repository without
    a `LICENSE` file). Those libraries are test oracles only: their output is compared with ours, their source is never
    read to write ours. When the license is unclear, ask the user before reading.
  - Port, do not paste: the result follows the rules of this library (managed, no reflection, untrusted input, the
    style of the repository), which win where they differ from the original.
  - Every port or adaptation (code, tables, constants, heuristics) is listed in `THIRD-PARTY-NOTICES.md` in the same
    change: project, source URL, license URL, the version or commit read, what was taken and into which files, and the
    copyright notice and license text (and, for Apache-2.0, the content of the project's `NOTICE` file). Add a comment
    naming the original file at the top of the ported code.
  - Reading a compatible source to understand an ambiguous part of a specification, without porting anything, needs no
    notice; cite the clause of the specification in the code as usual.
- Fully managed, trimmable and NativeAOT-compatible: no reflection.
- The tests are in `tests/Meziantou.Framework.Imaging.Tests` (`FontTests`, `FontVariationTests`, `ColorFontTests`,
  `TextShaperTests`, `Conformance/`), the fuzzing in `fuzz/Meziantou.Framework.Fonts.Fuzz` and `fuzz/Meziantou.Framework.Imaging.Fuzz` (`imaging-font`), and
  the corpus and the generated tables in `tools/Meziantou.Framework.Imaging.CorpusGenerator`.

## Font reader

`FontLoader` reads the file
and expands the containers (`WoffReader`, `Woff2Reader` and `Woff2GlyfTransform`), `FontFace` validates the table
directory and the fixed-size tables, `CmapTable` maps characters, `GlyfOutlineReader` and `CffTable` with
`CffCharstringInterpreter` decode outlines into an `OutlineSink`.

- Written from the OpenType specification, the WOFF 1.0 and 2.0 recommendations and Adobe Technical Notes #5176 (CFF)
  and #5177 (Type 2 charstrings); cite the section in the code.
- **A font is immutable, thread-safe and not disposable.** It keeps one exact garbage-collected `byte[]` (`FontData`,
  like `MetadataBlob`), shared by the faces of a collection, bounded by `MaxFontBytes` before it is allocated; tables are
  read in place, never copied. What a face keeps beyond that is safe for threads, bounded by the font and does not change
  a result: the pages of the character map that were looked up (`CmapTable`), the classes of the glyphs (`GdefTable`), and
  what an instance of a variable font keeps (see "Variable fonts"). Anything else that depends on the texts belongs to the
  `ShapingCache` of the caller. The working storage of a glyph is a caller-owned `GlyphScratch` charged to a
  `FontAllocator` (an allocation scope in the library), and a `GlyphBudget` per glyph.
- **Untrusted input.** Every read goes through `FontBinary` (bounds-checked, `InvalidFontException`), table sizes
  use 64-bit arithmetic, and nothing is sized from a declared length before it is checked against a limit. Anything that
  can expand (composite glyphs, subroutines, later paint graphs and lookups) charges `GlyphBudget` per elementary
  operation: recursion depth alone does not bound the work. So does a search or a read whose length the font gives
  and that can repeat: the index subtables of a bitmap strike, the regions of the item of a variation delta of a color
  paint, the private DICT a CFF hinter reads again for each glyph. So does what the caller draws from a graph of a few
  bytes: the surface the paints of a color glyph cover, in squares of an em (`ChargePaintedSurface`). Font DICTs that share a private DICT read it once
  when the table is read, and those that overlap are charged against the length of the table (as `CffSubsetWriter`).
  A CFF table keeps its first 256 font DICTs (all a selector of one byte can select); the others are read again, and
  charged, for each glyph that uses them. The objects of an INDEX can overlap: what copies them (the names of `CffFont`,
  the charstrings of a subset) bounds their total length.
  Outline coordinates are bounded (`FontErrors.MaxCoordinate`)
  so that no value that is not a number leaves a reader. Only the documented exceptions may escape (`fonts-outlines`, `imaging-font`).
  A dictionary or a set keyed by integers read from a file uses `RandomizedEqualityComparer`: the default comparer
  hashes an integer to itself, so that chosen keys would all fall in one bucket.
- **The faces of a collection share what they read** (`CollectionTables`): a table whose content does not depend on the face
  is read once per tag, offset and length, and the bytes the faces read are bounded by twice the length of the file plus
  64 KiB. A small file can declare a thousand faces with the same tables: read a new table that is parsed when the font
  is loaded through `FontFace.ReadTable`, and keep the glyph count, the units per em and the other tables out of what is
  shared (`CmapTable.WithGlyphCount`). The callers must not expand it per face either: `Font` and the `FontVariations` of
  WebPlatform create the axes and the named instances when they are first read.
- **Character maps** (`CmapTable`). A Windows symbol subtable completes the selected one when the font has no Unicode
  encoding for Windows, whatever it has for the other platforms (HarfBuzz takes the symbol subtable first). A font
  without a supported subtable loads and maps nothing, as in HarfBuzz and FreeType. `GetCoveredRanges` must say what `Map` says, also for segments that
  are out of order or overlap (`fonts-character-map` compares them).
- **WOFF 1.0.** The header is checked as the recommendation requires (`length`, `reserved`, `totalSfntSize`). Data between
  the tables, and metadata or private blocks outside the file, are accepted: the font is complete without them.
- **Validate eagerly what every use needs** (directory, required tables, headers, the structure of `cmap` and of the CFF
  INDEX and DICT structures) and lazily what one glyph needs (its data, its charstring).
- **A malformed optional table is left out, with what does not make sense without it.** The font loads whatever the
  length of `name`, `CPAL`, `COLR`, `fvar`, `gvar` or a layout table (`FontTests.AnOptionalTableThatIsTruncatedIsLeftOut`):
  the names are those of the records the table still has, the glyphs lose their colors with the palettes, and a face
  whose `gvar` is present but cannot be read has no axis, as its instances would have advances and metrics that are
  not those of the outlines. A font without `gvar` table is valid: its other tables vary. A required table is never optional.
- A compressed container is expanded to an sfnt in memory, then read as one. The temporary storage of the expansion is
  rented from an allocation scope; the font itself is not (it outlives every scope). `ZLibStream` and `BrotliDecoder`
  are given known-size destinations and must fill them exactly; a decompressor error of any type is malformed content.
- **Outlines are what the reference readers emit.** A TrueType contour is always closed by a line to its first point and
  a contour of one point is kept; a CFF contour is closed by a line only when its last point is another one, and a
  contour that draws nothing is not emitted. A TrueType outline is moved so that its origin (the left of its bounding
  box minus its left side bearing, or the origin of the component whose metrics a composite glyph uses) is at zero. The
  recorded outlines of the default instances compare as strings: keep that exact. The box a glyph declares
  (`TryGetGlyphBounds`) is moved with it, and the vertical phantom points follow the same component.
- **Variable fonts.** `FontFace.WithCoordinates` gives the face of an instance: a shallow copy of the default face with
  a `FontInstance` (the values of the axes, their normalized coordinates, and the scalar of each region of each item
  variation store, computed once) and the metrics `MVAR` varies. `Font.WithVariations` is the public form.
  - **What an instance keeps** is safe for threads, is bounded by the font, and does not change a result: the advances
    of the glyphs that were asked for (`GlyphValueCache`), and the deltas of the items of more than 64 regions
    (`ItemVariationDeltas`). An item can have 65,535 regions and be the one of every glyph and of every value of a
    lookup: read a delta through `ItemVariationDeltas`, never with `ItemVariationStore.GetDelta` in a loop, unless its
    regions are charged to a budget as the paints do. The bound comes from the items being distinct bytes: a store whose
    subtables of large items overlap is malformed. The items of real fonts (32 regions at most) are not kept.
  - `HVAR` and `VVAR` are validated whole when the face is created (`ItemVariationStore.IsValid`), as they are read for
    every glyph: a malformed one is left out, and the advances vary with the phantom points of `gvar`, as in FreeType.
  - Normalization follows "Coordinate scales and normalization" in its order: normalize as 16.16, map with `avar` at
    that precision, then round to 2.14 (add 2, drop two bits). Rounding before `avar`, or keeping 16.16 coordinates,
    both differ from the reference readers by a visible fraction of a unit. Version 2 of `avar` then adds the deltas
    of its variation store to the 2.14 values (`AvarTable.AddDeltas`): all the deltas are computed from the values
    before any is changed, rounded half away from zero, and the result is clamped to the range of an axis.
  - Outlines are not rounded (`gvar` deltas, inferred deltas, the offsets of components, `blend` in CFF2); what is a
    whole number of font units in the font stays one in an instance: advances (`HVAR` and `VVAR`, else the phantom
    points of `gvar`), `MVAR` metrics and `GPOS` deltas are rounded with `ItemVariationStore.Round` (halves upward).
  - `GvarTable.AddDeltas` reads the packed points and deltas as streams, without storing them, into sums that live in
    the work stack of `GlyphScratch` (`RentWork`; spans of it do not survive another rental). Tuple variations charge
    `GlyphBudget` per tuple, per run of point numbers and per point.
  - The subset of an instance has the metrics of the instance: `MvarTable` gives the field of each metric, the axes give
    the classes of `OS/2` and the slant of `post`. The oracle is `hb-subset --instance`; `xAvgCharWidth` is the one of the font.
  - The charstrings of `CFF2` are run by the same interpreter as CFF (`blend`, `vsindex`, no width); the tag of the
    table says which format it is, never its version byte.
  - The shaper applies `rvrn` before every other feature and resolves feature variations for every instance,
    including the default one (a condition can contain it).
  - The instance values of the corpus are the outlines HarfBuzz gives to three decimals (`--precision=3`), once
    FreeType has drawn the same segments within two units; the tests accept 0.005 unit, the precision of the single
    precision numbers of HarfBuzz. Advances and metrics are exact. `FontVariationTests` has the literals, computed by
    hand from `FontSamples.Variable` and `VariableCharstrings`.
- **Mathematical layout** (`MathTable`): the constants, the italics corrections, the top accent attachments, the
  extended shapes and the constructions (variants and assemblies) of the `MATH` table. A value whose device table is a
  variation index varies with the instance (the store of `GDEF`, as `GPOS`); the device tables of one size and
  `MathKernInfo` are not read. The header and the constants are validated when the face is created, the subtables of
  a glyph when it is looked up.
- **Bitmap strikes.** `CblcTable` reads `CBLC`/`CBDT` and `EBLC`/`EBDT` (`bloc`/`bdat` in Apple fonts, which can
  have `bhed` instead of `head`), `SbixTable` reads `sbix`. The encoded images (PNG, JPEG, TIFF of `sbix`, PNG of
  `CBDT`) are color glyphs: `BitmapGlyph` says which format the font gives for the data, and Imaging's
  `BitmapGlyphDecoder` decodes them and rejects data of another one. The pixels that are not encoded (image formats 1,
  2, 5, 6, 7, and the glyphs made of other glyphs, 8 and 9) are decoded here (`FontFace.DecodeBitmap`): 32 bits per
  pixel are colors (`Bgra`), 2, 4 and 8 bits a coverage drawn with the text color (`Mask`, `ColorGlyph.FromMask`,
  whose `IsMask` lets Imaging paint it with the brush of the text, through the coverage, instead of its display list).
  The bitmaps of one bit per pixel are outlines: `FontFace.DecodeOutline(glyph, size, ...)` emits a rectangle per run
  of pixels, so nothing of the drawing pipeline knows about them. Every caller that decodes an outline for a text
  passes the size; a cache of what depends on the outline of a glyph has the size in its key. A font with outlines
  uses `EBDT` only with `FontLoadOptions.UseEmbeddedBitmaps`, at exactly the size of a strike: the pixels of a text do
  not change with the tables a font happens to have. A font without outlines (`FontFace.IsBitmapOnly`) uses its
  bitmaps at every size, from the strike that suits the size (the smallest one at least as large, else the largest).
  The strikes, the records and the lists that are searched are charged to the budget of the glyph, and so are the pixels
  that are drawn, an operation for a row and for each 16 pixels of it.
- **SVG glyphs** (`SvgTable`). The document records are validated when the face is created (sorted, not overlapping,
  inside the table): a malformed list leaves the table out. `GetSvgDocument` returns the bytes of the font for a
  document that is not compressed, and expands a gzip one into an array sized from its trailer, bounded by
  `MaxFontBytes` before it is allocated, then checks its CRC-32. Nothing is cached: a document is read again for each
  glyph that asks for it (several records, or a record of many glyphs, can share one), so its text is bounded as the
  work of a glyph, an operation of `MaxGlyphComplexity` per 16 bytes (`SvgTable.BytesPerOperation`), before it is
  expanded; a compressed form longer than its text is charged instead. Reading and drawing the XML is the caller's:
  Imaging draws it with `SvgGlyphRenderer`.
- **Palettes** (`CpalTable`). A table whose palettes have more colors than its color records is left out, and the
  palettes after `CpalTable.MaxPaletteColors` colors of all the palettes together are ignored: palettes can share
  their records, and Imaging and WebPlatform expand every palette into an array when they load the font.
- Tests have three sources: literals computed by hand on fonts built in memory (`FontTests`, with `Common/FontBuilder.cs`,
  `FontCffWriter.cs`, `FontCharstring.cs` and `FontWoff2Writer.cs` of the corpus generator, linked into the tests), the
  values HarfBuzz and FreeType both give for the fonts of the corpus (`Conformance/FontConformanceTests`: names,
  metrics, the whole character map, every advance and outline; a container must give the tables of its original font),
  and fuzzing (`fonts-outlines`, `imaging-font`). The test-side writers are not oracles: a file they write is a fixture only
  after the corpus generator has read it back with the reference decoders.

## Type 1 fonts

`Type1/` reads PostScript Type 1 fonts (PFB and PFA files) and converts them to an OpenType font with CFF outlines when
they are loaded (`Type1FontConverter`), as a WOFF file is expanded: everything after `FontLoader` sees an ordinary
font. `Type1Font` reads the file (`PostScriptTokenizer`, eexec and charstring decryption), `Type1CharstringConverter`
runs each charstring into a Type 2 charstring (`Type2CharstringWriter`), `AdobeGlyphList` maps the glyph names with
the Adobe Glyph List (`Type1/GlyphList`, vendored, see `THIRD-PARTY-NOTICES.md`). `AdobeGlyphList` is public: Pdf and
VectorGraphics use it instead of carrying their own copy of the list. The lists stay the vendored text (deflated by the
build); on first use `AdobeGlyphList.GlyphTable` turns one into the names sorted ordinally as ASCII bytes of one array
and their characters as chars of another, searched by binary search, rather than a dictionary of two strings per name
(about 0.5 MB less heap, a lookup of ~60 ns instead of ~15 ns). The text of a name becomes a string once, then is shared.

- Written from the Adobe Type 1 Font Format and Technical Note #5040 (PFB segments). The font program is never run as
  PostScript: the dictionaries are read from the tokens of the usual layout of a font.
- **Rented storage.** The decrypted font program (the subroutines and the charstrings are decrypted in place, as ranges
  of it) and the converted charstrings (`FontByteWriter`) are rented from an allocation scope of the environment; the
  tables of the converted font are checked against `MaxFontBytes` before they are allocated.
- **Eager.** Every charstring is converted at load time, each one charged to its own `GlyphBudget`, and the
  whole font to a budget of `MaxGlyphComplexity` plus 64 operations per byte of the file. A malformed charstring becomes
  an empty glyph, which keeps its advance: a converted font has no charstring that fails to decode, which the fuzz
  targets check. The loading fails (`InvalidFontException` naming the first glyph) when no charstring can be converted,
  and when a glyph exceeds a limit or uses a feature that is not supported.
- **What FreeType accepts is accepted**: an operator that does not exist (such as the obsolete operator 15) clears the
  stack, a subroutine that is declared and not defined does nothing, the stack holds 48 numbers, and the first `/Subrs`
  array of a hybrid font is used. Only the four white space characters of 7.2 are skipped after `eexec`: a null can be the
  first encrypted byte.
- Subroutines, flex (the two curves) and `seac` are expanded; hints, hint replacement (subroutine 3) and counter
  control are dropped. Points are rounded to 16.16 and written relative to the previous rounded point, so the decoded
  outline is exact.
- **FreeType is the oracle** (the prebuilt `hb-*` tools have no Type 1 driver: embed the font as `/FontFile` in a PDF
  file and read the paths of `mutool draw -F svg -O text=path`). It moves the accent of `seac` by
  `adx - asb + sbx` (the side bearing of the accented glyph), which `FontTests` checks with a glyph whose side bearing
  differs from the one of its base. The sample font is `FontType1Writer.Sample` (corpus generator, shared with the
  fuzz project).

## Hinting

`GlyphHinter` (`Fonts/Hinting/`) decodes outlines fitted to the pixel grid of a size: `LightHinter` (vertical only,
no instructions, any outline format), `TrueTypeHinter` with `TrueTypeInterpreter` (the TrueType instructions) and
`CffHinter` (the hints of CFF and CFF2 outlines).

- Written from the OpenType specification ("TrueType Instructions", "Instructing TrueType Glyphs") and the Apple
  TrueType Reference Manual. FreeType is the oracle (version 40 interpreter, `FT_LOAD_TARGET_MONO`): the corpus suite
  `font-suites/truetype-hinting` has its points for every glyph of three fonts hinted by hand
  (`HintingConformanceTests`, exact), written by `truetype_hinting.py` of the corpus generator with freetype-py. The
  rules these fonts do not depend on have programs of their own in the same test class, with the points of FreeType as
  literals. FreeType 2.14 also rounds the horizontal offset of a component: the suite and the library have the points
  of 2.13.
- **Untrusted programs.** Every instruction, every repetition of a looping instruction, every point an instruction moves
  and every value it pushes or moves on the stack (`NPUSHB`, `MINDEX`, `GETVARIATION`) is charged to the `GlyphBudget`
  (the font program and the control value program have one each): exceeding it is a `FontResourceLimitException`, never
  a fallback. The stack (`maxp` plus 32), the storage, the functions (64 at least), the control values and the twilight
  zone (`maxp` plus 4, the phantom points) are rented from the allocator, about 65,535 entries each at most; calls are
  nested at most 64 deep. A size above 256 pixels per font unit is not hinted by the instructions: its scale is not a
  16.16 number. Any other broken rule (an opcode that does not exist, a point, a storage location or a control value out
  of range, a stack underflow or overflow) is a `HintingException`: the glyph is unhinted, or the font when it is in its
  programs. It never leaves the font code.
- **Determinism.** Every glyph starts from the state the control value program left (control values, storage,
  twilight zone, graphics state), so a hinted outline does not depend on the glyphs hinted before it. After each
  glyph program, the interpreter restores the range of entries it changed (or read, in the twilight zone), and the
  glyph is charged for it: a font with large maxp sizes does not make every component copy them.
- **What makes the points those of the reference** (each was found by comparing, and most of them changed hundreds of
  points; keep them):
  - the original distances of MDRP and MD, and the ratio of IP, are taken from the positions in font units when every
    zone they use is a simple glyph; in 26.6 pixels when one is the twilight zone, and for the points of a composite
    glyph, whose original positions are where its components put them. MIRP always compares its control value with the
    distance in 26.6 pixels, and the control value -1 is a distance of zero;
  - every glyph program starts with the rounding mode of the grid, whatever the control value program left; the rest of
    the graphics state is the one it left, but the vectors, the reference points, the zones and the loop count;
  - MIAP creates a twilight point along the freedom vector (its original and its current positions), and MSIRP at its
    distance from the original position of the reference point, along the freedom vector too;
  - the products of coordinates by 2.14 vectors round halves away from zero; ISECT rounds each of its products to 26.6
    before it subtracts them; SROUND and S45ROUND compute their period, phase and threshold in 2.14, then cut them to
    26.6;
  - IUP orders its two reference points by their positions in font units, and places a point with a 16.16 ratio of the
    distances (`MultiplyFixed` of a `MultiplyDivide(..., 0x10000, ...)`), not with one division;
  - only the current position of the phantom points is rounded before the instructions; a vector set from a line is
    truncated toward zero;
  - a composite glyph rounds only the vertical offset of a component (`ROUND_XY_TO_GRID`), halves upward, and nothing
    when the control value program turned the instructions off (`INSTCTRL`);
  - GETINFO reports version 40, no grayscale and no ClearType. GETVARIATION exists in a variable font only: another one
    can define the opcode 0x91 itself, and 0x92 (GETDATA) too.
- **Instances of variable fonts** are hinted from their own points and control values (`gvar`, `CvarTable`). What
  makes them those of FreeType, found with the two variable fonts of the suite (made by `truetype_hinting.py`): a
  varied point is scaled from its position rounded to 1/64 of a unit, its position in font units (the original
  distances) rounded to a whole unit, the offsets of the components too; a control value is scaled from its varied
  value rounded to 1/64 of a unit; the phantom points round halves upward. FreeType keeps normalized coordinates in
  16.16 and applies `hdmx` to every instance: the suite uses instances exact in 2.14 and fonts without `hdmx`, and the
  library follows the specification. 6 points differ by 1/64 of a pixel (`KnownDivergences` of the test).
- **CFF hints.** `CffCharstringInterpreter` gives the stems and the masks of a charstring to a sink that implements
  `ICffHintSink`; `CffTable.GetHintValues` reads the private DICT of a glyph (`CffHintValues`, blended for an instance
  of CFF2: `CffDictReader` evaluates the blends only for this reader). `CffHinter` builds a hint map per mask from the
  horizontal stems and the blue zones, and maps the vertical coordinates (vertical only, as the CFF engine of FreeType;
  the vertical stems are not used). It is written from TN #5177 and the Type 1 font format; the stems, masks and
  values are compared with fontTools (`FontTests`), the hinted outlines with literals, not with FreeType. A ghost hint
  of width -21 is a bottom edge at `edge + width`, of width -20 a top edge at `edge` (the CJK fonts of the corpus).
- Remaining differences, measured with FreeType 2.13.3 on 75 fonts, nearly all of macOS (Arial, Verdana, Georgia,
  Times New Roman and Courier New among them), which cannot be committed: at 8 sizes, 1,372 outlines of 827,700. Nearly
  half of them match when a vector set from a line is normalized with the iteration of FreeType, whose rounding is
  another one; it is not reproduced. The advances of the fonts that have an `hdmx` table differ too: FreeType takes them
  from it. FreeType goes on after an instruction that breaks a rule, where the library draws the glyph without hinting:
  97 outlines of these fonts.

## AFM reader

`AfmFontMetrics` (`Afm/`) reads AFM files (Adobe Font Metrics, Adobe Technical Note #5004, version 4.1); `AfmParser`
reads the text, `AfmFontMetrics` indexes the characters, and `AfmKerningTable` the kerning pairs.

- Written from TN #5004; cite its section in the code. fontTools (`afmLib`) is the oracle: the widths, boxes,
  codes and kerning pairs of the Core 14 files compare equal with it.
- **Text.** The file is ASCII; the bytes are read as ISO-8859-1 because the notices of some files have such
  characters. A line ends with CR, LF or CRLF; spaces and tabs separate the values. What follows `EndFontMetrics` is
  ignored.
- **Lenient where files are, strict on values.** The keys the reader does not know are ignored (section 3 requires
  it), and so are the lines of a section that have none of its keys. The counts after the `Start...` keys are not
  checked and nothing is sized from them. A key it knows with a malformed value, a delimiter outside its section, and
  a missing `EndFontMetrics` are an `InvalidFontException` with the line (`FontErrors.InvalidAfm`). Numbers are
  bounded by `FontErrors.MaxCoordinate`; no value that is not a number leaves the reader.
- **Memory.** A line of a few bytes makes a character or a pair, so what a file keeps is counted in bytes per line: a
  character holds its name, its code and its width, and has its box and its rare metrics in other objects; the indexes
  of the pairs hold their positions only; the arrays have exactly the size they need. A file with more than 1,048,576
  characters (a font has at most 65,536 glyphs) is an `InvalidFontException`.
- A name or a code that two characters have is the one of the first character, and the first of two identical
  kerning pairs applies. `KPH` pairs give codes: the reader fills the names from the characters, and the codes of the
  other pairs.
- AMFM (`StartMasterFontMetrics`) and ACFM (`StartCompFontMetrics`) files are `UnsupportedFontFeatureException`.
  `FontLoader` recognizes the three signatures and says to use `AfmFontMetrics`.
- **Standard fonts.** `Afm/StandardFonts` holds the 14 AFM files of `Core14_AFMs.zip` as Adobe published them (CRLF line
  endings, see `THIRD-PARTY-NOTICES.md`) and `MustRead.html`, which their license requires next to them. It is the only
  copy of these files in the repository; never modify them. They are not embedded:
  `tools/Meziantou.Framework.Fonts.StandardFonts.Generator` encodes their metrics into the byte literal of
  `Afm/AfmStandardFontsReader.g.cs` (the layout is in the remarks of `AfmStandardFontsReader`: a shared table of glyph
  names, the values of the characters in columns, the kerning pairs in runs of the same first character; 109 KB instead
  of 642 KB of text), which starts with a notice of the modification, as the license requires. The literal is read in
  place, with no decompression and no copy, and the trimmer removes it when nothing reads the standard fonts; the package
  and the Blazor download compress it with the rest of the assembly. `MustRead.html` is an embedded resource
  (`Meziantou.Framework.Fonts.Afm.MustRead.html`). Run the generator after changing the format or the files; it fails on
  a font that uses what the layout cannot encode. The library must compile to run it: replace the generated file, never
  delete it.
  `GetStandardFont` decodes a font once and shares the metrics.
- Tests: `FontTests` (literals of the specification, and the standard fonts: the test project embeds the AFM files and
  `TheStandardFontsHaveTheMetricsOfTheirAfmFiles` compares every public property of the decoded metrics with the parsed
  files), and the `fonts-afm` fuzz target (seeded with the standard fonts, which the fuzz project embeds).

## System fonts

`SystemFonts/` indexes the fonts installed on the machine: `SystemFontCollection` (`Default`, scanned once per process,
or `Create` for chosen directories) holds a `SystemFontDescriptor` per face (file, index in the file, names, style,
axes). Imaging loads a face with `Font.Load(SystemFontDescriptor)` and `Font.LoadInstalled`, and falls back to the
installed fonts with `FontStack.WithInstalledFallback`; WebPlatform wraps the collection in
`InstalledFontCollection.FromSystemFonts` when `BrowsingContextOptions.UseSystemFonts` is set.

- **Where the fonts are** (`SystemFontDirectories`). Windows: `SpecialFolder.Fonts`, `%LOCALAPPDATA%\Microsoft\Windows\Fonts`,
  and the full paths of the values of `HKLM` and `HKCU\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts`. macOS: the
  `Library/Fonts` directories of the user, the computer, the network and the system, and the
  `com_apple_MobileAsset_Font*` directories of `/System/Library/AssetsV2` (downloaded fonts). Other systems: the `dir`
  elements of the configuration of fontconfig (`FontConfigFile`: `fonts.conf`, its `include`s, `reset-dirs`; the other
  elements are ignored, nothing is run), and the XDG font directories. The fonts reserved by macOS for its interface
  (`PingFangUI.ttc`) are not scanned: their outlines are in a format the reader does not support.
- **A scan reads no font.** `SystemFontScanner` reads the table directories and the `head`, `OS/2`, `post`, `name` and
  `fvar` tables, and the header of `gvar`, with `RandomAccess` (a few kilobytes per file, 786 faces in about 30 ms on
  macOS). Only a WOFF or WOFF2
  file is loaded whole. A file reads each range once and at most twice its length (`FileSource`): the faces of a
  collection that share a directory or the tables of a face are read and parsed once, and a face keeps at most 256
  family names. The names and the style come from `FaceStyle`, which `FontFace` uses too: the index and a loaded
  face always agree (`FontTests.SystemFontsAreIndexedWithoutLoadingThem` compares them).
- **The characters of a face are read lazily** (`SystemFontDescriptor.Covers`, `SystemFontCoverage`): the first
  request reads the table directory, `maxp` and `cmap` of that face only (`SystemFontScanner.ReadCoverage`), and
  `CmapTable.GetCoveredRanges` turns the selected subtable into ranges, so the coverage is exactly what `Map` says. The coverages of a collection are charged to its
  `SystemFontCoverageCache` (16 MiB by default): over the budget, the oldest are dropped and read again on demand.
  A malformed character map covers nothing. So does a file that cannot be read (locked, removed), but that is not kept:
  the next request reads it again. Errors never escape. The tests count the reads (`ReadCount`) to check that a scan
  reads no character map.
- **A file the font code would not load is left out whole**: an invalid face, a face without outlines nor color glyphs (the
  rule of WebPlatform's `FontFile`), a file that cannot be read. Errors never escape a scan.
- `Match` is the font matching of CSS Fonts 4 §5.2 (width, then style, then weight) on the descriptors; WebPlatform has
  its own (`FontMatcher`), fed with `FontSelectionCapabilities.FromSystemFont`.
- **Links** (`FontFileFinder`). A directory and a file are identified by their path without links, so that a loop of links
  ends and a file is indexed once; the path that is kept is the one that was found. The links are followed after every
  directory, in the order of their paths, so that the result does not depend on the order of the file system. On Unix, do
  not read `FileSystemEntry.Attributes` (50 µs per file, for the read-only flag).
- The paths are compared with the rules of the file system (ignoring case on Windows and macOS), the names with
  `OrdinalIgnoreCase`; the order of `Fonts` (family, path, index) does not depend on the order of the file system.

## Shaping

`TextShaper` (`Shaping/`) turns the characters of a run (one font, script, language and direction) into
glyphs and positions in a `GlyphBuffer`; `LayoutApplier` (`OpenType/`) applies the lookups of `GSUB` and
`GPOS`, with `GdefTable`, `LayoutTable` and `LayoutCommon` for the tables they share.

- Written from the OpenType specification (GSUB, GPOS, GDEF and the common table formats) and, for what a script
  needs, from the script development specifications of Microsoft. HarfBuzz is the oracle (its code may be ported under
  the license rule above): where the specification leaves a behavior to the client (what a lookup sees through, how
  marks follow a ligature, the default features), write the rule in the terms of the specification and of Unicode,
  and let the corpus decide.
- **Everything is an integer in font units** until `TextLayout` scales it. Positions are an advance and an offset per
  glyph; an attached glyph records what it is attached to, and `FinishPositions` resolves the chains once.
- **Clusters are the contract with the rest of the layout**: every glyph has the index of the first character of its
  cluster, a cluster never splits what shaping tied together (a ligature, a character and its marks), and clusters never
  decrease along a run. Merge clusters whenever glyphs are merged, reordered or removed. `GlyphBuffer.MergeClusters`
  extends a range to the glyphs that share the largest cluster of the range, not only the cluster of its last glyph:
  the Indic shaper merges after reordering, and a joiner drawn before an anusvara (U+0982 U+200C U+09CD U+09A4) would
  otherwise leave the next syllable in a cluster that starts at the joiner's character. The reference shaper gives
  that cluster; the library does not (`TextShaperTests`). It does not extend it back over glyphs that already have the
  smallest cluster: nothing would change, and a growing cluster would be walked at each merge.
- **Bounds.** The buffer refuses to grow beyond `MaxTextGlyphs`. A pass of a lookup over the glyphs is what shaping
  is: it is not charged, and the subtables of the lookups of one run are limited in number instead (a font can have
  several thousand, tried at each glyph; it cannot have millions by pointing every offset at one table). The plan of a
  run is limited too: read the lookups of the features with `LayoutFeatures`, which reads a feature once and refuses
  more than 65,536 indexes of lookups together, and the conditions of the feature variations are limited to as many
  (the fonts of macOS have less than 200 lookup indexes in a language system). `PairKerningCache` applies the usual
  kerning from the pairs it keeps, and counts the subtables of its lookups as the applier does; it keeps 16,384 pairs
  per plan, and a plan of more than four groups of kerning lookups has none. What a rule
  adds to that is charged to the operation budget of the buffer, which is in proportion with the text: the lookups it
  applies, and the glyphs that the rules and the ligatures of a lookup compare and pass over
  (`GlyphBuffer.ChargeComparisons`, one operation per 64 glyphs compared or 512 passed over). The weights are measured:
  Noto Sans Duployan passes over a hundred thousand glyphs per character, and no installed font may be rejected; measure
  them again with fonts that have many rules before raising a charge. Nested lookups are limited in depth; the sequences
  a rule replaces are limited in length, those around them are only charged. A layout table is read
  through `FontBinary` like any other: a reference outside the table is `InvalidFontException`, raised when the
  layout is created.
- **What is passed over.** `LookupDigests` keeps a digest of the glyphs each lookup and each subtable may apply at
  (their first coverage tables): a glyph a digest does not contain is not tried, and a lookup with many subtables finds
  the subtables whose digests contain a glyph from the bits of the glyph (`SubtableDigests`). While a stage of
  substitutions, or the positioning, is applied, the applier keeps a digest of the glyphs of the buffer
  (`LayoutApplier.TrackGlyphs`) and passes over a lookup whose digest has none of them. Between `TrackGlyphs` and
  `StopTrackingGlyphs` only the lookups of the applier may change the glyphs, and every glyph a substitution writes goes
  through `SetGlyph`, which adds it to the digest: code that changes glyphs in between (a model of a script, a new
  kind of substitution) stops the tracking first or adds its glyphs. Nothing is passed over that could have thrown: a
  lookup that reads the mark glyph sets of the GDEF table to skip glyphs is still walked. The digests and the coverage
  caches (`CoverageCache`) depend on the font alone and live as long as the `ShapingCache`: the lookups at one offset
  share their digests, and so do the subtables of one large coverage table; the entries they read are charged to a
  work in proportion with the size of the table (`LookupDigests.TryCharge`) and what they keep to 8 MiB per table
  (`TryReserve`, the pages that cover no glyph are one shared page). Once either is spent, a lookup gets the digest of
  every glyph and a glyph is looked up in its coverage table: the same results, at the cost of the lookups of the font.
  A coverage table or a page of classes that is not complete is read directly too: do not build (and fail to build) a
  page again at each glyph. A `ShapingCache` keeps the faces used last (`MaxFaces`, `MaxMemory`): what is added to a
  plan or to a face is bounded, and counted in its `RetainedMemory`.
- **Marks find their base once.** A mark-to-base or mark-to-ligature attachment starts from the base the mark before
  it found (`PreviousBase`, the `last_base` of HarfBuzz), extends the range the mark before it marked unsafe to break,
  and `FinishPositions` takes the advances between a far mark and its base from sums: a base followed by many marks
  costs one walk over them.
- **A pass is linear in the glyphs.** A lookup whose subtables are all substitutions without context (GSUB types 1
  to 4, `LookupDigests.IsSimpleSubstitution`) writes its pass to a second array (`GlyphBuffer.BeginOutput`), as the
  output buffer of HarfBuzz does: a ligature or a sequence no longer moves every glyph after it, which made a long
  paragraph quadratic. The glyphs before the cursor of such a pass are in the output, not in `Info`: what reads them
  (merging clusters, deleting a glyph) goes through the `Output*` methods of the buffer. The pass of a contextual lookup,
  whose rules read and change glyphs on both sides of the cursor, leaves a gap where the number of glyphs changes
  (`GlyphBuffer.BeginGap`), and the next change moves the glyphs between the two: during such a pass the glyphs are read
  through `GlyphBuffer.Glyphs`, whose indexes ignore the gap, never through `Info`. Moving the gap back is charged, one
  operation per 64 glyphs. Everything a shaping model does between the stages changes the glyphs in place.
  `DisablesOutput` makes every pass change them in place, with the same charges, so that both ways fail alike: the tests
  (`APassThatWritesItsGlyphsToAnOutputGivesTheGlyphsOfAPassInPlace`,
  `TheLookupsGiveTheSameGlyphsWithoutTheirGapAndWithoutTheirSearches`) and the `fonts-shaping` and `fonts-lookups` fuzz
  targets compare the two ways, which must give every field of every glyph alike. A shaping model that inserts or
  removes glyphs between the stages does it in one pass too: it counts the glyphs it inserts, grows the buffer once at
  its end (`Resize`, or `Repeat` once the positions exist) and moves each glyph to its place from the end
  (`DottedCircles`, the vowel sequences of the Indic scripts, the stretching glyphs of Syriac), or removes the glyphs
  together with `GlyphBuffer.Remove` (the lam-alef ligatures of the presentation forms). `Resize` or `Delete` called
  for each glyph moves every glyph after it: a text of many broken syllables would be quadratic.
- **What a lookup passes over is read once.** A lookup can start at the glyphs its sequences also pass over (a run of
  joiners, of soft hyphens, of marks): each search of the next glyph would read the run again, with an ordinary font. A
  search that passed over more than 16 glyphs is remembered for the lookup (`PassedOverGlyphs`, by what it looks for and
  by the flag, the mark set and the syllable that decide what it passes over), and the next search for the same thing goes
  on where it stopped. Every substitution tells which glyphs it changed (`LayoutApplier.OnGlyphsChanged`,
  `OnGlyphsMoved`): a new kind of substitution must too. The glyphs a rule saw over such a run are marked unsafe to break
  once (`LayoutApplier.MarkUnsafeToBreak`). `GlyphBuffer.ReadsEveryGlyph` turns both off, for the comparison of the same
  tests and fuzz targets.
- **A null offset is no table**, as in HarfBuzz: a sequence of a multiple substitution is empty (the glyph is removed), a
  class definition gives the class 0 to every glyph, a coverage table covers nothing, and a mark without anchor is placed
  by its origin. HarfBuzz takes a null rule for a rule that matches and applies nothing; the library passes over it.
- **The passes of the shaper are linear too.** The text alone decides how many glyphs they insert or remove, so they
  never change the number of glyphs one at a time in place: the normalization, the variation selectors and the
  syllables of Hangul write to the output of the buffer; the sara am of Thai grow the buffer once and are decomposed
  from the end; the compositions of the normalization and the characters without visible form are removed in one pass
  (`GlyphBuffer.DeleteBackward` gives the clusters of `Delete` from the last one). A long run of marks of one cluster is
  sorted with a stable sort. `MergeClusters` returns at once for a range of one cluster, and
  `MergeClustersForward` does not walk back over the glyphs before a range when the clusters do not decrease, which a
  long cluster would make quadratic. The tests shape a text repeated ten thousand times
  (`AssertShapesEachRepetitionAlike`).
- A feature value lives in bits of the mask of each glyph, so a feature can differ along a run without splitting it.
  `FeaturePlan` gives the bits: a value has 8 bits at most, and a feature no bit is left for is as if the caller did not
  set it. Outside of the range of a setting, a feature has the value of a run without the setting (`GetDefaultMask`). The
  glyphs of some features are chosen by the shaper or by the model of the script, sometimes between two stages: such a
  feature has one more bit, for the glyphs of the ranges, and `UpdateChosenGlyphs` copies the choice to the others.
- **Languages** (`OpenTypeLanguage`). `TextStyle.Language` is a BCP 47 language tag; the shaper takes the tags of the
  language systems it can use, by order of preference, and uses the first one the font has for the script. The table
  (`OpenTypeLanguageTable.g.cs`) is generated by the `language-tags` command of the corpus generator from three
  sources that are not committed and are pinned by a hash of what is read from them: the registry of language system
  tags of the OpenType specification, the code list of ISO 639-2 and the language subtag registry of BCP 47 (see the
  remarks of `LanguageTagTable` in the generator). Never edit it by hand. What the codes alone do not say is a rule
  of `OpenTypeLanguage.cs`, with its reason from the registry (written forms, Chinese, the tags without code): add
  one there, never to the generated table. The font `fonts/synthetic-languages` has a language system per tag of the
  registry, and the corpus has what the reference shaper selects for some 1,500 language tags: a difference is an
  entry of `KnownDivergences`, by group, with the reason.
- **Shaping models** (`ScriptShaperKind`, `ShaperPlan`). A script that needs more than the lookups of the font has a
  model: an analysis of the characters that chooses the glyphs each of its features applies to (one mask bit per
  feature, after the bits of the default features), and its features in **stages**. The lookups of a stage are
  applied together in the order of the lookup list, and a stage sees the result of the stages before it; a feature
  belongs to the first stage that names it; the features every script has and those of the caller are the last
  stage. Stage 0 is `rvrn`, stage 1 the direction and fraction features. A feature the language system requires is
  applied in the stage of its tag, or in stage 0.
  - `ArabicShaper` (Arabic and Syriac): forms from the Joining_Type and Joining_Group properties, the stages of the
    Microsoft specifications, the order of marks of UTR #53, and the stretching glyphs of `stch`. A font with `rclt`
    gets `calt` in the last stage. The other joining scripts (N'Ko, Mongolian, Adlam, ...) belong to the universal
    model, not to this one.
  - `HebrewShaper`: the precomposed letters for a font that does not place points, and the meteg between the points
    of a vowel.
  - `ThaiShaper` (Thai and Lao): the sara am, decomposed before normalization, its ring moved before the marks above
    the consonant that precede it in the text (not the ones normalization would put there later).
  - `HangulShaper`: composition and decomposition of syllable blocks from what the font has, a feature per position
    for the blocks drawn with letters, tone marks. It does the work of normalization for its letters, which
    normalization then leaves alone. The dotted circle of a tone mark keeps the class of the mark, so that the marks
    around them are ordered as if it were not there.
  - Tibetan has no model of its own: Windows and the reference shaper both shape it with the universal model.
  - `IndicShaper` (nine scripts; Sinhala belongs to the universal model): the steps of the Microsoft
    specifications, with their names in the comments. `IndicCategories` derives what a character is from
    Indic_Syllabic_Category and Indic_Positional_Category, with a short list of exceptions, each one found by
    comparing with the reference shaper; `SyllablePattern` compiles the syllable grammar, written as text, into an
    automaton (reuse it for the other syllabic models), and cuts a text in a time linear in it
    (`SyllablePattern.FindSyllables`: a pattern that loops on joiners would read to the end of the run from each of
    them). A syllable has no bound on its length: the reorderings of the syllabic models move the glyphs in one pass (a
    stable sort or partition) and give the clusters of the moves one at a time (`ClusterMerges` emulates the merges of
    glyphs that move inside the range just merged), which the tests compare with them. The
    model has an instance per run (`IndicShaper` object):
    what the font does with a consonant and a halant is asked with `LayoutApplier.WouldSubstitute` on a scratch
    buffer and remembered for the run. A question passes over the lookups whose digests do not contain its first glyph,
    and is charged the subtables it tries, and the lookups they apply, from the budget of the run. The reordering runs between stages (`InitialReorderingStage`,
    `FinalReorderingStage`), whether the font has lookups in them or not. The features of the model work inside a
    syllable (`ShaperFeatureFlags.PerSyllable`, `GlyphInfo.Syllable`) and a rule only replaces glyphs that have the
    mask of its feature. Marks keep their advance in these scripts and in Hangul.
  - A font whose substitution table has the script only as `DFLT` or `latn`, or under a tag that ends with 3, is not
    shaped with the Indic model (`GetShaper`).
  - `KhmerShaper` and `MyanmarShaper` are the same kind of model with their own categories and grammar, and no
    question asked to the font: the base is the first consonant. Khmer reorders before any feature and applies the
    forms of its subscripts in one stage, to what follows the first character of each syllable; the vowels with two
    parts are decomposed by the model (the pre-base vowel, then the vowel itself), not by Unicode. Myanmar reorders
    after `locl` and `ccmp` by giving each character a place and sorting, and zeroes the advance of its marks before
    positioning. A Myanmar font with the tag `mymr` only is shaped with the default model, as the reference shaper
    does. These syllabic models decompose every character before shaping and do not compose onto marks.
  - `UniversalShaper`: the model of the scripts registered for the Universal Shaping Engine, and of an Indic font
    whose script tag ends with 3. The class of a character is derived at run time from Indic_Syllabic_Category,
    Indic_Positional_Category, General_Category and Joining_Type, with the values of the two data files of the
    specification transcribed in `GetSyllabicCategory` and `GetPositionalCategory` (update them when the files are
    updated for a new version of Unicode) and a few classes of its own (the al-lakuna, the sakot). The cluster
    schemas are `SyllablePattern`s; the joiners and the variation selectors are taken out before matching. The
    glyphs `rphf` and `pref` make are found with `GlyphInfo.Substituted`, which the model clears between its stages
    (an ignorable glyph a feature replaced is ignorable again after that, as in the reference shaper). The forms
    of the joining scripts come from `ArabicShaper.SetFormMasks`. Two things are the reference shaper's and not the
    specification's: a symbol cluster (a space, a digit) joins its neighbors for the topographical features of a
    script that does not join, which the specification leaves unspecified; a code point that is no character is a
    symbol. One thing is the specification's and not the reference shaper's: U+2015, U+2022 and U+25FB to U+25FE
    are generic bases (`KnownDivergences` in the conformance tests).
  - `GetShaper`: a model is not used for a font that has features for a default script only (`DFLT`, `dflt`,
    `latn`); a font without the script and without default script, or without substitution table, gets the model.
  - `ShapingCombiningClass` orders marks for shaping (Hebrew points, Arabic vowel marks, the vowel signs of
    Tibetan, and three marks by their code point); every script goes through it, and composition is blocked by
    these classes, not by the canonical ones.
- **Variation sequences.** A selector after a character whose sequence the font has (format 14 of `cmap`, with a
  glyph of its own or with the default one) leaves the buffer in `MapGlyphs`: emoji fonts list every emoji with
  U+FE0F, and a selector that stayed would be a glyph the reference shaper does not have.
- **Vertical shaping** (`isVertical`) is what the reference shaper does for the direction `ttb`, and is checked
  against it by the vectors that have a `direction` in the corpus. The initial positions are an advance of minus the
  advance height and an offset of minus the vertical origin (`FontFace.GetAdvanceHeight`, `GetVerticalOrigin`); the
  engine turns them into an advance down the line. Rules no specification states, found by comparing: the origin is
  half of the advance width, and `VORG`, or the top of the glyph plus the top side bearing of `vmtx` (for a TrueType
  glyph, its third phantom point: the declared box and the bearing of the glyph whose metrics it uses, plus the delta of
  `gvar`), or the top of the glyph plus half of what the ascent and the descent have more than its height (an
  arithmetic shift, so it rounds down); a glyph without outline is an empty box at the origin; a font without `vmtx`
  advances by the ascent
  plus the descent of the horizontal line. Only `vert` is added to the features that do not depend on the direction,
  and it is looked for in every script of the table; the joining of Arabic and Syriac, the `kern` table and the
  marks placed from the shapes of the glyphs are for horizontal text only. In `GPOS`, the advance of a value record
  is `YAdvance`, subtracted.
- **Fonts without layout tables.** Three fallbacks, each for a font that has no table (or no script) for what it
  replaces, each compared with the reference shaper on synthetic fonts of the corpus and on random texts:
  - `ArabicShaper.ApplyPresentationForms`: the forms and the lam-alef ligatures from the characters of the Arabic
    Presentation Forms blocks. The table (`ArabicPresentationForms.g.cs`) is generated from `UnicodeData.txt` by the
    `arabic-forms` command of the corpus generator; never edit it by hand.
  - `ThaiShaper.RecordPrivateUseForms` and `ApplyPrivateUseForms`: the forms of the private use area, from the
    public description of Thai shaping by Theppitak Karoonboonyanan; what it leaves open (several marks at one
    place, marks on what is no consonant) is what the reference shaper does. The forms are found in the order of the
    text, before normalization reorders the marks.
  - `FallbackMarkPositioner`: the marks of a font without `GPOS`. No specification describes it: the places come from
    the combining classes of Unicode, and the distances and the two rules about marks a font already draws far
    enough were found by comparing with the reference shaper. Say so in the code when a rule is added. A run decodes the
    outline of each glyph once, with one `GlyphBudget` for all of them.
- **Apple Advanced Typography** (`Aat/`, `Shaping/AatShaping.cs`): `MorxTable` and `MorxProcessor` (the five subtable
  types of `morx` versions 2 and 3), `KerxTable` and `KerxProcessor` (formats 0, 1, 2, 4 and 6 of `kerx` versions 2 to
  4), `FeatTable`, `TrakTable`, and `AatLookup` and `AatStateTable` for the lookup tables and the extended state tables
  they share. Written from the Apple TrueType Reference Manual (chapter 6 and the Font Feature Registry); the headers are
  read when the face is created (a malformed one leaves the table out, `FontFace.ReadOptional`), the content when a
  subtable is applied. Every visit of a state machine is charged to the budget of the buffer, and so are the glyphs
  an action reads or moves (a rearranged range, a merged cluster, the glyphs between the mark and the current glyph):
  the denials of service of the text-rendering-tests (MORX-24, 34, 36) are an `InvalidFontException`, where the
  reference shaper gives up silently (`TextShaperTests`). An insertion subtable inserts into a gap that moves with the
  state machine (`MorxProcessor.InsertionBuffer`), not into the buffer, whose glyphs after the insertion would move.
  - **Which tables** (`AatShaping`, found by shaping fonts that have the tables in every combination): `morx` replaces
    `GSUB` whenever the font has it; `kerx` replaces `GPOS` when the font has no `GPOS`, is shaped with `morx`, or has
    no `GSUB` table (one without script counts); the legacy `kern` table is not applied with `kerx`. A `morx` font is
    shaped with the default model; the model of the script still decides what is done with the marks: without
    positioning table they keep the advance the font gives them unless the model places them from the shapes of the
    glyphs (`FallbackMarkPositioner`), which a font kerned with `kerx`, or whose `kern` table has cross-stream kerning
    (`KernTable.HasCrossStreamSubtable`), does not get. The Thai private-use forms are not applied to a `morx` font.
  - **Features** (`AatFeatures`): the OpenType features of the caller select settings of the registry, only for the
    feature types the `feat` table lists; the features applied by default select nothing. The pairs of tags and
    settings are the reference shaper's, read from a font with a chain per setting of every type: keep the table as it
    is, and probe again before changing it.
  - **CoreText semantics the fonts rely on** (from the descriptions and the results of the MORX tests): the mark of a
    contextual or insertion subtable is on the first glyph until one is marked; at the end of the glyphs a contextual
    entry acts only once a glyph was marked; an insertion uses the mark it had before the entry, and the mark an entry
    sets is the place the glyph had before the insertions of that entry; a ligature action that pops more components
    than the stack has, or that reads outside its tables, changes nothing; a rearrangement merges the clusters from the
    start of the range to the current glyph. A glyph a subtable replaces stays the character it was for the hiding of
    the characters without visible form.
  - **`kerx` reads the glyphs in the order they are drawn** (the buffer is reversed for a right-to-left run); format 1
    adds a value to the offset and the advance of the glyph it pops, a cross-stream value moves the glyph and every
    glyph after it, and a pair splits its value between the two glyphs as the `kern` table does. Format 4 places the
    current glyph when the action is applied, from the advances at that point.
  - **Deliberate differences with the reference shaper**, each a `KnownDivergences` entry of the conformance tests:
    it reads the class values of `kerx` format 2 as indexes of values, where the specification and the fonts of Apple
    systems (row 0 and column 0 of zeros, left values that are multiples of the row width) make them byte offsets; it
    ends a list of values of format 1 like the `kern` table does (a value whose low bit is set, 0xFFFF kerning the
    next popped glyph by -2), where `kerx` says 0xFFFF ends it; it does not read the lookup tables of format 10 for a
    substitution; it does not apply `kerx` to a vertical line. It also tracks only a font that has a `STAT` table
    (the tracking font of the corpus has an empty one), and reads a value 0 of a lookup table of format 0 as glyph 0, where the specification says
    that 0 makes no substitution: the fixtures give such glyphs as themselves.
  - Tests: the fonts of the MORX tests of the text-rendering-tests and two fonts of the HarfBuzz tests (`fonts/trt-*`,
    `fonts/hb-*`), and synthetic fonts built by `FontSamples.Aat.cs` with `FontAatWriter` and `FontLayoutWriter` (the
    features, every lookup format, the orders of the glyphs, every `kerx` format, `trak`, the choice of the tables).
    The fonts of macOS are the best source of random texts to compare (`hb-shape` on a copy whose tables are renamed
    to hide them is how the rules above were found); they must not be committed.
- **Normalization** follows the text: a character without marks is kept when the font has it and decomposed (as far
  as needed) when it does not; a character followed by marks is decomposed as far as the font allows, with its marks,
  then ordered and composed again. A run without any mark is neither ordered nor composed.
- **What a lookup sees through** (`LayoutApplier.IsTransparent`): characters without visible form, with three
  exceptions. The zero width non-joiner separates the glyphs a substitution replaces (the components of a ligature,
  the input of a contextual rule) and is seen through around them and by positioning. The zero width joiner is seen
  through, except by the features of a shaping model that say otherwise and by `mark` and `mkmk`: a joiner between
  a letter and a mark keeps the mark off the letter (`abvm` and `blwm` see through it). A combining
  grapheme joiner that kept two marks from being reordered separates them for substitutions. The glyphs of these
  characters are the ones of the font until the positions are made, and are hidden afterward. The free variation
  selectors of Mongolian and the tag characters are `Hidden` from the start: substitutions see them. The fillers of
  Hangul and the format controls of the shorthands (U+1BCA0 to U+1BCA3) are not ignorable at all.
- **Ligature bookkeeping** (`GlyphInfo.Props`, `LigatureId`, `LigatureComponent`): a real ligature has
  `LigatureWithComponents` (a base with its marks, or marks together, are not one); becoming a ligature clears
  `Multiplied`; the glyphs that replace a glyph tied to a ligature keep its identifier instead of being numbered.
  Mark attachment depends on all three: a glyph of a multiplied sequence carries marks when it is the first one, when
  a mark precedes it, when the sequence lost the glyph before it, or when the lookup has it as a base.
- **Where a mark is placed.** A mark is placed vertically when it is attached, from where its target is at that
  point of the lookups, the glyphs a cursive attachment connects the target to included
  (`GetVerticalOffset`); horizontally it follows its target to the end. A later lookup that moves the target
  vertically (another mark lookup, a cursive attachment made afterward) does not move the mark: the reference
  shaper does the same, and the fonts are made with it.
- **Cursive chains.** A glyph follows one other glyph. When a lookup connects a glyph that already followed
  another one, the links of its old chain are reversed (`ReverseCursiveChain`), so that what was connected stays
  connected; two glyphs that would follow each other are separated.
- In a mark-to-ligature lookup, the glyphs a substitution put after another one are passed over when the ligature
  is looked for.
- A mark is attached to the first of the glyphs one glyph was replaced by, unless a later one is a base of the mark
  in the lookup (nastaliq fonts insert a spacing glyph before a letter).
- Tests have three sources: the Annotated OpenType Specification tests of Adobe (`Conformance/ShapingSuiteTests`, the
  `font-suites/aots` directory of the corpus: every format of every lookup, with the results the specification
  gives), the glyphs and positions `hb-shape` gives for texts set in the fonts of the corpus
  (`Conformance/ShapingConformanceTests`: glyphs, clusters, the place each glyph is drawn at, the advance of the text),
  and literals computed by hand (`TextShaperTests`). A deliberate difference with a reference is an entry of the
  `KnownDivergences` map of the test, with its reason; an entry that no longer differs fails the test.
- **Compare random texts before trusting a shaping model.** The corpus has the cases someone thought of. Shaping
  thousands of random sequences of the letters, marks, joiners and punctuation of a script with several fonts, with
  the library and with `hb-shape --shapers=ot` (same script and direction), found what the written cases did not:
  when a character is decomposed, when a joiner blocks a mark, which glyph of a multiplied sequence is a base. Add
  the text that differs to the cases of `FontCorpus.cs` once it is understood. For a new script, build the texts
  from the characters the font has: each one alone, around a letter, after a halant, a joiner and a space, the
  pairs of marks, then random sequences; and give them to `hb-shape` in one call (`--text-file`).
- The reference shaper numbers the syllables of a run from 1 to 15 and starts again; it shows no dotted circle for a
  syllable without base that has the number of the last one it showed a circle for. The library shows it. Keep the
  lines of the corpus that have such syllables short, so that the two agree, rather than listing a divergence.
