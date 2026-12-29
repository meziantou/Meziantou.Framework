namespace Meziantou.Framework.Pdf.Filters;

/// <summary>The limits of the decoding of streams, from the read options of a document.</summary>
internal sealed class PdfDecodeLimits
{
    public PdfDecodeLimits(long maxDecodedStreamLength)
    {
        MaxDecodedStreamLength = maxDecodedStreamLength;
    }

    public static PdfDecodeLimits Default { get; } = new(PdfReadOptions.DefaultMaxDecodedStreamLength);

    public long MaxDecodedStreamLength { get; }

    /// <summary>
    /// Gets the maximum memory of the objects read from decoded data, in bytes: 4 times the length of the data, and at least
    /// 256 MiB. The objects of the usual data take up to 10 times its length, those of the shortest values 45 times.
    /// </summary>
    public long MaxObjectMemory => Math.Max(256L * 1024 * 1024, Math.Min(MaxDecodedStreamLength, long.MaxValue / 4) * 4);

    /// <summary>Gets the diagnostics of the document the streams belong to, which the filters report the damaged data to.</summary>
    public PdfDiagnosticCollector? Diagnostics { get; init; }

    /// <summary>Gets what counts the pixels the JBIG2 filter codes while it decodes them, or <see langword="null"/>. It can throw to stop the decoding.</summary>
    public Action<long>? ChargeWork { get; private init; }

    /// <summary>Gets the same limits, with a function that counts the work of the filters.</summary>
    public PdfDecodeLimits WithWork(Action<long> chargeWork) => new(MaxDecodedStreamLength) { Diagnostics = Diagnostics, ChargeWork = chargeWork };
}
