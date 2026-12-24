using System.Net;

namespace Meziantou.Framework.Pdf.Tests;

/// <summary>What a server does instead of answering a request.</summary>
public enum TestHttpFailure
{
    /// <summary>The server accepts the request, and never answers.</summary>
    NoResponse,

    /// <summary>The server sends the start of the content, and never ends it.</summary>
    ContentNeverEnds,

    /// <summary>The server closes the connection in the middle of the content.</summary>
    ContentIsCut,

    /// <summary>The server sends bytes without end.</summary>
    ContentIsEndless,

    /// <summary>The server announces a content of several gigabytes.</summary>
    ContentIsAnnouncedTooLarge,
}

/// <summary>Sends the requests to another handler, and breaks the responses of some addresses.</summary>
internal sealed class TestUnreliableHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
{
    /// <summary>Gets the failures, by the path of the address.</summary>
    public Dictionary<string, TestHttpFailure> Failures { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the requests, as the method and the address.</summary>
    public List<string> Requests { get; } = [];

    /// <summary>Gets the number of bytes the client read from the broken responses.</summary>
    public long BytesRead { get; private set; }

    /// <summary>Gets a task that ends when a client reads a content that does not end, or waits for a response that never comes.</summary>
    public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.Method.Method + " " + request.RequestUri!.AbsoluteUri);
        if (!Failures.TryGetValue(request.RequestUri.AbsolutePath, out var failure))
            return await base.SendAsync(request, cancellationToken);

        if (failure is TestHttpFailure.NoResponse)
        {
            Waiting.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        var content = new StreamContent(new BrokenStream(this, failure));
        if (failure is TestHttpFailure.ContentIsAnnouncedTooLarge)
        {
            content.Headers.ContentLength = 4L * 1024 * 1024 * 1024;
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private sealed class BrokenStream(TestUnreliableHandler handler, TestHttpFailure failure) : Stream
    {
        private bool _hasStarted;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_hasStarted && failure is TestHttpFailure.ContentIsCut)
                throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.");

            if (_hasStarted && failure is TestHttpFailure.ContentNeverEnds)
            {
                handler.Waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            // The start of a DER sequence of 4 KB
            _hasStarted = true;
            buffer.Span.Fill((byte)' ');
            ReadOnlySpan<byte> start = [0x30, 0x82, 0x10, 0x00];
            var count = failure is TestHttpFailure.ContentIsEndless ? buffer.Length : Math.Min(100, buffer.Length);
            start[..Math.Min(start.Length, count)].CopyTo(buffer.Span);
            handler.BytesRead += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("The content is read asynchronously");

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
