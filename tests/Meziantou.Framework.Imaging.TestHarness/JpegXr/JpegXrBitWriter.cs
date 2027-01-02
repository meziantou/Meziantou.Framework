namespace Meziantou.Framework.Imaging.TestHarness.JpegXr;

/// <summary>Writes the bits of a JPEG XR codestream, the most significant one first.</summary>
public sealed class JpegXrBitWriter
{
    private readonly List<byte> _bytes = [];
    private int _bitCount;

    public void Write(bool value) => Write(value ? 1u : 0u, 1);

    public void Write(uint value, int bits)
    {
        for (var i = bits - 1; i >= 0; i--)
        {
            if ((_bitCount & 7) == 0)
            {
                _bytes.Add(0);
            }

            _bytes[^1] |= (byte)(((value >> i) & 1) << (7 - (_bitCount & 7)));
            _bitCount++;
        }
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            Write(value, 8);
        }
    }

    public void Align()
    {
        while ((_bitCount & 7) != 0)
        {
            Write(0, 1);
        }
    }

    public byte[] ToArray() => [.. _bytes];
}
