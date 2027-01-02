namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Encodes the data of a segment with the predictions of a context model.</summary>
internal sealed class ZpaqArithmeticEncoder(ZpaqPredictor predictor, ZpaqOutputBuffer output)
{
    private uint _low = 1;
    private uint _high = uint.MaxValue;

    public void Encode(ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
        {
            // The segment does not end
            EncodeBit(0, probability: 0);
            for (var i = 7; i >= 0; i--)
            {
                var bit = (value >> i) & 1;
                EncodeBit(bit, ((uint)predictor.Predict() * 2) + 1);
                predictor.Update(bit);
            }
        }
    }

    /// <summary>Writes the end of the segment.</summary>
    public void Complete() => EncodeBit(1, probability: 0);

    /// <summary>Encodes a bit, whose probability to be 1 is <paramref name="probability"/> / 2^16.</summary>
    private void EncodeBit(int bit, uint probability)
    {
        var middle = _low + (uint)(((ulong)(_high - _low) * probability) >> 16);
        if (bit is not 0)
        {
            _high = middle;
        }
        else
        {
            _low = middle + 1;
        }

        while ((_high ^ _low) < 0x1000000)
        {
            output.Write((byte)(_high >> 24));
            _high = (_high << 8) | 255;
            _low <<= 8;
            _low += _low is 0 ? 1u : 0;
        }
    }
}
