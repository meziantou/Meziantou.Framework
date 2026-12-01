using System.Buffers;

namespace Meziantou.Framework.Bencode;

/// <summary>Encodes a value to a stream through a small buffer, so the encoded value is never whole in memory.</summary>
/// <remarks>
/// The containers are walked with an explicit stack instead of asynchronous recursion, so a deeply nested value does not
/// overflow the call stack. Large strings are written from their own memory, without going through the buffer. A value whose
/// type is not one of this library can only write itself synchronously, so its encoding is buffered.
/// </remarks>
internal sealed class BencodeStreamEncoder
{
    // The buffer grows on demand, so writing a small document does not allocate a large buffer
    private const int InitialBufferLength = 256;

    /// <summary>The number of buffered bytes from which they are written to the stream.</summary>
    private const int FlushThreshold = 16 * 1024;

    /// <summary>The maximum length of a write of the bytes that do not go through the buffer.</summary>
    /// <remarks>A stream may copy what it is asked to write, and may only observe the cancellation between two writes.</remarks>
    private const int MaxDirectWriteLength = 64 * 1024;

    private readonly Stream _stream;
    private readonly CancellationToken _cancellationToken;
    private readonly ArrayBufferWriter<byte> _buffer = new(InitialBufferLength);
    private readonly BencodeWriter _writer;
    private readonly Stack<Container> _containers = [];

    private BencodeStreamEncoder(Stream stream, CancellationToken cancellationToken)
    {
        _stream = stream;
        _cancellationToken = cancellationToken;
        _writer = new BencodeWriter(_buffer);
    }

    public static ValueTask WriteAsync(BencodeValue value, Stream stream, bool canonical, CancellationToken cancellationToken)
    {
        return new BencodeStreamEncoder(stream, cancellationToken).WriteAsync(value, canonical);
    }

    private async ValueTask WriteAsync(BencodeValue value, bool canonical)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        await WriteValueAsync(value, canonical).ConfigureAwait(false);
        while (_containers.TryPeek(out var container))
        {
            if (container.Items is { } items)
            {
                if (items.MoveNext())
                {
                    await WriteValueAsync(items.Current, container.Canonical).ConfigureAwait(false);
                }
                else
                {
                    _writer.WriteEndList();
                    _containers.Pop();
                }
            }
            else if (container.Entries!.MoveNext())
            {
                var entry = container.Entries.Current;
                await WriteKeyAsync(entry.Key.Value).ConfigureAwait(false);
                await WriteValueAsync(entry.Value, container.Canonical).ConfigureAwait(false);
            }
            else
            {
                _writer.WriteEndDictionary();
                _containers.Pop();
            }

            if (_buffer.WrittenCount >= FlushThreshold)
            {
                await FlushAsync().ConfigureAwait(false);
            }
        }

        _writer.Complete();
        await FlushAsync().ConfigureAwait(false);
    }

    /// <summary>Writes a value, or the start of a list or a dictionary, whose items are then written one at a time.</summary>
    private ValueTask WriteValueAsync(BencodeValue value, bool canonical)
    {
        while (value is BencodeCanonicalValue canonicalValue)
        {
            value = canonicalValue.Value;
            canonical = true;
        }

        switch (value)
        {
            case BencodeString text when IsLarge(text.Value):
                _writer.WriteStringHeader(text.Value.Length);
                return WriteDirectlyAsync(text.Value);

            case BencodeEncodedValue encodedValue when IsLarge(encodedValue.EncodedValue):
                _writer.WriteEncodedValueStart();
                return WriteDirectlyAsync(encodedValue.EncodedValue);

            case BencodeList list:
                _writer.WriteStartList();
                _containers.Push(new Container(list.GetEnumerator(), Entries: null, canonical));
                break;

            case BencodeDictionary dictionary:
                _writer.WriteStartDictionary();
                _containers.Push(new Container(Items: null, dictionary.GetEntries(canonical).GetEnumerator(), canonical));
                break;

            default:
                value.WriteTo(_writer, canonical);
                break;
        }

        return ValueTask.CompletedTask;
    }

    private ValueTask WriteKeyAsync(ReadOnlyMemory<byte> key)
    {
        if (IsLarge(key))
        {
            _writer.WriteKeyHeader(key.Length);
            return WriteDirectlyAsync(key);
        }

        _writer.WriteKey(key.Span);
        return ValueTask.CompletedTask;
    }

    private static bool IsLarge(ReadOnlyMemory<byte> value) => value.Length >= FlushThreshold;

    /// <summary>Writes bytes to the stream after the buffered ones, without copying them to the buffer.</summary>
    private async ValueTask WriteDirectlyAsync(ReadOnlyMemory<byte> bytes)
    {
        await FlushAsync().ConfigureAwait(false);
        while (!bytes.IsEmpty)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(bytes.Length, MaxDirectWriteLength);
            await _stream.WriteAsync(bytes[..length], _cancellationToken).ConfigureAwait(false);
            bytes = bytes[length..];
        }
    }

    /// <summary>Writes the buffered bytes to the stream. The stream itself is not flushed.</summary>
    private async ValueTask FlushAsync()
    {
        if (_buffer.WrittenCount is 0)
            return;

        _cancellationToken.ThrowIfCancellationRequested();
        await _stream.WriteAsync(_buffer.WrittenMemory, _cancellationToken).ConfigureAwait(false);
        _buffer.ResetWrittenCount();
    }

    /// <summary>A list or a dictionary whose start is written, and what remains to be written.</summary>
    /// <remarks>The enumerators report a container modified while it is written, instead of writing a mix of its contents.</remarks>
    private sealed record Container(IEnumerator<BencodeValue>? Items, IEnumerator<KeyValuePair<BencodeString, BencodeValue>>? Entries, bool Canonical);
}
