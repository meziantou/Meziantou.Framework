using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>
/// Reads trusted lists (ETSI TS 119 612) and checks their XAdES signatures: the list of trusted lists of the European
/// Union and the lists of the member states, or one list.
/// </summary>
public static class PdfTrustedLists
{
    private const string XmlMimeType = "application/vnd.etsi.tsl+xml";

    /// <summary>
    /// Downloads the list of trusted lists of the European Union, checks its signature with the pinned certificates of the
    /// options, then downloads the list of each territory it points to, and checks its signature with the certificates the
    /// list of trusted lists gives for the territory.
    /// </summary>
    /// <param name="httpClient">The client the lists are downloaded with.</param>
    /// <param name="options">The address of the list of trusted lists, and the certificates it can be signed with.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The lists. A list of a territory that cannot be read is reported in <see cref="PdfTrustedListSet.Failures"/>.</returns>
    /// <exception cref="ArgumentException">The options pin no certificate.</exception>
    /// <exception cref="HttpRequestException">The list of trusted lists could not be downloaded.</exception>
    /// <exception cref="CryptographicException">The signature of the list of trusted lists is not valid, or is not made with a pinned certificate.</exception>
    /// <exception cref="InvalidDataException">The list of trusted lists is not a trusted list, is too large, or is out of date (past its next update) and <see cref="PdfTrustedListOptions.AllowExpiredLists"/> is not set.</exception>
    [RequiresUnreferencedCode(TrustedListSignature.TrimmingMessage)]
    [RequiresDynamicCode(TrustedListSignature.TrimmingMessage)]
    public static async Task<PdfTrustedListSet> OpenEuAsync(HttpClient httpClient, PdfTrustedListOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        if (options.ListOfTrustedListsSigningCertificates.Count == 0 && options.ListOfTrustedListsSigningCertificateDigests.Count == 0)
            throw new ArgumentException("The options pin no certificate of the list of trusted lists", nameof(options));

        var now = DateTimeOffset.UtcNow;
        var data = await DownloadAsync(httpClient, options.ListOfTrustedListsUri, options.MaxListSize, cancellationToken).ConfigureAwait(false);
        var listOfTrustedLists = Open(data, options.ListOfTrustedListsSigningCertificates, options.ListOfTrustedListsSigningCertificateDigests);
        CheckUpToDate(listOfTrustedLists, options, now);

        var lists = new List<PdfTrustedList>();
        var failures = new List<PdfTrustedListFailure>();
        foreach (var pointer in listOfTrustedLists.Pointers)
        {
            // The XML form of the lists of the territories; the list of trusted lists points to itself too
            if (!string.Equals(pointer.MimeType, XmlMimeType, StringComparison.OrdinalIgnoreCase)
                || string.Equals(pointer.Territory, listOfTrustedLists.Territory, StringComparison.OrdinalIgnoreCase)
                || (options.Territories.Count > 0 && !options.Territories.Contains(pointer.Territory ?? "", StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            try
            {
                var listData = await DownloadAsync(httpClient, pointer.Location, options.MaxListSize, cancellationToken).ConfigureAwait(false);
                var list = Open(listData, pointer.Certificates, []);
                if (!string.Equals(list.Territory, pointer.Territory, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"The list of the territory '{pointer.Territory}' is the list of the territory '{list.Territory}'");

                CheckUpToDate(list, options, now);
                lists.Add(list);
            }
            catch (Exception ex) when (ex is HttpRequestException or CryptographicException or InvalidDataException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                failures.Add(new PdfTrustedListFailure(pointer.Territory, pointer.Location, ex));
            }
        }

        return new PdfTrustedListSet(listOfTrustedLists, lists, failures);
    }

    /// <summary>Reads a trusted list and checks its signature: it must be signed with one of the certificates.</summary>
    /// <param name="stream">The XML of the list.</param>
    /// <param name="signingCertificates">The certificates the list can be signed with: for the list of a territory, those the list of trusted lists gives for it.</param>
    /// <returns>The list.</returns>
    /// <exception cref="CryptographicException">The signature of the list is not valid, or is not made with one of the certificates.</exception>
    /// <exception cref="InvalidDataException">The stream does not hold a trusted list.</exception>
    [RequiresUnreferencedCode(TrustedListSignature.TrimmingMessage)]
    [RequiresDynamicCode(TrustedListSignature.TrimmingMessage)]
    public static PdfTrustedList OpenSigned(Stream stream, IEnumerable<X509Certificate2> signingCertificates)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(signingCertificates);
        return Open(ReadAll(stream), signingCertificates, []);
    }

    /// <summary>Checks that a downloaded list is not out of date: a list past its next update, or closed (no next update), is not trusted.</summary>
    private static void CheckUpToDate(PdfTrustedList list, PdfTrustedListOptions options, DateTimeOffset now)
    {
        if (options.AllowExpiredLists)
            return;

        if (list.NextUpdate is not { } nextUpdate)
            throw new InvalidDataException($"The trusted list of the territory '{list.Territory}' is closed: it has no next update");

        if (nextUpdate < now)
            throw new InvalidDataException($"The trusted list of the territory '{list.Territory}' is out of date: its next update was due on {nextUpdate:O}");
    }

    [RequiresUnreferencedCode(TrustedListSignature.TrimmingMessage)]
    [RequiresDynamicCode(TrustedListSignature.TrimmingMessage)]
    internal static PdfTrustedList Open(byte[] data, IEnumerable<X509Certificate2> certificates, IEnumerable<string> digests)
    {
        var document = TrustedListSignature.Load(data);
        TrustedListSignature.Verify(document, certificates, digests);
        return TrustedListReader.Read(data, document);
    }

    internal static byte[] ReadAll(Stream stream, int maxSize = TrustedListReader.MaxListSize)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > maxSize)
                throw new InvalidDataException("The trusted list is too large");

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static async Task<byte[]> DownloadAsync(HttpClient httpClient, Uri uri, int maxSize, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maxSize)
            throw new InvalidDataException($"The trusted list '{uri}' is larger than {maxSize} bytes");

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxSize)
                    throw new InvalidDataException($"The trusted list '{uri}' is larger than {maxSize} bytes");

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
    }
}
