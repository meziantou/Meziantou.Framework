using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Parsing;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    // The objects a prefetch of a page reads at most
    private const int MaxPrefetchedObjects = 100_000;

    /// <summary>
    /// Opens a document over HTTP, downloading only the parts of the file it reads (range requests, RFC 9110, 14): the
    /// end of the file and its cross-reference sections when it is opened, then the objects when they are first used. A
    /// server that does not support range requests sends the whole file, which is read from memory.
    /// </summary>
    /// <param name="httpClient">The client that sends the requests. It must stay usable while the document is used.</param>
    /// <param name="uri">The URI of the file.</param>
    /// <param name="options">The read options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">The token to cancel the downloads of the opening.</param>
    /// <returns>The document.</returns>
    /// <remarks>
    /// <para>
    /// The file is downloaded in blocks of 16 KiB, which are kept: each byte is downloaded once. The first page of a
    /// linearized file is downloaded with the first request after the start of the file. The whole file is downloaded when
    /// it must be repaired, and with <see cref="PdfReadOptions.LoadAllObjects"/>, which reads all of it.
    /// </para>
    /// <para>
    /// After the document is opened, an object read for the first time is downloaded synchronously, with
    /// <see cref="HttpClient.Send(HttpRequestMessage, CancellationToken)"/>, which some platforms (the browser) do not
    /// support: call <see cref="PrefetchPageAsync(int, CancellationToken)"/> to download what a page needs first. A network
    /// error then throws <see cref="HttpRequestException"/> where the object is used. The file must not change while
    /// the document is used.
    /// </para>
    /// <para>
    /// <see cref="HttpClient.Timeout"/> applies to the headers of each response, then to each 16 KiB of its body: a server
    /// that stops sending the file throws <see cref="TaskCanceledException"/>, whose inner exception is a
    /// <see cref="TimeoutException"/>, when the document is opened or where the object is used.
    /// </para>
    /// </remarks>
    /// <exception cref="HttpRequestException">The server returned an error, or a range that is not the one requested.</exception>
    /// <exception cref="TaskCanceledException">The server did not send the file during <see cref="HttpClient.Timeout"/>, or <paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="InvalidPdfContentException">The file is not a PDF document, or it cannot be recovered.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">The file must be repaired, which reads the whole file, and <see cref="PdfReadOptions.AllowFullDownload"/> is <see langword="false"/>.</exception>
    /// <exception cref="PdfResourceLimitException">The document exceeds a limit of the options.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and the password of the options does not open it.</exception>
    public static async Task<PdfDocument> OpenAsync(HttpClient httpClient, Uri uri, PdfReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(uri);
        options ??= PdfReadOptions.Default;
        var (input, wholeFile) = await HttpRangePdfInput.OpenAsync(httpClient, uri, options.AllowFullDownload, cancellationToken).ConfigureAwait(false);
        if (wholeFile is { } data)
            return Open(data, options);

        var start = new byte[(int)Math.Min(input!.Length, HttpRangePdfInput.BlockSize)];
        start = start[..input.Read(0, start)];
        if (LinearizationReader.TryRead(start, input.Length) is { } linearization)
        {
            await input.PrefetchAsync([(0, (int)Math.Min(linearization.EndOfFirstPage, int.MaxValue))], cancellationToken).ConfigureAwait(false);
        }

        var document = await input.RunDeferred(() => new PdfDocument(PdfFileReader.Open(input, options)), cancellationToken).ConfigureAwait(false);
        if (options.LoadAllObjects)
        {
            // Every object is read: the file is downloaded with a few large requests, not with one for each object
            await input.PrefetchAllAsync(cancellationToken).ConfigureAwait(false);
            document.ValidateStructure();
        }

        return document;
    }

    /// <summary>
    /// Downloads what a page of a document opened over HTTP needs and that is not downloaded yet: its objects, the data of
    /// its content streams, of its resources (fonts, images, forms) and of its annotations. The page is then read without
    /// network requests. The method does nothing for a document that was not opened over HTTP. An object that cannot be
    /// read is skipped: reading the page reports the error if the page needs the object. A few requests are sent at the same
    /// time.
    /// </summary>
    /// <param name="pageIndex">The zero-based index of the page.</param>
    /// <param name="cancellationToken">The token to cancel the downloads.</param>
    /// <returns>A task that completes when the page is downloaded.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not the index of a page.</exception>
    /// <exception cref="HttpRequestException">The server returned an error.</exception>
    /// <exception cref="TaskCanceledException">The server did not send the file during <see cref="HttpClient.Timeout"/>, or <paramref name="cancellationToken"/> was canceled.</exception>
    public Task PrefetchPageAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        if (Reader?.Input is not HttpRangePdfInput input)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, Pages.Count);
            return Task.CompletedTask;
        }

        // The progress is kept from one run to the next: a run only reads what the previous ones missed
        var prefetch = new PagePrefetch(this, pageIndex);
        return input.RunDeferred(prefetch.Run, cancellationToken);
    }

    /// <summary>
    /// Reads the objects a page uses and the data of their streams, without the other pages they refer to (destinations,
    /// parents). An object or the data of a stream whose bytes are not downloaded is set aside: the run goes on with the
    /// others, then reports all the ranges it misses, and the next run reads what was set aside.
    /// </summary>
    private sealed class PagePrefetch(PdfDocument document, int pageIndex)
    {
        private readonly HashSet<PdfObject> _visited = new(ReferenceEqualityComparer.Instance);
        private readonly Stack<PdfObject> _pending = new();
        private List<PdfObject> _missingObjects = [];
        private List<PdfStream> _missingData = [];
        private List<(long Offset, int Length)> _missingRanges = [];
        private PdfDictionary? _pageDictionary;

        public bool Run()
        {
            if (_pageDictionary is null)
            {
                Initialize();
            }

            foreach (var value in _missingObjects)
            {
                _pending.Push(value);
            }

            _missingObjects = [];
            var streams = _missingData;
            _missingData = [];
            foreach (var stream in streams)
            {
                ReadData(stream);
            }

            while (_pending.Count > 0 && _visited.Count < MaxPrefetchedObjects)
            {
                Visit(_pending.Pop());
            }

            if (_missingRanges.Count > 0)
            {
                var ranges = _missingRanges;
                _missingRanges = [];
                throw new PdfInputMissingDataException(ranges);
            }

            if (_pending.Count > 0)
                throw new PdfResourceLimitException($"The page uses more than {MaxPrefetchedObjects} objects: they are not all downloaded");

            return true;
        }

        private void Initialize()
        {
            ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, document.Pages.Count);
            var page = document.Pages[pageIndex];
            _pending.Clear();
            _pending.Push(page.Dictionary);
            if (page.Resources is { } resources)
            {
                _pending.Push(resources);
            }

            // What rendering reads outside the page: the layers of the document, and the form of the widgets (its default
            // resources and appearance)
            foreach (var key in new[] { PdfName.Create("OCProperties"), PdfNames.AcroForm })
            {
                if (document.Catalog[key] is { } value)
                {
                    _pending.Push(value);
                }
            }

            _pageDictionary = page.Dictionary;
        }

        // An object that cannot be read (damaged, nested too deeply, ...) is skipped: its bytes are downloaded, and reading
        // the page reports the error only if the page needs the object (fuzz regression: an object the text does not use)
        private void Visit(PdfObject item)
        {
            PdfObject value;
            bool isOtherPage;
            try
            {
                value = item is PdfReference reference ? reference.Resolve() : item;
                if (_visited.Contains(value))
                    return;

                isOtherPage = value is PdfDictionary dictionary && !ReferenceEquals(dictionary, _pageDictionary) && (dictionary.IsType(PdfNames.Page) || dictionary.IsType(PdfNames.Pages));
            }
            catch (PdfException) when (item is PdfReference)
            {
                return;
            }
            catch (PdfInputMissingDataException ex)
            {
                _missingObjects.Add(item);
                _missingRanges.AddRange(ex.Ranges);
                return;
            }

            _visited.Add(value);
            switch (value)
            {
                case PdfStream stream:
                    ReadData(stream);
                    PushEntries(stream.Dictionary);
                    break;

                // The other pages, which the page tree, the annotations (/P) and the destinations lead to, are not followed:
                // a page or page tree node is not entered, except the page itself. The parents of the form fields are followed
                case PdfDictionary dictionary when !isOtherPage:
                    PushEntries(dictionary);
                    break;
                case PdfArray array:
                    foreach (var child in array)
                    {
                        _pending.Push(child);
                    }

                    break;
            }
        }

        private void ReadData(PdfStream stream)
        {
            try
            {
                _ = stream.EncodedData;
            }
            catch (PdfException)
            {
            }
            catch (PdfInputMissingDataException ex)
            {
                _missingData.Add(stream);
                _missingRanges.AddRange(ex.Ranges);
            }
        }

        private void PushEntries(PdfDictionary dictionary)
        {
            foreach (var (_, item) in dictionary)
            {
                if (item is not null)
                {
                    _pending.Push(item);
                }
            }
        }
    }
}
