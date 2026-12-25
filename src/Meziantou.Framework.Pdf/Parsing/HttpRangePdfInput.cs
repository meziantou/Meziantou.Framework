using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Pdf.Parsing;

/// <summary>
/// A file read on demand over HTTP with range requests (RFC 9110, 14): the bytes are downloaded in aligned blocks, kept,
/// and the adjacent missing blocks are requested together.
/// </summary>
/// <remarks>
/// A block that is not downloaded yet is downloaded synchronously when it is read (<see cref="HttpClient.Send(HttpRequestMessage, CancellationToken)"/>),
/// except while <see cref="RunDeferred"/> runs: the missing blocks are then reported by
/// <see cref="PdfInputMissingDataException"/>, so that the caller downloads them asynchronously and runs its work again.
/// <see cref="HttpClient.Timeout"/> ends with the headers of a response whose body is read as it comes: the input applies
/// it to the body too, to each block of it, so that a server that stops sending does not block a read forever and a slow
/// download completes.
/// </remarks>
internal sealed class HttpRangePdfInput : PdfInput
{
    public const int BlockSize = 16 * 1024;

    // The blocks a request downloads at most: the adjacent missing blocks are merged up to this length
    private const int MaxBlocksPerRequest = 256;

    /// <summary>The length of the end of the file that is downloaded when it is opened.</summary>
    public const int EndLength = 4 * BlockSize;

    // The requests sent at the same time for the ranges that are not next to each other
    private const int MaxConcurrentRequests = 4;

    private readonly HttpClient _client;
    private readonly Uri _uri;
    private readonly long _length;
    private readonly Dictionary<long, byte[]> _blocks = [];
    private readonly Lock _lock = new();
    private bool _deferMisses;
    private long _downloadedBytes;
    private int _requestCount;

    public HttpRangePdfInput(HttpClient client, Uri uri, long length, bool allowFullDownload)
    {
        _client = client;
        _uri = uri;
        _length = length;
        AllowFullDownload = allowFullDownload;
    }

    public override long Length => _length;

    public override bool IsInMemory => false;

    /// <summary>Gets a value indicating whether the reader can read the whole file: to repair it, or to look for a header beyond the first kilobyte.</summary>
    public bool AllowFullDownload { get; }

    /// <summary>Gets the number of bytes downloaded.</summary>
    public long DownloadedBytes
    {
        get
        {
            lock (_lock)
            {
                return _downloadedBytes;
            }
        }
    }

    /// <summary>Gets the number of requests sent.</summary>
    public int RequestCount => _requestCount;

    /// <summary>Opens the input: the first request downloads the first block and gives the length of the file (<c>Content-Range</c>); a server that ignores the range returns the whole file.</summary>
    /// <returns>The input, or the bytes of the whole file when the server does not support range requests.</returns>
    public static async Task<(HttpRangePdfInput? Input, ReadOnlyMemory<byte>? WholeFile)> OpenAsync(HttpClient client, Uri uri, bool allowFullDownload, CancellationToken cancellationToken)
    {
        var (input, wholeFile) = await RunWithTimeoutAsync(client, async timeout =>
        {
            using var request = CreateRequest(uri, 0, BlockSize - 1);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);

            // The first range of an empty file is not satisfiable (RFC 9110, 15.5.17)
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && response.Content.Headers.ContentRange is { Length: 0 })
                return ((HttpRangePdfInput?)null, (ReadOnlyMemory<byte>?)ReadOnlyMemory<byte>.Empty);

            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange is not { Length: { } length, From: 0 })
            {
                // The server sends the whole file
                return (null, await ReadBoundedAsync(response, Array.MaxLength, timeout).ConfigureAwait(false));
            }

            var input = new HttpRangePdfInput(client, uri, length, allowFullDownload) { _requestCount = 1 };
            input.Store(0, await ReadBoundedAsync(response, Math.Min(length, BlockSize), timeout).ConfigureAwait(false));
            input.CheckStored(0, 0);
            return (input, null);
        }, cancellationToken).ConfigureAwait(false);

        if (input is not null)
        {
            // The end of the file: the startxref keyword and the last cross-reference section are there
            await input.PrefetchAsync([(Math.Max(0, input.Length - EndLength), (int)Math.Min(input.Length, EndLength))], cancellationToken).ConfigureAwait(false);
        }

        return (input, wholeFile);
    }

    public override int Read(long offset, Span<byte> destination)
    {
        if (offset >= _length || destination.IsEmpty)
            return 0;

        if (destination.Length > _length - offset)
        {
            destination = destination[..(int)(_length - offset)];
        }

        EnsureBlocks([(offset, destination.Length)]);
        var total = 0;
        lock (_lock)
        {
            while (total < destination.Length)
            {
                var position = offset + total;
                var block = _blocks[position / BlockSize];
                var start = (int)(position % BlockSize);
                var count = Math.Min(block.Length - start, destination.Length - total);
                if (count <= 0)
                    break;

                block.AsSpan(start, count).CopyTo(destination[total..]);
                total += count;
            }
        }

        return total;
    }

    /// <summary>
    /// Runs work that reads the input: the blocks it misses are downloaded asynchronously, and the work runs again, until
    /// it misses none. The work can keep its progress from one run to the next, and report the ranges of several misses
    /// at once (<see cref="PdfInputMissingDataException.Ranges"/>), so that they are downloaded together.
    /// </summary>
    /// <exception cref="PdfResourceLimitException">The work misses blocks more times than the limit.</exception>
    public async Task<T> RunDeferred<T>(Func<T> work, CancellationToken cancellationToken)
    {
        // The work runs again as long as each run downloads something: a large file can miss many blocks one after the
        // other. A run that downloads nothing new would run forever
        var attemptsWithoutProgress = 0;
        while (attemptsWithoutProgress < 3)
        {
            List<(long Offset, int Length)> missing;
            _deferMisses = true;
            try
            {
                return work();
            }
            catch (PdfInputMissingDataException ex)
            {
                missing = ex.Ranges;
            }
            finally
            {
                _deferMisses = false;
            }

            var before = DownloadedBytes;
            await PrefetchAsync(missing, cancellationToken).ConfigureAwait(false);
            attemptsWithoutProgress = DownloadedBytes > before ? 0 : attemptsWithoutProgress + 1;
        }

        throw new HttpRequestException("The server does not return the ranges of the file the document needs");
    }

    /// <summary>Downloads the blocks of the file that are not downloaded yet.</summary>
    public Task PrefetchAllAsync(CancellationToken cancellationToken) => PrefetchAsync(GetRangesOfFile(), cancellationToken);

    /// <summary>Downloads the blocks of the file that are not downloaded yet, or reports them all while the work is deferred: work that reads the whole file does not start again for each block.</summary>
    public void EnsureDownloaded() => EnsureBlocks(GetRangesOfFile());

    /// <summary>Downloads the blocks of ranges that are not downloaded yet. The method completes when all its requests are completed, also when one fails: the others are then canceled.</summary>
    public async Task PrefetchAsync(IEnumerable<(long Offset, int Length)> ranges, CancellationToken cancellationToken)
    {
        var requests = new ConcurrentQueue<(long First, long Last)>(GetMissingRequests(ranges));
        if (requests.Count <= 1)
        {
            if (requests.TryDequeue(out var request))
            {
                await DownloadAsync(request.First, request.Last, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Exception? error = null;
        var workers = new Task[Math.Min(requests.Count, MaxConcurrentRequests)];
        for (var i = 0; i < workers.Length; i++)
        {
            workers[i] = RunAsync();
        }

        await Task.WhenAll(workers).ConfigureAwait(false);

        // The error of the first request that failed, not the cancellation of the others
        if (error is not null)
        {
            ExceptionDispatchInfo.Throw(error);
        }

        async Task RunAsync()
        {
            while (requests.TryDequeue(out var request))
            {
                try
                {
                    await DownloadAsync(request.First, request.Last, cancellation.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (Interlocked.CompareExchange(ref error, ex, null) is null)
                    {
                        await cancellation.CancelAsync().ConfigureAwait(false);
                    }

                    return;
                }
            }
        }
    }

    private async Task DownloadAsync(long first, long last, CancellationToken cancellationToken) => await RunWithTimeoutAsync(_client, async timeout =>
    {
        using var request = CreateRequest(_uri, first * BlockSize, Math.Min(_length, (last + 1) * BlockSize) - 1);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var data = await ReadBoundedAsync(response, GetMaxResponseLength(response, first, last), timeout).ConfigureAwait(false);
        Store(first * BlockSize, CheckResponse(response, data, first));
        CheckStored(first, last);
        return true;
    }, cancellationToken).ConfigureAwait(false);

    private void Download(long first, long last)
    {
        using var timeout = new DownloadTimeout(_client.Timeout, CancellationToken.None);
        try
        {
            using var request = CreateRequest(_uri, first * BlockSize, Math.Min(_length, (last + 1) * BlockSize) - 1);
            using var response = _client.Send(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();

            // A synchronous read takes no token: closing the response ends the one that waits for the server
            using var registration = timeout.Token.UnsafeRegister(static state => ((HttpResponseMessage)state!).Dispose(), response);
            using var body = response.Content.ReadAsStream(timeout.Token);
            var data = ReadBounded(body, response.Content.Headers.ContentLength, GetMaxResponseLength(response, first, last), timeout);
            Store(first * BlockSize, CheckResponse(response, data, first));
            CheckStored(first, last);
        }
        catch (Exception ex) when (timeout.Token.IsCancellationRequested)
        {
            throw timeout.CreateException(ex);
        }
    }

    /// <summary>Runs a download that is canceled when the server sends nothing during the timeout of the client.</summary>
    /// <exception cref="TaskCanceledException">The timeout elapsed, or the caller canceled the download.</exception>
    private static async Task<T> RunWithTimeoutAsync<T>(HttpClient client, Func<DownloadTimeout, Task<T>> download, CancellationToken cancellationToken)
    {
        using var timeout = new DownloadTimeout(client.Timeout, cancellationToken);
        try
        {
            return await download(timeout).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            // The token of the caller, not the one of the download
            throw new TaskCanceledException(ex.Message, ex, cancellationToken);
        }
        catch (OperationCanceledException ex) when (timeout.Token.IsCancellationRequested)
        {
            throw timeout.CreateException(ex);
        }
    }

    /// <summary>Gets the ranges of the whole file: a length is 32-bit.</summary>
    private IEnumerable<(long Offset, int Length)> GetRangesOfFile()
    {
        const int RangeLength = 1 << 30;
        for (long offset = 0; offset < _length; offset += RangeLength)
        {
            yield return (offset, (int)Math.Min(RangeLength, _length - offset));
        }
    }

    private void EnsureBlocks(IEnumerable<(long Offset, int Length)> ranges)
    {
        var requests = GetMissingRequests(ranges);
        if (requests.Count == 0)
            return;

        if (_deferMisses)
            throw new PdfInputMissingDataException([.. requests.Select(request => (request.First * BlockSize, (int)Math.Min((request.Last - request.First + 1) * (long)BlockSize, int.MaxValue)))]);

        foreach (var (first, last) in requests)
        {
            Download(first, last);
        }
    }

    /// <summary>Gets the runs of adjacent missing blocks of ranges, as (first block, last block), at most <see cref="MaxBlocksPerRequest"/> blocks each.</summary>
    private List<(long First, long Last)> GetMissingRequests(IEnumerable<(long Offset, int Length)> ranges)
    {
        var missing = new SortedSet<long>();
        lock (_lock)
        {
            foreach (var (offset, length) in ranges)
            {
                if (length <= 0 || offset >= _length)
                    continue;

                var end = Math.Min(_length, offset + length) - 1;
                for (var block = Math.Max(0, offset) / BlockSize; block <= end / BlockSize; block++)
                {
                    if (!_blocks.ContainsKey(block))
                    {
                        missing.Add(block);
                    }
                }
            }
        }

        var result = new List<(long, long)>();
        foreach (var block in missing)
        {
            if (result.Count > 0 && result[^1].Item2 == block - 1 && block - result[^1].Item1 < MaxBlocksPerRequest)
            {
                result[^1] = (result[^1].Item1, block);
            }
            else
            {
                result.Add((block, block));
            }
        }

        return result;
    }


    /// <summary>Gets the length a response may have: the range requested, or the file when the server ignores the range.</summary>
    private long GetMaxResponseLength(HttpResponseMessage response, long firstBlock, long lastBlock)
    {
        if (response.StatusCode == HttpStatusCode.OK)
            return _length;

        return Math.Min(_length, (lastBlock + 1) * BlockSize) - (firstBlock * BlockSize);
    }

    /// <summary>Checks that the blocks of a request are stored: a response shorter than the range is an error, not a block missing later.</summary>
    private void CheckStored(long firstBlock, long lastBlock)
    {
        lock (_lock)
        {
            for (var block = firstBlock; block <= lastBlock; block++)
            {
                if (!_blocks.ContainsKey(block))
                    throw new HttpRequestException(string.Create(CultureInfo.InvariantCulture, $"The server returned fewer bytes than the range of the file at offset {block * BlockSize}"));
            }
        }
    }

    /// <summary>Reads the body of a response, refusing a body longer than the range: a server cannot make the reader buffer more than it asked for.</summary>
    private static async Task<ReadOnlyMemory<byte>> ReadBoundedAsync(HttpResponseMessage response, long maxLength, DownloadTimeout timeout)
    {
        var buffer = new ResponseBuffer(response.Content.Headers.ContentLength, maxLength);
        var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            timeout.Restart();
            int read;
            do
            {
                read = await stream.ReadAsync(buffer.GetFreeMemory(), timeout.Token).ConfigureAwait(false);
                timeout.AddReceivedBytes(read);
            }
            while (buffer.Advance(read));
        }

        return buffer.GetData();
    }

    private static ReadOnlyMemory<byte> ReadBounded(Stream stream, long? declaredLength, long maxLength, DownloadTimeout timeout)
    {
        var buffer = new ResponseBuffer(declaredLength, maxLength);
        timeout.Restart();
        int read;
        do
        {
            read = stream.Read(buffer.GetFreeMemory().Span);
            timeout.AddReceivedBytes(read);
        }
        while (buffer.Advance(read));

        return buffer.GetData();
    }

    /// <summary>Gets the bytes of a response from its first block: the range requested, or the same range of the whole file a server that ignores ranges sends.</summary>
    private ReadOnlyMemory<byte> CheckResponse(HttpResponseMessage response, ReadOnlyMemory<byte> data, long firstBlock)
    {
        Interlocked.Increment(ref _requestCount);
        if (response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange is { From: { } from } && from == firstBlock * BlockSize)
            return data;

        // A server that ignores the range sends the whole file: the blocks are taken from it
        if (response.StatusCode == HttpStatusCode.OK && data.Length == _length)
            return data[(int)(firstBlock * BlockSize)..];

        throw new HttpRequestException(string.Create(CultureInfo.InvariantCulture, $"The server did not return the range of the file at offset {firstBlock * BlockSize} ({(int)response.StatusCode})"));
    }

    /// <summary>Keeps the bytes of a response, which starts at a block, as blocks.</summary>
    private void Store(long offset, ReadOnlyMemory<byte> data)
    {
        lock (_lock)
        {
            for (var position = 0; position < data.Length; position += BlockSize)
            {
                var blockOffset = offset + position;
                var length = (int)Math.Min(BlockSize, Math.Min(data.Length - position, _length - blockOffset));
                if (length <= 0)
                    break;

                // The last block of the file is shorter; a block is complete, or the file ends in it
                if (length == BlockSize || blockOffset + length == _length)
                {
                    if (_blocks.TryAdd(blockOffset / BlockSize, data.Slice(position, length).ToArray()))
                    {
                        _downloadedBytes += length;
                    }
                }
            }
        }
    }

    private static HttpRequestMessage CreateRequest(Uri uri, long from, long to)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Range = new RangeHeaderValue(from, to);
        return request;
    }

    /// <summary>
    /// The body of a response. The length the server gives, for the file or for the response, may be wrong: the buffer has
    /// the length of a few blocks, then grows with the bytes received.
    /// </summary>
    private sealed class ResponseBuffer
    {
        private const int InitialLength = 4 * BlockSize;

        private readonly long? _declaredLength;
        private readonly long _maxLength;
        private readonly int _maxBufferLength;
        private byte[] _buffer;
        private int _length;

        public ResponseBuffer(long? declaredLength, long maxLength)
        {
            if (declaredLength > maxLength)
                throw new HttpRequestException(string.Create(CultureInfo.InvariantCulture, $"The server returned {declaredLength} bytes instead of at most {maxLength}"));

            // One more byte finds that the body is longer than the maximum
            _declaredLength = declaredLength;
            _maxLength = maxLength;
            _maxBufferLength = (int)Math.Min(maxLength + 1, Array.MaxLength);
            _buffer = new byte[Math.Min(GetExpectedLength(), InitialLength + 1)];
        }

        public Memory<byte> GetFreeMemory()
        {
            if (_length == _buffer.Length)
            {
                var length = Math.Min(_buffer.Length * 2L, _maxBufferLength);
                if (GetExpectedLength() > _length)
                {
                    length = Math.Min(length, GetExpectedLength());
                }

                Array.Resize(ref _buffer, (int)length);
            }

            return _buffer.AsMemory(_length);
        }

        /// <summary>Adds the bytes written to the free memory.</summary>
        /// <returns><see langword="false"/> when the body is complete.</returns>
        /// <exception cref="HttpRequestException">The body is longer than the maximum.</exception>
        public bool Advance(int count)
        {
            _length += count;
            if (_length > _maxLength)
                throw new HttpRequestException(string.Create(CultureInfo.InvariantCulture, $"The server returned more than the {_maxLength} bytes requested"));

            return count > 0 && _length < _maxBufferLength;
        }

        /// <summary>Gets the bytes of the body, without the free memory when it is large.</summary>
        public ReadOnlyMemory<byte> GetData() => _buffer.Length - _length <= BlockSize ? _buffer.AsMemory(0, _length) : _buffer.AsSpan(0, _length).ToArray();

        /// <summary>Gets the length of the buffer that holds the body the server announced, and one more byte to find its end.</summary>
        private int GetExpectedLength() => (int)Math.Min((_declaredLength ?? _maxLength) + 1, _maxBufferLength);
    }

    /// <summary>Cancels a download when the server does not send a block, or the rest of the body, during the timeout of the client.</summary>
    private sealed class DownloadTimeout : IDisposable
    {
        private readonly CancellationTokenSource _source;
        private readonly TimeSpan _timeout;
        private int _receivedBytes;

        public DownloadTimeout(TimeSpan timeout, CancellationToken cancellationToken)
        {
            _timeout = timeout;
            _source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _source.CancelAfter(timeout);
        }

        public CancellationToken Token => _source.Token;

        public void Restart()
        {
            _receivedBytes = 0;
            _source.CancelAfter(_timeout);
        }

        /// <summary>Restarts the timeout for each block: a server that sends a few bytes from time to time does not extend it forever.</summary>
        public void AddReceivedBytes(int count)
        {
            _receivedBytes += count;
            if (_receivedBytes >= BlockSize)
            {
                Restart();
            }
        }

        /// <summary>Gets the exception <see cref="HttpClient"/> throws for its timeout.</summary>
        public TaskCanceledException CreateException(Exception exception)
        {
            var message = string.Create(CultureInfo.InvariantCulture, $"The download was canceled: the server stopped sending the file during the {nameof(HttpClient)}.{nameof(HttpClient.Timeout)} of {_timeout.TotalSeconds} seconds");
            return new TaskCanceledException(message, new TimeoutException(message, exception), Token);
        }

        public void Dispose() => _source.Dispose();
    }
}
