using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Csv.Internals;

/// <summary>Finds the characters that matter to the CSV grammar (separator, quote, CR and LF) in blocks of 16, 32 or 64 elements.</summary>
/// <remarks>
/// UTF-16 code units are narrowed to bytes before the comparison. On x86, the pack instructions saturate them as signed values: U+0100 to U+7FFF
/// become 0xFF and U+8000 to U+FFFF become 0x00. Elsewhere, they are saturated to 0xFF. The parser uses the scalar path when the separator or the
/// quote is U+0000 or above U+00FE, so the masks are exact and the parser does not read the elements they report.
/// </remarks>
internal static class CsvSimd
{
    private const int MinLongValueLength = 256;

    // The number of blocks without quote after which Unescape searches the next quote
    private const int MaxPlainBlocks = 8;

    // For each byte, the positions of its bits, one per byte from the lowest one: Arm64 has no instruction to compress a vector
    private static readonly ulong[] BitPositions = AdvSimd.Arm64.IsSupported ? CreateBitPositions() : [];

    // On Arm64, the 64-element blocks are four 128-bit vectors (see MatchArm64): building a 64-bit mask from them costs less per element than
    // a 16-bit mask from one vector, which has no movemask instruction
    public static int DefaultVectorSize { get; } =
        Vector512.IsHardwareAccelerated || AdvSimd.Arm64.IsSupported ? 64 :
        Vector256.IsHardwareAccelerated ? 32 :
        Vector128.IsHardwareAccelerated ? 16 :
        0;

    public static int Resolve(int vectorSize) => vectorSize switch
    {
        < 0 => DefaultVectorSize,
        0 or 16 or 32 or 64 => vectorSize,
        _ => throw new ArgumentOutOfRangeException(nameof(vectorSize)),
    };

    /// <summary>Gets the masks of the separators, of the quotes, and of all the special characters of a block.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void GetMasks<T>(ref T start, int vectorSize, byte separator, byte quote, out ulong separators, out ulong quotes, out ulong specials)
        where T : unmanaged
    {
        if (typeof(T) == typeof(byte))
        {
            ref var bytes = ref unsafe(Unsafe.As<T, byte>(ref start));
            switch (vectorSize)
            {
                case 64 when AdvSimd.Arm64.IsSupported:
                    MatchArm64(
                        unsafe(Vector128.LoadUnsafe(ref bytes)),
                        unsafe(Vector128.LoadUnsafe(ref bytes, 16)),
                        unsafe(Vector128.LoadUnsafe(ref bytes, 32)),
                        unsafe(Vector128.LoadUnsafe(ref bytes, 48)),
                        separator, quote, out separators, out quotes, out specials);
                    return;

                case 64:
                    Match(unsafe(Vector512.LoadUnsafe(ref bytes)), separator, quote, out separators, out quotes, out specials);
                    return;

                case 32:
                    Match(unsafe(Vector256.LoadUnsafe(ref bytes)), separator, quote, out separators, out quotes, out specials);
                    return;

                default:
                    Match(unsafe(Vector128.LoadUnsafe(ref bytes)), separator, quote, out separators, out quotes, out specials);
                    return;
            }
        }

        ref var chars = ref unsafe(Unsafe.As<T, ushort>(ref start));
        switch (vectorSize)
        {
            case 64 when AdvSimd.Arm64.IsSupported:
                MatchArm64(
                    NarrowArm64(ref chars, 0),
                    NarrowArm64(ref chars, 16),
                    NarrowArm64(ref chars, 32),
                    NarrowArm64(ref chars, 48),
                    separator, quote, out separators, out quotes, out specials);
                return;

            case 64:
                {
                    if (Avx512BW.IsSupported)
                    {
                        // The pack orders the 128-bit lanes of the two vectors alternately: the permutation restores the order of the elements
                        var packed = Avx512BW.PackUnsignedSaturate(unsafe(Vector512.LoadUnsafe(ref chars)).AsInt16(), unsafe(Vector512.LoadUnsafe(ref chars, 32)).AsInt16());
                        Match(Avx512F.PermuteVar8x64(packed.AsInt64(), Vector512.Create(0L, 2, 4, 6, 1, 3, 5, 7)).AsByte(), separator, quote, out separators, out quotes, out specials);
                        return;
                    }

                    var max = Vector512.Create((ushort)0xFF);
                    var value = Vector512.Narrow(Vector512.Min(unsafe(Vector512.LoadUnsafe(ref chars)), max), Vector512.Min(unsafe(Vector512.LoadUnsafe(ref chars, 32)), max));
                    Match(value, separator, quote, out separators, out quotes, out specials);
                    return;
                }

            case 32:
                {
                    if (Avx2.IsSupported)
                    {
                        var packed = Avx2.PackUnsignedSaturate(unsafe(Vector256.LoadUnsafe(ref chars)).AsInt16(), unsafe(Vector256.LoadUnsafe(ref chars, 16)).AsInt16());
                        Match(Avx2.Permute4x64(packed.AsInt64(), 0b11_01_10_00).AsByte(), separator, quote, out separators, out quotes, out specials);
                        return;
                    }

                    var max = Vector256.Create((ushort)0xFF);
                    var value = Vector256.Narrow(Vector256.Min(unsafe(Vector256.LoadUnsafe(ref chars)), max), Vector256.Min(unsafe(Vector256.LoadUnsafe(ref chars, 16)), max));
                    Match(value, separator, quote, out separators, out quotes, out specials);
                    return;
                }

            default:
                {
                    if (Sse2.IsSupported)
                    {
                        Match(Sse2.PackUnsignedSaturate(unsafe(Vector128.LoadUnsafe(ref chars)).AsInt16(), unsafe(Vector128.LoadUnsafe(ref chars, 8)).AsInt16()), separator, quote, out separators, out quotes, out specials);
                        return;
                    }

                    var max = Vector128.Create((ushort)0xFF);
                    var value = Vector128.Narrow(Vector128.Min(unsafe(Vector128.LoadUnsafe(ref chars)), max), Vector128.Min(unsafe(Vector128.LoadUnsafe(ref chars, 8)), max));
                    Match(value, separator, quote, out separators, out quotes, out specials);
                    return;
                }
        }
    }

    /// <summary>Gets the mask of the spaces (U+0020) of a block of <paramref name="vectorSize"/> elements.</summary>
    /// <remarks>Only the parser of trimmed values uses it: the elements are compared without narrowing them, so that U+0120 is not a space.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetSpaces<T>(ref T start, int vectorSize)
        where T : unmanaged
    {
        if (typeof(T) == typeof(byte))
        {
            ref var bytes = ref unsafe(Unsafe.As<T, byte>(ref start));
            var space = (byte)' ';
            return vectorSize switch
            {
                64 when Vector512.IsHardwareAccelerated => Vector512.Equals(unsafe(Vector512.LoadUnsafe(ref bytes)), Vector512.Create(space)).ExtractMostSignificantBits(),
                64 => GetSpaces128(ref bytes, 0) | (GetSpaces128(ref bytes, 16) << 16) | (GetSpaces128(ref bytes, 32) << 32) | (GetSpaces128(ref bytes, 48) << 48),
                32 => Vector256.Equals(unsafe(Vector256.LoadUnsafe(ref bytes)), Vector256.Create(space)).ExtractMostSignificantBits(),
                _ => GetSpaces128(ref bytes, 0),
            };
        }

        ref var chars = ref unsafe(Unsafe.As<T, ushort>(ref start));
        return vectorSize switch
        {
            64 when Vector512.IsHardwareAccelerated => GetSpaces512(ref chars, 0) | (GetSpaces512(ref chars, 32) << 32),
            64 => GetSpaces128(ref chars, 0) | (GetSpaces128(ref chars, 8) << 8) | (GetSpaces128(ref chars, 16) << 16) | (GetSpaces128(ref chars, 24) << 24) |
                (GetSpaces128(ref chars, 32) << 32) | (GetSpaces128(ref chars, 40) << 40) | (GetSpaces128(ref chars, 48) << 48) | (GetSpaces128(ref chars, 56) << 56),
            32 => GetSpaces256(ref chars, 0) | (GetSpaces256(ref chars, 16) << 16),
            _ => GetSpaces128(ref chars, 0) | (GetSpaces128(ref chars, 8) << 8),
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetSpaces128(ref byte bytes, nuint offset) => Vector128.Equals(unsafe(Vector128.LoadUnsafe(ref bytes, offset)), Vector128.Create((byte)' ')).ExtractMostSignificantBits();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetSpaces128(ref ushort chars, nuint offset) => Vector128.Equals(unsafe(Vector128.LoadUnsafe(ref chars, offset)), Vector128.Create((ushort)' ')).ExtractMostSignificantBits();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetSpaces256(ref ushort chars, nuint offset) => Vector256.Equals(unsafe(Vector256.LoadUnsafe(ref chars, offset)), Vector256.Create((ushort)' ')).ExtractMostSignificantBits();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetSpaces512(ref ushort chars, nuint offset) => Vector512.Equals(unsafe(Vector512.LoadUnsafe(ref chars, offset)), Vector512.Create((ushort)' ')).ExtractMostSignificantBits();

    /// <summary>Copies a value that has no separator, quote, CR or LF to <paramref name="destination"/>.</summary>
    /// <returns><see langword="false"/> when the value has one of these characters: the content of <paramref name="destination"/> is then undefined.</returns>
    /// <remarks>
    /// The writer checks most values before it copies them. Checking each block while it is copied reads the value once, and saves the call to the
    /// search: about 20% faster than <c>ContainsAny</c> with <see cref="System.Buffers.SearchValues{T}"/> then <c>CopyTo</c> for the short values of
    /// most CSV data. <paramref name="destination"/> must have at least the length of <paramref name="value"/>.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryCopyPlain<T>(ReadOnlySpan<T> value, Span<T> destination, T separator, T quote)
        where T : unmanaged
    {
        if (typeof(T) == typeof(byte))
            return TryCopyPlainCore(unsafe(MemoryMarshal.Cast<T, byte>(value)), unsafe(MemoryMarshal.Cast<T, byte>(destination)), unsafe(Unsafe.As<T, byte>(ref separator)), unsafe(Unsafe.As<T, byte>(ref quote)));

        return TryCopyPlainCore(unsafe(MemoryMarshal.Cast<T, ushort>(value)), unsafe(MemoryMarshal.Cast<T, ushort>(destination)), unsafe(Unsafe.As<T, ushort>(ref separator)), unsafe(Unsafe.As<T, ushort>(ref quote)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryCopyPlainCore<T>(ReadOnlySpan<T> value, Span<T> destination, T separator, T quote)
        where T : unmanaged, IBinaryInteger<T>
    {
        if ((uint)destination.Length < (uint)value.Length)
            throw new ArgumentException("The destination is too short.", nameof(destination));

        ref var source = ref unsafe(MemoryMarshal.GetReference(value));
        ref var target = ref unsafe(MemoryMarshal.GetReference(destination));
        var length = value.Length;
        if (Vector256.IsHardwareAccelerated && length >= MinLongValueLength)
            return TryCopyLongPlain(value, destination, separator, quote);

        if (Vector128.IsHardwareAccelerated && length >= Vector128<T>.Count)
        {
            var separators = Vector128.Create(separator);
            var quotes = Vector128.Create(quote);
            var cr = Vector128.Create(T.CreateTruncating('\r'));
            var lf = Vector128.Create(T.CreateTruncating('\n'));

            // The last block overlaps the previous one when the length is not a multiple of the vector size
            var lastOffset = (nuint)(length - Vector128<T>.Count);
            nuint offset = 0;
            while (true)
            {
                var blockOffset = Math.Min(offset, lastOffset);
                var block = unsafe(Vector128.LoadUnsafe(ref source, blockOffset));
                if ((Vector128.Equals(block, separators) | Vector128.Equals(block, quotes) | Vector128.Equals(block, cr) | Vector128.Equals(block, lf)) != Vector128<T>.Zero)
                    return false;

                unsafe { block.StoreUnsafe(ref target, blockOffset); }
                if (offset >= lastOffset)
                    return true;

                offset += (nuint)Vector128<T>.Count;
            }
        }

        if (Vector128.IsHardwareAccelerated && length > 0)
            return TryCopyShortPlain(ref source, ref target, length, separator, quote);

        for (var i = 0; i < length; i++)
        {
            var c = unsafe(Unsafe.Add(ref source, i));
            if (c == separator || c == quote || c == T.CreateTruncating('\r') || c == T.CreateTruncating('\n'))
                return false;

            unsafe { Unsafe.Add(ref target, i) = c; }
        }

        return true;
    }

    // The value is checked while it is copied, by blocks of four vectors of 256 or 512 bits. The value has at least MinLongValueLength elements: a block.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryCopyLongPlain<T>(ReadOnlySpan<T> value, Span<T> destination, T separator, T quote)
        where T : unmanaged, IBinaryInteger<T>
    {
        ref var source = ref unsafe(MemoryMarshal.GetReference(value));
        ref var target = ref unsafe(MemoryMarshal.GetReference(destination[..value.Length]));
        if (Vector512.IsHardwareAccelerated)
        {
            var size = (nuint)Vector512<T>.Count;
            var lastOffset = (nuint)value.Length - (4 * size);
            for (nuint offset = 0; ; offset += 4 * size)
            {
                // The last block overlaps the previous one
                offset = Math.Min(offset, lastOffset);
                var block0 = unsafe(Vector512.LoadUnsafe(ref source, offset));
                var block1 = unsafe(Vector512.LoadUnsafe(ref source, offset + size));
                var block2 = unsafe(Vector512.LoadUnsafe(ref source, offset + (2 * size)));
                var block3 = unsafe(Vector512.LoadUnsafe(ref source, offset + (3 * size)));
                if ((MatchSpecials(block0, separator, quote) | MatchSpecials(block1, separator, quote) | MatchSpecials(block2, separator, quote) | MatchSpecials(block3, separator, quote)) != Vector512<T>.Zero)
                    return false;

                unsafe
                {
                    block0.StoreUnsafe(ref target, offset);
                    block1.StoreUnsafe(ref target, offset + size);
                    block2.StoreUnsafe(ref target, offset + (2 * size));
                    block3.StoreUnsafe(ref target, offset + (3 * size));
                }

                if (offset == lastOffset)
                    return true;
            }
        }
        else
        {
            var size = (nuint)Vector256<T>.Count;
            var lastOffset = (nuint)value.Length - (4 * size);
            for (nuint offset = 0; ; offset += 4 * size)
            {
                offset = Math.Min(offset, lastOffset);
                var block0 = unsafe(Vector256.LoadUnsafe(ref source, offset));
                var block1 = unsafe(Vector256.LoadUnsafe(ref source, offset + size));
                var block2 = unsafe(Vector256.LoadUnsafe(ref source, offset + (2 * size)));
                var block3 = unsafe(Vector256.LoadUnsafe(ref source, offset + (3 * size)));
                if ((MatchSpecials(block0, separator, quote) | MatchSpecials(block1, separator, quote) | MatchSpecials(block2, separator, quote) | MatchSpecials(block3, separator, quote)) != Vector256<T>.Zero)
                    return false;

                unsafe
                {
                    block0.StoreUnsafe(ref target, offset);
                    block1.StoreUnsafe(ref target, offset + size);
                    block2.StoreUnsafe(ref target, offset + (2 * size));
                    block3.StoreUnsafe(ref target, offset + (3 * size));
                }

                if (offset == lastOffset)
                    return true;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<T> MatchSpecials<T>(Vector512<T> block, T separator, T quote)
        where T : unmanaged, IBinaryInteger<T>
    {
        return Vector512.Equals(block, Vector512.Create(separator)) | Vector512.Equals(block, Vector512.Create(quote)) |
            Vector512.Equals(block, Vector512.Create(T.CreateTruncating('\r'))) | Vector512.Equals(block, Vector512.Create(T.CreateTruncating('\n')));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<T> MatchSpecials<T>(Vector256<T> block, T separator, T quote)
        where T : unmanaged, IBinaryInteger<T>
    {
        return Vector256.Equals(block, Vector256.Create(separator)) | Vector256.Equals(block, Vector256.Create(quote)) |
            Vector256.Equals(block, Vector256.Create(T.CreateTruncating('\r'))) | Vector256.Equals(block, Vector256.Create(T.CreateTruncating('\n')));
    }

    // Copies a value shorter than a vector: two overlapping reads of 8, 4 or 2 bytes have all its elements, and fill a vector that is compared once.
    // Every element of the vector is an element of the value, so that a separator or a quote that is U+0000 is not found elsewhere.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryCopyShortPlain<T>(ref T source, ref T target, int length, T separator, T quote)
        where T : unmanaged, IBinaryInteger<T>
    {
        ref var sourceBytes = ref unsafe(Unsafe.As<T, byte>(ref source));
        ref var targetBytes = ref unsafe(Unsafe.As<T, byte>(ref target));
        var byteLength = length * unsafe(sizeof(T));
        if (byteLength >= sizeof(ulong))
        {
            var last = byteLength - sizeof(ulong);
            var first8 = unsafe(Unsafe.ReadUnaligned<ulong>(ref sourceBytes));
            var last8 = unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref sourceBytes, last)));
            if (ContainsSpecial(unsafe(Vector128.Create(first8, last8).As<ulong, T>()), separator, quote))
                return false;

            unsafe
            {
                Unsafe.WriteUnaligned(ref targetBytes, first8);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref targetBytes, last), last8);
            }

            return true;
        }

        if (byteLength >= sizeof(uint))
        {
            var last = byteLength - sizeof(uint);
            var first4 = unsafe(Unsafe.ReadUnaligned<uint>(ref sourceBytes));
            var last4 = unsafe(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref sourceBytes, last)));
            if (ContainsSpecial(unsafe(Vector128.Create(first4 | ((ulong)last4 << 32)).As<ulong, T>()), separator, quote))
                return false;

            unsafe
            {
                Unsafe.WriteUnaligned(ref targetBytes, first4);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref targetBytes, last), last4);
            }

            return true;
        }

        // One UTF-16 code unit, or 1 to 3 bytes
        for (var i = 0; i < length; i++)
        {
            var c = unsafe(Unsafe.Add(ref source, i));
            if (c == separator || c == quote || c == T.CreateTruncating('\r') || c == T.CreateTruncating('\n'))
                return false;

            unsafe { Unsafe.Add(ref target, i) = c; }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ContainsSpecial<T>(Vector128<T> value, T separator, T quote)
        where T : unmanaged, IBinaryInteger<T>
    {
        return (Vector128.Equals(value, Vector128.Create(separator)) | Vector128.Equals(value, Vector128.Create(quote)) |
            Vector128.Equals(value, Vector128.Create(T.CreateTruncating('\r'))) | Vector128.Equals(value, Vector128.Create(T.CreateTruncating('\n')))) != Vector128<T>.Zero;
    }

    /// <summary>Copies the content of a quoted value, after its opening quote: two quotes become one, and the closing quote is removed.</summary>
    /// <returns>The number of elements written.</returns>
    /// <remarks>
    /// <para>
    /// The text after the closing quote is copied as is, even when it has quotes. The value can have no closing quote.
    /// <paramref name="source"/> starts with the <paramref name="length"/> elements of the content. The elements after them do not change the result, but
    /// they can be read: the vectors are used up to the end of the content when 32 elements follow it in <paramref name="source"/> and in
    /// <paramref name="destination"/>. The elements of <paramref name="destination"/> after the ones written are undefined.
    /// </para>
    /// <para>
    /// Each block is copied, then copied again from the element after each quote to remove, one position before: a pair of quotes costs a load and a
    /// store, whatever the distance to the next one, instead of a search and a copy of the text between them.
    /// </para>
    /// </remarks>
    public static int Unescape<T>(ReadOnlySpan<T> source, int length, Span<T> destination, T quote, bool vectorized)
        where T : unmanaged
    {
        if (typeof(T) == typeof(byte))
            return UnescapeCore(unsafe(MemoryMarshal.Cast<T, byte>(source)), length, unsafe(MemoryMarshal.Cast<T, byte>(destination)), unsafe(Unsafe.As<T, byte>(ref quote)), vectorized);

        return UnescapeCore(unsafe(MemoryMarshal.Cast<T, ushort>(source)), length, unsafe(MemoryMarshal.Cast<T, ushort>(destination)), unsafe(Unsafe.As<T, ushort>(ref quote)), vectorized);
    }

    private static int UnescapeCore<T>(ReadOnlySpan<T> source, int length, Span<T> destination, T quote, bool vectorized)
        where T : unmanaged, IBinaryInteger<T>
    {
        // The slice checks the length of the source
        var content = source[..length];
        if (destination.Length < length)
            throw new ArgumentException("The destination is too short.", nameof(destination));

        ref var sourceRef = ref unsafe(MemoryMarshal.GetReference(source));
        ref var target = ref unsafe(MemoryMarshal.GetReference(destination));
        var position = 0;
        var written = 0;
        if (Vector128.IsHardwareAccelerated && vectorized)
        {
            var size = Vector128<T>.Count;
            var quotes = Vector128.Create(quote);
            var plainBlocks = 0;

            // The reads and the writes after a pair of quotes end at most at the end of the next block
            var end = Math.Min(length, Math.Min(source.Length, destination.Length) - (2 * size) + 1);
            while (position < end)
            {
                var block = unsafe(Vector128.LoadUnsafe(ref sourceRef, (nuint)position));
                unsafe { block.StoreUnsafe(ref target, (nuint)written); }
                var matches = Vector128.Equals(block, quotes);
                if (matches == Vector128<T>.Zero)
                {
                    position += size;
                    written += size;

                    // Long texts without quote: searching the next one with the largest vectors is faster
                    if (++plainBlocks == MaxPlainBlocks && position < length)
                    {
                        plainBlocks = 0;
                        var nextQuote = content[position..].IndexOf(quote);
                        var text = content.Slice(position, nextQuote < 0 ? length - position : nextQuote);
                        text.CopyTo(destination[written..]);
                        position += text.Length;
                        written += text.Length;
                    }

                    continue;
                }

                plainBlocks = 0;

                // Half of the quotes of a run of quotes stay
                if (matches == Vector128<T>.AllBitsSet && length - position >= size)
                {
                    position += size;
                    written += size / 2;
                    continue;
                }

                var mask = matches.ExtractMostSignificantBits();
                if (length - position < size)
                {
                    // The quotes after the content are not in the value
                    mask &= (1U << (length - position)) - 1;
                    if (mask == 0)
                    {
                        written += length - position;
                        position = length;
                        break;
                    }
                }

                var blockTarget = written; // Where the first element of the block would be, with the elements removed before the current one
                do
                {
                    var bit = BitOperations.TrailingZeroCount(mask);
                    var next = position + bit + 1;
                    if (next >= length || unsafe(Unsafe.Add(ref sourceRef, next)) != quote)
                        return blockTarget + bit + CopyRest(content[next..], destination[(blockTarget + bit)..]);

                    if (bit == size - 1)
                    {
                        // The second quote of the pair starts the next block
                        position++;
                        break;
                    }

                    blockTarget--;
                    unsafe { Vector128.LoadUnsafe(ref sourceRef, (nuint)(position + bit + 2)).StoreUnsafe(ref target, (nuint)(blockTarget + bit + 2)); }
                    mask &= mask - 1;
                    mask &= mask - 1;
                }
                while (mask != 0);

                position += size;
                written = blockTarget + size;
            }

            // Without closing quote, the last block can end after the content
            if (position >= length)
                return written - (position - length);
        }

        while (position < length)
        {
            var c = unsafe(Unsafe.Add(ref sourceRef, position++));
            if (c == quote)
            {
                if (position >= length || unsafe(Unsafe.Add(ref sourceRef, position)) != quote)
                    return written + CopyRest(content[position..], destination[written..]);

                position++;
            }

            unsafe { Unsafe.Add(ref target, written++) = c; }
        }

        return written;
    }

    /// <summary>Copies a value to write between quotes: each quote is doubled.</summary>
    /// <returns>The number of elements written: the length of the value plus its number of quotes.</returns>
    /// <remarks>
    /// <paramref name="destination"/> must have at least this length. As in <see cref="Unescape"/>, each block is copied, then copied again from each
    /// quote, one position after.
    /// </remarks>
    public static int DoubleQuotes<T>(ReadOnlySpan<T> value, int quoteCount, Span<T> destination, T quote)
        where T : unmanaged
    {
        if (typeof(T) == typeof(byte))
            return DoubleQuotesCore(unsafe(MemoryMarshal.Cast<T, byte>(value)), quoteCount, unsafe(MemoryMarshal.Cast<T, byte>(destination)), unsafe(Unsafe.As<T, byte>(ref quote)));

        return DoubleQuotesCore(unsafe(MemoryMarshal.Cast<T, ushort>(value)), quoteCount, unsafe(MemoryMarshal.Cast<T, ushort>(destination)), unsafe(Unsafe.As<T, ushort>(ref quote)));
    }

    private static int DoubleQuotesCore<T>(ReadOnlySpan<T> value, int quoteCount, Span<T> destination, T quote)
        where T : unmanaged, IBinaryInteger<T>
    {
        // A wrong number of quotes would write after the destination: the number of quotes left is checked before each one is doubled
        if (destination.Length < value.Length + (long)quoteCount)
            throw new ArgumentException("The destination is too short.", nameof(destination));

        ref var source = ref unsafe(MemoryMarshal.GetReference(value));
        ref var target = ref unsafe(MemoryMarshal.GetReference(destination));
        var length = value.Length;
        var position = 0;
        var left = quoteCount;
        if (Vector128.IsHardwareAccelerated)
        {
            var size = Vector128<T>.Count;
            var quotes = Vector128.Create(quote);

            // The reads from a quote end at most at the end of the next block
            while (left > 0 && length - position >= 2 * size)
            {
                var block = unsafe(Vector128.LoadUnsafe(ref source, (nuint)position));
                unsafe { block.StoreUnsafe(ref target, (nuint)(position + quoteCount - left)); }
                var matches = Vector128.Equals(block, quotes);
                if (matches == Vector128<T>.AllBitsSet && left >= size)
                {
                    // The other half of the run of quotes. It ends where the next element is written.
                    left -= size;
                    unsafe { block.StoreUnsafe(ref target, (nuint)(position + quoteCount - left)); }
                }
                else if (matches != Vector128<T>.Zero)
                {
                    var mask = matches.ExtractMostSignificantBits();
                    do
                    {
                        var index = position + BitOperations.TrailingZeroCount(mask);
                        mask &= mask - 1;
                        if (--left < 0)
                            throw new ArgumentOutOfRangeException(nameof(quoteCount));

                        unsafe { Vector128.LoadUnsafe(ref source, (nuint)index).StoreUnsafe(ref target, (nuint)(index + quoteCount - left)); }
                    }
                    while (mask != 0);
                }

                position += size;
            }
        }

        while (left > 0 && position < length)
        {
            var c = value[position];
            destination[position + quoteCount - left] = c;
            if (c == quote)
            {
                left--;
                destination[position + quoteCount - left] = c;
            }

            position++;
        }

        // Most values have no quote, or have text after the last one
        value[position..].CopyTo(destination[(position + quoteCount - left)..]);
        return length + quoteCount - left;
    }

    private static int CopyRest<T>(ReadOnlySpan<T> value, Span<T> destination)
    {
        value.CopyTo(destination);
        return value.Length;
    }

    /// <summary>Converts an ASCII value that has no separator, quote, CR or LF to UTF-8 in <paramref name="destination"/>.</summary>
    /// <returns><see langword="false"/> when the value is not ASCII or has one of these characters: the content of <paramref name="destination"/> is then undefined.</returns>
    /// <remarks>
    /// This is <see cref="TryCopyPlain{T}"/> for the UTF-8 writer of text: the value is checked while it is narrowed, instead of searched before
    /// <see cref="Ascii.FromUtf16"/>. <paramref name="destination"/> must have at least the length of <paramref name="value"/>.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryCopyPlainAscii(ReadOnlySpan<char> value, Span<byte> destination, byte separator, byte quote)
    {
        if ((uint)destination.Length < (uint)value.Length)
            throw new ArgumentException("The destination is too short.", nameof(destination));

        ref var source = ref unsafe(Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(value)));
        ref var target = ref unsafe(MemoryMarshal.GetReference(destination));
        var length = value.Length;
        if (Vector128.IsHardwareAccelerated && length >= Vector128<byte>.Count)
        {
            var nonAscii = Vector128.Create((ushort)0xFF80);
            var separators = Vector128.Create(separator);
            var quotes = Vector128.Create(quote);
            var cr = Vector128.Create((byte)'\r');
            var lf = Vector128.Create((byte)'\n');

            // The last block overlaps the previous one when the length is not a multiple of the vector size
            var lastOffset = (nuint)(length - Vector128<byte>.Count);
            nuint offset = 0;
            while (true)
            {
                var blockOffset = Math.Min(offset, lastOffset);
                var lower = unsafe(Vector128.LoadUnsafe(ref source, blockOffset));
                var upper = unsafe(Vector128.LoadUnsafe(ref source, blockOffset + (nuint)Vector128<ushort>.Count));
                if (((lower | upper) & nonAscii) != Vector128<ushort>.Zero)
                    return false;

                var block = Vector128.Narrow(lower, upper);
                if ((Vector128.Equals(block, separators) | Vector128.Equals(block, quotes) | Vector128.Equals(block, cr) | Vector128.Equals(block, lf)) != Vector128<byte>.Zero)
                    return false;

                unsafe { block.StoreUnsafe(ref target, blockOffset); }
                if (offset >= lastOffset)
                    return true;

                offset += (nuint)Vector128<byte>.Count;
            }
        }

        // 4 to 15 characters: two overlapping reads of 8 or 4 characters have all of them (see TryCopyShortPlain)
        if (Vector128.IsHardwareAccelerated && length >= 4)
        {
            Vector128<ushort> lower;
            Vector128<ushort> upper;
            if (length >= 8)
            {
                lower = unsafe(Vector128.LoadUnsafe(ref source));
                upper = unsafe(Vector128.LoadUnsafe(ref source, (nuint)(length - 8)));
            }
            else
            {
                ref var sourceBytes = ref unsafe(Unsafe.As<ushort, byte>(ref source));
                lower = Vector128.Create(unsafe(Unsafe.ReadUnaligned<ulong>(ref sourceBytes)), unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref sourceBytes, (length - 4) * sizeof(ushort))))).AsUInt16();
                upper = lower;
            }

            if (((lower | upper) & Vector128.Create((ushort)0xFF80)) != Vector128<ushort>.Zero)
                return false;

            var block = Vector128.Narrow(lower, upper);
            if (ContainsSpecial(block, separator, quote))
                return false;

            if (length >= 8)
            {
                unsafe
                {
                    Unsafe.WriteUnaligned(ref target, block.AsUInt64().ToScalar());
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, length - 8), block.AsUInt64().GetElement(1));
                }
            }
            else
            {
                unsafe
                {
                    Unsafe.WriteUnaligned(ref target, block.AsUInt32().ToScalar());
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, length - 4), block.AsUInt32().GetElement(1));
                }
            }

            return true;
        }

        for (var i = 0; i < length; i++)
        {
            var c = unsafe(Unsafe.Add(ref source, i));
            if (c > 0x7F || c == separator || c == quote || c == '\r' || c == '\n')
                return false;

            unsafe { Unsafe.Add(ref target, i) = (byte)c; }
        }

        return true;
    }

    // Narrows 16 UTF-16 code units, saturated to 0xFF
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> NarrowArm64(ref ushort chars, nuint offset)
    {
        var lower = AdvSimd.ExtractNarrowingSaturateLower(unsafe(Vector128.LoadUnsafe(ref chars, offset)));
        return AdvSimd.ExtractNarrowingSaturateUpper(lower, unsafe(Vector128.LoadUnsafe(ref chars, offset + 8)));
    }

    // The line terminators are found with one table lookup per vector: TBL gives the element of the table at the index of each byte, and 0 for the
    // bytes from 16. The masks of the separators and of the quotes share their last pairwise addition, and the mask of the special characters is
    // combined from the three masks
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MatchArm64(Vector128<byte> value0, Vector128<byte> value1, Vector128<byte> value2, Vector128<byte> value3, byte separator, byte quote, out ulong separators, out ulong quotes, out ulong specials)
    {
        var separatorVector = Vector128.Create(separator);
        var quoteVector = Vector128.Create(quote);
        var lineTerminatorTable = Vector128.Create((byte)0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0, 0, 0xFF, 0, 0);

        var separatorSums = SumBitsArm64(Vector128.Equals(value0, separatorVector), Vector128.Equals(value1, separatorVector), Vector128.Equals(value2, separatorVector), Vector128.Equals(value3, separatorVector));
        var quoteSums = SumBitsArm64(Vector128.Equals(value0, quoteVector), Vector128.Equals(value1, quoteVector), Vector128.Equals(value2, quoteVector), Vector128.Equals(value3, quoteVector));
        var lineTerminatorSums = SumBitsArm64(
            AdvSimd.Arm64.VectorTableLookup(lineTerminatorTable, value0),
            AdvSimd.Arm64.VectorTableLookup(lineTerminatorTable, value1),
            AdvSimd.Arm64.VectorTableLookup(lineTerminatorTable, value2),
            AdvSimd.Arm64.VectorTableLookup(lineTerminatorTable, value3));

        var separatorsAndQuotes = AdvSimd.Arm64.AddPairwise(separatorSums, quoteSums).AsUInt64();
        separators = separatorsAndQuotes.GetElement(0);
        quotes = separatorsAndQuotes.GetElement(1);
        specials = separators | quotes | AdvSimd.Arm64.AddPairwise(lineTerminatorSums, lineTerminatorSums).AsUInt64().ToScalar();
    }

    // Arm64 has no movemask instruction: each element keeps the bit of its position in its byte, and two pairwise additions gather the bytes of the
    // four vectors, so that the byte i of the result has the bits of the elements 4i to 4i + 3. A third pairwise addition gives the 64-bit mask
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> SumBitsArm64(Vector128<byte> matches0, Vector128<byte> matches1, Vector128<byte> matches2, Vector128<byte> matches3)
    {
        var weights = Vector128.Create((byte)1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128);
        var sum01 = AdvSimd.Arm64.AddPairwise(matches0 & weights, matches1 & weights);
        var sum23 = AdvSimd.Arm64.AddPairwise(matches2 & weights, matches3 & weights);
        return AdvSimd.Arm64.AddPairwise(sum01, sum23);
    }

    /// <summary>Gets a value indicating whether <see cref="StorePositions(ref int, ulong, int)"/> is supported.</summary>
    public static bool IsStorePositionsSupported => Avx512Vbmi2.IsSupported;

    /// <summary>Writes <paramref name="offset"/> plus the position of each bit of <paramref name="mask"/> that is set, from the lowest one.</summary>
    /// <remarks>
    /// <para>
    /// This is the decoding of a bit set with the compression of AVX-512 VBMI2 (Lemire, "Faster bitset decoding using Intel AVX-512", 2022): the
    /// positions of a block of separators are written at once, instead of one at a time in a loop that ends at a mispredicted branch.
    /// </para>
    /// <para>
    /// The positions are written by 16: <paramref name="destination"/> must have room for 64 values, and the values after the positions are undefined.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StorePositions(ref int destination, ulong mask, int offset)
    {
        StorePositions(ref destination, ExpandMask(mask), BitOperations.PopCount(mask), offset);
    }

    /// <summary>Writes <paramref name="offset"/> plus the index of each element of <paramref name="selected"/> that is set, from the lowest one.</summary>
    /// <param name="destination">Where to write the positions: it must have room for 64 values.</param>
    /// <param name="selected">The elements to write the index of, all bits set or all bits clear, such as the result of a comparison.</param>
    /// <param name="count">The number of elements of <paramref name="selected"/> that are set.</param>
    /// <param name="offset">The value to add to the indexes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StorePositions(ref int destination, Vector512<byte> selected, int count, int offset)
    {
        var positions = Avx512Vbmi2.Compress(Vector512<byte>.Zero, selected, Vector512<byte>.Indices);
        var origin = Vector512.Create(offset);
        unsafe { (Avx512F.ConvertToVector512Int32(positions.GetLower().GetLower()) + origin).StoreUnsafe(ref destination); }
        if (count > 16)
        {
            unsafe { (Avx512F.ConvertToVector512Int32(Avx512F.ExtractVector128(positions, 1)) + origin).StoreUnsafe(ref destination, 16); }
            if (count > 32)
            {
                unsafe { (Avx512F.ConvertToVector512Int32(Avx512F.ExtractVector128(positions, 2)) + origin).StoreUnsafe(ref destination, 32); }
                if (count > 48)
                {
                    unsafe { (Avx512F.ConvertToVector512Int32(Avx512F.ExtractVector128(positions, 3)) + origin).StoreUnsafe(ref destination, 48); }
                }
            }
        }
    }

    /// <summary>Gets a value indicating whether <see cref="StorePositionsArm64(ref int, ulong, int)"/> is supported.</summary>
    public static bool IsStorePositionsArm64Supported => AdvSimd.Arm64.IsSupported;

    /// <summary>Writes <paramref name="offset"/> plus the position of each bit of <paramref name="mask"/> that is set, from the lowest one.</summary>
    /// <returns>The number of positions.</returns>
    /// <remarks>
    /// A table gives the positions of the bits of each byte of the mask. 8 values are always written for each byte, after the positions of the previous
    /// ones, so that no branch depends on the data: <paramref name="destination"/> must have room for 64 values, and the values after the positions are
    /// undefined.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int StorePositionsArm64(ref int destination, ulong mask, int offset)
    {
        // Byte i of the sums is the number of bits in the bytes 0 to i of the mask
        var sums = AdvSimd.PopCount(Vector64.CreateScalar(mask).AsByte()).AsUInt64().ToScalar() * 0x0101_0101_0101_0101UL;
        var origin = Vector128.Create((uint)offset);
        StorePositionsArm64(ref destination, 0, (byte)mask, origin);
        StorePositionsArm64(ref destination, (byte)sums, (byte)(mask >> 8), origin + Vector128.Create(8u));
        StorePositionsArm64(ref destination, (byte)(sums >> 8), (byte)(mask >> 16), origin + Vector128.Create(16u));
        StorePositionsArm64(ref destination, (byte)(sums >> 16), (byte)(mask >> 24), origin + Vector128.Create(24u));
        StorePositionsArm64(ref destination, (byte)(sums >> 24), (byte)(mask >> 32), origin + Vector128.Create(32u));
        StorePositionsArm64(ref destination, (byte)(sums >> 32), (byte)(mask >> 40), origin + Vector128.Create(40u));
        StorePositionsArm64(ref destination, (byte)(sums >> 40), (byte)(mask >> 48), origin + Vector128.Create(48u));
        StorePositionsArm64(ref destination, (byte)(sums >> 48), (byte)(mask >> 56), origin + Vector128.Create(56u));
        return (int)(sums >> 56);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StorePositionsArm64(ref int destination, nuint index, byte mask, Vector128<uint> origin)
    {
        var positions = AdvSimd.ZeroExtendWideningLower(Vector64.CreateScalar(BitPositions[mask]).AsByte());
        ref var target = ref unsafe(Unsafe.As<int, uint>(ref destination));
        unsafe
        {
            AdvSimd.AddWideningLower(origin, positions.GetLower()).StoreUnsafe(ref target, index);
            AdvSimd.AddWideningUpper(origin, positions).StoreUnsafe(ref target, index + 4);
        }
    }

    private static ulong[] CreateBitPositions()
    {
        var result = new ulong[256];
        for (var mask = 0; mask < result.Length; mask++)
        {
            var count = 0;
            for (var bit = 0; bit < 8; bit++)
            {
                if ((mask & (1 << bit)) != 0)
                {
                    result[mask] |= (ulong)bit << (8 * count++);
                }
            }
        }

        return result;
    }

    /// <summary>Gets a value indicating whether <see cref="GetQuotes"/> and <see cref="Compress"/> are supported.</summary>
    public static bool IsCompressSupported => Avx512Vbmi2.IsSupported || AdvSimd.Arm64.IsSupported;

    /// <summary>Gets the number of elements that <see cref="GetQuotes"/> reads, and that <see cref="Compress"/> reads and writes.</summary>
    /// <remarks>This is a vector of 512 bits with AVX-512, and 32 elements on Arm64.</remarks>
    public static int GetCompressCount<T>()
        where T : unmanaged
    {
        return AdvSimd.Arm64.IsSupported ? 32 : Vector512<byte>.Count / Unsafe.SizeOf<T>();
    }

    /// <summary>Gets the mask of the quotes in the <see cref="GetCompressCount"/> elements at <paramref name="start"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetQuotes<T>(ref T start, T quote)
        where T : unmanaged
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            Vector128<byte> matches0;
            Vector128<byte> matches1;
            if (typeof(T) == typeof(byte))
            {
                ref var bytes = ref unsafe(Unsafe.As<T, byte>(ref start));
                var quotes = Vector128.Create(unsafe(Unsafe.As<T, byte>(ref quote)));
                matches0 = Vector128.Equals(unsafe(Vector128.LoadUnsafe(ref bytes)), quotes);
                matches1 = Vector128.Equals(unsafe(Vector128.LoadUnsafe(ref bytes, 16)), quotes);
            }
            else
            {
                ref var chars = ref unsafe(Unsafe.As<T, ushort>(ref start));
                var quotes = Vector128.Create(unsafe(Unsafe.As<T, ushort>(ref quote)));
                matches0 = AdvSimd.Arm64.UnzipEven(Vector128.Equals(unsafe(Vector128.LoadUnsafe(ref chars)), quotes).AsByte(), Vector128.Equals(unsafe(Vector128.LoadUnsafe(ref chars, 8)), quotes).AsByte());
                matches1 = AdvSimd.Arm64.UnzipEven(Vector128.Equals(unsafe(Vector128.LoadUnsafe(ref chars, 16)), quotes).AsByte(), Vector128.Equals(unsafe(Vector128.LoadUnsafe(ref chars, 24)), quotes).AsByte());
            }

            var weights = Vector128.Create((byte)1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128);
            var sum = AdvSimd.Arm64.AddPairwise(matches0 & weights, matches1 & weights);
            sum = AdvSimd.Arm64.AddPairwise(sum, sum);
            return AdvSimd.Arm64.AddPairwise(sum, sum).AsUInt32().ToScalar();
        }

        if (typeof(T) == typeof(byte))
            return Vector512.Equals(unsafe(Vector512.LoadUnsafe(ref Unsafe.As<T, byte>(ref start))), Vector512.Create(unsafe(Unsafe.As<T, byte>(ref quote)))).ExtractMostSignificantBits();

        return Vector512.Equals(unsafe(Vector512.LoadUnsafe(ref Unsafe.As<T, ushort>(ref start))), Vector512.Create(unsafe(Unsafe.As<T, ushort>(ref quote)))).ExtractMostSignificantBits();
    }

    /// <summary>Copies the elements whose bit is set in <paramref name="mask"/>, next to each other.</summary>
    /// <param name="source">The elements: at least <see cref="GetCompressCount"/>.</param>
    /// <param name="destination">Where to copy the elements. <see cref="GetCompressCount"/> elements can be written: the ones after the copied elements are undefined.</param>
    /// <param name="mask">The elements to copy.</param>
    /// <param name="length">The number of elements of <paramref name="source"/> that matter.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Compress<T>(ReadOnlySpan<T> source, Span<T> destination, ulong mask, int length)
        where T : unmanaged
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            CompressArm64(source, destination, (uint)mask, length);
            return;
        }

        if (typeof(T) == typeof(byte))
        {
            var bytes = Vector512.Create(unsafe(MemoryMarshal.Cast<T, byte>(source)));
            Avx512Vbmi2.Compress(Vector512<byte>.Zero, ExpandMask(mask), bytes).CopyTo(unsafe(MemoryMarshal.Cast<T, byte>(destination)));
            return;
        }

        // Element i of the vector is set when bit i of the mask is
        var bits = Vector256.Create((ushort)0x0001, 0x0002, 0x0004, 0x0008, 0x0010, 0x0020, 0x0040, 0x0080, 0x0100, 0x0200, 0x0400, 0x0800, 0x1000, 0x2000, 0x4000, 0x8000);
        var maskBits = Vector512.Create(Vector256.Create((ushort)mask), Vector256.Create((ushort)(mask >> 16)));
        var selected = ~Vector512.Equals(maskBits & Vector512.Create(bits, bits), Vector512<ushort>.Zero);
        var chars = Vector512.Create(unsafe(MemoryMarshal.Cast<T, ushort>(source)));
        Avx512Vbmi2.Compress(Vector512<ushort>.Zero, selected, chars).CopyTo(unsafe(MemoryMarshal.Cast<T, ushort>(destination)));
    }

    // The table of the positions of the bits of a byte gives the elements to keep: 8 elements are written at once, after the ones already kept
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CompressArm64<T>(ReadOnlySpan<T> source, Span<T> destination, uint mask, int length)
        where T : unmanaged
    {
        if (source.Length < 32 || destination.Length < 32)
            throw new ArgumentException("The vectors are too short.", nameof(source));

        // Byte i of the sums is the number of bits in the bytes 0 to i of the mask
        var sums = AdvSimd.PopCount(Vector64.CreateScalar(mask).AsByte()).AsUInt32().ToScalar() * 0x0101_0101U;
        ref var sourceRef = ref unsafe(MemoryMarshal.GetReference(source));
        ref var target = ref unsafe(MemoryMarshal.GetReference(destination));
        CompressArm64(ref sourceRef, ref target, (byte)mask);
        CompressArm64(ref unsafe(Unsafe.Add(ref sourceRef, 8)), ref unsafe(Unsafe.Add(ref target, (nuint)(byte)sums)), (byte)(mask >> 8));

        // Most values are short
        if (length <= 16)
            return;

        CompressArm64(ref unsafe(Unsafe.Add(ref sourceRef, 16)), ref unsafe(Unsafe.Add(ref target, (nuint)(byte)(sums >> 8))), (byte)(mask >> 16));
        CompressArm64(ref unsafe(Unsafe.Add(ref sourceRef, 24)), ref unsafe(Unsafe.Add(ref target, (nuint)(byte)(sums >> 16))), (byte)(mask >> 24));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CompressArm64<T>(ref T source, ref T destination, byte mask)
        where T : unmanaged
    {
        var positions = Vector64.CreateScalar(BitPositions[mask]).AsByte();
        ref var sourceBytes = ref unsafe(Unsafe.As<T, byte>(ref source));
        ref var targetBytes = ref unsafe(Unsafe.As<T, byte>(ref destination));
        if (typeof(T) == typeof(byte))
        {
            var bytes = unsafe(Vector64.LoadUnsafe(ref sourceBytes)).ToVector128();
            unsafe { AdvSimd.VectorTableLookup(bytes, positions).StoreUnsafe(ref targetBytes); }
            return;
        }

        // The indexes of the two bytes of each UTF-16 code unit
        var indexes = AdvSimd.ZeroExtendWideningLower(positions) * 0x0202 + Vector128.Create((ushort)0x0100);
        unsafe { AdvSimd.Arm64.VectorTableLookup(Vector128.LoadUnsafe(ref sourceBytes), indexes.AsByte()).StoreUnsafe(ref targetBytes); }
    }

    // Byte i of the vector is set when bit i of the mask is: each byte of the mask is copied to 8 bytes, which keep one of its bits
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<byte> ExpandMask(ulong mask)
    {
        var maskBytes = Avx512BW.Shuffle(Vector512.Create(mask).AsByte(), Vector512.Create(0x0000_0000_0000_0000UL, 0x0101_0101_0101_0101UL, 0x0202_0202_0202_0202UL, 0x0303_0303_0303_0303UL, 0x0404_0404_0404_0404UL, 0x0505_0505_0505_0505UL, 0x0606_0606_0606_0606UL, 0x0707_0707_0707_0707UL).AsByte());
        return ~Vector512.Equals(maskBytes & Vector512.Create(0x8040_2010_0804_0201UL).AsByte(), Vector512<byte>.Zero);
    }

    /// <summary>Loads 64 elements as bytes, with AVX-512: the UTF-16 code units from U+0100 become 0xFF.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> LoadBlock512<T>(ref T start)
        where T : unmanaged
    {
        if (typeof(T) == typeof(byte))
            return unsafe(Vector512.LoadUnsafe(ref Unsafe.As<T, byte>(ref start)));

        // The pack orders the 128-bit lanes of the two vectors alternately: the permutation restores the order of the elements
        ref var chars = ref unsafe(Unsafe.As<T, ushort>(ref start));
        var packed = Avx512BW.PackUnsignedSaturate(unsafe(Vector512.LoadUnsafe(ref chars)).AsInt16(), unsafe(Vector512.LoadUnsafe(ref chars, 32)).AsInt16());
        return Avx512F.PermuteVar8x64(packed.AsInt64(), Vector512.Create(0L, 2, 4, 6, 1, 3, 5, 7)).AsByte();
    }

    /// <summary>Gets a value indicating whether the bytes of a block are ASCII.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsAscii(ref byte start, int vectorSize)
    {
        var nonAscii = Vector128.Create((byte)0x80);
        switch (vectorSize)
        {
            case 64 when Vector512.IsHardwareAccelerated:
                return (unsafe(Vector512.LoadUnsafe(ref start)) & Vector512.Create((byte)0x80)) == Vector512<byte>.Zero;

            case 64:
                return ((unsafe(Vector128.LoadUnsafe(ref start)) | unsafe(Vector128.LoadUnsafe(ref start, 16)) | unsafe(Vector128.LoadUnsafe(ref start, 32)) | unsafe(Vector128.LoadUnsafe(ref start, 48))) & nonAscii) == Vector128<byte>.Zero;

            case 32:
                return ((unsafe(Vector128.LoadUnsafe(ref start)) | unsafe(Vector128.LoadUnsafe(ref start, 16))) & nonAscii) == Vector128<byte>.Zero;

            default:
                return (unsafe(Vector128.LoadUnsafe(ref start)) & nonAscii) == Vector128<byte>.Zero;
        }
    }

    /// <summary>Gets, for each bit of <paramref name="value"/>, the XOR of this bit and of the bits below it.</summary>
    /// <remarks>
    /// With the mask of the quotes of a block, the bits that are set are the elements after an odd number of quotes: the elements of the quoted
    /// values, with their opening quote and without their closing quote. This is the carry-less multiplication of the value by a value with all its
    /// bits set: one instruction when the CPU has one.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong PrefixXor(ulong value)
    {
        if (Pclmulqdq.IsSupported)
            return Pclmulqdq.CarrylessMultiply(Vector128.CreateScalar(value), Vector128.CreateScalar(ulong.MaxValue), 0).ToScalar();

        if (System.Runtime.Intrinsics.Arm.Aes.IsSupported)
            return System.Runtime.Intrinsics.Arm.Aes.PolynomialMultiplyWideningLower(Vector64.CreateScalar(value), Vector64.CreateScalar(ulong.MaxValue)).ToScalar();

        value ^= value << 1;
        value ^= value << 2;
        value ^= value << 4;
        value ^= value << 8;
        value ^= value << 16;
        value ^= value << 32;
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Match(Vector512<byte> value, byte separator, byte quote, out ulong separators, out ulong quotes, out ulong specials)
    {
        // The masks are combined after the extraction: combining the comparisons first is slower with AVX-512, where they are mask registers
        separators = Vector512.Equals(value, Vector512.Create(separator)).ExtractMostSignificantBits();
        quotes = Vector512.Equals(value, Vector512.Create(quote)).ExtractMostSignificantBits();
        var lineTerminators = (Vector512.Equals(value, Vector512.Create((byte)'\r')) | Vector512.Equals(value, Vector512.Create((byte)'\n'))).ExtractMostSignificantBits();
        specials = separators | quotes | lineTerminators;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Match(Vector256<byte> value, byte separator, byte quote, out ulong separators, out ulong quotes, out ulong specials)
    {
        // The masks are combined after the extraction: combining the comparisons first is slower with AVX-512, where they are mask registers
        separators = Vector256.Equals(value, Vector256.Create(separator)).ExtractMostSignificantBits();
        quotes = Vector256.Equals(value, Vector256.Create(quote)).ExtractMostSignificantBits();
        var lineTerminators = (Vector256.Equals(value, Vector256.Create((byte)'\r')) | Vector256.Equals(value, Vector256.Create((byte)'\n'))).ExtractMostSignificantBits();
        specials = separators | quotes | lineTerminators;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Match(Vector128<byte> value, byte separator, byte quote, out ulong separators, out ulong quotes, out ulong specials)
    {
        // The masks are combined after the extraction: combining the comparisons first is slower with AVX-512, where they are mask registers
        separators = Vector128.Equals(value, Vector128.Create(separator)).ExtractMostSignificantBits();
        quotes = Vector128.Equals(value, Vector128.Create(quote)).ExtractMostSignificantBits();
        var lineTerminators = (Vector128.Equals(value, Vector128.Create((byte)'\r')) | Vector128.Equals(value, Vector128.Create((byte)'\n'))).ExtractMostSignificantBits();
        specials = separators | quotes | lineTerminators;
    }
}
