using System.Numerics;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>A FLAC decoder (RFC 9639), for the small files of the tests. The checksums are not verified.</summary>
internal sealed class FlacStreamDecoder
{
    private readonly int _sampleRate;
    private readonly int _bitsPerSample;

    /// <param name="header">The beginning of the stream: the <c>fLaC</c> marker and the STREAMINFO metadata block.</param>
    public FlacStreamDecoder(ReadOnlySpan<byte> header)
    {
        if (header.Length < 42 || !header.StartsWith("fLaC"u8) || (header[4] & 0x7F) != 0)
            throw new InvalidDataException("The FLAC stream has no STREAMINFO block");

        // Section 8.2: the sample rate (20 bits), the number of channels (3) and the bits per sample (5)
        _sampleRate = (header[18] << 12) | (header[19] << 4) | (header[20] >> 4);
        _bitsPerSample = (((header[20] & 1) << 4) | (header[21] >> 4)) + 1;
    }

    /// <summary>Decodes a frame, and returns its interleaved samples.</summary>
    /// <exception cref="InvalidDataException">The frame is malformed or truncated.</exception>
    public (int[] Samples, int SampleRate, int Channels, int BitsPerSample) DecodeFrame(ReadOnlySpan<byte> data)
    {
        // The frame header (section 9.1)
        var reader = new BitReader(data);
        if (reader.Read(15) != 0b111111111111100)
            throw new InvalidDataException("The FLAC frame has no sync code");

        reader.Read(1);
        var blockSizeCode = reader.Read(4);
        var sampleRateCode = reader.Read(4);
        var channelCode = reader.Read(4);
        var sampleSizeCode = reader.Read(3);
        reader.Read(1);

        // The number of the frame or of the sample is coded as UTF-8
        var first = reader.Read(8);
        var extraBytes = Math.Max(0, BitOperations.LeadingZeroCount(~((uint)first << 24)) - 1);
        for (var i = 0; i < extraBytes; i++)
        {
            reader.Read(8);
        }

        var blockSize = blockSizeCode switch
        {
            1 => 192,
            >= 2 and <= 5 => 144 << blockSizeCode,
            6 => reader.Read(8) + 1,
            7 => reader.Read(16) + 1,
            >= 8 => 1 << blockSizeCode,
            _ => throw new InvalidDataException("The block size of the FLAC frame is reserved"),
        };
        var sampleRate = sampleRateCode switch
        {
            0 => _sampleRate,
            1 => 88200,
            2 => 176400,
            3 => 192000,
            4 => 8000,
            5 => 16000,
            6 => 22050,
            7 => 24000,
            8 => 32000,
            9 => 44100,
            10 => 48000,
            11 => 96000,
            12 => reader.Read(8) * 1000,
            13 => reader.Read(16),
            14 => reader.Read(16) * 10,
            _ => throw new InvalidDataException("The sample rate of the FLAC frame is invalid"),
        };
        var bitsPerSample = sampleSizeCode switch
        {
            0 => _bitsPerSample,
            1 => 8,
            2 => 12,
            4 => 16,
            5 => 20,
            6 => 24,
            7 => 32,
            _ => throw new InvalidDataException("The sample size of the FLAC frame is reserved"),
        };
        reader.Read(8);

        // The subframes, then the decorrelation of the stereo channels (section 4.2)
        var channels = channelCode < 8 ? channelCode + 1 : channelCode <= 10 ? 2 : throw new InvalidDataException("The channels of the FLAC frame are reserved");
        var subframes = new long[channels][];
        for (var channel = 0; channel < channels; channel++)
        {
            var isSide = channelCode switch { 8 or 10 => channel == 1, 9 => channel == 0, _ => false };
            subframes[channel] = ReadSubframe(ref reader, blockSize, bitsPerSample + (isSide ? 1 : 0));
        }

        var samples = new int[blockSize * channels];
        for (var i = 0; i < blockSize; i++)
        {
            switch (channelCode)
            {
                case 8:
                    subframes[1][i] = subframes[0][i] - subframes[1][i];
                    break;

                case 9:
                    subframes[0][i] += subframes[1][i];
                    break;

                case 10:
                    var (mid, side) = ((subframes[0][i] << 1) | (subframes[1][i] & 1), subframes[1][i]);
                    subframes[0][i] = (mid + side) >> 1;
                    subframes[1][i] = (mid - side) >> 1;
                    break;
            }

            for (var channel = 0; channel < channels; channel++)
            {
                samples[(i * channels) + channel] = unchecked((int)subframes[channel][i]);
            }
        }

        return (samples, sampleRate, channels, bitsPerSample);
    }

    private static long[] ReadSubframe(ref BitReader reader, int blockSize, int bitsPerSample)
    {
        // Section 9.2: the type of the subframe, and the bits that all its samples have in common
        if (reader.Read(1) != 0)
            throw new InvalidDataException("The FLAC subframe has no padding bit");

        var type = reader.Read(6);
        var wastedBits = reader.Read(1) == 0 ? 0 : reader.ReadUnary() + 1;
        bitsPerSample -= wastedBits;
        if (bitsPerSample < 1)
            throw new InvalidDataException("The FLAC subframe has no bit");

        var samples = new long[blockSize];
        switch (type)
        {
            case 0:
                samples.AsSpan().Fill(reader.ReadSigned(bitsPerSample));
                break;

            case 1:
                for (var i = 0; i < blockSize; i++)
                {
                    samples[i] = reader.ReadSigned(bitsPerSample);
                }

                break;

            case >= 8 and <= 12:
                ReadWarmUp(ref reader, samples, type - 8, bitsPerSample);
                ReadResidual(ref reader, samples, type - 8);
                Predict(samples, (type - 8) switch { 0 => [], 1 => [1], 2 => [2, -1], 3 => [3, -3, 1], _ => [4, -6, 4, -1] }, shift: 0);
                break;

            case >= 32:
                var order = type - 31;
                ReadWarmUp(ref reader, samples, order, bitsPerSample);
                var precision = reader.Read(4) + 1;
                var shift = (int)reader.ReadSigned(5);
                if (precision == 16 || shift < 0)
                    throw new InvalidDataException("The linear predictor of the FLAC subframe is invalid");

                var coefficients = new int[order];
                for (var i = 0; i < order; i++)
                {
                    coefficients[i] = (int)reader.ReadSigned(precision);
                }

                ReadResidual(ref reader, samples, order);
                Predict(samples, coefficients, shift);
                break;

            default:
                throw new InvalidDataException("The type of the FLAC subframe is reserved");
        }

        for (var i = 0; i < blockSize; i++)
        {
            samples[i] <<= wastedBits;
        }

        return samples;
    }

    private static void ReadWarmUp(ref BitReader reader, long[] samples, int order, int bitsPerSample)
    {
        if (order > samples.Length)
            throw new InvalidDataException("The FLAC block is smaller than the order of its predictor");

        for (var i = 0; i < order; i++)
        {
            samples[i] = reader.ReadSigned(bitsPerSample);
        }
    }

    /// <summary>Reads the residual (section 9.2.7), coded with the Rice code.</summary>
    private static void ReadResidual(ref BitReader reader, long[] samples, int order)
    {
        var method = reader.Read(2);
        if (method > 1)
            throw new InvalidDataException("The coding of the FLAC residual is reserved");

        var parameterBits = method == 0 ? 4 : 5;
        var partitions = 1 << reader.Read(4);
        var partitionSize = samples.Length / partitions;
        var index = order;
        for (var partition = 0; partition < partitions; partition++)
        {
            var end = (partition + 1) * partitionSize;
            var parameter = reader.Read(parameterBits);
            if (parameter == (1 << parameterBits) - 1)
            {
                // An escaped partition: the residuals are not coded
                var bits = reader.Read(5);
                for (; index < end; index++)
                {
                    samples[index] = bits == 0 ? 0 : reader.ReadSigned(bits);
                }

                continue;
            }

            for (; index < end; index++)
            {
                var value = ((ulong)reader.ReadUnary() << parameter) | (uint)reader.Read(parameter);
                samples[index] = (long)(value >> 1) ^ -(long)(value & 1);
            }
        }
    }

    private static void Predict(long[] samples, ReadOnlySpan<int> coefficients, int shift)
    {
        for (var i = coefficients.Length; i < samples.Length; i++)
        {
            var sum = 0L;
            for (var j = 0; j < coefficients.Length; j++)
            {
                sum += coefficients[j] * samples[i - 1 - j];
            }

            samples[i] += sum >> shift;
        }
    }

    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public int Read(int bits)
        {
            var value = 0;
            for (var i = 0; i < bits; i++)
            {
                value = (value << 1) | ReadBit();
            }

            return value;
        }

        public long ReadSigned(int bits)
        {
            var value = 0L;
            for (var i = 0; i < bits; i++)
            {
                value = (value << 1) | (uint)ReadBit();
            }

            return value << (64 - bits) >> (64 - bits);
        }

        public int ReadUnary()
        {
            var value = 0;
            while (ReadBit() == 0)
            {
                value++;
            }

            return value;
        }

        private int ReadBit()
        {
            if (_position >= _data.Length * 8)
                throw new InvalidDataException("The FLAC frame is truncated");

            var bit = (_data[_position >> 3] >> (7 - (_position & 7))) & 1;
            _position++;
            return bit;
        }
    }
}
