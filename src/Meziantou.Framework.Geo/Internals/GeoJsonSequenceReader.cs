using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>Reads the records of GeoJSON sequences.</summary>
internal static class GeoJsonSequenceReader
{
    public const byte RecordSeparator = 0x1E;

    private const int InitialBufferLength = 64 * 1024;

    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    public static GeoFeatureCollection Read(ReadOnlyMemory<byte> data)
    {
        var collection = new GeoFeatureCollection();
        var splitter = new Splitter();
        while (splitter.TryRead(data.Span, isFinalBlock: true, out var record))
        {
            foreach (var feature in ReadRecord(data[record]))
            {
                collection.Add(feature);
            }
        }

        return collection;
    }

    public static async IAsyncEnumerable<GeoFeature> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(InitialBufferLength);
        var isReading = false;
        try
        {
            var splitter = new Splitter();
            var length = 0;
            var isFinalBlock = false;
            while (true)
            {
                while (splitter.TryRead(buffer.AsSpan(0, length), isFinalBlock, out var record))
                {
                    foreach (var feature in ReadRecord(buffer.AsMemory()[record]))
                    {
                        yield return feature;
                    }
                }

                if (isFinalBlock)
                    yield break;

                // Keep the start of the record that is not complete
                var consumed = splitter.Consume();
                buffer.AsSpan(consumed, length - consumed).CopyTo(buffer);
                length -= consumed;
                if (length == buffer.Length)
                {
                    var newBuffer = ArrayPool<byte>.Shared.Rent(checked(buffer.Length * 2));
                    buffer.AsSpan(0, length).CopyTo(newBuffer);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = newBuffer;
                }

                isReading = true;
                var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
                isReading = false;
                length += read;
                isFinalBlock = read is 0;
            }
        }
        finally
        {
            // When a read failed or was canceled, the stream may still write into the buffer: it is then left to the GC
            // instead of being returned to the pool
            if (!isReading)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    private static GeoFeatureCollection ReadRecord(ReadOnlyMemory<byte> record)
    {
        try
        {
            using var document = JsonDocument.Parse(record);
            return GeoJson.ReadFeatures(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new FormatException("A record is not valid JSON: " + ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            // A string with an escaped unpaired surrogate ("\ud800"), which a .NET string cannot be read from
            throw new FormatException("A record contains a string that is not valid UTF-16: " + ex.Message, ex);
        }
    }

    private static bool IsWhiteSpace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    /// <summary>Finds the records in a buffer, which grows and whose start is dropped once it is consumed.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Splitter()
    {
        private byte _separator;
        private bool _isStarted;

        // The start of the record being read, and the position up to which its end was searched for
        private int _start;
        private int _position;

        /// <summary>Gets the next record that is not blank.</summary>
        /// <returns><see langword="false"/> when the buffer does not contain the end of the record.</returns>
        public bool TryRead(ReadOnlySpan<byte> buffer, bool isFinalBlock, out Range record)
        {
            record = default;
            if (_separator is 0 && !TryDetectSeparator(buffer, isFinalBlock))
                return false;

            while (_start < buffer.Length)
            {
                var index = buffer[_position..].IndexOf(_separator);
                if (index < 0 && !isFinalBlock)
                {
                    _position = buffer.Length;
                    return false;
                }

                var start = _start;
                var end = index < 0 ? buffer.Length : _position + index;
                _start = index < 0 ? end : end + 1;
                _position = _start;
                while (start < end && IsWhiteSpace(buffer[start]))
                {
                    start++;
                }

                if (start < end)
                {
                    record = start..end;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Gets the number of bytes that are not needed anymore. The caller drops them from the start of the buffer.</summary>
        public int Consume()
        {
            var consumed = _start;
            _start = 0;
            _position -= consumed;
            return consumed;
        }

        // The first byte that is not white space tells the format
        private bool TryDetectSeparator(ReadOnlySpan<byte> buffer, bool isFinalBlock)
        {
            if (!_isStarted)
            {
                if (buffer.Length < Utf8Bom.Length && !isFinalBlock)
                    return false;

                _isStarted = true;
                if (buffer.StartsWith(Utf8Bom))
                {
                    _start = Utf8Bom.Length;
                }
            }

            while (_start < buffer.Length && IsWhiteSpace(buffer[_start]))
            {
                _start++;
            }

            _position = _start;
            if (_start == buffer.Length)
                return false;

            _separator = buffer[_start] is RecordSeparator ? RecordSeparator : (byte)'\n';
            return true;
        }
    }
}
