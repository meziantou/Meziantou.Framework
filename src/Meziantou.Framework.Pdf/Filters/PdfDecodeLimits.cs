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

    /// <summary>Gets the diagnostics of the document the streams belong to, which the filters report the damaged data to.</summary>
    public PdfDiagnosticCollector? Diagnostics { get; init; }

    /// <summary>Gets what counts the pixels the JBIG2 filter codes while it decodes them, or <see langword="null"/>. It can throw to stop the decoding.</summary>
    public Action<long>? ChargeWork { get; private init; }

    /// <summary>Gets the same limits, with a function that counts the work of the filters.</summary>
    public PdfDecodeLimits WithWork(Action<long> chargeWork) => new(MaxDecodedStreamLength) { Diagnostics = Diagnostics, ChargeWork = chargeWork };
}
