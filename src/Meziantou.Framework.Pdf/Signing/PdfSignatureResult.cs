using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>A signed or time-stamped file, with the time stamp authority that stamped it and those that failed.</summary>
public sealed class PdfSignatureResult
{
    internal PdfSignatureResult(byte[] file, Uri? timestampAuthority, IReadOnlyList<PdfTimestampFailure> timestampFailures)
    {
        File = file;
        TimestampAuthority = timestampAuthority;
        TimestampFailures = timestampFailures;
    }

    /// <summary>Gets the file.</summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "The file is the array the methods of PdfSigner return, the caller owns it")]
    public byte[] File { get; }

    /// <summary>Gets the time stamp authority that gave the time stamp, or <see langword="null"/> when the file has no new time stamp.</summary>
    public Uri? TimestampAuthority { get; }

    /// <summary>Gets a value indicating whether a time stamp was added: the signature is PAdES B-T, or the document time stamp was added.</summary>
    public bool IsTimestamped => TimestampAuthority is not null;

    /// <summary>Gets the time stamp authorities that were tried before <see cref="TimestampAuthority"/>, or all of them when none gave a time stamp, with their errors.</summary>
    public IReadOnlyList<PdfTimestampFailure> TimestampFailures { get; }
}
