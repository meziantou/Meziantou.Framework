---
title: Data Matrix, PDF417 and Aztec
description: Create Data Matrix (including GS1 Data Matrix), PDF417 and Aztec symbols, choose their size and error correction, and render them.
---

## Choose the symbology

[Barcode2D](cref:Meziantou.Framework.Barcodes.Barcode2D) holds the two-dimensional symbols that are not QR codes. Each symbology has its own method:

| Symbology | Method | Size in modules | Standard |
| --- | --- | --- | --- |
| Data Matrix (ECC 200) | [CreateDataMatrix](cref:Meziantou.Framework.Barcodes.Barcode2D.CreateDataMatrix) | 10×10 to 144×144, or rectangular from 8×18 to 16×48 (26×64 with the [rectangular extension](#rectangular-extension)) | ISO/IEC 16022, ISO/IEC 21471 |
| GS1 Data Matrix | [CreateGs1DataMatrix](cref:Meziantou.Framework.Barcodes.Barcode2D.CreateGs1DataMatrix) | Same as Data Matrix | GS1 General Specifications |
| PDF417 | [CreatePdf417](cref:Meziantou.Framework.Barcodes.Barcode2D.CreatePdf417) | 3 to 90 rows of 1 to 30 columns | ISO/IEC 15438 |
| Aztec | [CreateAztec](cref:Meziantou.Framework.Barcodes.Barcode2D.CreateAztec) | 15×15 to 27×27 (compact), 19×19 to 151×151 (full-range) | ISO/IEC 24778 |

The symbology is usually imposed by what reads it: Data Matrix marks small parts and healthcare products, GS1 Data Matrix carries GS1 element strings on products, PDF417 is on identity cards and boarding passes, Aztec on transport tickets. For a code that phones read, prefer a [QR code](03-QRCodes.md).

A text of ASCII characters only is encoded as it is. Another text is encoded as UTF-8, after an ECI designator that tells readers so. Each method also has an overload that takes bytes, encoded as they are.

## Data Matrix

[CreateDataMatrix](cref:Meziantou.Framework.Barcodes.Barcode2D.CreateDataMatrix) encodes the data in the smallest square symbol that holds it. The encoder switches between the encodation schemes of the standard (ASCII, C40, Text, X12, EDIFACT and Base 256) to keep the symbol small:

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/DataMatrixTests.cs;region=Barcode2D_DataMatrix;format=md-fenced-code-block;dedent=true -->
```csharp
// The smallest square symbol that holds the data
var dataMatrix = Barcode2D.CreateDataMatrix("https://www.meziantou.net");
Assert.Equal((Barcode2DType.DataMatrix, 22, 22), (dataMatrix.Type, dataMatrix.Width, dataMatrix.Height));

// A rectangular symbol, for a narrow space
var rectangle = Barcode2D.CreateDataMatrix("ABC-12345", new DataMatrixOptions { Shape = DataMatrixShape.Rectangle });
Assert.Equal((32, 8), (rectangle.Width, rectangle.Height));

// A longer text in a narrow space, with the sizes of the rectangular extension (DMRE), which not every reader supports
var extended = Barcode2D.CreateDataMatrix("https://www.meziantou.net", new DataMatrixOptions { Shape = DataMatrixShape.Rectangle, AllowRectangularExtension = true });
Assert.Equal((64, 8), (extended.Width, extended.Height));

// A symbol of an exact size: the data is padded
var fixedSize = Barcode2D.CreateDataMatrix("42", new DataMatrixOptions { Height = 24, Width = 24 });
Assert.Equal((24, 24), (fixedSize.Width, fixedSize.Height));

// Binary data
var binary = Barcode2D.CreateDataMatrix([0x00, 0xFF, 0x10, 0x80]);
Assert.Equal((14, 14), (binary.Width, binary.Height));
```
<!-- endref -->

![A square Data Matrix symbol, with a solid border on its left and bottom sides](images/DataMatrix.png) ![A rectangular Data Matrix symbol, twice as wide as high](images/DataMatrixRectangle.png)

[DataMatrixOptions](cref:Meziantou.Framework.Barcodes.DataMatrixOptions) sets the size:

- [Shape](cref:Meziantou.Framework.Barcodes.DataMatrixOptions.Shape): [Square](cref:Meziantou.Framework.Barcodes.DataMatrixShape.Square) (the default), [Rectangle](cref:Meziantou.Framework.Barcodes.DataMatrixShape.Rectangle) for a narrow space, or [Any](cref:Meziantou.Framework.Barcodes.DataMatrixShape.Any) for the one with the fewest modules.
- [Height](cref:Meziantou.Framework.Barcodes.DataMatrixOptions.Height) and [Width](cref:Meziantou.Framework.Barcodes.DataMatrixOptions.Width): an exact size. The shape is ignored when one of them is set, and data shorter than the capacity is padded.
- [AllowRectangularExtension](cref:Meziantou.Framework.Barcodes.DataMatrixOptions.AllowRectangularExtension): whether the symbol can have a size of the [rectangular extension](#rectangular-extension).

Data that does not fit in the largest allowed size throws an `InvalidOperationException`. The largest symbol holds 3,116 digits, 2,335 uppercase letters or 1,556 bytes.

### Rectangular extension

The largest rectangle of ISO/IEC 16022 holds 98 digits or 47 bytes. The Data Matrix rectangular extension (DMRE, ISO/IEC 21471) adds 18 sizes for longer data in a narrow space, up to 236 digits or 116 bytes:

| Height | Widths |
| --- | --- |
| 8 | 48, 64, 80, 96, 120, 144 |
| 12 | 64, 88 |
| 16 | 64 |
| 20 | 36, 44, 64 |
| 22 | 48 |
| 24 | 48, 64 |
| 26 | 40, 48, 64 |

Not every scanner reads these sizes, so a symbol only has one of them when you ask for it:

- Set [AllowRectangularExtension](cref:Meziantou.Framework.Barcodes.DataMatrixOptions.AllowRectangularExtension) to `true` with the shape [Rectangle](cref:Meziantou.Framework.Barcodes.DataMatrixShape.Rectangle) or [Any](cref:Meziantou.Framework.Barcodes.DataMatrixShape.Any), or with a height or a width alone. The symbol has the size with the fewest modules among all the sizes.
- Or set both [Height](cref:Meziantou.Framework.Barcodes.DataMatrixOptions.Height) and [Width](cref:Meziantou.Framework.Barcodes.DataMatrixOptions.Width) to one of these sizes.

The same options apply to GS1 Data Matrix. The [readers](10-Reading.md) read these sizes without any option.

## GS1 Data Matrix

[CreateGs1DataMatrix](cref:Meziantou.Framework.Barcodes.Barcode2D.CreateGs1DataMatrix) takes [Gs1Element](cref:Meziantou.Framework.Barcodes.Gs1Element) values, like [GS1-128](04-LinearBarcodes.md). The symbol starts with the FNC1 that identifies GS1 data, and a FNC1 separates an element of variable length from the next one:

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/DataMatrixTests.cs;region=Barcode2D_Gs1DataMatrix;format=md-fenced-code-block;dedent=true -->
```csharp
// GTIN, expiration date, batch and serial number: a FNC1 separates the batch, of variable length, from the serial number
var gs1 = Barcode2D.CreateGs1DataMatrix(
    new Gs1Element("01", "09521234543213"),
    new Gs1Element("17", "250101"),
    new Gs1Element("10", "ABC123"),
    new Gs1Element("21", "XYZ"));
Assert.Equal((Barcode2DType.DataMatrix, 22, 22), (gs1.Type, gs1.Width, gs1.Height));
```
<!-- endref -->

A reader returns the data with the separators as the group separator character (U+001D), and the symbology identifier `]d2`. Put the elements of variable length last to save separators.

## PDF417

A PDF417 symbol is a stack of rows. [Pdf417Options](cref:Meziantou.Framework.Barcodes.Pdf417Options) sets the number of data columns, the error correction level, and the height of the rows:

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/Pdf417Tests.cs;region=Barcode2D_Pdf417;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new Pdf417Options
{
    Columns = 4,       // 4 data columns: 17 × (4 + 4) + 1 = 137 modules wide
    SecurityLevel = 3, // 16 error correction codewords
    RowHeight = 3,     // each row of the symbol is 3 modules high
};
var pdf417 = Barcode2D.CreatePdf417("Hello, PDF417!", options);

Assert.Equal(Barcode2DType.Pdf417, pdf417.Type);
Assert.Equal(137, pdf417.Width);
Assert.Equal(21, pdf417.Height); // 7 rows of 3 modules
string svg = pdf417.ToSvg();
```
<!-- endref -->

![A PDF417 symbol: rows of bars between a start pattern and a stop pattern](images/Pdf417.png)

- [Columns](cref:Meziantou.Framework.Barcodes.Pdf417Options.Columns): 1 to 30. By default, the number of columns gives a symbol about three times wider than high. The number of rows is the smallest that holds the data.
- [MaximumRows](cref:Meziantou.Framework.Barcodes.Pdf417Options.MaximumRows): the largest number of rows, from 3 to 90 (the default). The data that needs more rows does not fit.
- [SecurityLevel](cref:Meziantou.Framework.Barcodes.Pdf417Options.SecurityLevel): the error correction level, from 0 (2 codewords) to 8 (512 codewords). By default, the level ISO/IEC 15438 recommends for the length of the data, from 2 to 5. When the data does not fit with this level in the number of columns and rows you set, the highest level that fits is used, down to 2.
- [RowHeight](cref:Meziantou.Framework.Barcodes.Pdf417Options.RowHeight): the height of each row, in modules. It is 3 by default, the minimum the standard recommends. The modules of [Barcode2D](cref:Meziantou.Framework.Barcodes.Barcode2D) are square, so each row of the symbol is this number of rows of the matrix: [Height](cref:Meziantou.Framework.Barcodes.Barcode2D.Height) is the number of rows times the row height.

The encoder switches between the text, byte and numeric compaction modes. A symbol holds at most 2,710 digits, 1,850 uppercase letters or 1,108 bytes, with error correction level 0.

### Macro PDF417

A Macro PDF417 sequence splits data across several PDF417 symbols. Use it for data too large for one symbol, or to print several small symbols instead of a large one. [Barcode2D.CreateMacroPdf417](cref:Meziantou.Framework.Barcodes.Barcode2D.CreateMacroPdf417) takes a text or bytes:

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/Pdf417Tests.cs;region=Barcode2D_MacroPdf417;format=md-fenced-code-block;dedent=true -->
```csharp
var data = string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. ", 30));

// Symbols of 6 columns and 30 rows at most, instead of one symbol of 16 columns and 50 rows
var options = new Pdf417Options { Columns = 6, MaximumRows = 30 };
var macroOptions = new MacroPdf417Options { FileId = "017053", FileName = "fox.txt" };
IReadOnlyList<Barcode2D> symbols = Barcode2D.CreateMacroPdf417(data, options, macroOptions);
Assert.Equal(5, symbols.Count);

// Each symbol knows its place in the sequence, and the first one describes the file
var first = Barcode2DDecoder.Decode(symbols[0]).MacroPdf417!;
Assert.Equal((0, 5, "017053"), (first.SegmentIndex, first.SegmentCount, first.FileId));
Assert.Equal("fox.txt", first.FileName);
```
<!-- endref -->

- [Columns](cref:Meziantou.Framework.Barcodes.Pdf417Options.Columns) and [MaximumRows](cref:Meziantou.Framework.Barcodes.Pdf417Options.MaximumRows) limit the size of the symbols. By default, each symbol holds as much data as possible. All the symbols of a sequence have the same size, and a character is never split between two of them.
- [FileId](cref:Meziantou.Framework.Barcodes.MacroPdf417Options.FileId) tells the symbols of a sequence from the ones of another: groups of 3 digits from 000 to 899. By default, it is computed from the data, so the same data always gives the same symbols.
- [FileName](cref:Meziantou.Framework.Barcodes.MacroPdf417Options.FileName), [Timestamp](cref:Meziantou.Framework.Barcodes.MacroPdf417Options.Timestamp), [Sender](cref:Meziantou.Framework.Barcodes.MacroPdf417Options.Sender) and [Addressee](cref:Meziantou.Framework.Barcodes.MacroPdf417Options.Addressee) describe the file. They are optional, and only the first symbol holds them. The texts are limited to ASCII.
- A reader that does not support Macro PDF417 reads each symbol alone, as a part of the data, or does not read it. Check the readers of your users before you print a sequence.

To put the data back together, see [Macro PDF417](10-Reading.md#macro-pdf417).

## Aztec

An Aztec symbol has a bullseye at its center, so it needs no quiet zone. [AztecOptions](cref:Meziantou.Framework.Barcodes.AztecOptions) sets the error correction and the size:

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/AztecTests.cs;region=Barcode2D_Aztec;format=md-fenced-code-block;dedent=true -->
```csharp
var barcode = Barcode2D.CreateAztec("Hello, World!", new AztecOptions
{
    ErrorCorrectionPercent = 50, // 50% of the symbol and 3 codewords are error correction
    Compact = true, // 1 to 4 layers: 15 × 15 to 27 × 27 modules
});

Assert.Equal(Barcode2DType.Aztec, barcode.Type);
Assert.Equal(19, barcode.Width);
Assert.Equal(19, barcode.Height);
```
<!-- endref -->

![An Aztec symbol, with a square bullseye at its center](images/Aztec.png)

- [ErrorCorrectionPercent](cref:Meziantou.Framework.Barcodes.AztecOptions.ErrorCorrectionPercent): the minimum share of the codewords of the symbol used for error correction, from 5 to 95. It is 23 by default, as the standard recommends, and the symbol gets 3 more error correction codewords.
- [Compact](cref:Meziantou.Framework.Barcodes.AztecOptions.Compact): `true` for a compact symbol (1 to 4 layers), `false` for a full-range one (1 to 32 layers), or `null` (the default) for the smallest of both.
- [Layers](cref:Meziantou.Framework.Barcodes.AztecOptions.Layers): an exact number of layers. The error correction codewords fill the space the data leaves.

With the default error correction, the largest symbol holds 3,832 digits, 3,067 uppercase letters or 1,754 bytes.

## Render

[Barcode2D](cref:Meziantou.Framework.Barcodes.Barcode2D) is rendered like a QR code, with square modules: `ToSvg` gives an SVG document, `ToImage` of `Meziantou.Framework.Imaging.Barcodes` an image to save as PNG, and `CreateScene` the drawing for a PDF document (see [SVG, images and PDF](06-SvgImagesAndPdf.md)):

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/DataMatrixTests.cs;region=Barcode2D_Render;format=md-fenced-code-block;dedent=true -->
```csharp
var barcode = Barcode2D.CreateDataMatrix("https://www.meziantou.net");

// SVG: a viewBox of (22 + 2 × 2) × 4 units, a rectangle of the light color and a path of the dark modules
var svg = barcode.ToSvg(new Barcode2DRenderOptions { ModuleSize = 4, QuietZoneModules = 2 });
Assert.Contains("viewBox=\"0 0 104 104\"", svg);

// An image (Meziantou.Framework.Imaging.Barcodes), to save as PNG with image.Save("datamatrix.png")
using var image = barcode.ToImage(new Barcode2DRenderOptions
{
    ModuleSize = 6,
    QuietZoneModules = 2,
    DarkPaint = new SceneColor(0x1f, 0x29, 0x37),
    LightPaint = SceneColor.White,
});
Assert.Equal((156, 156), (image.Width, image.Height));
```
<!-- endref -->

- [ModuleSize](cref:Meziantou.Framework.Barcodes.Barcode2DRenderOptions.ModuleSize) is 4 by default.
- [QuietZoneModules](cref:Meziantou.Framework.Barcodes.Barcode2DRenderOptions.QuietZoneModules) is 2 by default: the minimum of PDF417, and more than Data Matrix (1) and Aztec (0) need.

`Meziantou.Framework.Imaging.Barcodes` also draws them on a canvas, like QR codes: see [Images](08-Images.md). The terminal renderer writes them as text: see [Terminal output](07-TerminalOutput.md).
