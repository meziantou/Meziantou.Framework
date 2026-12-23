namespace Meziantou.Framework.ResxSourceGenerator;

/// <summary>
/// Gives unique names: two resx names can produce the same identifier once the characters that are invalid in one are
/// replaced, and a resx name can collide with a member the generated type always declares.
/// </summary>
internal sealed class UniqueNameSet(StringComparer comparer)
{
    private readonly HashSet<string> _names = new(comparer);

    // The last suffix of each name, so that many resources with the same identifier do not try all the previous ones
    private readonly Dictionary<string, int> _lastSuffixes = new(comparer);

    /// <summary>
    /// Returns <paramref name="name"/>, or the first "name1", "name2"... that is still free.
    /// </summary>
    public string Add(string name)
    {
        if (_names.Add(name))
            return name;

        _ = _lastSuffixes.TryGetValue(name, out var suffix);
        while (true)
        {
            suffix++;
            var candidate = name + suffix.ToString(CultureInfo.InvariantCulture);
            if (_names.Add(candidate))
            {
                _lastSuffixes[name] = suffix;
                return candidate;
            }
        }
    }
}
