using Meziantou.Framework.Barcodes.Internal;

namespace Meziantou.Framework.Barcodes;

/// <summary>
/// Represents the content of a Data Matrix, PDF417 or Aztec symbol read by <see cref="Barcode2DDecoder"/>.
/// </summary>
public sealed class Barcode2DDecodeResult
{
    private readonly byte[] _bytes;

    internal Barcode2DDecodeResult(Barcode2DType type, DecodedDataBuilder data, bool isGs1, int correctedErrorCount)
    {
        Type = type;
        Text = data.GetText(isGs1);
        _bytes = data.GetBytes();
        EciAssignmentNumber = data.FirstEci;
        IsGs1 = isGs1;
        CorrectedErrorCount = correctedErrorCount;
        MacroPdf417 = data.MacroPdf417;

        // The text of a sequence is not always the one of its symbols put together: a character set goes on in the next symbols
        Data = data.MacroPdf417 is null ? null : data;
    }

    /// <summary>Gets the data of a symbol of a Macro PDF417 sequence, or <see langword="null"/>.</summary>
    internal DecodedDataBuilder? Data { get; }

    /// <summary>Gets the type of the symbol.</summary>
    public Barcode2DType Type { get; }

    /// <summary>
    /// Gets the text of the data. The bytes are decoded with the character set of the ECI designator that precedes them;
    /// without one, as UTF-8 when they are valid UTF-8, as Shift JIS when they look like Japanese text in Shift JIS, and as
    /// ISO/IEC 8859-1 otherwise. The FNC1 characters that separate the elements of GS1 data are GS characters (U+001D).
    /// For GS1 data (<see cref="IsGs1"/>), the text is the human-readable interpretation: each application identifier in
    /// parentheses, followed by its data.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Gets the bytes of the data, without the ECI designators. The FNC1 characters that separate the elements of GS1 data
    /// are GS bytes (0x1D); the FNC1 that marks GS1 data at the start of the symbol is not included.
    /// </summary>
    public ReadOnlyMemory<byte> Bytes => _bytes;

    /// <summary>Gets the assignment number of the first ECI designator of the data, or <see langword="null"/>.</summary>
    public int? EciAssignmentNumber { get; }

    /// <summary>Gets whether the data is GS1 element strings: the symbol starts with a FNC1 character.</summary>
    public bool IsGs1 { get; }

    /// <summary>
    /// Gets the place of a PDF417 symbol in a Macro PDF417 sequence, or <see langword="null"/> when the symbol holds all of
    /// its data. Use <see cref="Barcode2DDecoder.MergeMacroPdf417(IEnumerable{Barcode2DDecodeResult})"/> to put the data of
    /// the symbols back together.
    /// </summary>
    public MacroPdf417Info? MacroPdf417 { get; }

    /// <summary>Gets the number of codewords that the error correction fixed.</summary>
    public int CorrectedErrorCount { get; }

    /// <inheritdoc/>
    public override string ToString() => Text;
}
