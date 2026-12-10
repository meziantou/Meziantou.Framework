using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Compression.Internals.Filters;

namespace Meziantou.Framework.Compression.Benchmarks;

/// <summary>
/// The BCJ2 decoder of 7z on the code of an executable, without a codec on its four streams (like a BCJ2 + Copy folder).
/// The library has no BCJ2 encoder, so the setup encodes the data as the BCJ2 encoder of 7-Zip does.
/// </summary>
[MemoryDiagnoser]
public class Bcj2Benchmark
{
    private byte[] _data = [];
    private byte[] _main = [];
    private byte[] _call = [];
    private byte[] _jump = [];
    private byte[] _rangeCoder = [];
    private byte[] _buffer = [];

    [Params(81920)]
    public int ReadSize { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _data = BenchmarkData.Create(DataKind.Executable);
        (_main, _call, _jump, _rangeCoder) = Bcj2Encoder.Encode(_data);
        _buffer = new byte[ReadSize];

        using var decoder = CreateDecoder();
        using var output = new MemoryStream();
        decoder.CopyTo(output);
        if (!output.ToArray().AsSpan().SequenceEqual(_data))
            throw new InvalidOperationException("The BCJ2 encoder of the benchmark is incorrect");
    }

    [Benchmark]
    public long Decode()
    {
        using var decoder = CreateDecoder();
        long total = 0;
        int read;
        while ((read = decoder.Read(_buffer)) > 0)
        {
            total += read;
        }

        return total;
    }

    private Bcj2DecoderStream CreateDecoder() => new(new MemoryStream(_main), new MemoryStream(_call), new MemoryStream(_jump), new MemoryStream(_rangeCoder), _data.Length, leaveOpen: false);

    /// <summary>The BCJ2 encoder of 7-Zip 9.20: it converts the E8, E9 and Jcc instructions whose absolute target is in the data.</summary>
    private static class Bcj2Encoder
    {
        public static (byte[] Main, byte[] Call, byte[] Jump, byte[] RangeCoder) Encode(byte[] data)
        {
            var main = new MemoryStream(data.Length);
            var call = new MemoryStream();
            var jump = new MemoryStream();
            var rangeEncoder = new RangeEncoder();
            var probs = new ushort[256 + 2];
            probs.AsSpan().Fill(1024);
            byte previous = 0;
            var i = 0;
            while (i < data.Length)
            {
                var b = data[i];
                main.WriteByte(b);
                i++;
                if ((b & 0xFE) != 0xE8 && (previous != 0x0F || (b & 0xF0) != 0x80))
                {
                    previous = b;
                    continue;
                }

                // The decoder decodes no bit for an instruction on the last byte
                if (i == data.Length)
                    break;

                var index = b == 0xE8 ? previous : b == 0xE9 ? 256 : 257;
                if (i + 4 <= data.Length && data[i + 3] is 0x00 or 0xFF)
                {
                    var dest = (uint)(BitConverter.ToInt32(data, i) + i + 4);
                    if (dest < (uint)data.Length)
                    {
                        rangeEncoder.EncodeBit(ref probs[index], 1);
                        var target = b == 0xE8 ? call : jump;
                        target.WriteByte((byte)(dest >> 24));
                        target.WriteByte((byte)(dest >> 16));
                        target.WriteByte((byte)(dest >> 8));
                        target.WriteByte((byte)dest);
                        i += 4;
                        previous = data[i - 1];
                        continue;
                    }
                }

                rangeEncoder.EncodeBit(ref probs[index], 0);
                previous = b;
            }

            return (main.ToArray(), call.ToArray(), jump.ToArray(), rangeEncoder.Finish());
        }

        private sealed class RangeEncoder
        {
            private readonly List<byte> _output = [];
            private ulong _low;
            private uint _range = uint.MaxValue;
            private byte _cache;
            private long _cacheSize = 1;

            public void EncodeBit(ref ushort prob, int bit)
            {
                var bound = (_range >> 11) * prob;
                if (bit == 0)
                {
                    _range = bound;
                    prob = (ushort)(prob + ((2048 - prob) >> 5));
                }
                else
                {
                    _low += bound;
                    _range -= bound;
                    prob = (ushort)(prob - (prob >> 5));
                }

                while (_range < (1u << 24))
                {
                    _range <<= 8;
                    ShiftLow();
                }
            }

            public byte[] Finish()
            {
                for (var i = 0; i < 5; i++)
                {
                    ShiftLow();
                }

                return [.. _output];
            }

            private void ShiftLow()
            {
                if ((uint)_low < 0xFF000000u || (_low >> 32) != 0)
                {
                    var temp = _cache;
                    do
                    {
                        _output.Add((byte)(temp + (byte)(_low >> 32)));
                        temp = 0xFF;
                    }
                    while (--_cacheSize != 0);

                    _cache = (byte)((uint)_low >> 24);
                }

                _cacheSize++;
                _low = (uint)_low << 8;
            }
        }
    }
}
