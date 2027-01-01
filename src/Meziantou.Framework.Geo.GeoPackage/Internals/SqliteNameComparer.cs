namespace Meziantou.Framework.Geo.Internals;

/// <summary>Compares the names of tables and columns as SQLite does: it ignores the case of the ASCII letters only.</summary>
internal sealed class SqliteNameComparer : IEqualityComparer<string>
{
    public static SqliteNameComparer Instance { get; } = new();

    // Ascii.EqualsIgnoreCase returns false when the texts have other characters than ASCII ones
    public bool Equals(string? x, string? y)
    {
        if (x is null || y is null)
            return x is null && y is null;

        if (x.Length != y.Length)
            return false;

        for (var i = 0; i < x.Length; i++)
        {
            if (x[i] != y[i] && ToLower(x[i]) != ToLower(y[i]))
                return false;
        }

        return true;
    }

    public int GetHashCode(string obj)
    {
        var hash = new HashCode();
        foreach (var c in obj)
        {
            hash.Add(ToLower(c));
        }

        return hash.ToHashCode();
    }

    private static char ToLower(char c) => char.IsAsciiLetterUpper(c) ? (char)(c | 0x20) : c;
}
