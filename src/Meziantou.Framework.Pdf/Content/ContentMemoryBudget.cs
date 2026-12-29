using Meziantou.Framework.Pdf.Filters;

namespace Meziantou.Framework.Pdf.Content;

/// <summary>
/// Counts the memory of the operations that an operation on a page keeps while it changes the contents: an operand takes
/// up to 40 times its bytes in the content.
/// </summary>
/// <param name="limits">The limits of the document: see <see cref="PdfDecodeLimits.MaxObjectMemory"/>.</param>
internal sealed class ContentMemoryBudget(PdfDecodeLimits limits)
{
    private long _used;

    public static ContentMemoryBudget Create(PdfDocument document) => new(document.Reader?.DecodeLimits ?? PdfDecodeLimits.Default);

    /// <exception cref="PdfResourceLimitException">The operations kept take more memory than the limit.</exception>
    public void Charge(long bytes)
    {
        _used += bytes;
        if (_used > limits.MaxObjectMemory)
            throw new PdfResourceLimitException(string.Create(CultureInfo.InvariantCulture, $"The operations of the contents take more than {limits.MaxObjectMemory} bytes of memory ({nameof(PdfReadOptions)}.{nameof(PdfReadOptions.MaxDecodedStreamLength)})"));
    }

    /// <summary>Gives back the memory of operations that are not kept anymore.</summary>
    public void Release(long bytes) => _used -= bytes;
}
