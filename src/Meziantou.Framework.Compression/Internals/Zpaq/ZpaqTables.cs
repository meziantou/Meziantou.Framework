namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The tables that every context model uses. They do not depend on the model.</summary>
internal static class ZpaqTables
{
    private const int MaxStateCount = 50;

    /// <summary>The maximum count of a symbol in a bit history, by the count of the other symbol.</summary>
    private static ReadOnlySpan<byte> StateBounds => [20, 48, 15, 8, 6, 5];

    /// <summary>The probabilities, in [0, 32767], by the predictions, in [-2048, 2047]: <c>floor(32768 / (1 + e^(-x / 64)))</c>.</summary>
    public static ushort[] Squash { get; } = CreateSquash();

    /// <summary>The predictions by the probabilities: <c>round(64 * ln((x + 0.5) / (32767.5 - x)))</c>.</summary>
    public static short[] Stretch { get; } = CreateStretch();

    /// <summary>The rate of an update by the count of the previous ones: <c>2^16 / (x + 1.5)</c>.</summary>
    public static int[] UpdateRates { get; } = CreateUpdateRates();

    /// <summary>The bit histories, each as 4 bytes: the next history for a 0, the one for a 1, the count of 0, and the count of 1.</summary>
    public static byte[] States { get; } = CreateStates();

    /// <summary>Gets the probability of a 1 after a bit history, as an integer of 23 bits.</summary>
    public static uint GetInitialProbability(int state)
    {
        uint zeros = States[(state * 4) + 2];
        uint ones = States[(state * 4) + 3];
        return (((ones * 2) + 1) << 22) / (zeros + ones + 1);
    }

    private static ushort[] CreateSquash()
    {
        var result = new ushort[4096];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = (ushort)(32768.0 / (1 + Math.Exp((i - 2048) * (-1.0 / 64))));
        }

        return result;
    }

    private static short[] CreateStretch()
    {
        var result = new short[32768];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = (short)Math.Floor((Math.Log((i + 0.5) / (32767.5 - i)) * 64) + 0.5);
        }

        return result;
    }

    private static int[] CreateUpdateRates()
    {
        var result = new int[1024];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = (1 << 17) / ((i * 2) + 3) * 2;
        }

        return result;
    }

    private static byte[] CreateStates()
    {
        // The histories are numbered by increasing length. A history that is not too long also has its last bit.
        var numbers = new byte[MaxStateCount * MaxStateCount * 2];
        var state = 0;
        for (var length = 0; length < MaxStateCount; length++)
        {
            for (var ones = 0; ones <= length; ones++)
            {
                var count = GetStateCount(length - ones, ones);
                if (count > 0)
                {
                    numbers[GetIndex(length - ones, ones, last: 0)] = (byte)state;
                    numbers[GetIndex(length - ones, ones, last: 1)] = (byte)(state + count - 1);
                    state += count;
                }
            }
        }

        var result = new byte[1024];
        for (var zeros = 0; zeros < MaxStateCount; zeros++)
        {
            for (var ones = 0; ones < MaxStateCount; ones++)
            {
                for (var last = 0; last < GetStateCount(zeros, ones); last++)
                {
                    var item = result.AsSpan(numbers[GetIndex(zeros, ones, last)] * 4, 4);
                    var (nextZeros, nextOnes) = GetNextState(zeros, ones, bit: 0);
                    item[0] = numbers[GetIndex(nextZeros, nextOnes, last: 0)];
                    (nextZeros, nextOnes) = GetNextState(zeros, ones, bit: 1);
                    item[1] = numbers[GetIndex(nextZeros, nextOnes, last: 1)];
                    item[2] = (byte)zeros;
                    item[3] = (byte)ones;
                }
            }
        }

        return result;

        static int GetIndex(int zeros, int ones, int last) => (((zeros * MaxStateCount) + ones) * 2) + last;
    }

    /// <summary>Gets the number of bit histories that have these counts: 0 to 2.</summary>
    private static int GetStateCount(int zeros, int ones)
    {
        var max = Math.Max(zeros, ones);
        var min = Math.Min(zeros, ones);
        if (min >= StateBounds.Length || max > StateBounds[min])
            return 0;

        return min > 0 && zeros + ones <= 17 ? 2 : 1;
    }

    private static (int Zeros, int Ones) GetNextState(int zeros, int ones, int bit)
    {
        if (zeros < ones)
        {
            var (nextOnes, nextZeros) = GetNextState(ones, zeros, 1 - bit);
            return (nextZeros, nextOnes);
        }

        if (bit is 0)
        {
            zeros++;
            ones = Discount(ones);
        }
        else
        {
            ones++;
            zeros = Discount(zeros);
        }

        while (GetStateCount(zeros, ones) is 0)
        {
            if (ones < 2)
            {
                zeros--;
            }
            else
            {
                zeros = ((zeros * (ones - 1)) + (ones / 2)) / ones;
                ones--;
            }
        }

        return (zeros, ones);
    }

    /// <summary>Gets the new count of a bit when the other one is observed.</summary>
    private static int Discount(int count) => count switch
    {
        > 7 => 7,
        > 5 => count - 1,
        _ => count,
    };
}
