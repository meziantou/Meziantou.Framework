using System.Numerics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The quantized coefficients of the three channels of a VarDCT frame, group by group, as 16-bit integers: half the memory
/// of the values that the encoder computes. The finest quantization of the largest transforms may need more bits: a group
/// with such a value keeps the 32-bit integers of its three channels instead.
/// </summary>
/// <remarks>Several workers may store and read different groups at the same time.</remarks>
internal sealed class JpegXlQuantizedCoefficients : IDisposable
{
    private readonly AllocationScope _scope;
    private readonly Av1PooledArray<short>?[] _channels = new Av1PooledArray<short>?[3];
    private readonly Av1PooledArray<int>?[] _wideGroups;

    /// <param name="count">The number of coefficients of a channel of the frame.</param>
    /// <param name="groupCount">The number of groups of the frame.</param>
    /// <param name="scope">The scope of the memory.</param>
    public JpegXlQuantizedCoefficients(long count, int groupCount, AllocationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
        _wideGroups = new Av1PooledArray<int>?[groupCount];
        try
        {
            for (var c = 0; c < _channels.Length; c++)
            {
                _channels[c] = Av1PooledArray<short>.Rent(scope, count, clear: false);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Stores the coefficients of a group.</summary>
    /// <param name="group">The index of the group.</param>
    /// <param name="groupOffset">The offset of the coefficients of the group in a channel of the frame.</param>
    /// <param name="values">The coefficients of the three channels of the group, one channel after the other.</param>
    /// <param name="stride">The offset between two channels in <paramref name="values"/>.</param>
    /// <param name="count">The number of coefficients of a channel of the group.</param>
    public void SetGroup(int group, int groupOffset, ReadOnlySpan<int> values, int stride, int count)
    {
        for (var c = 0; c < _channels.Length; c++)
        {
            if (TryNarrow(values.Slice(c * stride, count), _channels[c]!.Span.Slice(groupOffset, count)))
                continue;

            var wide = _wideGroups[group] = Av1PooledArray<int>.Rent(_scope, 3L * count, clear: false);
            for (var i = 0; i < _channels.Length; i++)
            {
                values.Slice(i * stride, count).CopyTo(wide.Span[(i * count)..]);
            }

            return;
        }
    }

    /// <summary>Gets coefficients that follow each other in a channel of a group, or an empty span when all of them are zero.</summary>
    /// <param name="channel">The channel.</param>
    /// <param name="group">The index of the group.</param>
    /// <param name="groupOffset">The offset of the coefficients of the group in a channel of the frame.</param>
    /// <param name="offset">The offset of the first coefficient in the group.</param>
    /// <param name="buffer">Receives the coefficients, unless they are stored as 32-bit integers.</param>
    public ReadOnlySpan<int> Get(int channel, int group, int groupOffset, int offset, Span<int> buffer)
    {
        if (_wideGroups[group] is { } wide)
            return wide.Span.Slice((channel * (wide.Length / _channels.Length)) + offset, buffer.Length);

        var values = _channels[channel]!.Span.Slice(groupOffset + offset, buffer.Length);
        if (!values.ContainsAnyExcept((short)0))
            return default;

        Widen(values, buffer);
        return buffer;
    }

    public void Dispose()
    {
        for (var c = 0; c < _channels.Length; c++)
        {
            _channels[c]?.Dispose();
            _channels[c] = null;
        }

        for (var group = 0; group < _wideGroups.Length; group++)
        {
            _wideGroups[group]?.Dispose();
            _wideGroups[group] = null;
        }
    }

    private static bool TryNarrow(ReadOnlySpan<int> source, Span<short> destination)
    {
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector<short>.Count; i += Vector<short>.Count)
            {
                var low = new Vector<int>(source[i..]);
                var high = new Vector<int>(source[(i + Vector<int>.Count)..]);
                var narrow = Vector.Narrow(low, high);
                Vector.Widen(narrow, out var wideLow, out var wideHigh);
                if (wideLow != low || wideHigh != high)
                    return false;

                narrow.CopyTo(destination[i..]);
            }
        }

        for (; i < source.Length; i++)
        {
            var value = unchecked((short)source[i]);
            if (value != source[i])
                return false;

            destination[i] = value;
        }

        return true;
    }

    private static void Widen(ReadOnlySpan<short> source, Span<int> destination)
    {
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector<short>.Count; i += Vector<short>.Count)
            {
                Vector.Widen(new Vector<short>(source[i..]), out var low, out var high);
                low.CopyTo(destination[i..]);
                high.CopyTo(destination[(i + Vector<int>.Count)..]);
            }
        }

        for (; i < source.Length; i++)
        {
            destination[i] = source[i];
        }
    }
}
