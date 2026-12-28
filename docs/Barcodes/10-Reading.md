---
title: Reading
description: Read QR codes, Data Matrix, PDF417, Aztec symbols and linear barcodes from images, modules or scan lines.
---

The packages read the codes back: `Meziantou.Framework.Imaging.Barcodes` finds the codes of an image, and `Meziantou.Framework.Barcodes` decodes every symbology from its modules, or the linear barcodes from the widths of their bars.

## Reading images

`Meziantou.Framework.Imaging.Barcodes` reads the codes of the images of [Meziantou.Framework.Imaging](../Imaging/01-Introduction.md): any format it loads. Install it:

<InstallNuGetPackage Id="Meziantou.Framework.Imaging.Barcodes" />

[ReadQRCodes](cref:Meziantou.Framework.Imaging.Barcodes.QRCodeImageReader.ReadQRCodes) finds the QR codes, Micro QR codes and rMQR codes of an image and decodes them. It gives each one once, with its [Result](cref:Meziantou.Framework.Imaging.Barcodes.QRCodeImageResult.Result) and its [Corners](cref:Meziantou.Framework.Imaging.Barcodes.QRCodeImageResult.Corners) in the image. A symbol without data (an empty text) is not read: in an image, it comes from modules that error correction turned into a valid symbol. Symbols do not overlap: a Micro QR or rMQR code whose finder pattern is inside a symbol already read (the data of a QR code can draw a finder-like pattern) is not a result.

<!-- ref:../../tests/Meziantou.Framework.Imaging.Barcodes.Tests/ImageRendererTests.cs;region=ImagingBarcodes_ReadQRCodes;format=md-fenced-code-block;dedent=true -->
```csharp
using var image = QRCode.Create("https://www.meziantou.net").ToImage(); // or Image.Load("photo.png")

var results = image.ReadQRCodes();

var result = Assert.Single(results);
Assert.Equal("https://www.meziantou.net", result.Text);

// The corners of the symbol in the image: top-left, top-right, bottom-right, bottom-left
var topLeft = result.Corners[0];
Assert.True(topLeft.DistanceTo(new PointD(40, 40)) < 1); // after the quiet zone of 4 modules of 10 pixels
```
<!-- endref -->

The readers read generated, printed and scanned images, and photographs taken with a phone: the symbols can be rotated, mirrored, scaled, blurred, compressed, unevenly lit (a shadow, a gradient) or photographed at an angle. A local threshold classifies the pixels as dark or light whatever the lighting, and the corners of the finder patterns of a QR code (and its alignment patterns), the timing patterns of a Micro QR code, the timing pattern and the finder sub-pattern of an rMQR code, the edges of a Data Matrix symbol, the start and stop patterns of a PDF417 symbol and the bullseye of an Aztec symbol give the perspective. A symbol needs its quiet zone and modules of about 2 pixels or more. Smaller modules, down to about 1.5 pixels, are often read too: when nothing is read but the image shows a symbol with small modules, the image is enlarged and searched again. A QR code can also be on a curved or crumpled surface, such as a bottle, the page of an open book or a wrinkled label: the reader follows its timing patterns, then finds each module from the ones around it. A standard QR code is also read when one of its three finder patterns is torn off or hidden. When the QR codes of an image are not all read, the image is smoothed, then reduced by half, and searched again: the noise of a photograph taken in the dark hides the finder patterns. An image out of focus is sharpened and searched again. Symbols printed light on a dark background are read when the image has none printed dark on light. A transparent background reads as white. When an image holds several symbols and the finder pattern of one of them is found but not its data, the image is also searched with two other thresholds: a photograph of many labels takes longer to read when one of them is damaged.

The readers are checked against the sample images of [zxing-cpp](https://github.com/zxing-cpp/zxing-cpp), including photographs and images without symbols. For the photographs they read and their limits, see [Limitations](11-Limitations.md).

[QRCodeReadingOptions](cref:Meziantou.Framework.Imaging.Barcodes.QRCodeReadingOptions) limits the [Types](cref:Meziantou.Framework.Imaging.Barcodes.QRCodeReadingOptions.Types) to read and the [MaximumResults](cref:Meziantou.Framework.Imaging.Barcodes.QRCodeReadingOptions.MaximumResults).

[ReadBarcodes2D](cref:Meziantou.Framework.Imaging.Barcodes.Barcode2DImageReader.ReadBarcodes2D) reads the Data Matrix, PDF417 and Aztec symbols of an image the same way, with [Barcode2DReadingOptions](cref:Meziantou.Framework.Imaging.Barcodes.Barcode2DReadingOptions). The symbols can be in any orientation; the start and stop patterns of a PDF417 symbol must both be in the image. Symbols do not overlap: when a symbol is read inside another one (the modules of a Data Matrix symbol that look like the bullseye of an Aztec symbol), only the larger one is returned. An Aztec symbol is read only when at least four fifths of the 9x9 modules at the center of its bullseye are right, and a full-range one only when at least four fifths of the modules of its reference grid are right.

<!-- ref:../../tests/Meziantou.Framework.Imaging.Barcodes.Tests/ImageRendererTests.cs;region=ImagingBarcodes_ReadBarcodes2D;format=md-fenced-code-block;dedent=true -->
```csharp
using var image = Barcode2D.CreateDataMatrix("https://www.meziantou.net").ToImage(); // or Image.Load("label.png")

var results = image.ReadBarcodes2D();

var result = Assert.Single(results);
Assert.Equal((Barcode2DType.DataMatrix, "https://www.meziantou.net"), (result.Result.Type, result.Text));
```
<!-- endref -->

[ReadBarcodes](cref:Meziantou.Framework.Imaging.Barcodes.BarcodeImageReader.ReadBarcodes) reads the linear barcodes, with [BarcodeReadingOptions](cref:Meziantou.Framework.Imaging.Barcodes.BarcodeReadingOptions). Parallel scan lines cross the image horizontally, vertically and at 30°, 60°, 120° and 150°: a barcode turned by another angle is read when a line crosses all its bars. The edges of the bars are found in the grayscale image, between the pixels, so that small and blurred barcodes keep the widths of their bars, and the outside of the image reads as white: a barcode cropped at its first and last bars is read. A barcode must be crossed by two lines that agree; Code 39, Codabar and ITF, whose check is weak or missing, by lines that cover at least 4% of their length, with 4 characters or more for Codabar and 6 digits or more for ITF, so that the patterns of other barcodes and of text are not read as them. The text printed under the bars is not read: it is not needed.

<!-- ref:../../tests/Meziantou.Framework.Imaging.Barcodes.Tests/ImageRendererTests.cs;region=ImagingBarcodes_ReadBarcodes;format=md-fenced-code-block;dedent=true -->
```csharp
using var image = Barcode.CreateEan13("590123412345").ToImage(); // or Image.Load("product.jpg")

var results = image.ReadBarcodes();

var result = Assert.Single(results);
Assert.Equal((BarcodeType.Ean13, "5901234123457"), (result.Result.Type, result.Text));
```
<!-- endref -->

## Reading modules

[QRCodeDecoder](cref:Meziantou.Framework.Barcodes.QRCodeDecoder) reads the data of a QR code from its modules: it reads the format information, fixes the errors that the error correction can fix, and decodes the segments. It reads the three kinds of QR codes: standard QR codes, Micro QR codes and rMQR codes.

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/QRCodeTests.cs;region=QRCodeDecoder_Decode;format=md-fenced-code-block;dedent=true -->
```csharp
var qrCode = QRCode.Create("https://www.meziantou.net", ErrorCorrectionLevel.M);

var result = QRCodeDecoder.Decode(qrCode);

Assert.Equal("https://www.meziantou.net", result.Text);
Assert.Equal((QRCodeType.Standard, 2, ErrorCorrectionLevel.M), (result.Type, result.Version, result.ErrorCorrectionLevel));
```
<!-- endref -->

The decoder works on modules, not on pixels. Pass the modules as a matrix of `bool`, `true` for dark, indexed by row then column, without the quiet zone. The size of the matrix gives the kind of symbol: a square of 21 to 177 modules is a standard QR code, a square of 11 to 17 modules a Micro QR code, and a rectangle an rMQR code.

[QRCodeDecoder.TryDecode](cref:Meziantou.Framework.Barcodes.QRCodeDecoder.TryDecode) returns `false` when the modules are not a QR code it can read; [QRCodeDecoder.Decode](cref:Meziantou.Framework.Barcodes.QRCodeDecoder.Decode) throws a `FormatException` that tells why.

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/QRCodeTests.cs;region=QRCodeDecoder_DecodeModules;format=md-fenced-code-block;dedent=true -->
```csharp
// The modules, true for dark, indexed by row then column, without quiet zone
var qrCode = QRCode.Create("HELLO WORLD", ErrorCorrectionLevel.Q);
var modules = new bool[qrCode.Height, qrCode.Width];
for (var row = 0; row < qrCode.Height; row++)
{
    for (var column = 0; column < qrCode.Width; column++)
    {
        modules[row, column] = qrCode[row, column];
    }
}

// Damage the symbol: the error correction restores the data
for (var column = 9; column < 14; column++)
{
    modules[12, column] = !modules[12, column];
}

Assert.True(QRCodeDecoder.TryDecode(modules, out var result));
Assert.Equal("HELLO WORLD", result.Text);
Assert.True(result.CorrectedErrorCount > 0);
```
<!-- endref -->

A standard or Micro QR code read in a mirror has its rows and columns swapped: the decoder reads it too, and sets [IsMirrored](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.IsMirrored).

## What the result holds

[QRCodeDecodeResult](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult) gives:

- [Text](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.Text): the data as text. The byte segments are decoded with the character set of the ECI designator that precedes them. Without one, they are decoded as UTF-8 when they are valid UTF-8, which is what [QRCode.Create](cref:Meziantou.Framework.Barcodes.QRCode.Create) writes, as Shift JIS when they look like Japanese text in Shift JIS (a word of 3 katakana or kanji, or bytes that are control characters in ISO/IEC 8859-1), which many Japanese generators write, and as ISO/IEC 8859-1 otherwise.
- [Segments](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.Segments): the segments of the data, with their [Mode](cref:Meziantou.Framework.Barcodes.QRCodeSegment.Mode), their [Text](cref:Meziantou.Framework.Barcodes.QRCodeSegment.Text), the raw [Bytes](cref:Meziantou.Framework.Barcodes.QRCodeSegment.Bytes) of a byte segment, and the [EciAssignmentNumber](cref:Meziantou.Framework.Barcodes.QRCodeSegment.EciAssignmentNumber) of an ECI designator. Read the bytes when the QR code holds binary data. Pass the segments to [QRCode.Create](cref:Meziantou.Framework.Barcodes.QRCode.Create) to encode the same data again.
- [IsGs1](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.IsGs1) and [ApplicationIndicator](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.ApplicationIndicator): the kind of data that a FNC1 mode indicator declares. See [GS1 QR codes](#gs1-qr-codes).
- The parameters of the symbol: [Type](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.Type), [Version](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.Version), [ErrorCorrectionLevel](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.ErrorCorrectionLevel) and [MaskPattern](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.MaskPattern).
- [CorrectedErrorCount](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.CorrectedErrorCount): the number of codewords the error correction fixed. A high count means a damaged symbol. Micro QR version M1 only detects errors: the decoder rejects an M1 symbol with an error.

## GS1 QR codes

A standard QR code or an rMQR code with a FNC1 mode indicator in first position holds GS1 element strings: [IsGs1](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.IsGs1) is `true`, and the text is the human-readable interpretation, each application identifier in parentheses. When an application identifier is unknown, the text is the element strings, with a GS character (U+001D) for each FNC1 separator.

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/QRCodeTests.cs;region=QRCodeDecoder_DecodeGs1;format=md-fenced-code-block;dedent=true -->
```csharp
var qrCode = QRCode.CreateGs1(
    new Gs1Element("01", "09521234543213"),
    new Gs1Element("10", "ABC123"),
    new Gs1Element("21", "XYZ"));

var result = QRCodeDecoder.Decode(qrCode);

Assert.True(result.IsGs1);
Assert.Equal("(01)09521234543213(10)ABC123(21)XYZ", result.Text);
```
<!-- endref -->

With a FNC1 mode indicator in second position, the data follows the standard of another industry. [ApplicationIndicator](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.ApplicationIndicator) gives the two digits or the letter that identify it, and the text starts with them.

The segments keep the characters as they are encoded: in an alphanumeric segment of these codes, a FNC1 separator is a `%` and a `%` of the data is `%%`. For the same reason, [QRCode.Create](cref:Meziantou.Framework.Barcodes.QRCode.Create) does not encode the same code again from these segments: the FNC1 mode indicator is not one of them.

## Structured append

The symbols of a structured append sequence each hold a part of the data. [StructuredAppend](cref:Meziantou.Framework.Barcodes.QRCodeDecodeResult.StructuredAppend) gives the place of a symbol in its sequence, and [QRCodeDecoder.MergeStructuredAppend](cref:Meziantou.Framework.Barcodes.QRCodeDecoder.MergeStructuredAppend) puts the data back together. It checks that every symbol of the sequence is there, once, and that the parity of the data matches.

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/QRCodeTests.cs;region=QRCodeDecoder_MergeStructuredAppend;format=md-fenced-code-block;dedent=true -->
```csharp
var text = "Structured append splits this text across several QR codes, and the reader puts it back together.";
var symbols = QRCode.CreateStructuredAppend(text, ErrorCorrectionLevel.M, new QRCodeOptions { MaximumVersion = 2 });

// The symbols can be read in any order
var results = symbols.Reverse().Select(QRCodeDecoder.Decode).ToList();

Assert.Equal(text, QRCodeDecoder.MergeStructuredAppend(results));
```
<!-- endref -->

## Data Matrix, PDF417 and Aztec

[Barcode2DDecoder](cref:Meziantou.Framework.Barcodes.Barcode2DDecoder) reads Data Matrix (ECC 200, including the sizes of the rectangular extension), PDF417 and Aztec symbols. Pass the modules and the type of the symbol: the decoder finds the orientation of a Data Matrix or Aztec symbol from its finder pattern, mirrored included, and reads the rows of a PDF417 symbol from either side. A row of a PDF417 symbol can span several rows of the matrix.

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/DataMatrixTests.cs;region=Barcode2DDecoder_Decode;format=md-fenced-code-block;dedent=true -->
```csharp
var dataMatrix = Barcode2D.CreateDataMatrix("https://www.meziantou.net");

var result = Barcode2DDecoder.Decode(dataMatrix);

Assert.Equal("https://www.meziantou.net", result.Text);
Assert.Equal(Barcode2DType.DataMatrix, result.Type);
```
<!-- endref -->

### Macro PDF417

The symbols of a Macro PDF417 sequence each hold a part of the data. [MacroPdf417](cref:Meziantou.Framework.Barcodes.Barcode2DDecodeResult.MacroPdf417) is not `null` for these symbols: it gives the place of the symbol in its sequence, the identifier of the sequence, and the description of the file when the symbol holds it. [Barcode2DDecoder.MergeMacroPdf417](cref:Meziantou.Framework.Barcodes.Barcode2DDecoder.MergeMacroPdf417) puts the data back together, and checks that every symbol of the sequence is there, once:

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/Pdf417Tests.cs;region=Barcode2DDecoder_MergeMacroPdf417;format=md-fenced-code-block;dedent=true -->
```csharp
var text = "Macro PDF417 splits this text across several symbols, and the reader puts it back together.";
var symbols = Barcode2D.CreateMacroPdf417(text, new Pdf417Options { Columns = 3, MaximumRows = 15 });

// The symbols can be read in any order
var results = symbols.Reverse().Select(Barcode2DDecoder.Decode).ToList();

Barcode2DDecodeResult merged = Barcode2DDecoder.MergeMacroPdf417(results);
Assert.Equal(text, merged.Text);
```
<!-- endref -->

The result has the [Text](cref:Meziantou.Framework.Barcodes.Barcode2DDecodeResult.Text) and the [Bytes](cref:Meziantou.Framework.Barcodes.Barcode2DDecodeResult.Bytes) of the whole sequence. Use it instead of joining the texts of the symbols: a character set declared in a symbol goes on in the next ones, and some encoders split a character between two symbols.

The file size and the checksum that a sequence can declare are in [FileSize](cref:Meziantou.Framework.Barcodes.MacroPdf417Info.FileSize) and [Checksum](cref:Meziantou.Framework.Barcodes.MacroPdf417Info.Checksum), but the decoder does not compare them with the data.

[Barcode2DDecodeResult](cref:Meziantou.Framework.Barcodes.Barcode2DDecodeResult) gives the [Text](cref:Meziantou.Framework.Barcodes.Barcode2DDecodeResult.Text), the raw [Bytes](cref:Meziantou.Framework.Barcodes.Barcode2DDecodeResult.Bytes), the [EciAssignmentNumber](cref:Meziantou.Framework.Barcodes.Barcode2DDecodeResult.EciAssignmentNumber) of the first ECI designator, and the [CorrectedErrorCount](cref:Meziantou.Framework.Barcodes.Barcode2DDecodeResult.CorrectedErrorCount). The bytes are decoded as for QR codes: with the character set of their ECI designator, or as UTF-8 when they are valid UTF-8, as Shift JIS when they look like Japanese text in Shift JIS, and as ISO/IEC 8859-1 otherwise.

A Data Matrix or Aztec symbol that starts with a FNC1 character holds GS1 element strings: [IsGs1](cref:Meziantou.Framework.Barcodes.Barcode2DDecodeResult.IsGs1) is `true`, and the text is the human-readable interpretation, each application identifier in parentheses. The bytes keep the element strings, with a GS character for each FNC1 separator.

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/DataMatrixTests.cs;region=Barcode2DDecoder_DecodeGs1;format=md-fenced-code-block;dedent=true -->
```csharp
var gs1 = Barcode2D.CreateGs1DataMatrix(
    new Gs1Element("01", "09521234543213"),
    new Gs1Element("10", "ABC123"),
    new Gs1Element("21", "XYZ"));

var result = Barcode2DDecoder.Decode(gs1);

// The human-readable interpretation, and the bytes with a GS character for each FNC1 separator
Assert.True(result.IsGs1);
Assert.Equal("(01)09521234543213(10)ABC123(21)XYZ", result.Text);
Assert.Equal("010952123454321310ABC123\u001D21XYZ"u8.ToArray(), result.Bytes.ToArray());
```
<!-- endref -->

## Linear barcodes

[BarcodeDecoder](cref:Meziantou.Framework.Barcodes.BarcodeDecoder) reads Code 39, Code 93, Code 128, GS1-128, EAN-8, EAN-13, UPC-A, UPC-E (with their 2- and 5-digit add-ons), Codabar, ITF and all the GS1 DataBar symbols. Pass a [Barcode](cref:Meziantou.Framework.Barcodes.Barcode) or its modules: the text is the one that [Barcode.Text](cref:Meziantou.Framework.Barcodes.Barcode.Text) gives for a generated barcode. The check characters of Code 39 and the start and stop characters of Codabar are part of it, the add-on follows a space, and GS1 data is its human-readable interpretation. When the data has an application identifier that the GS1 dictionary does not know, the decoder cannot tell where its elements end: the text is then the element strings as they are encoded, with a GS character (U+001D) for each FNC1 separator, and the type is still [BarcodeType.Gs1128](cref:Meziantou.Framework.Barcodes.BarcodeType.Gs1128).

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/BarCode128Tests.cs;region=BarcodeDecoder_Decode;format=md-fenced-code-block;dedent=true -->
```csharp
var barcode = Barcode.CreateCode128("SKU-123456");

var result = BarcodeDecoder.Decode(barcode);

Assert.Equal((BarcodeType.Code128, "SKU-123456"), (result.Type, result.Text));
```
<!-- endref -->

An EAN-13 symbol whose first digit is 0 has the same bars as a UPC-A symbol: the decoder reports it as [BarcodeType.UpcA](cref:Meziantou.Framework.Barcodes.BarcodeType.UpcA), with 12 digits.

### Scan lines

[BarcodeDecoder.DecodeScanLines](cref:Meziantou.Framework.Barcodes.BarcodeDecoder.DecodeScanLines) reads the barcodes that scan lines cross. A scan line is the widths of its light and dark runs, starting with a light run, in any unit, such as the pixels of a row of an image. The decoder reads each line in both directions, measures the widths relative to each other, corrects bars that are uniformly too wide or too narrow, and requires the quiet zones around a symbol. The rows of a stacked GS1 DataBar symbol are put together from the lines that cross them. Barcodes do not overlap: a symbol read inside the bars of a symbol that has a check character, on the same lines, is not a result. A GS1 DataBar Limited symbol, whose check character is weak, can be read in a row of a GS1 DataBar Expanded Stacked symbol: the stacked symbol replaces it.

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/BarCode128Tests.cs;region=BarcodeDecoder_DecodeScanLines;format=md-fenced-code-block;dedent=true -->
```csharp
// A scan line: the widths of its light and dark runs, starting with a light run, here 3 pixels per module
var barcode = Barcode.CreateEan13("590123412345");
var runs = new List<int> { 30 };
for (var column = 0; column < barcode.Width; column++)
{
    if (barcode[0, column] != (runs.Count % 2 == 0))
    {
        runs.Add(0);
    }

    runs[^1] += 3;
}

// The quiet zone after the last bar
runs.Add(30);

var results = BarcodeDecoder.DecodeScanLines([runs.ToArray()]);

var result = Assert.Single(results);
Assert.Equal((BarcodeType.Ean13, "5901234123457"), (result.Type, result.Text));
Assert.Equal((30, 30 + (95 * 3)), (result.Start, result.End));
```
<!-- endref -->

A result gives the lines that cross the barcode ([FirstScanLine](cref:Meziantou.Framework.Barcodes.BarcodeDecodeResult.FirstScanLine) and [LastScanLine](cref:Meziantou.Framework.Barcodes.BarcodeDecodeResult.LastScanLine)) and its position on them ([Start](cref:Meziantou.Framework.Barcodes.BarcodeDecodeResult.Start) and [End](cref:Meziantou.Framework.Barcodes.BarcodeDecodeResult.End)). Code 39 without check character, Codabar and ITF have no check character: a damaged line can read as another text, so require several lines to agree.
