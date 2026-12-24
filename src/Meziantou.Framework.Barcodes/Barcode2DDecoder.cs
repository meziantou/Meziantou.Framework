using Meziantou.Framework.Barcodes.Internal;
using Meziantou.Framework.Barcodes.Internal.Aztec;
using Meziantou.Framework.Barcodes.Internal.DataMatrix;
using Meziantou.Framework.Barcodes.Internal.Pdf417;

namespace Meziantou.Framework.Barcodes;

/// <summary>
/// Reads the data of Data Matrix (ECC 200), PDF417 and Aztec symbols from their modules, with error correction.
/// </summary>
/// <remarks>
/// <para>
/// The decoder works on modules, not on pixels. To read the symbols of an image, use the <c>ReadBarcodes2D</c> methods of
/// the <c>Meziantou.Framework.Imaging.Barcodes</c> package, which locate the symbols and sample their modules.
/// </para>
/// <para>
/// A Data Matrix or Aztec symbol can be in any orientation, mirrored included: the decoder finds it from the finder
/// pattern. The rows of a PDF417 symbol can be read from either side, and each row of the symbol can span several rows of
/// the matrix, as <see cref="Barcode2D"/> draws them.
/// </para>
/// </remarks>
public static class Barcode2DDecoder
{
    /// <summary>Reads the data of a symbol.</summary>
    /// <param name="barcode">The symbol.</param>
    /// <returns>The content of the symbol.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="barcode"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The decoder cannot read the symbol.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Barcodes.Tests/DataMatrixTests.cs" ref:region="Barcode2DDecoder_Decode" ref:dedent="true">
    /// var dataMatrix = Barcode2D.CreateDataMatrix("https://www.meziantou.net");
    ///
    /// var result = Barcode2DDecoder.Decode(dataMatrix);
    ///
    /// Assert.Equal("https://www.meziantou.net", result.Text);
    /// Assert.Equal(Barcode2DType.DataMatrix, result.Type);
    /// </code>
    /// </example>
    public static Barcode2DDecodeResult Decode(Barcode2D barcode)
    {
        ArgumentNullException.ThrowIfNull(barcode);
        return Decode(barcode.Modules, barcode.Type);
    }

    /// <summary>Reads the data of a symbol from its modules.</summary>
    /// <param name="modules">The modules, <see langword="true"/> for dark, indexed by row then column, without quiet zone.</param>
    /// <param name="type">The type of the symbol.</param>
    /// <returns>The content of the symbol.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="modules"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is not a value of <see cref="Barcode2DType"/>.</exception>
    /// <exception cref="FormatException">The modules are not a symbol of the type, or have more errors than the error correction can fix.</exception>
    public static Barcode2DDecodeResult Decode(bool[,] modules, Barcode2DType type)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ValidateType(type);
        var error = TryDecodeCore(modules, type, out var result);
        if (result is not null)
            return result;

        throw new FormatException(error);
    }

    /// <summary>Tries to read the data of a symbol from its modules.</summary>
    /// <param name="modules">The modules, <see langword="true"/> for dark, indexed by row then column, without quiet zone.</param>
    /// <param name="type">The type of the symbol.</param>
    /// <param name="result">When this method returns <see langword="true"/>, the content of the symbol.</param>
    /// <returns><see langword="true"/> if the modules are a symbol that could be read; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="modules"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is not a value of <see cref="Barcode2DType"/>.</exception>
    public static bool TryDecode(bool[,] modules, Barcode2DType type, [NotNullWhen(true)] out Barcode2DDecodeResult? result)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ValidateType(type);
        TryDecodeCore(modules, type, out result);
        return result is not null;
    }

    /// <summary>Puts the data of a Macro PDF417 sequence back together.</summary>
    /// <param name="results">The decoded symbols of the sequence, in any order.</param>
    /// <returns>
    /// The content of the sequence: its text, its bytes, and the errors fixed in all of its symbols. Its
    /// <see cref="Barcode2DDecodeResult.MacroPdf417"/> is <see langword="null"/>.
    /// </returns>
    /// <remarks>
    /// The text can differ from the texts of the symbols put together: a character set declared in a symbol goes on in the
    /// next ones, and a symbol can end in the middle of a character.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="results"/> is <see langword="null"/> or contains <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// A symbol is not part of a Macro PDF417 sequence, the symbols belong to different sequences, or a symbol is missing or
    /// repeated.
    /// </exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Barcodes.Tests/Pdf417Tests.cs" ref:region="Barcode2DDecoder_MergeMacroPdf417" ref:dedent="true">
    /// var text = "Macro PDF417 splits this text across several symbols, and the reader puts it back together.";
    /// var symbols = Barcode2D.CreateMacroPdf417(text, new Pdf417Options { Columns = 3, MaximumRows = 15 });
    ///
    /// // The symbols can be read in any order
    /// var results = symbols.Reverse().Select(Barcode2DDecoder.Decode).ToList();
    ///
    /// Barcode2DDecodeResult merged = Barcode2DDecoder.MergeMacroPdf417(results);
    /// Assert.Equal(text, merged.Text);
    /// </code>
    /// </example>
    public static Barcode2DDecodeResult MergeMacroPdf417(IEnumerable<Barcode2DDecodeResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        string? fileId = null;
        int? count = null;
        int? lastIndex = null;
        var correctedErrorCount = 0;
        var parts = new SortedList<int, DecodedDataBuilder>();
        foreach (var result in results)
        {
            if (result is null)
                throw new ArgumentNullException(nameof(results), "The sequence contains a null result.");

            if (result is not { MacroPdf417: { } info, Data: { } data })
                throw new ArgumentException("A symbol is not part of a Macro PDF417 sequence.", nameof(results));

            fileId ??= info.FileId;
            count ??= info.SegmentCount;
            if (fileId != info.FileId || (info.SegmentCount is not null && info.SegmentCount != count))
                throw new ArgumentException("The symbols belong to different Macro PDF417 sequences: their file identifier or their number of symbols differ.", nameof(results));

            if (!parts.TryAdd(info.SegmentIndex, data))
                throw new ArgumentException($"The symbol {info} is repeated.", nameof(results));

            if (info.IsLastSegment)
            {
                lastIndex = Math.Max(lastIndex ?? 0, info.SegmentIndex);
            }

            correctedErrorCount += result.CorrectedErrorCount;
        }

        if (parts.Count is 0)
            throw new ArgumentException("The sequence is empty.", nameof(results));

        count ??= lastIndex + 1;
        if (count is null)
            throw new ArgumentException("The last symbol of the sequence is missing.", nameof(results));

        var merged = new DecodedDataBuilder();
        var expectedIndex = 0;
        foreach (var (index, data) in parts)
        {
            if (index >= count)
                throw new ArgumentException($"The symbol {index + 1} is after the last symbol of the sequence, {count}.", nameof(results));

            if (index != expectedIndex)
                break;

            data.AppendTo(merged);
            expectedIndex++;
        }

        if (expectedIndex != count)
            throw new ArgumentException($"The symbol {expectedIndex + 1}/{count} is missing.", nameof(results));

        return new Barcode2DDecodeResult(Barcode2DType.Pdf417, merged, isGs1: false, correctedErrorCount);
    }

    private static void ValidateType(Barcode2DType type)
    {
        if (type is not (Barcode2DType.DataMatrix or Barcode2DType.Pdf417 or Barcode2DType.Aztec))
            throw new ArgumentOutOfRangeException(nameof(type), type, "The type is not a two-dimensional barcode type.");
    }

    private static string TryDecodeCore(bool[,] modules, Barcode2DType type, out Barcode2DDecodeResult? result)
    {
        result = null;
        DecodedDataBuilder? data;
        string? error;
        var isGs1 = false;
        int correctedErrorCount;
        switch (type)
        {
            case Barcode2DType.DataMatrix:
                error = DataMatrixDecoder.TryDecodeAnyOrientation(modules, out data, out isGs1, out correctedErrorCount);
                break;

            case Barcode2DType.Aztec:
                error = AztecDecoder.TryDecode(modules, out data, out isGs1, out correctedErrorCount, out _);
                break;

            default:
                // The rows of the symbol are the rows of the matrix, or its columns when it is turned by a quarter
                data = new DecodedDataBuilder();
                error = Pdf417Decoder.TryDecode(modules, data, out correctedErrorCount);
                // A matrix whose height is not the width of a symbol cannot be a turned symbol: no need to turn it
                if (error is not null && Pdf417Decoder.IsSymbolWidth(modules.GetLength(0)))
                {
                    var turned = new DecodedDataBuilder();
                    if (Pdf417Decoder.TryDecode(MatrixTransforms.Apply(modules, 1), turned, out correctedErrorCount) is null)
                    {
                        data = turned;
                        error = null;
                    }
                }

                break;
        }

        if (error is not null || data is null)
            return error ?? "";

        result = new Barcode2DDecodeResult(type, data, isGs1, correctedErrorCount);
        return "";
    }
}
