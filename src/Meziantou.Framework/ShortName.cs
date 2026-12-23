namespace Meziantou.Framework;

/// <summary>A utility class to compute unique short names for a given collection of names.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Tests/ShortNameUtilitiesTests.cs" ref:region="ShortName_Create" ref:dedent="true">
/// // Create short names for a collection
/// var names = new[] { "CustomerName", "CustomerNumber", "CustomerAddress" };
/// var shortNames = ShortName.Create(names, maxLength: 5, StringComparer.OrdinalIgnoreCase);
/// Assert.Equal("Custo", shortNames["CustomerName"]);
/// Assert.Equal("Custm", shortNames["CustomerNumber"]);
/// Assert.Equal("Custe", shortNames["CustomerAddress"]);
/// </code>
/// </example>
public static class ShortName
{
    /// <summary>Create a short name, making sure it does not collide with an existing collection of short names.</summary>
    /// <param name="shortNames">The set of existing short names.</param>
    /// <param name="maxLength">Maximum length of computed short name.</param>
    /// <param name="name">The name to shorten.</param>
    /// <returns>A string representing the short name; <see langword="null"/> if the short name cannot be created</returns>
    /// <remarks>The length is a number of UTF-16 code units. A surrogate pair, such as an emoji, is never cut: the short name is shorter when the pair does not fit.</remarks>
    public static string? Create(ISet<string> shortNames, int maxLength, string name)
    {
        ArgumentNullException.ThrowIfNull(shortNames);
        ArgumentNullException.ThrowIfNull(name);

        var shortName = Truncate(name, maxLength).ToString();
        var number = 0;
        var pos = name.Length <= maxLength ? maxLength : shortName.Length;
        string? oldName = null;

        // The truncated name is empty when it starts with a surrogate pair that does not fit
        while (shortNames.Contains(shortName) || (shortName.Length is 0 && name.Length > 0 && maxLength > 0))
        {
            if ((name.Length <= maxLength) || (pos >= name.Length))
            {
                var sn = number.ToString(CultureInfo.InvariantCulture);
                if (sn.Length < maxLength)
                {
                    shortName = string.Concat(Truncate(name, maxLength - sn.Length), sn);
                }

                number++;
            }
            else
            {
                // Replace the end of the name with one of the next characters
                var characterLength = pos + 1 < name.Length && char.IsSurrogatePair(name[pos], name[pos + 1]) ? 2 : 1;
                if (characterLength <= maxLength)
                {
                    shortName = string.Concat(Truncate(name, maxLength - characterLength), name.AsSpan(pos, characterLength));
                }

                pos += characterLength;
            }

            if (number > 1 && string.Equals(oldName, shortName, StringComparison.Ordinal))
                return null;

            oldName = shortName;
        }

        return shortName;
    }

    private static ReadOnlySpan<char> Truncate(string name, int length)
    {
        if (name.Length <= length)
            return name;

        if (length > 0 && char.IsSurrogatePair(name[length - 1], name[length]))
        {
            length--;
        }

        return name.AsSpan(0, length);
    }

    /// <summary>Create a short name, making sure it does not collide with an existing collection of short names.</summary>
    /// <param name="shortNames">The list of existing short names.</param>
    /// <param name="maxLength">Maximum length of computed short name.</param>
    /// <param name="name">The shorten name.</param>
    /// <returns>A string representing the short name; <see langword="null"/> if the short name cannot be created</returns>
    public static string? Create(IEnumerable<string> shortNames, int maxLength, string name)
    {
        ArgumentNullException.ThrowIfNull(shortNames);
        ArgumentNullException.ThrowIfNull(name);

        HashSet<string> dict;
        if (shortNames is HashSet<string> hashSet)
        {
            dict = hashSet;
        }
        else
        {
            dict = new HashSet<string>(shortNames, StringComparer.OrdinalIgnoreCase);
        }

        return Create(dict, maxLength, name);
    }

    /// <summary>Builds a short names collection.</summary>
    /// <param name="names">The input collection of names to shorten. May not be null.</param>
    /// <param name="maxLength">Maximum length of computed short names.</param>
    /// <returns>A dictionary of shorten names</returns>
    public static IDictionary<string, string> Create(IReadOnlyCollection<string> names, int maxLength)
    {
        return Create(names, maxLength, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Builds a short names collection.</summary>
    /// <param name="names">The input collection of names to shorten. May not be null.</param>
    /// <param name="maxLength">Maximum length of computed short names.</param>
    /// <param name="comparer">Comparer use to compare short names</param>
    /// <returns>A dictionary of shorten names</returns>
    public static IDictionary<string, string> Create(IReadOnlyCollection<string> names, int maxLength, IEqualityComparer<string>? comparer)
    {
        ArgumentNullException.ThrowIfNull(names);

        var shortNames = new Dictionary<string, string>(comparer);
        var dict = new HashSet<string>(names, comparer);
        foreach (var name in names)
        {
            if (name is null)
                throw new ArgumentException("The collection contains a null item", nameof(names));

            dict.Remove(name);
            var shortName = Create(dict, maxLength, name) ?? throw new ArgumentException($"Cannot compute a unique short name with a maximum length of {maxLength.ToStringInvariant()} characters", nameof(names));

            dict.Add(shortName);
            shortNames.Add(name, shortName);
        }

        return shortNames;
    }
}
