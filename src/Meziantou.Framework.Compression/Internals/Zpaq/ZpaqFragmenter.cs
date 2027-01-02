namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// Splits a content into fragments of about 64 KiB, whose limits depend on the content: a change moves the limits that are
/// near it only, so the other fragments are found in the archive. The limits are the ones of zpaq.
/// </summary>
internal sealed class ZpaqFragmenter
{
    public const int MinLength = 4096;
    public const int MaxLength = 520_192;

    // One hash out of 2^16 ends a fragment
    private const uint EndLimit = 1 << 16;

    private readonly byte[] _buffer = new byte[MaxLength];
    private readonly byte[] _predictions = new byte[256];
    private int _length;
    private uint _hash;
    private byte _previous;

    /// <summary>Gets the content of the fragment.</summary>
    public ReadOnlySpan<byte> Content => _buffer.AsSpan(0, _length);

    /// <summary>Gets, for each byte, the one that followed its last occurrence.</summary>
    public ReadOnlySpan<byte> Predictions => _predictions;

    /// <summary>Gets the number of bytes that <see cref="Predictions"/> predicted.</summary>
    public int PredictedCount { get; private set; }

    /// <summary>Starts a fragment.</summary>
    public void Reset()
    {
        _length = 0;
        _hash = 0;
        _previous = 0;
        PredictedCount = 0;
        _predictions.AsSpan().Clear();
    }

    /// <summary>Adds data to the fragment, until it is complete.</summary>
    /// <returns>The number of bytes that are added.</returns>
    public int Append(ReadOnlySpan<byte> data, out bool isCompleted)
    {
        var buffer = _buffer.AsSpan(_length);
        var predictions = _predictions.AsSpan(0, 256);
        var hash = _hash;
        var previous = _previous;
        var predictedCount = PredictedCount;
        isCompleted = false;
        var count = Math.Min(data.Length, buffer.Length);
        var minCount = MinLength - _length - 1;
        var i = 0;
        while (i < count)
        {
            var value = data[i];
            ref var prediction = ref predictions[previous];
            if (value == prediction)
            {
                hash = (hash + value + 1) * 314159265;
                predictedCount++;
            }
            else
            {
                hash = (hash + value + 1) * 271828182;
                prediction = value;
            }

            previous = value;
            buffer[i] = value;
            if (hash < EndLimit && i >= minCount)
            {
                isCompleted = true;
                i++;
                break;
            }

            i++;
        }

        _length += i;
        isCompleted |= _length == MaxLength;
        _hash = hash;
        _previous = previous;
        PredictedCount = predictedCount;
        return i;
    }
}
