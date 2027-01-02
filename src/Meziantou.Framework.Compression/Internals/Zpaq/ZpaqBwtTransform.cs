using System.Buffers.Binary;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// The inverse of the Burrows-Wheeler transform. The data of the segment are the last column of the sorted suffixes, with a
/// byte that stands for the end of the content, and the index of this byte.
/// </summary>
internal sealed class ZpaqBwtTransform(int memoryBits, int hashBits, bool x86) : ZpaqTransform
{
    private const int MinCapacity = 64 * 1024;
    private const int IndexLength = sizeof(uint);

    // Above it, an index and a byte do not fit in an item
    private const int MaxPackedLength = 1 << 24;

    private byte[] _data = [];
    private int _length;
    private bool _isCompleted;

    // For each suffix, the next one. The items also have the byte in their low bits when the block is small enough
    private uint[] _next = [];
    private uint _current;
    private int _remaining;
    private byte[] _filtered = [];
    private int _filteredLength;
    private int _filteredPosition;

    public override bool IsSuspended => _remaining > 0 || _filteredPosition < _filteredLength;

    public override int Process(ReadOnlySpan<byte> input, Span<byte> output, ref int written)
    {
        // The program does not clear its memory: the next segments of a block are not decoded correctly by zpaq either
        var length = _length + (long)input.Length;
        if (_isCompleted || length > 1L << memoryBits)
            throw CreateException();

        if (length > _data.Length)
        {
            Array.Resize(ref _data, (int)Math.Min(1L << memoryBits, Math.Max(length, Math.Max(MinCapacity, _data.Length * 2L))));
        }

        input.CopyTo(_data.AsSpan(_length));
        _length = (int)length;
        return input.Length;
    }

    public override void Complete(Span<byte> output, ref int written)
    {
        if (_isCompleted || _length <= IndexLength)
            throw CreateException();

        _isCompleted = true;
        var data = _data.AsSpan(0, _length - IndexLength);
        var index = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(data.Length));

        // The program has the counts of the bytes at the end of the list
        if (index >= (uint)data.Length || data.Length + 257L > 1L << hashBits)
            throw CreateException();

        BuildList(data, (int)index);
        _current = index;
        _remaining = data.Length - 1;
        if (x86)
        {
            var filtered = new byte[_remaining];
            var length = 0;
            WriteContent(filtered, ref length);
            ZpaqX86Filter.Decode(filtered.AsSpan(0, length));
            _filtered = filtered;
            _filteredLength = length;
            _next = [];
            _data = [];
        }

        Resume(output, ref written);
    }

    public override void Resume(Span<byte> output, ref int written)
    {
        if (x86)
        {
            var length = Math.Min(_filteredLength - _filteredPosition, output.Length - written);
            _filtered.AsSpan(_filteredPosition, length).CopyTo(output[written..]);
            written += length;
            _filteredPosition += length;
        }
        else
        {
            WriteContent(output, ref written);
        }
    }

    private void BuildList(ReadOnlySpan<byte> data, int index)
    {
        // The number of suffixes that start with a lower byte, the empty one included. The byte of the end is counted too, as
        // the program of zpaq does: its value is 255, so it does not change the start of another byte
        Span<int> starts = stackalloc int[257];
        starts.Clear();
        starts[0] = 1;
        foreach (var value in data)
        {
            starts[value + 1]++;
        }

        for (var i = 1; i < starts.Length; i++)
        {
            starts[i] += starts[i - 1];
        }

        var next = new uint[data.Length + 1];
        for (var i = 0; i < data.Length; i++)
        {
            if (i != index)
            {
                next[starts[data[i]]++] = (uint)i;
            }
        }

        if (data.Length <= MaxPackedLength)
        {
            for (var i = 0; i < data.Length; i++)
            {
                next[i] = (next[i] << 8) | data[i];
            }
        }

        _next = next;
    }

    private void WriteContent(Span<byte> output, ref int written)
    {
        // The first suffix is the whole content: the list ends before it
        var next = _next;
        var current = _current;
        var destination = output.Slice(written, Math.Min(_remaining, output.Length - written));
        var count = 0;
        if (next.Length <= MaxPackedLength + 1)
        {
            while (count < destination.Length && current is not 0)
            {
                current = next[current] >> 8;
                destination[count++] = (byte)next[current];
            }
        }
        else
        {
            var data = _data;
            while (count < destination.Length && current is not 0)
            {
                current = next[current];
                destination[count++] = data[current];
            }
        }

        _current = current;
        _remaining -= count;
        written += count;
        if (current is 0)
        {
            _remaining = 0;
        }
        else if (_remaining is 0)
        {
            throw CreateException();
        }
    }

    private static InvalidDataException CreateException() => new("The data of a BWT transform of a ZPAQ block are not valid.");
}
