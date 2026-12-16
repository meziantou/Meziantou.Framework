namespace Meziantou.Framework.Fonts;

/// <summary>Compares values, and hashes them with the random seed of the process (<see cref="HashCode"/>).</summary>
/// <remarks>
/// The default comparer of an integer hashes it to itself: keys read from a file can be chosen to fall in one bucket of
/// a dictionary, which makes each lookup walk all of them. Strings are hashed with a random seed by default; use this
/// comparer for the integer keys that come from untrusted input.
/// </remarks>
internal sealed class RandomizedEqualityComparer<T> : IEqualityComparer<T>
    where T : struct, IEquatable<T>
{
    public static RandomizedEqualityComparer<T> Instance { get; } = new();

    private RandomizedEqualityComparer()
    {
    }

    public bool Equals(T x, T y) => x.Equals(y);

    public int GetHashCode(T obj) => HashCode.Combine(obj);
}
