namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>
/// The locale data of CLDR (locales.bin), stored and read in place. Chunk 0 is the index, decoded on first use:
/// <code>
/// keyCount key*                                   (sorted by ordinal: the id of a key is its index)
/// localeCount (name parentIndex+1)*               (sorted by ordinal, "und" is the root)
/// aliasCount (name localeIndex)*                  (default content locales, e.g. "fr-FR" -> "fr", and "zh-TW" -> "zh-Hant-TW")
/// categoryCount (name (chunk table)[localeCount])* (chunk 0 when the locale has no data of its own in the category; a file may hold a subset of the categories)
/// </code>
/// The other chunks are data trees (<see cref="CldrTreeChunk"/>), one per category and language.
/// </summary>
internal sealed class CldrLocaleData
{
    private readonly CldrChunkedFile _file;
    private readonly CldrKeys _keys;
    private readonly CldrLocale[] _locales;
    private readonly Dictionary<string, CldrLocale> _localesByName;
    private const int CategoryCount = (int)CldrCategory.Misc + 1;

    private readonly (int Chunk, int Table)[]?[] _roots;
    private readonly CldrTreeChunk?[] _chunks;
    private readonly Func<CldrSupplemental> _supplemental;

    internal CldrLocaleData(CldrChunkedFile file, Func<CldrSupplemental> supplemental)
    {
        _file = file;
        _supplemental = supplemental;
        var reader = new CldrBinaryReader(file.GetChunkSpan(0), 0);
        _keys = CldrKeys.Read(ref reader);

        var localeCount = reader.ReadVarInt32();
        _locales = new CldrLocale[localeCount];
        var parents = new int[localeCount];
        for (var i = 0; i < localeCount; i++)
        {
            var name = reader.ReadString();
            parents[i] = reader.ReadVarInt32() - 1;
            _locales[i] = new CldrLocale(this, name, i);
        }

        _localesByName = new Dictionary<string, CldrLocale>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < localeCount; i++)
        {
            _locales[i].Parent = parents[i] < 0 ? null : _locales[parents[i]];
            _localesByName.Add(_locales[i].Name, _locales[i]);
            if (parents[i] < 0)
            {
                Root = _locales[i];
            }
        }

        var available = new List<string>();
        foreach (var locale in _locales)
        {
            if (!locale.IsRoot)
            {
                available.Add(locale.Name);
            }
        }

        var aliasCount = reader.ReadVarInt32();
        for (var i = 0; i < aliasCount; i++)
        {
            var name = reader.ReadString();
            _localesByName.Add(name, _locales[reader.ReadVarInt32()]);
            available.Add(name);
        }

        available.Sort(StringComparer.Ordinal);
        AvailableLocales = available.AsReadOnly();

        // A data file may hold a subset of the categories (the packages embed only the ones they use): a missing
        // category has no data
        var categoryCount = reader.ReadVarInt32();
        _roots = new (int, int)[]?[CategoryCount];
        for (var i = 0; i < categoryCount; i++)
        {
            var name = reader.ReadString();
            if (!TryParseCategory(name, out var category) || _roots[(int)category] is not null)
                throw new InvalidDataException("The categories of the locale data are not supported: " + name);

            var roots = new (int, int)[localeCount];
            for (var j = 0; j < localeCount; j++)
            {
                roots[j] = (reader.ReadVarInt32(), reader.ReadVarInt32());
            }

            _roots[(int)category] = roots;
        }

        _chunks = new CldrTreeChunk?[file.ChunkCount];
        if (Root is null)
            throw new InvalidDataException("The locale data has no root");
    }

    /// <summary>Gets the root locale ("und").</summary>
    public CldrLocale Root { get; }

    /// <summary>Gets the locales that have data (each one may store nothing of its own in a category), with the root.</summary>
    public IReadOnlyList<CldrLocale> Locales => _locales;

    /// <summary>
    /// Gets the available locales of ECMA-402, sorted by ordinal: the locales of CLDR coverage modern and moderate,
    /// their parents and their aliases (the default content locales such as "fr-FR", and the regions implying a script
    /// such as "zh-TW"), without the root.
    /// </summary>
    public IReadOnlyList<string> AvailableLocales { get; }

    internal CldrKeys Keys => _keys;

    /// <summary>Finds an available locale or alias by name, ignoring the case (e.g. "fr-CA", "zh-TW").</summary>
    public bool TryGetLocale(string name, [NotNullWhen(true)] out CldrLocale? locale) => _localesByName.TryGetValue(name, out locale);

    /// <summary>Gets whether a locale is available (see <see cref="AvailableLocales"/>).</summary>
    public bool IsAvailableLocale(string name) => _localesByName.TryGetValue(name, out var locale) && !locale.IsRoot;

    /// <summary>
    /// Finds the locale whose data to use for a language identifier: the locale itself or its alias, else its fallback
    /// (a region implying another script is looked up with that script, e.g. "zh-MO" as "zh-Hant-MO"; then the
    /// variants, the region and the script are removed in turn; a script that is not the likely one of the language
    /// falls back to the root, as the parentLocales rule "nonlikelyScript" of CLDR). A script that is the likely one of the
    /// region changes nothing, as in ICU: "en-Latn-GB" is "en-GB". The Nastaliq style of the Arabic script ("Aran") uses the
    /// data of the Arabic script: macOS has the cultures "ur-Aran-PK" and "ur-Aran-IN".
    /// </summary>
    public CldrLocale FindLocale(LanguageId id) => FindLocale(id, out _);

    /// <summary>Finds the locale whose data to use for a language identifier, and the name of the available locale that matches: "en-US", an alias of the locale "en", for "en-US-oxendict".</summary>
    public CldrLocale FindLocale(LanguageId id, out string name)
    {
        name = id.ToString();
        if (TryGetLocale(name, out var locale))
            return locale;

        if (id.Script is "Aran")
        {
            id = id.WithScript("Arab");
            name = id.ToString();
            if (TryGetLocale(name, out locale))
                return locale;
        }

        var likely = _supplemental().LikelySubtags;
        var isImpliedScript = false;
        if (!id.HasScript && id.HasRegion && !id.IsUnknownLanguage)
        {
            var languageScript = likely.AddLikelySubtags(new LanguageId(id.Language, "", "")).Script;
            var regionScript = likely.AddLikelySubtags(new LanguageId(id.Language, "", id.Region)).Script;
            if (!string.Equals(languageScript, regionScript, StringComparison.Ordinal) && regionScript.Length > 0)
            {
                id = id.WithScript(regionScript);
                isImpliedScript = true;
                name = id.ToString();
                if (TryGetLocale(name, out locale))
                    return locale;
            }
        }

        while (true)
        {
            // The name without the script is the one of the data. The fallback goes on with the script: "zh-Hant-MY" uses "zh-Hant", not "zh".
            if (id.HasScript && id.HasRegion && string.Equals(likely.AddLikelySubtags(new LanguageId(id.Language, "", id.Region)).Script, id.Script, StringComparison.Ordinal))
            {
                name = id.WithScript("").ToString();
                if (TryGetLocale(name, out locale))
                    return locale;
            }

            if (id.HasVariants)
            {
                id = id.WithoutVariants();
                if (isImpliedScript)
                {
                    // The tag has no script: "zh-TW-abcde" is "zh-TW", as without its variant, and not "zh-Hant-TW"
                    name = id.WithScript("").ToString();
                    if (TryGetLocale(name, out locale))
                        return locale;
                }
            }
            else if (id.HasRegion)
            {
                id = id.WithRegion("");
            }
            else if (id.HasScript)
            {
                var languageScript = likely.AddLikelySubtags(new LanguageId(id.Language, "", "")).Script;
                if (!string.Equals(languageScript, id.Script, StringComparison.Ordinal))
                {
                    name = Root.Name;
                    return Root;
                }

                id = id.WithScript("");
            }
            else
            {
                name = Root.Name;
                return Root;
            }

            name = id.ToString();
            if (TryGetLocale(name, out locale))
                return locale;
        }
    }

    /// <summary>Gets the indexes of the chunks of a category, sorted.</summary>
    internal IReadOnlyList<int> GetChunkIndexes(CldrCategory category)
    {
        var result = new SortedSet<int>();
        foreach (var (chunk, _) in _roots[(int)category] ?? [])
        {
            if (chunk != 0)
            {
                result.Add(chunk);
            }
        }

        return [.. result];
    }

    /// <summary>Gets the root table of the own data of a locale in a category, or null when it has none.</summary>
    internal CldrTable? GetOwnTable(CldrCategory category, int localeIndex)
    {
        if (_roots[(int)category] is not { } roots)
            return null;

        var (chunkIndex, table) = roots[localeIndex];
        if (chunkIndex == 0)
            return null;

        var chunk = Volatile.Read(ref _chunks[chunkIndex]);
        if (chunk is null)
        {
            chunk = new CldrTreeChunk(_keys, _file, chunkIndex);
            chunk = Interlocked.CompareExchange(ref _chunks[chunkIndex], chunk, comparand: null) ?? chunk;
        }

        return chunk.GetTable(table);
    }

    /// <summary>Gets whether the data file holds a category.</summary>
    public bool HasCategory(CldrCategory category) => _roots[(int)category] is not null;

    private static bool TryParseCategory(string name, out CldrCategory category)
    {
        for (var i = 0; i < CategoryCount; i++)
        {
            if (string.Equals(name, ((CldrCategory)i).ToString(), StringComparison.Ordinal))
            {
                category = (CldrCategory)i;
                return true;
            }
        }

        category = default;
        return false;
    }
}
