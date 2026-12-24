using System.Globalization;

namespace Meziantou.Framework.Barcodes;

/// <summary>
/// Represents the control block of a Macro PDF417 symbol: the place of the symbol in a sequence that holds a file or a text
/// too large for one symbol, and the optional description of the file.
/// </summary>
/// <seealso cref="Barcode2D.CreateMacroPdf417(string, Pdf417Options?, MacroPdf417Options?)"/>
/// <seealso cref="Barcode2DDecoder.MergeMacroPdf417(IEnumerable{Barcode2DDecodeResult})"/>
public sealed class MacroPdf417Info
{
    internal MacroPdf417Info(int segmentIndex, string fileId)
    {
        SegmentIndex = segmentIndex;
        FileId = fileId;
    }

    /// <summary>Gets the position of the symbol in the sequence, from 0.</summary>
    public int SegmentIndex { get; }

    /// <summary>
    /// Gets the identifier of the sequence, the same in all of its symbols: 3 digits for each codeword, from 000 to 899.
    /// </summary>
    public string FileId { get; }

    /// <summary>Gets whether the symbol is marked as the last one of the sequence.</summary>
    public bool IsLastSegment { get; internal set; }

    /// <summary>Gets the number of symbols of the sequence, or <see langword="null"/> when the symbol does not give it.</summary>
    public int? SegmentCount { get; internal set; }

    /// <summary>Gets the name of the file, or <see langword="null"/>.</summary>
    /// <remarks>A single symbol of the sequence, usually the first one, can hold the description of the file.</remarks>
    public string? FileName { get; internal set; }

    /// <summary>Gets the time stamp of the file, with a precision of one second, or <see langword="null"/>.</summary>
    public DateTimeOffset? Timestamp { get; internal set; }

    /// <summary>Gets the sender of the file, or <see langword="null"/>.</summary>
    public string? Sender { get; internal set; }

    /// <summary>Gets the addressee of the file, or <see langword="null"/>.</summary>
    public string? Addressee { get; internal set; }

    /// <summary>Gets the size of the file that the symbol declares, in bytes, or <see langword="null"/>.</summary>
    public long? FileSize { get; internal set; }

    /// <summary>
    /// Gets the CRC-16 of the file that the symbol declares, or <see langword="null"/>. The decoder does not check it.
    /// </summary>
    public int? Checksum { get; internal set; }

    /// <inheritdoc/>
    public override string ToString()
    {
        return SegmentCount is { } count
            ? string.Create(CultureInfo.InvariantCulture, $"{SegmentIndex + 1}/{count}")
            : string.Create(CultureInfo.InvariantCulture, $"{SegmentIndex + 1}");
    }
}
