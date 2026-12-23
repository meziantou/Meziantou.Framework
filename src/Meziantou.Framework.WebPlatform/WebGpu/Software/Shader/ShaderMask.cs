using System.Numerics;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The operations on the masks of the lanes (a bit per lane, 64 lanes per word).</summary>
internal static class ShaderMask
{
    public static int GetWordCount(int lanes) => (lanes + 63) / 64;

    public static ulong[] Create(int lanes)
    {
        var mask = new ulong[GetWordCount(lanes)];
        Fill(mask, lanes);
        return mask;
    }

    /// <summary>Sets the first lanes of a mask, and clears the other ones.</summary>
    public static void Fill(ulong[] mask, int lanes)
    {
        for (var i = 0; i < mask.Length; i++)
        {
            var count = lanes - (i * 64);
            mask[i] = count >= 64 ? ulong.MaxValue : count <= 0 ? 0 : (1UL << count) - 1;
        }
    }

    public static bool IsEmpty(ulong[] mask)
    {
        foreach (var word in mask)
        {
            if (word != 0)
                return false;
        }

        return true;
    }

    public static int Count(ulong[] mask)
    {
        var count = 0;
        foreach (var word in mask)
        {
            count += BitOperations.PopCount(word);
        }

        return count;
    }

    public static bool Contains(ulong[] mask, int lane) => (mask[lane >> 6] & (1UL << lane)) != 0;

    public static void Set(ulong[] mask, int lane) => mask[lane >> 6] |= 1UL << lane;

    /// <summary>Computes <c>mask &amp; ~excluded</c>; the result can be one of the masks.</summary>
    public static void AndNot(ulong[] mask, ulong[] excluded, ulong[] result)
    {
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = mask[i] & ~excluded[i];
        }
    }

    public static void OrInPlace(ulong[] target, ulong[] value)
    {
        for (var i = 0; i < target.Length; i++)
        {
            target[i] |= value[i];
        }
    }

    public static void AndNotInPlace(ulong[] target, ulong[] value)
    {
        for (var i = 0; i < target.Length; i++)
        {
            target[i] &= ~value[i];
        }
    }

    /// <summary>Computes the lanes of a mask whose component of a boolean register is true (or false).</summary>
    public static void Where(ulong[] mask, uint[] register, bool value, ulong[] result)
    {
        Array.Clear(result);
        foreach (var lane in Lanes(mask))
        {
            if ((register[lane] != 0) == value)
            {
                result[lane >> 6] |= 1UL << lane;
            }
        }
    }

    /// <summary>Enumerates the lanes of a mask.</summary>
    public static LaneEnumerable Lanes(ulong[] mask) => new(mask);

    internal readonly struct LaneEnumerable(ulong[] mask)
    {
        public LaneEnumerator GetEnumerator() => new(mask);
    }

    internal struct LaneEnumerator(ulong[] mask)
    {
        private int _word = -1;
        private ulong _bits;

        public int Current { get; private set; }

        public bool MoveNext()
        {
            while (_bits == 0)
            {
                _word++;
                if (_word >= mask.Length)
                    return false;

                _bits = mask[_word];
            }

            var bit = BitOperations.TrailingZeroCount(_bits);
            _bits &= _bits - 1;
            Current = (_word << 6) + bit;
            return true;
        }
    }
}
