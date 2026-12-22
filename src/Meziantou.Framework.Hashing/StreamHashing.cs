using System.Buffers;

namespace Meziantou.Framework.Hashing;

/// <summary>Appends the content of a stream, from its current position to its end, to a hash function.</summary>
internal static class StreamHashing
{
    // A multiple of the chunks of KangarooTwelve (8 KiB), which are hashed several at a time
    private const int BufferSize = 128 * 1024;

    public static void AppendStream<T>(T hash, Stream source)
        where T : class, IIncrementalHash
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int length;
            while ((length = source.ReadAtLeast(buffer.AsSpan(0, BufferSize), BufferSize, throwOnEndOfStream: false)) > 0)
            {
                hash.AppendData(buffer.AsSpan(0, length));
            }
        }
        finally
        {
            // The data may be secret, and the next user of the buffer can read it
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    public static async ValueTask AppendStreamAsync<T>(T hash, Stream source, CancellationToken cancellationToken)
        where T : class, IIncrementalHash
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int length;
            while ((length = await source.ReadAtLeastAsync(buffer.AsMemory(0, BufferSize), BufferSize, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer.AsSpan(0, length));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
