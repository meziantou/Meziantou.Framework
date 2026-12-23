using System.Numerics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Assertions;

public partial class Assert
{
    public static void NotEqual(Half expected, Half actual, Half tolerance, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        ThrowIfInvalidTolerance(tolerance);

        if (expected.Equals(actual) || MathF.Abs((float)expected - (float)actual) <= (float)tolerance)
        {
            throw new AssertionException(ErrorFormatter.Format(new NegativeEqualWithToleranceAssertionError<Half>(expected, actual, tolerance, message, actualExpression, expectedExpression)));
        }
    }

    public static void NotEqual(float expected, float actual, float tolerance, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        ThrowIfInvalidTolerance(tolerance);

        if (expected.Equals(actual) || MathF.Abs(expected - actual) <= tolerance)
        {
            throw new AssertionException(ErrorFormatter.Format(new NegativeEqualWithToleranceAssertionError<float>(expected, actual, tolerance, message, actualExpression, expectedExpression)));
        }
    }

    public static void NotEqual(double expected, double actual, double tolerance, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        ThrowIfInvalidTolerance(tolerance);

        if (expected.Equals(actual) || Math.Abs(expected - actual) <= tolerance)
        {
            throw new AssertionException(ErrorFormatter.Format(new NegativeEqualWithToleranceAssertionError<double>(expected, actual, tolerance, message, actualExpression, expectedExpression)));
        }
    }

    public static void NotEqual(decimal expected, decimal actual, decimal tolerance, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        ThrowIfInvalidTolerance(tolerance);

        if (IsWithinTolerance(expected, actual, tolerance))
        {
            throw new AssertionException(ErrorFormatter.Format(new NegativeEqualWithToleranceAssertionError<decimal>(expected, actual, tolerance, message, actualExpression, expectedExpression)));
        }
    }

    public static void NotEqual<T>(T expected, T actual, T tolerance, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
        where T : IFloatingPoint<T>
    {
        ThrowIfInvalidTolerance(tolerance);

        if (expected.Equals(actual) || T.Abs(expected - actual) <= tolerance)
        {
            throw new AssertionException(ErrorFormatter.Format(new NegativeEqualWithToleranceAssertionError<T>(expected, actual, tolerance, message, actualExpression, expectedExpression)));
        }
    }

    public static void NotEqual(double expected, double actual, int precision, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding: null, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(double expected, double actual, int precision, MidpointRounding rounding, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(float expected, float actual, int precision, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding: null, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(float expected, float actual, int precision, MidpointRounding rounding, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(decimal expected, decimal actual, int precision, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding: null, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(decimal expected, decimal actual, int precision, MidpointRounding rounding, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding, message, actualExpression, expectedExpression);
    }

#if NET11_0_OR_GREATER
    public static void NotEqual(System.Numerics.Decimal32 expected, System.Numerics.Decimal32 actual, int precision, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding: null, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(System.Numerics.Decimal32 expected, System.Numerics.Decimal32 actual, int precision, MidpointRounding rounding, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(System.Numerics.Decimal64 expected, System.Numerics.Decimal64 actual, int precision, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding: null, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(System.Numerics.Decimal64 expected, System.Numerics.Decimal64 actual, int precision, MidpointRounding rounding, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(System.Numerics.Decimal128 expected, System.Numerics.Decimal128 actual, int precision, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding: null, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(System.Numerics.Decimal128 expected, System.Numerics.Decimal128 actual, int precision, MidpointRounding rounding, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualWithPrecision(expected, actual, precision, rounding, message, actualExpression, expectedExpression);
    }
#endif

    private static void NotEqualWithPrecision<T>(T expected, T actual, int precision, MidpointRounding? rounding, string? message, string? actualExpression, string? expectedExpression)
        where T : struct, IFloatingPoint<T>
    {
        var roundedExpected = RoundToPrecision(expected, precision, rounding);
        var roundedActual = RoundToPrecision(actual, precision, rounding);
        if (!roundedExpected.Equals(roundedActual))
            return;

        throw new AssertionException(ErrorFormatter.Format(new EqualWithPrecisionAssertionError<T, T>(isNegative: true, expected, actual, roundedExpected, roundedActual, precision, rounding, message, actualExpression, expectedExpression)));
    }

    private static void NotEqualWithPrecision(float expected, float actual, int precision, MidpointRounding? rounding, string? message, string? actualExpression, string? expectedExpression)
    {
        var roundedExpected = RoundToPrecision((double)expected, precision, rounding);
        var roundedActual = RoundToPrecision((double)actual, precision, rounding);
        if (!roundedExpected.Equals(roundedActual))
            return;

        throw new AssertionException(ErrorFormatter.Format(new EqualWithPrecisionAssertionError<float, double>(isNegative: true, expected, actual, roundedExpected, roundedActual, precision, rounding, message, actualExpression, expectedExpression)));
    }

    public static void NotEqual(DateTime expected, DateTime actual, TimeSpan precision, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(precision, TimeSpan.Zero);

        var difference = (expected - actual).Duration();
        if (difference > precision)
            return;

        throw new AssertionException(ErrorFormatter.Format(new EqualWithTimePrecisionAssertionError<DateTime>(isNegative: true, expected, actual, difference, precision, message, actualExpression, expectedExpression)));
    }

    public static void NotEqual(DateTimeOffset expected, DateTimeOffset actual, TimeSpan precision, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(precision, TimeSpan.Zero);

        var difference = (expected - actual).Duration();
        if (difference > precision)
            return;

        throw new AssertionException(ErrorFormatter.Format(new EqualWithTimePrecisionAssertionError<DateTimeOffset>(isNegative: true, expected, actual, difference, precision, message, actualExpression, expectedExpression)));
    }

    public static void NotEqual<T>(T expected, T? actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        // Memory<T> and ReadOnlyMemory<T> compare by backing object, index and length, so a boxed pair holding equal
        // content has to be unwrapped and compared element by element, exactly as Assert.Equal does.
        if (TryNotEqualMemory(expected, actual, message, actualExpression, expectedExpression))
            return;

        if (ValuesEqual(expected, actual))
        {
            throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<T, T?>("Not expected", expected, actual, actualExpression, expectedExpression, message)));
        }
    }

    [OverloadResolutionPriority(-1)]
    public static void NotEqual<TExpected, TActual>(TExpected expected, TActual? actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        if (TryNotEqualMemory(expected, actual, message, actualExpression, expectedExpression))
            return;

        if (ValuesEqual(expected, actual))
        {
            throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<TExpected, TActual?>("Not expected", expected, actual, actualExpression, expectedExpression, message)));
        }
    }

    /// <summary>Verifies that two values of a <see langword="ref struct"/> type are not equal according to <see cref="IEquatable{T}.Equals(T)"/>.</summary>
    /// <remarks>
    /// This overload is used only when no other overload applies, such as for a <see langword="ref struct"/> that implements <see cref="IEquatable{T}"/>.
    /// A <see langword="ref struct"/> value cannot be boxed, so the failure message shows the type of the values instead of the values.
    /// </remarks>
    [OverloadResolutionPriority(-3)]
    public static void NotEqual<T>(scoped in T expected, scoped in T actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
        where T : IEquatable<T>, allows ref struct
    {
        if (!expected.Equals(actual))
            return;

        throw new AssertionException(ErrorFormatter.Format(new RefStructEqualAssertionError(isNegative: true, typeof(T), message, actualExpression, expectedExpression)));
    }

    /// <summary>Verifies that two values are not equal according to <paramref name="comparer"/>.</summary>
    /// <remarks>When <paramref name="comparer"/> is <see langword="null"/>, the values are compared the way <c>Assert.NotEqual(expected, actual)</c> compares them.</remarks>
    public static void NotEqual<T>(T expected, T actual, IEqualityComparer<T>? comparer, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        if (comparer is null)
        {
            NotEqual<T>(expected, actual, message, actualExpression, expectedExpression);
            return;
        }

        if (!comparer.Equals(expected, actual))
            return;

        throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<T, T>("Not expected", expected, actual, actualExpression, expectedExpression, message)));
    }

    // NotEqual<T>(T, T?) has the default priority, and the two would be ambiguous for two strings.
    [OverloadResolutionPriority(1)]
    public static void NotEqual(string? expected, string? actual, bool ignoreCase = false, bool ignoreLineEndingDifferences = false, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        if (!StringsEqual(expected, actual, GetStringComparison(ignoreCase), ignoreLineEndingDifferences))
            return;

        throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<string?, string?>("Not expected", expected, actual, actualExpression, expectedExpression, message)));
    }

    public static void NotEqual(ReadOnlySpan<char> expected, ReadOnlySpan<char> actual, bool ignoreCase = false, bool ignoreLineEndingDifferences = false, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        if (!CharSpansEqual(expected, actual, GetStringComparison(ignoreCase), ignoreLineEndingDifferences))
            return;

        throw new AssertionException(ErrorFormatter.Format(new NegativeReadOnlySpanValueAssertionError<char, char>(nameof(NotEqual), "Not expected", expected, actual, actualExpression, expectedExpression, message)));
    }

    // Below the ReadOnlySpan<char> overload, which would otherwise be ambiguous with this one for two char spans.
    [OverloadResolutionPriority(-1)]
    public static void NotEqual<T>(ReadOnlySpan<T> expected, ReadOnlySpan<T> actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        // Assert.Equal compares the items as values, so a boxed 1 equals a boxed 1L. Comparing the raw bytes gives the
        // same answer only for the primitive types BitwiseEquatable admits.
        var areEqual = BitwiseEquatable<T>.IsSupported
            ? expected.Length == actual.Length && BitwiseSequenceEqual(expected, actual)
            : SpansEqual(expected, actual);
        if (!areEqual)
            return;

        throw new AssertionException(ErrorFormatter.Format(new NegativeReadOnlySpanValueAssertionError<T, T>(nameof(NotEqual), "Not expected", expected, actual, actualExpression, expectedExpression, message)));
    }

    [OverloadResolutionPriority(-2)]
    public static void NotEqual<TExpected, TActual>(ReadOnlySpan<TExpected> expected, ReadOnlySpan<TActual> actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        if (!SpansEqual(expected, actual))
            return;

        throw new AssertionException(ErrorFormatter.Format(new NegativeReadOnlySpanValueAssertionError<TExpected, TActual>(nameof(NotEqual), "Not expected", expected, actual, actualExpression, expectedExpression, message)));
    }

    public static void NotEqual<TExpected, TActual>(ReadOnlyMemory<TExpected> expected, ReadOnlyMemory<TActual> actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        if (!SpansEqual(expected.Span, actual.Span))
            return;

        throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<ReadOnlyMemory<TExpected>, ReadOnlyMemory<TActual>>("Not expected", expected, actual, actualExpression, expectedExpression, message)));
    }

    public static void NotEqual<T>(IEnumerable<T>? expected, IEnumerable<T>? actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualCollections(expected, actual, comparer: null, message, actualExpression, expectedExpression);
    }

    public static void NotEqual<T>(IEnumerable<T>? expected, IEnumerable<T>? actual, IEqualityComparer<T>? comparer, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqualCollections(expected, actual, comparer, message, actualExpression, expectedExpression);
    }

    private static void NotEqualCollections<T>(IEnumerable<T>? expected, IEnumerable<T>? actual, IEqualityComparer<T>? comparer, string? message, string? actualExpression, string? expectedExpression)
    {
        expected = NullIfDefaultImmutableArray(expected);
        actual = NullIfDefaultImmutableArray(actual);
        if (expected is null || actual is null)
        {
            ThrowIfBothCollectionsAreNull(expected, actual, message, actualExpression, expectedExpression);
            return;
        }

        if (comparer is null && CompareContentBeyondItems(expected, actual) is { } areEqual)
        {
            ThrowIfContentIsEqual(areEqual, expected, actual, message, actualExpression, expectedExpression);
            return;
        }

        using var actualSnapshot = CollectionSnapshot.Create<T>(actual);
        using var expectedSnapshot = CollectionSnapshot.Create<T>(expected);
        if (IndexOfFirstDifference(expectedSnapshot, actualSnapshot, comparer) >= 0)
            return;

        // The sequences may not be enumerable twice, so the message is built from what the comparison already read.
        throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<IReadOnlyList<T>, IReadOnlyList<T>>("Not expected", expectedSnapshot.GetReportedItems(), actualSnapshot.GetReportedItems(), actualExpression, expectedExpression, message)));
    }

    [OverloadResolutionPriority(-1)]
    public static void NotEqual<TExpected, TActual>(IEnumerable<TExpected>? expected, IEnumerable<TActual>? actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        expected = NullIfDefaultImmutableArray(expected);
        actual = NullIfDefaultImmutableArray(actual);
        if (expected is null || actual is null)
        {
            ThrowIfBothCollectionsAreNull(expected, actual, message, actualExpression, expectedExpression);
            return;
        }

        if (CompareContentBeyondItems(expected, actual) is { } areEqual)
        {
            ThrowIfContentIsEqual(areEqual, expected, actual, message, actualExpression, expectedExpression);
            return;
        }

        using var actualSnapshot = CollectionSnapshot.Create<TActual>(actual);
        using var expectedSnapshot = CollectionSnapshot.Create<TExpected>(expected);
        if (IndexOfFirstValueDifference(expectedSnapshot, actualSnapshot, comparer: null) >= 0)
            return;

        throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<IReadOnlyList<TExpected>, IReadOnlyList<TActual>>("Not expected", expectedSnapshot.GetReportedItems(), actualSnapshot.GetReportedItems(), actualExpression, expectedExpression, message)));
    }

    public static async Task NotEqual<T>(IAsyncEnumerable<T>? expected, IAsyncEnumerable<T>? actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        await NotEqual(expected, actual, comparer: (IEqualityComparer<T>?)null, message, actualExpression, expectedExpression).ConfigureAwait(false);
    }

    public static async Task NotEqual<T>(IAsyncEnumerable<T>? expected, IAsyncEnumerable<T>? actual, IEqualityComparer<T>? comparer, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        if (expected is null || actual is null)
        {
            ThrowIfBothCollectionsAreNull(expected, actual, message, actualExpression, expectedExpression);
            return;
        }

        await using var actualSnapshot = CollectionSnapshot.Create<T>(actual);
        await using var expectedSnapshot = CollectionSnapshot.Create<T>(expected);
        if (await IndexOfFirstDifferenceAsync(expectedSnapshot, actualSnapshot, comparer).ConfigureAwait(false) >= 0)
            return;

        throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<IReadOnlyList<T>, IReadOnlyList<T>>("Not expected", expectedSnapshot.GetReportedItems(), actualSnapshot.GetReportedItems(), actualExpression, expectedExpression, message)));
    }

    [OverloadResolutionPriority(-1)]
    public static async Task NotEqual<TExpected, TActual>(IAsyncEnumerable<TExpected>? expected, IAsyncEnumerable<TActual>? actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        if (expected is null || actual is null)
        {
            ThrowIfBothCollectionsAreNull(expected, actual, message, actualExpression, expectedExpression);
            return;
        }

        await using var actualSnapshot = CollectionSnapshot.Create<TActual>(actual);
        await using var expectedSnapshot = CollectionSnapshot.Create<TExpected>(expected);
        if (await IndexOfFirstValueDifferenceAsync(expectedSnapshot, actualSnapshot, comparer: null).ConfigureAwait(false) >= 0)
            return;

        throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<IReadOnlyList<TExpected>, IReadOnlyList<TActual>>("Not expected", expectedSnapshot.GetReportedItems(), actualSnapshot.GetReportedItems(), actualExpression, expectedExpression, message)));
    }

    /// <summary>Asserts that a sequence and an asynchronous sequence do not hold equal items in the same order.</summary>
    /// <param name="expected">The unexpected value.</param>
    /// <param name="actual">The value to inspect.</param>
    /// <param name="actualExpression">The expression that produced the actual value.</param>
    /// <param name="expectedExpression">The expression that produced the expected value.</param>
    [OverloadResolutionPriority(-1)]
    public static async Task NotEqual<T>(IEnumerable<T>? expected, IAsyncEnumerable<T>? actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        await NotEqual(NullIfDefaultImmutableArray(expected)?.ToAsyncEnumerable(), actual, comparer: (IEqualityComparer<T>?)null, message, actualExpression, expectedExpression).ConfigureAwait(false);
    }

    /// <summary>Asserts that a sequence and an asynchronous sequence do not hold equal items in the same order.</summary>
    /// <param name="expected">The unexpected value.</param>
    /// <param name="actual">The value to inspect.</param>
    /// <param name="actualExpression">The expression that produced the actual value.</param>
    /// <param name="expectedExpression">The expression that produced the expected value.</param>
    [OverloadResolutionPriority(-1)]
    public static async Task NotEqual<T>(IAsyncEnumerable<T>? expected, IEnumerable<T>? actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        await NotEqual(expected, NullIfDefaultImmutableArray(actual)?.ToAsyncEnumerable(), comparer: (IEqualityComparer<T>?)null, message, actualExpression, expectedExpression).ConfigureAwait(false);
    }

    public static void NotEqual(System.Collections.IEnumerable? expected, System.Collections.IEnumerable? actual, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        NotEqual(expected, actual, comparer: (System.Collections.IEqualityComparer?)null, message, actualExpression, expectedExpression);
    }

    public static void NotEqual(System.Collections.IEnumerable? expected, System.Collections.IEnumerable? actual, System.Collections.IEqualityComparer? comparer, string? message = null, [CallerArgumentExpression(nameof(actual))] string? actualExpression = null, [CallerArgumentExpression(nameof(expected))] string? expectedExpression = null)
    {
        expected = NullIfDefaultImmutableArray(expected);
        actual = NullIfDefaultImmutableArray(actual);
        if (expected is null || actual is null)
        {
            ThrowIfBothCollectionsAreNull(expected, actual, message, actualExpression, expectedExpression);
            return;
        }

        // Multidimensional arrays with different shapes are different even when they hold the same items.
        if (!HaveSameArrayShape(expected, actual))
            return;

        if (comparer is null && CompareContentBeyondItems(expected, actual) is { } areEqual)
        {
            ThrowIfContentIsEqual(areEqual, expected, actual, message, actualExpression, expectedExpression);
            return;
        }

        using var actualSnapshot = CollectionSnapshot.Create(actual);
        using var expectedSnapshot = CollectionSnapshot.Create(expected);
        if (IndexOfFirstValueDifference(expectedSnapshot, actualSnapshot, comparer) >= 0)
            return;

        throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<IReadOnlyList<object?>, IReadOnlyList<object?>>("Not expected", expectedSnapshot.GetReportedItems(), actualSnapshot.GetReportedItems(), actualExpression, expectedExpression, message)));
    }

    private static void ThrowIfContentIsEqual(bool areEqual, object expected, object actual, string? message, string? actualExpression, string? expectedExpression)
    {
        if (areEqual)
            throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<object, object>("Not expected", expected, actual, actualExpression, expectedExpression, message)));
    }

    /// <summary>Called when at least one collection is null: a null collection only equals another null collection.</summary>
    private static void ThrowIfBothCollectionsAreNull(object? expected, object? actual, string? message, string? actualExpression, string? expectedExpression)
    {
        if (expected is null && actual is null)
            throw new AssertionException(ErrorFormatter.Format(new NotEqualAssertionError<object?, object?>("Not expected", expected, actual, actualExpression, expectedExpression, message)));
    }

    private static bool SpansEqual<TExpected, TActual>(ReadOnlySpan<TExpected> expected, ReadOnlySpan<TActual> actual)
    {
        if (expected.Length != actual.Length)
            return false;

        for (var i = 0; i < expected.Length; i++)
        {
            if (!ValuesEqual(expected[i], actual[i]))
                return false;
        }

        return true;
    }
}
