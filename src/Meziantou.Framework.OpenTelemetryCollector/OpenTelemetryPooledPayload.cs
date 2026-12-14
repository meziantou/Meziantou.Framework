using System.Buffers;

namespace Meziantou.Framework.OpenTelemetryCollector;

/// <summary>The body of a request, in a buffer rented from the shared pool. The buffer returns to the pool when the instance is disposed.</summary>
internal sealed class OpenTelemetryPooledPayload : IDisposable
{
    internal const int MinBufferSize = 4096;

    private readonly int _length;
    private byte[]? _buffer;

    private OpenTelemetryPooledPayload(byte[] buffer, int length)
    {
        _buffer = buffer;
        _length = length;
    }

    /// <summary>The content of the body. It must not be used after the instance is disposed.</summary>
    public ReadOnlySpan<byte> Span
    {
        get
        {
            var buffer = _buffer;
            ObjectDisposedException.ThrowIf(buffer is null, this);
            return buffer.AsSpan(0, _length);
        }
    }

    /// <summary>Reads a stream to its end.</summary>
    /// <param name="stream">The stream to read.</param>
    /// <param name="capacity">The expected length of the content. It is only a hint.</param>
    /// <param name="maxLength">The maximum length of the content.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <exception cref="IOException">The content is longer than <paramref name="maxLength"/>.</exception>
    public static async Task<OpenTelemetryPooledPayload> ReadAsync(Stream stream, int capacity, int maxLength, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(capacity, MinBufferSize));
        try
        {
            var length = 0;
            byte[]? probe = null;
            while (true)
            {
                if (length == buffer.Length)
                {
                    // The length of the body is often the length of the buffer: look for the end before growing
                    probe ??= new byte[1];
                    if (await stream.ReadAsync(probe, cancellationToken) is 0)
                        break;

                    if (length >= Math.Min(maxLength, Array.MaxLength))
                        throw CreateTooLongException();

                    var newSize = (int)Math.Min(buffer.Length * 2L, Array.MaxLength);
                    var newBuffer = ArrayPool<byte>.Shared.Rent(newSize);
                    buffer.AsSpan(0, length).CopyTo(newBuffer);
                    newBuffer[length] = probe[0];
                    length++;

                    var oldBuffer = buffer;
                    buffer = newBuffer;
                    ArrayPool<byte>.Shared.Return(oldBuffer);
                    continue;
                }

                var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
                if (read is 0)
                    break;

                length += read;
                if (length > maxLength)
                    throw CreateTooLongException();
            }

            return new OpenTelemetryPooledPayload(buffer, length);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }

    public void Dispose()
    {
        var buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // The exception of MemoryStream
    private static IOException CreateTooLongException() => new("Stream was too long.");
}
