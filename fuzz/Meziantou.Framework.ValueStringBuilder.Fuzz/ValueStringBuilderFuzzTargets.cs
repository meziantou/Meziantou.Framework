using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.ValueStringBuilderFuzz;

/// <summary>
/// <c>valuestringbuilder-operations</c>: runs a sequence of operations on two <see cref="ValueStringBuilder"/> and on two
/// <see cref="StringBuilder"/>, which must have the same content after each of them.
/// </summary>
/// <remarks>
/// <para>
/// The input starts with two bytes for each builder: how it is created, and the size of its first buffer. Each operation is
/// one byte, whose highest bit selects the builder, followed by its arguments.
/// </para>
/// <para>
/// Two builders are alive at the same time, so that an array returned to the pool twice, or used after it was returned,
/// ends up shared by both and changes the content of one of them. The free space of the buffers is overwritten after each
/// operation, so that stale data exposed as content is a difference.
/// </para>
/// </remarks>
public static class ValueStringBuilderFuzzTargets
{
    private const int MaxOperations = 128;
    private const int MaxLength = 2048;
    private const byte SecondBuilder = 0x80;
    private const byte NullText = 255;
    private const int MaxFormatFailures = 5;
    private const char Garbage = '\uFFFE';

    private static readonly CustomFormatterProvider CustomFormatter = new();
    private static readonly IFormatProvider?[] Providers = [null, CultureInfo.InvariantCulture, CustomFormatter];
    private static readonly string?[] IntegerFormats = [null, "", "D5", "X", "N2", "D40"];
    private static readonly string?[] DoubleFormats = [null, "F2", "E10", "R", "F60"];

    [FuzzTarget("valuestringbuilder-operations")]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void Operations(ReadOnlySpan<byte> data)
    {
        var first = Create(FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data));
        var second = Create(FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data));
        var firstExpected = new StringBuilder();
        var secondExpected = new StringBuilder();

        try
        {
            for (var i = 0; i < MaxOperations && !data.IsEmpty; i++)
            {
                var operation = FuzzReader.ReadByte(ref data);
                if ((operation & SecondBuilder) == 0)
                {
                    Run(ref first, firstExpected, operation, ref data);
                }
                else
                {
                    Run(ref second, secondExpected, (byte)(operation & ~SecondBuilder), ref data);
                }

                // Check both: an operation on a builder must not change the other one
                CheckContent(ref first, firstExpected, i);
                CheckContent(ref second, secondExpected, i);
            }

            FuzzAssert.Equal(firstExpected.ToString(), first.ToString(), "ToString returns a different content");
            FuzzAssert.Equal(secondExpected.ToString(), second.ToString(), "ToString returns a different content");
        }
        finally
        {
            first.Dispose();
            second.Dispose();
        }
    }

    private static ValueStringBuilder Create(byte kind, byte size) => (kind % 3) switch
    {
        0 => new ValueStringBuilder(new char[size]),
        1 => new ValueStringBuilder(initialCapacity: size),
        _ => default,
    };

    private static void Run(ref ValueStringBuilder sb, StringBuilder expected, byte operation, ref ReadOnlySpan<byte> data)
    {
        if (expected.Length > MaxLength)
        {
            sb.Clear();
            expected.Clear();
        }

        switch ((Operation)(operation % (int)Operation.Count))
        {
            case Operation.AppendChar:
                var c = ReadChar(ref data);
                sb.Append(c);
                expected.Append(c);
                break;

            case Operation.AppendRepeatedChar:
                var repeated = ReadChar(ref data);
                var repeatCount = FuzzReader.ReadByte(ref data);
                sb.Append(repeated, repeatCount);
                expected.Append(repeated, repeatCount);
                break;

            case Operation.AppendString:
                var text = ReadText(ref data);
                sb.Append(text);
                expected.Append(text);
                break;

            case Operation.AppendSpanOfChars:
                var characters = ReadText(ref data);
                sb.Append(characters.AsSpan());
                expected.Append(characters);
                break;

            case Operation.AppendRune:
                var rune = ReadRune(ref data);
                sb.Append(rune);
                Span<char> runeCharacters = stackalloc char[2];
                expected.Append(runeCharacters[..rune.EncodeToUtf16(runeCharacters)]);
                break;

            case Operation.AppendSpan:
                var written = ReadText(ref data) ?? "";
                var destination = sb.AppendSpan(written.Length);
                FuzzAssert.Equal(written.Length, destination.Length, "AppendSpan returns a span of a different length");
                written.CopyTo(destination);
                expected.Append(written);
                break;

            case Operation.AppendSpanFormattable:
                AppendSpanFormattable(ref sb, expected, ref data);
                break;

            case Operation.AppendInterpolatedString:
                AppendInterpolatedString(ref sb, expected, ref data);
                break;

            case Operation.AppendThrowingInterpolatedString:
                AppendThrowingInterpolatedString(ref sb, ReadText(ref data));
                break;

            case Operation.InsertRepeatedChar:
                var charIndex = ReadIndex(ref data, expected.Length);
                var inserted = ReadChar(ref data);
                var insertCount = FuzzReader.ReadByte(ref data);
                sb.Insert(charIndex, inserted, insertCount);
                expected.Insert(charIndex, new string(inserted, insertCount));
                break;

            case Operation.InsertString:
                var stringIndex = ReadIndex(ref data, expected.Length);
                var insertedText = ReadText(ref data);
                sb.Insert(stringIndex, insertedText);
                expected.Insert(stringIndex, insertedText);
                break;

            case Operation.SetLength:
                // The length can grow up to the capacity
                var length = ReadIndex(ref data, Math.Min(sb.Capacity, MaxLength));
                sb.Length = length;
                expected.Length = length;
                break;

            case Operation.SetChar:
                if (expected.Length > 0)
                {
                    var position = ReadIndex(ref data, expected.Length - 1);
                    var replacement = ReadChar(ref data);
                    FuzzAssert.Equal(expected[position], sb[position], "The indexer returns a different character");
                    sb[position] = replacement;
                    expected[position] = replacement;
                }

                break;

            case Operation.Clear:
                var capacityBeforeClear = sb.Capacity;
                sb.Clear();
                expected.Clear();
                FuzzAssert.Equal(capacityBeforeClear, sb.Capacity, "Clear changes the capacity");
                break;

            case Operation.EnsureCapacity:
                var capacity = ReadIndex(ref data, 2 * MaxLength);
                sb.EnsureCapacity(capacity);
                FuzzAssert.True(sb.Capacity >= capacity, $"The capacity is {sb.Capacity} after EnsureCapacity({capacity})");
                break;

            case Operation.NullTerminate:
                sb.NullTerminate();
                FuzzAssert.True(sb.Capacity > sb.Length, "NullTerminate does not keep room for the null character");
                FuzzAssert.Equal('\0', sb.RawChars[sb.Length], "The content is not followed by a null character");
                break;

            case Operation.ToStringAndReuse:
                FuzzAssert.Equal(expected.ToString(), sb.ToString(), "ToString returns a different content");
                expected.Clear();
                FuzzAssert.Equal(0, sb.Capacity, "ToString does not reset the builder");
                break;

            case Operation.DisposeAndReuse:
                sb.Dispose();
                sb.Dispose();
                expected.Clear();
                FuzzAssert.Equal(0, sb.Capacity, "Dispose does not reset the builder");
                break;

            case Operation.InvalidArgument:
                FuzzAssert.True(ThrowsArgumentOutOfRange(ref sb, FuzzReader.ReadByte(ref data), 1 + FuzzReader.ReadByte(ref data)), "An argument out of range is accepted");
                break;
        }
    }

    private static void CheckContent(ref ValueStringBuilder sb, StringBuilder expected, int operationIndex)
    {
        var content = expected.ToString();
        FuzzAssert.Equal(content.Length, sb.Length, "The lengths are different");
        FuzzAssert.True(sb.Capacity >= sb.Length, "The capacity is lower than the length");
        FuzzAssert.True(sb.AsSpan().SequenceEqual(content), $"The contents are different after operation {operationIndex}. Expected: {FuzzAssert.Format(content)}. Actual: {FuzzAssert.Format(sb.AsSpan().ToString())}");

        var middle = content.Length / 2;
        FuzzAssert.True(sb.AsSpan(middle).SequenceEqual(content.AsSpan(middle)), "AsSpan(start) returns a different content");
        FuzzAssert.True(sb.AsSpan(middle / 2, middle).SequenceEqual(content.AsSpan(middle / 2, middle)), "AsSpan(start, length) returns a different content");

        sb.RawChars[sb.Length..].Fill(Garbage);
    }

    private static void AppendSpanFormattable(ref ValueStringBuilder sb, StringBuilder expected, ref ReadOnlySpan<byte> data)
    {
        var kind = FuzzReader.ReadByte(ref data);
        var provider = FuzzReader.Pick(Providers, FuzzReader.ReadByte(ref data));
        switch (kind % 3)
        {
            case 0:
                var integer = ReadInt32(ref data);
                var integerFormat = FuzzReader.Pick(IntegerFormats, FuzzReader.ReadByte(ref data));
                sb.AppendSpanFormattable(integer, integerFormat, provider);
                expected.Append(integer.ToString(integerFormat, provider));
                break;

            case 1:
                var number = ReadDouble(ref data);
                var doubleFormat = FuzzReader.Pick(DoubleFormats, FuzzReader.ReadByte(ref data));
                sb.AppendSpanFormattable(number, doubleFormat, provider);
                expected.Append(number.ToString(doubleFormat, provider));
                break;

            default:
                var text = ReadText(ref data) ?? "";
                sb.AppendSpanFormattable(new RetryFormattable(text, FuzzReader.ReadByte(ref data) % (MaxFormatFailures + 1)), format: null, provider);
                expected.Append(text);
                break;
        }
    }

    /// <summary>
    /// Calls the handler as the compiler does for an interpolated string, with parts and alignments that come from the input
    /// (they are constants in C#). The handler of <see cref="StringBuilder"/> receives the same calls.
    /// </summary>
    private static void AppendInterpolatedString(ref ValueStringBuilder sb, StringBuilder expected, ref ReadOnlySpan<byte> data)
    {
        var options = FuzzReader.ReadByte(ref data);
        var provider = FuzzReader.Pick(Providers, FuzzReader.ReadByte(ref data));
        var partCount = options % 8;
        var useProvider = (options & 0x10) != 0;

        // The handler only uses these values to choose the size of its first buffer
        var literalLength = FuzzReader.ReadByte(ref data);

        var handler = useProvider
            ? new ValueStringBuilder.AppendInterpolatedStringHandler(literalLength, partCount, sb, provider)
            : new ValueStringBuilder.AppendInterpolatedStringHandler(literalLength, partCount, sb);
        var expectedHandler = useProvider
            ? new StringBuilder.AppendInterpolatedStringHandler(literalLength, partCount, expected, provider)
            : new StringBuilder.AppendInterpolatedStringHandler(literalLength, partCount, expected);

        // Each failure doubles the buffer of the handler: limit them for the whole string, not for each part
        var remainingFailures = MaxFormatFailures;

        for (var i = 0; i < partCount; i++)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var alignment = (sbyte)FuzzReader.ReadByte(ref data);
            switch (kind % 9)
            {
                case 0:
                    var literal = ReadText(ref data) ?? "";
                    handler.AppendLiteral(literal);
                    expectedHandler.AppendLiteral(literal);
                    break;

                case 1:
                    var integer = ReadInt32(ref data);
                    var integerFormat = FuzzReader.Pick(IntegerFormats, FuzzReader.ReadByte(ref data));
                    handler.AppendFormatted(integer, alignment, integerFormat);
                    expectedHandler.AppendFormatted(integer, alignment, integerFormat);
                    break;

                case 2:
                    var number = ReadDouble(ref data);
                    var doubleFormat = FuzzReader.Pick(DoubleFormats, FuzzReader.ReadByte(ref data));
                    handler.AppendFormatted(number, alignment, doubleFormat);
                    expectedHandler.AppendFormatted(number, alignment, doubleFormat);
                    break;

                case 3:
                    var text = ReadText(ref data);
                    handler.AppendFormatted(text, alignment);
                    expectedHandler.AppendFormatted(text, alignment);
                    break;

                case 4:
                    var characters = ReadText(ref data);
                    handler.AppendFormatted(characters.AsSpan(), alignment);
                    expectedHandler.AppendFormatted(characters.AsSpan(), alignment);
                    break;

                case 5:
                    object? boxed = (alignment & 1) == 0 ? ReadInt32(ref data) : ReadText(ref data);
                    handler.AppendFormatted(boxed, alignment);
                    expectedHandler.AppendFormatted(boxed, alignment);
                    break;

                case 6:
                    var retryText = ReadText(ref data) ?? "";
                    var failures = FuzzReader.ReadByte(ref data) % (remainingFailures + 1);
                    remainingFailures -= failures;
                    handler.AppendFormatted(new RetryFormattable(retryText, failures), alignment);
                    expectedHandler.AppendFormatted(new RetryFormattable(retryText, failures: 0), alignment);
                    break;

                case 7:
                    var formattable = new FormattableOnly(ReadText(ref data) ?? "");
                    handler.AppendFormatted(formattable, alignment);
                    expectedHandler.AppendFormatted(formattable, alignment);
                    break;

                default:
                    var unaligned = ReadText(ref data);
                    handler.AppendFormatted(unaligned);
                    expectedHandler.AppendFormatted(unaligned);
                    break;
            }
        }

        // The handler of StringBuilder already appended the parts
        if (useProvider)
        {
            sb.Append(provider, in handler);
        }
        else
        {
            sb.Append(in handler);
        }
    }

    /// <summary>A value that throws leaves the builder unchanged, which the caller checks.</summary>
    private static void AppendThrowingInterpolatedString(ref ValueStringBuilder sb, string? text)
    {
        var handler = new ValueStringBuilder.AppendInterpolatedStringHandler(literalLength: 0, formattedCount: 2, sb);
        try
        {
            handler.AppendFormatted(text);
            handler.AppendFormatted(new ThrowingFormattable());
            sb.Append(CultureInfo.InvariantCulture, in handler);
        }
        catch (FormatException)
        {
            return;
        }

        FuzzAssert.Fail("The exception of the formatted value is not thrown");
    }

    /// <summary>Calls a method with an argument that is out of range by <paramref name="offset"/>. The caller checks that the content does not change.</summary>
    private static bool ThrowsArgumentOutOfRange(ref ValueStringBuilder sb, byte kind, int offset)
    {
        try
        {
            switch (kind % 13)
            {
                case 0:
                    sb.Append('x', -offset);
                    break;
                case 1:
                    _ = sb.AppendSpan(-offset);
                    break;
                case 2:
                    sb.Insert(-offset, "x");
                    break;
                case 3:
                    sb.Insert(sb.Length + offset, "x");
                    break;
                case 4:
                    sb.Insert(-offset, 'x', 1);
                    break;
                case 5:
                    sb.Insert(sb.Length + offset, 'x', 1);
                    break;
                case 6:
                    sb.Insert(0, 'x', -offset);
                    break;
                case 7:
                    sb.Length = -offset;
                    break;
                case 8:
                    sb.Length = sb.Capacity + offset;
                    break;
                case 9:
                    sb.EnsureCapacity(-offset);
                    break;
                case 10:
                    sb[-offset] = 'x';
                    break;
                case 11:
                    sb[sb.Length + offset - 1] = 'x';
                    break;
                default:
                    _ = sb.AsSpan(sb.Length + offset);
                    break;
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return true;
        }

        return false;
    }

    private static char ReadChar(ref ReadOnlySpan<byte> data) => (char)(FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8));

    private static int ReadInt32(ref ReadOnlySpan<byte> data) => ReadChar(ref data) | (ReadChar(ref data) << 16);

    private static double ReadDouble(ref ReadOnlySpan<byte> data) => BitConverter.Int64BitsToDouble((uint)ReadInt32(ref data) | ((long)ReadInt32(ref data) << 32));

    private static Rune ReadRune(ref ReadOnlySpan<byte> data)
    {
        // Every number below 0x10F800 is a scalar value once the surrogates are skipped
        var value = (int)((uint)ReadInt32(ref data) % 0x10F800);
        return new Rune(value < 0xD800 ? value : value + 0x800);
    }

    /// <summary>Reads an index between 0 and <paramref name="max"/>, both included.</summary>
    private static int ReadIndex(ref ReadOnlySpan<byte> data, int max) => ReadChar(ref data) % (max + 1);

    /// <summary>Reads the length of a text and its first character: the characters are all different, so that a misplaced one is a difference.</summary>
    private static string? ReadText(ref ReadOnlySpan<byte> data)
    {
        var length = FuzzReader.ReadByte(ref data);
        if (length == NullText)
            return null;

        return string.Create(length, FuzzReader.ReadByte(ref data), static (span, start) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = (char)(start + i);
            }
        });
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        const byte Second = SecondBuilder;

        // How the first builder is created, and the size of its first buffer. The second one starts with a rented buffer.
        foreach (var (name, kind, size) in new (string, byte, byte)[] { ("buffer-4", 0, 4), ("buffer-64", 0, 64), ("empty", 0, 0), ("rented-16", 1, 16), ("default", 2, 0) })
        {
            byte[] start = [kind, size, 1, 16];

            yield return ("append-char-" + name, [.. start, .. Repeat([(byte)Operation.AppendChar, (byte)'a', 0], 20)]);
            yield return ("append-repeated-char-" + name, [.. start, (byte)Operation.AppendRepeatedChar, (byte)'a', 0, 0, (byte)Operation.AppendRepeatedChar, (byte)'b', 0, 3, (byte)Operation.AppendRepeatedChar, (byte)'c', 0x20, 200]);
            yield return ("append-text-" + name, [.. start, (byte)Operation.AppendString, 1, (byte)'a', (byte)Operation.AppendString, NullText, (byte)Operation.AppendString, 30, (byte)'b', (byte)Operation.AppendSpanOfChars, 0, 0, (byte)Operation.AppendSpanOfChars, 100, (byte)'c', (byte)Operation.AppendSpan, 0, 0, (byte)Operation.AppendSpan, 200, (byte)'d']);
            yield return ("append-rune-" + name, [.. start, .. Repeat([(byte)Operation.AppendRune, 0, 0xF6, 1, 0, (byte)Operation.AppendRune, (byte)'e', 0, 0, 0], 10)]);
            yield return ("insert-" + name, [.. start, (byte)Operation.AppendString, 11, (byte)'a', (byte)Operation.InsertString, 5, 0, 1, (byte)',', (byte)Operation.InsertString, 0, 0, 40, (byte)'>', (byte)Operation.InsertRepeatedChar, 3, 0, (byte)'x', 0, 90, (byte)Operation.InsertString, 1, 0, NullText]);
            yield return ("length-" + name, [.. start, (byte)Operation.AppendString, 40, (byte)'a', (byte)Operation.SetLength, 3, 0, (byte)Operation.SetLength, 30, 0, (byte)Operation.SetChar, 5, 0, (byte)'z', 0, (byte)Operation.Clear, (byte)Operation.SetLength, 2, 0]);
            yield return ("capacity-" + name, [.. start, (byte)Operation.AppendString, 2, (byte)'a', (byte)Operation.NullTerminate, (byte)Operation.EnsureCapacity, 0, 4, (byte)Operation.EnsureCapacity, 1, 0, (byte)Operation.NullTerminate]);
            yield return ("reuse-" + name, [.. start, (byte)Operation.AppendString, 100, (byte)'a', (byte)Operation.DisposeAndReuse, Second | (byte)Operation.AppendString, 100, (byte)'b', (byte)Operation.AppendString, 100, (byte)'c', (byte)Operation.ToStringAndReuse, Second | (byte)Operation.AppendString, 100, (byte)'d', (byte)Operation.AppendString, 100, (byte)'e']);

            for (byte formattable = 0; formattable < 3; formattable++)
            {
                for (byte provider = 0; provider < 3; provider++)
                {
                    yield return ($"append-formattable-{formattable}-{provider}-{name}", [.. start, .. Repeat([(byte)Operation.AppendSpanFormattable, formattable, provider, 42, 5, 1, 7, 2, 6, 3, 0x40, 2], 4)]);
                }
            }

            // Each kind of part, aligned to the left, not aligned, and aligned to the right
            for (byte part = 0; part < 9; part++)
            {
                foreach (byte alignment in new byte[] { 0xE0, 0, 0x7F })
                {
                    yield return ($"interpolated-{part}-{alignment}-{name}", [.. start, .. Repeat([(byte)Operation.AppendInterpolatedString, 0x11, part, 4, part, alignment, 20, 4, 3, 2, 1, 8, 9, 0x40, 5], 4)]);
                }
            }

            yield return ("interpolated-throws-" + name, [.. start, (byte)Operation.AppendString, 3, (byte)'a', (byte)Operation.AppendThrowingInterpolatedString, 100, (byte)'b', Second | (byte)Operation.AppendString, 100, (byte)'c', (byte)Operation.AppendString, 100, (byte)'d']);

            for (byte argument = 0; argument < 13; argument++)
            {
                yield return ($"invalid-argument-{argument}-{name}", [.. start, (byte)Operation.InvalidArgument, argument, 0, (byte)Operation.AppendString, 9, (byte)'a', (byte)Operation.InvalidArgument, argument, 0, (byte)Operation.InvalidArgument, argument, 200]);
            }
        }

        // Pseudo-random sequences of operations
        var state = 12345u;
        for (var i = 0; i < 500; i++)
        {
            var data = new byte[4 * MaxOperations];
            for (var j = 0; j < data.Length; j++)
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                data[j] = (byte)(state >> 8);
            }

            yield return ($"random-{i}", data);
        }
    }

    private static byte[] Repeat(byte[] operation, int count) => [.. Enumerable.Repeat(operation, count).SelectMany(static bytes => bytes)];

    private enum Operation
    {
        AppendChar,
        AppendRepeatedChar,
        AppendString,
        AppendSpanOfChars,
        AppendRune,
        AppendSpan,
        AppendSpanFormattable,
        AppendInterpolatedString,
        AppendThrowingInterpolatedString,
        InsertRepeatedChar,
        InsertString,
        SetLength,
        SetChar,
        Clear,
        EnsureCapacity,
        NullTerminate,
        ToStringAndReuse,
        DisposeAndReuse,
        InvalidArgument,
        Count,
    }

    /// <summary>Fails to format a number of times, whatever the size of the destination, after writing into all of it.</summary>
    private sealed class RetryFormattable(string text, int failures) : ISpanFormattable
    {
        private int _remainingFailures = failures;

        public string ToString(string? format, IFormatProvider? formatProvider) => text;

        public override string ToString() => text;

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        {
            charsWritten = 0;
            if (_remainingFailures > 0 || destination.Length < text.Length)
            {
                _remainingFailures--;
                destination.Fill(Garbage);
                return false;
            }

            text.CopyTo(destination);
            charsWritten = text.Length;
            return true;
        }
    }

    private sealed class FormattableOnly(string text) : IFormattable
    {
        public string ToString(string? format, IFormatProvider? formatProvider) => text;

        public override string ToString() => text;
    }

    private sealed class ThrowingFormattable : IFormattable
    {
        public string ToString(string? format, IFormatProvider? formatProvider) => throw new FormatException();
    }

    private sealed class CustomFormatterProvider : IFormatProvider, ICustomFormatter
    {
        public object? GetFormat(Type? formatType) => formatType == typeof(ICustomFormatter) ? this : null;

        public string Format(string? format, object? arg, IFormatProvider? formatProvider) => $"<{format}:{arg}>";
    }
}
