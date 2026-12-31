using System.Buffers;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Json.Internals;

/// <summary>
/// Growing buffers. The small ones are allocated, as renting one costs more, and the result can then keep it. The large
/// ones come from the pool, and are copied once to an array of the right size.
/// </summary>
/// <remarks>When the evaluation throws, the buffers are not returned: the garbage collector reclaims them.</remarks>
internal static class PooledArray
{
    /// <summary>The length of the largest buffer that does not come from the pool.</summary>
    public const int MaxUnpooledLength = 32;

    /// <summary>The first length of the buffers of the whole query. A short result fits in it.</summary>
    private const int InitialLength = 16;

    /// <summary>The first length of the other buffers. A filter creates them for each node it tests, often for a single result.</summary>
    private const int InitialUnpooledLength = 4;

    /// <summary>Creates a buffer. The caller must then call <see cref="Trim"/> or <see cref="Return"/>.</summary>
    /// <param name="length">The minimum length.</param>
    public static T[] Create<T>(int length) => length > MaxUnpooledLength ? ArrayPool<T>.Shared.Rent(length) : new T[length];

    /// <summary>Replaces a full buffer by a larger one.</summary>
    /// <param name="array">The buffer. It must come from this method with the same value of <paramref name="usePool"/>, or be empty.</param>
    /// <param name="count">The number of items to keep.</param>
    /// <param name="usePool">Whether a large buffer can come from the pool. The caller must then call <see cref="Trim"/> or <see cref="Return"/>.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Grow<T>(ref T[] array, int count, bool usePool)
    {
        var length = array.Length switch
        {
            0 => usePool ? InitialLength : InitialUnpooledLength,
            var current => (int)Math.Min(current * 2L, Array.MaxLength),
        };

        // At the maximum length, this fails as growing a list does
        length = Math.Max(length, count + 1);
        var larger = usePool ? Create<T>(length) : new T[length];
        array.AsSpan(0, count).CopyTo(larger);
        if (usePool)
        {
            Return(array);
        }

        array = larger;
    }

    /// <summary>Replaces a buffer from the pool by an array of the right size.</summary>
    public static void Trim<T>(ref T[] array, int count)
    {
        if (array.Length <= MaxUnpooledLength)
            return;

        var result = array.AsSpan(0, count).ToArray();
        Return(array);
        array = result;
    }

    /// <summary>Returns a buffer to the pool when it comes from there.</summary>
    public static void Return<T>(T[] array)
    {
        if (array.Length > MaxUnpooledLength)
        {
            // Clear the buffer so the pool does not keep the values, and whatever they reference, alive
            ArrayPool<T>.Shared.Return(array, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
    }
}
