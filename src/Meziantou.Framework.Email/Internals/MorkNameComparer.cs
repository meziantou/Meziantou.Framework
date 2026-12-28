using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Email.Internals;

/// <summary>Compares the names and the values of a Mork database, character by character. The rows and the cells share the strings of the dictionaries: the hash code of a long string is computed once, not each time a row or a cell uses it.</summary>
internal sealed class MorkNameComparer : IEqualityComparer<string>
{
    private const int MaxShortLength = 256;

    private readonly ConditionalWeakTable<string, StrongBox<int>> _hashCodes = [];

    private MorkNameComparer()
    {
    }

    public static MorkNameComparer Instance { get; } = new();

    public bool Equals(string? x, string? y) => string.Equals(x, y, StringComparison.Ordinal);

    public int GetHashCode(string obj)
    {
        return obj.Length <= MaxShortLength
            ? string.GetHashCode(obj, StringComparison.Ordinal)
            : _hashCodes.GetValue(obj, static value => new StrongBox<int>(string.GetHashCode(value, StringComparison.Ordinal))).Value;
    }
}
