using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.SimpleQueryLanguage.Ranges;

/// <summary>Represents a range expression that can evaluate whether a value falls within the range.</summary>
/// <typeparam name="T">The type of values in the range.</typeparam>
public abstract class RangeSyntax<T>
{
    // Null when T has no NaN. Testing the type of each value instead would box the nullable numbers.
    private static readonly Func<T, bool>? IsNaN = CreateIsNaN();

    private protected RangeSyntax()
    {
    }

    /// <summary>Determines whether a value is within the range using the default comparer.</summary>
    /// <remarks>
    /// As with the operators of C#, a <see langword="null"/> value and <c>NaN</c> are neither less nor greater than another value:
    /// they are not in a range, such as <c>*..5</c> or <c>&lt;5</c>.
    /// </remarks>
    /// <param name="value">The value to check.</param>
    /// <returns><see langword="true"/> if the value is within the range; otherwise, <see langword="false"/>.</returns>
    public bool IsInRange(T value)
    {
        return IsInRange(value, comparer: null);
    }

    /// <summary>Determines whether a value is within the range using a custom comparer.</summary>
    /// <param name="value">The value to check.</param>
    /// <param name="comparer">
    /// The comparer to use for comparison, or null to use the default comparer. A comparer receives all the values,
    /// including <see langword="null"/> and <c>NaN</c>, and decides how to order them.
    /// </param>
    /// <returns><see langword="true"/> if the value is within the range; otherwise, <see langword="false"/>.</returns>
    public abstract bool IsInRange(T value, IComparer<T>? comparer);

    /// <summary>Compares with the comparer, or with the default comparer, called directly so the JIT can devirtualize and inline it.</summary>
    private protected static int Compare(T x, T y, IComparer<T>? comparer)
    {
        return comparer is null ? Comparer<T>.Default.Compare(x, y) : comparer.Compare(x, y);
    }

    /// <summary>
    /// Gets whether <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c> and <c>&gt;=</c> can hold between the values. The default comparer orders
    /// <see langword="null"/> and <c>NaN</c> before the other values, but the operators of C# and of SQL do not order them.
    /// </summary>
    private protected static bool CanBeOrdered(T x, T y, IComparer<T>? comparer)
    {
        return comparer is not null || (!IsNullOrNaN(x) && !IsNullOrNaN(y));
    }

    private static bool IsNullOrNaN(T value)
    {
        return value is null || (IsNaN is not null && IsNaN(value));
    }

    private static Func<T, bool>? CreateIsNaN()
    {
        return TryCreate<double>()
            ?? TryCreate<float>()
            ?? TryCreate<Half>()
            ?? TryCreate<NFloat>()
#if NET11_0_OR_GREATER
            ?? TryCreate<BFloat16>()
            ?? TryCreate<Decimal32>()
            ?? TryCreate<Decimal64>()
            ?? TryCreate<Decimal128>()
#endif
            ;

        static Func<T, bool>? TryCreate<TNumber>()
            where TNumber : struct, INumberBase<TNumber>
        {
            if (typeof(T) == typeof(TNumber))
                return (Func<T, bool>)(object)(Func<TNumber, bool>)TNumber.IsNaN;

            if (typeof(T) == typeof(TNumber?))
                return (Func<T, bool>)(object)(Func<TNumber?, bool>)(static value => value is { } number && TNumber.IsNaN(number));

            return null;
        }
    }
}
