namespace Meziantou.Framework.Compression.Tests;

/// <summary>Writes bits, most significant bit first, as the compressed data of RAR.</summary>
internal sealed class RarBitWriter
{
    private readonly List<byte> _output = [];
    private uint _current;
    private int _count;

    public long BitCount => (_output.Count * 8L) + _count;

    public void Write(ulong value, int count)
    {
        for (var i = count - 1; i >= 0; i--)
        {
            _current = (_current << 1) | (uint)((value >> i) & 1);
            if (++_count is 8)
            {
                _output.Add((byte)_current);
                _current = 0;
                _count = 0;
            }
        }
    }

    public void Align()
    {
        while (_count is not 0)
        {
            Write(0, 1);
        }
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        if (_count is 0)
        {
            _output.AddRange(bytes);
            return;
        }

        foreach (var value in bytes)
        {
            Write(value, 8);
        }
    }

    public byte[] ToArray()
    {
        Align();
        return _output.ToArray();
    }
}
