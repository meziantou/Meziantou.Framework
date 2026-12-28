namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// A compiled pattern (the [[RegExpMatcher]] of a RegExp object). It is immutable and thread-safe: the state of a
/// match lives in a <see cref="RegExpRunner"/>.
/// </summary>
internal sealed class RegExpProgram
{
    internal RegExpProgram(
        string source,
        RegExpFlags flags,
        int[] code,
        RegExpCharClass[] classes,
        string[] strings,
        RegExpLookaroundInfo[] lookarounds,
        RegExpBackreferenceInfo[] backreferences,
        int registerCount,
        int groupCount,
        string?[] groupNames,
        RegExpSearchInfo search)
    {
        Source = source;
        Flags = flags;
        Code = code;
        Classes = classes;
        Strings = strings;
        Lookarounds = lookarounds;
        Backreferences = backreferences;
        RegisterCount = registerCount;
        GroupCount = groupCount;
        GroupNames = groupNames;
        Search = search;
        foreach (var name in groupNames)
        {
            if (name is not null)
            {
                HasNamedGroups = true;
                break;
            }
        }

        if (HasNamedGroups)
        {
            // The properties of the groups object: one per distinct name, in the order of the first group of each name
            // (with duplicate named groups, CreateDataProperty replaces the value of the existing property)
            var positions = new Dictionary<string, int>(StringComparer.Ordinal);
            var keys = new List<PropertyKey>();
            var properties = new int[groupNames.Length];
            properties[0] = -1;
            for (var i = 1; i < groupNames.Length; i++)
            {
                if (groupNames[i] is not { } name)
                {
                    properties[i] = -1;
                    continue;
                }

                if (!positions.TryGetValue(name, out var property))
                {
                    property = keys.Count;
                    positions.Add(name, property);
                    keys.Add(new PropertyKey(name));
                }

                properties[i] = property;
            }

            GroupPropertyKeys = [.. keys];
            GroupProperties = properties;
        }
        else
        {
            GroupPropertyKeys = [];
            GroupProperties = [];
        }
    }

    /// <summary>Gets the pattern.</summary>
    public string Source { get; }

    /// <summary>Gets the flags the pattern was compiled with.</summary>
    public RegExpFlags Flags { get; }

    /// <summary>Gets whether the pattern has the "u" or the "v" flag: it matches code points.</summary>
    public bool IsUnicode => Flags.HasEitherUnicodeFlag();

    /// <summary>Gets the number of capturing groups.</summary>
    public int GroupCount { get; }

    /// <summary>Gets the number of capture slots of a match: the start and the end of the match and of each group.</summary>
    public int SlotCount => (GroupCount + 1) * 2;

    /// <summary>Gets the name of each group (index 0 is the whole match), null for an unnamed group.</summary>
    public string?[] GroupNames { get; }

    /// <summary>Gets whether the pattern contains a GroupName.</summary>
    public bool HasNamedGroups { get; }

    /// <summary>Gets the keys of the properties of the groups object of a match: the distinct group names, in the order of their first group.</summary>
    public PropertyKey[] GroupPropertyKeys { get; }

    /// <summary>
    /// Gets the position in <see cref="GroupPropertyKeys"/> of the name of each group (index 0 is the whole match), or -1
    /// for an unnamed group; empty when the pattern has no named group.
    /// </summary>
    public int[] GroupProperties { get; }

    /// <summary>
    /// Gets whether the pattern is empty (<c>(?:)</c>): it matches the empty string at every position, and has no group. The
    /// groups of <c>(a){0}</c> have no code either, but they are captures (undefined) of the match.
    /// </summary>
    internal bool IsEmpty => GroupCount == 0 && Code is [RegExpOpCode.Match];

    internal int[] Code { get; }

    internal RegExpCharClass[] Classes { get; }

    internal string[] Strings { get; }

    internal RegExpLookaroundInfo[] Lookarounds { get; }

    internal RegExpBackreferenceInfo[] Backreferences { get; }

    internal int RegisterCount { get; }

    internal RegExpSearchInfo Search { get; }

    /// <summary>Compiles a pattern.</summary>
    public static RegExpProgram? Compile(string pattern, RegExpFlags flags, out string? error) => Compile(pattern, flags, optimize: true, out error);

    private static RegExpProgram? Compile(string pattern, RegExpFlags flags, bool optimize, out string? error)
    {
        if (!RegExpParser.TryParse(pattern, flags, out var parsed, out error))
            return null;

        try
        {
            return RegExpCodeGenerator.Generate(parsed!, flags, pattern, optimize);
        }
        catch (RegExpSyntaxException exception)
        {
            error = exception.Message;
            return null;
        }
    }

    /// <summary>
    /// Compiles a pattern without the shortcuts of the matchers (see <see cref="RegExpCodeGenerator.Generate"/>): a slower
    /// program that must give the same results, the reference of the differential tests.
    /// </summary>
    internal static RegExpProgram? CompileUnoptimized(string pattern, RegExpFlags flags, out string? error) => Compile(pattern, flags, optimize: false, out error);

    /// <summary>
    /// Finds the first match at or after <paramref name="lastIndex"/> (only at <paramref name="lastIndex"/> when
    /// <paramref name="sticky"/>), as RegExpBuiltinExec does.
    /// </summary>
    /// <param name="input">The string.</param>
    /// <param name="lastIndex">The index where the search starts, at most the length of the string.</param>
    /// <param name="sticky">Whether the match must start at <paramref name="lastIndex"/>.</param>
    /// <param name="engine">The engine whose budget the match uses, if any.</param>
    /// <param name="destination">
    /// The array that receives the capture slots when its length is <see cref="SlotCount"/>; otherwise a new array is
    /// allocated.
    /// </param>
    /// <returns>
    /// The capture slots (start and end of each group, -1 when undefined), or null when there is no match.
    /// </returns>
    public int[]? Exec(string input, int lastIndex, bool sticky, JsEngine? engine, int[]? destination = null) => Exec(input, 0, input.Length, lastIndex, sticky, engine, destination);

    /// <inheritdoc cref="Exec(string, int, bool, JsEngine?, int[])"/>
    /// <remarks>A sliced string is not flattened.</remarks>
    public int[]? Exec(JsString input, int lastIndex, bool sticky, JsEngine? engine, int[]? destination = null)
    {
        input.GetSegment(out var text, out var offset);
        return Exec(text, offset, input.Length, lastIndex, sticky, engine, destination);
    }

    /// <summary>
    /// <see cref="Exec(string, int, bool, JsEngine?, int[])"/> with a runner that the caller rented for several matches
    /// (<see cref="RegExpRunner.Rent"/>): no code of the script can run until the caller returns it.
    /// </summary>
    internal int[]? Exec(RegExpRunner runner, string input, int lastIndex, bool sticky, JsEngine? engine, int[]? destination)
    {
        return runner.Exec(this, input, 0, input.Length, lastIndex, sticky, engine, destination);
    }

    private int[]? Exec(string inputText, int inputOffset, int inputLength, int lastIndex, bool sticky, JsEngine? engine, int[]? destination)
    {
        var runner = RegExpRunner.Rent();
        try
        {
            return runner.Exec(this, inputText, inputOffset, inputLength, lastIndex, sticky, engine, destination);
        }
        finally
        {
            RegExpRunner.Return(runner);
        }
    }

    /// <summary>Gets whether the pattern matches somewhere in the input.</summary>
    public bool IsMatch(string input) => Exec(input, 0, sticky: false, engine: null) is not null;
}
