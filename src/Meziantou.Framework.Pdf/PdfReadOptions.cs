using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf;

/// <summary>The options of <see cref="PdfDocument.Open(byte[], PdfReadOptions?)"/>. The limits bound the memory and the work of hostile files.</summary>
public sealed class PdfReadOptions
{
    internal const long DefaultMaxDecodedStreamLength = 256L * 1024 * 1024;
    internal const int DefaultMaxNestingDepth = 256;

    /// <summary>Gets the default options.</summary>
    public static PdfReadOptions Default { get; } = new();

    /// <summary>Gets the maximum length of the decoded data of one stream, and of the content streams of a page together, in bytes. The default is 256 MiB.</summary>
    /// <remarks>
    /// The objects read from the decoded data take more memory than the data, which is limited too. The operations of the
    /// contents of a page that is edited take up to 4 times this length, and at least 256 MiB. The objects of the object
    /// streams of a document take up to 256 MiB and 256 times the length of the file; a value over 256 MiB adds 4 times the
    /// difference.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public long MaxDecodedStreamLength
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = DefaultMaxDecodedStreamLength;

    /// <summary>Gets the maximum depth of nested arrays and dictionaries. The default is 256.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int MaxNestingDepth
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = DefaultMaxNestingDepth;

    /// <summary>Gets the password of an encrypted document: the user or the owner password. The default is the empty password.</summary>
    public string? Password { get; init; }

    /// <summary>
    /// Gets the certificate, with its private key, of a recipient of a document encrypted for certificates (the public-key
    /// security handler, <c>/Adobe.PubSec</c>). The default is <see langword="null"/>.
    /// </summary>
    public X509Certificate2? Certificate { get; init; }

    /// <summary>
    /// Gets a value indicating whether a document opened over HTTP (<see cref="PdfDocument.OpenAsync(HttpClient, Uri, PdfReadOptions?, CancellationToken)"/>)
    /// can download the whole file: to repair a damaged file, which scans it, or to look for a header beyond the first
    /// kilobyte. When it is <see langword="false"/>, such a file throws <see cref="UnsupportedPdfFeatureException"/>. The
    /// default is <see langword="true"/>.
    /// </summary>
    public bool AllowFullDownload { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the document reads all its objects, its page tree and the data of its streams when
    /// it is opened, so that <see cref="PdfDocument.Diagnostics"/> lists every problem of the file
    /// (<see cref="PdfDocument.ValidateStructure"/>). The default is <see langword="false"/>: the objects are read when
    /// they are first used.
    /// </summary>
    public bool LoadAllObjects { get; init; }
}
