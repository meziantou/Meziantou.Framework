namespace Meziantou.Framework.JavaScriptEngine.Intl.Data;

/// <summary>
/// The likely subtags of CLDR (supplemental likelySubtags.json) and the Add Likely Subtags and Remove Likely Subtags
/// algorithms of UTS 35 (section 4.4). The input must already be canonicalized (aliases replaced). Decoded from a chunk
/// of supplemental.bin:
/// <code>
/// entryCount
/// languageCount language*     (the languages of the values that are not the language of their key, e.g. "zh" of "und-TW")
/// scriptCount script*
/// regionCount region*
/// keysLength (sharedPrefixLength:u8 keySuffix)*       (sorted by ordinal, the prefix shared with the previous key)
/// (languageRef scriptIndex regionIndex)*              (languageRef: 0 for the language of the key, else index + 1)
/// </code>
/// The keys are kept in a single string and the values as indexes, so the table is small on the heap. The instances
/// are immutable and thread-safe.
/// </summary>
internal sealed class LikelySubtags
{
    // The language of the value is the one of the key
    private const ushort KeyLanguage = ushort.MaxValue;

    private readonly string _keys;
    private readonly int[] _keyEnds;
    private readonly string?[] _keyLanguages;
    private readonly string[] _languageNames;
    private readonly string[] _scriptNames;
    private readonly string[] _regionNames;
    private readonly ushort[] _languages;
    private readonly ushort[] _scripts;
    private readonly ushort[] _regions;

    internal LikelySubtags(byte[] data)
    {
        var reader = new CldrBinaryReader(data, 0);
        var count = reader.ReadVarInt32();
        if (count > data.Length)
            throw new InvalidDataException("The likely subtags are invalid");

        _languageNames = ReadStrings(ref reader);
        _scriptNames = ReadStrings(ref reader);
        _regionNames = ReadStrings(ref reader);
        if (_languageNames.Length >= KeyLanguage || _scriptNames.Length > ushort.MaxValue || _regionNames.Length > ushort.MaxValue)
            throw new InvalidDataException("The likely subtags are invalid");

        var keysLength = reader.ReadVarInt32();
        var keyReader = new CldrBinaryReader(data, reader.Position);
        reader.Position += keysLength;
        _keyEnds = new int[count];
        _keyLanguages = new string?[count];
        _languages = new ushort[count];
        _scripts = new ushort[count];
        _regions = new ushort[count];
        var keys = new StringBuilder(count * 5);
        Span<char> key = stackalloc char[byte.MaxValue * 2];
        var keyLength = 0;
        for (var i = 0; i < count; i++)
        {
            var prefixLength = keyReader.ReadByte();
            var suffix = keyReader.ReadBytes(keyReader.ReadVarInt32());
            if (prefixLength > keyLength || suffix.Length > byte.MaxValue || !Ascii.IsValid(suffix))
                throw new InvalidDataException("The likely subtags are invalid");

            keyLength = prefixLength + Encoding.ASCII.GetChars(suffix, key[prefixLength..]);
            keys.Append(key[..keyLength]);
            _keyEnds[i] = keys.Length;

            // The strings of the languages of the keys are created on first use: most languages have a single entry
            var language = reader.ReadVarInt32() - 1;
            if (language >= _languageNames.Length)
                throw new InvalidDataException("The likely subtags are invalid");

            var script = reader.ReadVarInt32();
            var region = reader.ReadVarInt32();
            if (script >= _scriptNames.Length || region >= _regionNames.Length)
                throw new InvalidDataException("The likely subtags are invalid");

            _languages[i] = language < 0 ? KeyLanguage : (ushort)language;
            _scripts[i] = (ushort)script;
            _regions[i] = (ushort)region;
        }

        _keys = keys.ToString();
        for (var i = 1; i < count; i++)
        {
            if (GetKey(i - 1).SequenceCompareTo(GetKey(i)) >= 0)
                throw new InvalidDataException("The likely subtags are not sorted");
        }

        static string[] ReadStrings(ref CldrBinaryReader reader)
        {
            var result = new string[reader.ReadVarInt32()];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = reader.ReadString();
            }

            return result;
        }
    }

    public int Count => _keyEnds.Length;

    /// <summary>Gets an entry of the table (e.g. "und-TW" \u2192 "zh-Hant-TW"), from 0 to <see cref="Count"/> - 1, in the order of the keys.</summary>
    public (string Key, LanguageId Value) GetEntry(int index) => (GetKey(index).ToString(), GetValue(index));

    /// <summary>
    /// Add Likely Subtags: returns false when no entry matches (an unknown language such as "qaa", even with a script
    /// and a region, as the test data of CLDR expects).
    /// </summary>
    public bool TryAddLikelySubtags(LanguageId source, out LanguageId result)
    {
        // The script "Zzzz" and the region "ZZ" are empty
        if (source.Script is "Zzzz")
        {
            source = source.WithScript("");
        }

        if (source.Region is "ZZ")
        {
            source = source.WithRegion("");
        }

        if (TryLookup(source, out var match))
        {
            result = new LanguageId(
                source.IsUnknownLanguage ? match.Language : source.Language,
                source.HasScript ? source.Script : match.Script,
                source.HasRegion ? source.Region : match.Region,
                source.Variants);
            return true;
        }

        result = source;
        return false;
    }

    /// <summary>Add Likely Subtags, returning the source unchanged when it fails.</summary>
    public LanguageId AddLikelySubtags(LanguageId source) => TryAddLikelySubtags(source, out var result) ? result : source;

    /// <summary>Remove Likely Subtags. When <paramref name="favorRegion"/> is true, "zh-TW" is preferred to "zh-Hant".</summary>
    public LanguageId RemoveLikelySubtags(LanguageId source, bool favorRegion = false)
    {
        if (!TryAddLikelySubtags(source.WithoutVariants(), out var max))
            return source;

        var language = new LanguageId(max.Language, "", "");
        if (Matches(language, max))
            return language with { Variants = source.Variants };

        var first = favorRegion ? language.WithRegion(max.Region) : language.WithScript(max.Script);
        if (Matches(first, max))
            return first with { Variants = source.Variants };

        var second = favorRegion ? language.WithScript(max.Script) : language.WithRegion(max.Region);
        if (Matches(second, max))
            return second with { Variants = source.Variants };

        return max with { Variants = source.Variants };

        bool Matches(LanguageId trial, LanguageId expected) => TryAddLikelySubtags(trial, out var maximized) && maximized == expected;
    }

    private bool TryLookup(LanguageId source, out LanguageId match)
    {
        if (source.HasScript && source.HasRegion && TryGet(source.Language + "-" + source.Script + "-" + source.Region, out match))
            return true;

        if (source.HasScript && TryGet(source.Language + "-" + source.Script, out match))
            return true;

        if (source.HasRegion && TryGet(source.Language + "-" + source.Region, out match))
            return true;

        if (TryGet(source.Language, out match))
            return true;

        match = default;
        return false;
    }

    private bool TryGet(string key, out LanguageId value)
    {
        var low = 0;
        var high = _keyEnds.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) >> 1);
            var comparison = GetKey(middle).SequenceCompareTo(key);
            if (comparison == 0)
            {
                value = GetValue(middle);
                return true;
            }

            if (comparison < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        value = default;
        return false;
    }

    private ReadOnlySpan<char> GetKey(int index)
    {
        var start = index == 0 ? 0 : _keyEnds[index - 1];
        return _keys.AsSpan(start, _keyEnds[index] - start);
    }

    private LanguageId GetValue(int index)
    {
        var language = _languages[index];
        return new(language == KeyLanguage ? GetKeyLanguage(index) : _languageNames[language], _scriptNames[_scripts[index]], _regionNames[_regions[index]]);
    }

    private string GetKeyLanguage(int index)
    {
        // Two threads may create the same string: either one is kept
        var result = Volatile.Read(ref _keyLanguages[index]);
        if (result is null)
        {
            var key = GetKey(index);
            var separator = key.IndexOf('-');
            result = (separator < 0 ? key : key[..separator]).ToString();
            Volatile.Write(ref _keyLanguages[index], result);
        }

        return result;
    }
}
