using System.Numerics;
using System.Runtime.CompilerServices;

// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals;
#else
namespace Meziantou.Framework.Compression.Internals;
#endif

/// <summary>Compares the positions of the buffer of a match finder.</summary>
internal static class CommonPrefix
{
    /// <summary>
    /// Returns the length of the common prefix of two positions of a buffer, from <paramref name="start"/> up to
    /// <paramref name="limit"/>, which must not exceed the input (<paramref name="start"/> when it is after the limit). It reads at most 7 bytes after the limit.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint GetLength(ref byte a, ref byte b, uint start, uint limit)
    {
        unsafe
        {
            if (start >= limit)
                return start;

            do
            {
                var difference = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref a, (nint)start)) ^ Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref b, (nint)start));
                if (difference != 0)
                {
                    var bits = BitConverter.IsLittleEndian ? BitOperations.TrailingZeroCount(difference) : BitOperations.LeadingZeroCount(difference);
                    return Math.Min(start + ((uint)bits >> 3), limit);
                }

                start += sizeof(ulong);
            }
            while (start < limit);

            return limit;
        }
    }
}
