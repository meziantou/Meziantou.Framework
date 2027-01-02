namespace Meziantou.Framework.Compression.Internals.Zpaq;

internal static class ZpaqMemory
{
    // The next power of two is not a valid length of an array
    private const int MaxLengthBits = 30;

    /// <summary>Allocates an array of <paramref name="count"/> * 2^<paramref name="bits"/> items. The caller has checked the memory that the block needs.</summary>
    /// <exception cref="NotSupportedException">The array is longer than what .NET supports.</exception>
    public static T[] Allocate<T>(int bits, int count = 1)
        where T : unmanaged
    {
        if (bits > MaxLengthBits || ((long)count << bits) > Array.MaxLength)
            throw new NotSupportedException("A ZPAQ block uses a table that is larger than the maximum length of an array.");

        return new T[count << bits];
    }
}
