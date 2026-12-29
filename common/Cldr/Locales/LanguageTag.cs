using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>
/// A Unicode BCP 47 locale identifier (UTS 35 unicode_locale_id) as ECMA-402 accepts it (IsStructurallyValidLanguageTag:
/// "-" separators only, no duplicate variant or singleton, no extlang, no grandfathered tag). The subtags are stored in
/// canonical case. <see cref="Canonicalize"/> applies the canonicalization of UTS 35 (aliases, order of the variants,
/// of the extensions and of the keywords).
/// </summary>
internal sealed partial class LanguageTag
{
    private static readonly SearchValues<char> TagCharacters = SearchValues.Create("-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    public string Language { get; set; } = "";

    /// <summary>Gets or sets the script subtag (title case), or an empty string.</summary>
    public string Script { get; set; } = "";

    /// <summary>Gets or sets the region subtag (upper case), or an empty string.</summary>
    public string Region { get; set; } = "";

    /// <summary>Gets the variant subtags (lower case).</summary>
    public List<string> Variants { get; } = [];

    /// <summary>Gets or sets whether the identifier has a Unicode locale extension (-u-).</summary>
    public bool HasUnicodeExtension { get; set; }

    /// <summary>Gets the attributes of the Unicode locale extension.</summary>
    public List<string> Attributes { get; } = [];

    /// <summary>Gets the keywords of the Unicode locale extension; a keyword without a type has the value "".</summary>
    public List<KeyValuePair<string, string>> Keywords { get; } = [];

    /// <summary>Gets or sets the tlang of the transformed extension (-t-), with its subtags in lower case, or null.</summary>
    public LanguageTag? TransformedLanguage { get; set; }

    /// <summary>Gets or sets whether the identifier has a transformed extension (-t-).</summary>
    public bool HasTransformedExtension { get; set; }

    /// <summary>Gets the fields of the transformed extension (tkey, tvalue).</summary>
    public List<KeyValuePair<string, string>> TransformedFields { get; } = [];

    /// <summary>Gets the other extensions: the singleton and the subtags after it ("a", "bar-baz").</summary>
    public List<KeyValuePair<char, string>> OtherExtensions { get; } = [];

    /// <summary>Gets or sets the subtags of the private use extension, after "x-", or null.</summary>
    public string? PrivateUse { get; set; }

    /// <summary>Counts a step of a loop over the subtags. A JavaScript engine checks its limits there: a tag can be as long as a string.</summary>
    static partial void CountStep(ref int steps);

    /// <summary>Checks the memory limit of a JavaScript engine before a large allocation.</summary>
    static partial void EnsureCanAllocate(long byteCount);

    /// <summary>Gets the subtags in lower case; null when a character or the length of a subtag is not valid.</summary>
    internal static string[]? SplitSubtags(string value)
    {
        if (value.AsSpan().ContainsAnyExcept(TagCharacters))
            return null;

        // Checked before anything is allocated
        var steps = 0;
        var count = 1;
        var length = 0;
        foreach (var c in value)
        {
            CountStep(ref steps);
            if (c != '-')
            {
                length++;
                if (length > 8)
                    return null;

                continue;
            }

            if (length == 0)
                return null;

            count++;
            length = 0;
        }

        if (length == 0)
            return null;

        // The text in lower case, the array, and the subtags: a string of at most 8 characters takes at most 40 bytes
        EnsureCanAllocate(((long)value.Length * sizeof(char)) + (count * 48L));
        value = value.ToLowerInvariant();
        var result = new string[count];
        var start = 0;
        for (var i = 0; i < result.Length; i++)
        {
            CountStep(ref steps);
            var subtagLength = value.AsSpan(start).IndexOf('-');
            result[i] = subtagLength < 0 ? value[start..] : value.Substring(start, subtagLength);
            start += subtagLength + 1;
        }

        return result;
    }

    /// <summary>Joins subtags with "-".</summary>
    private static string Join(string[] subtags, int start, int count)
    {
        if (count <= 1024)
            return string.Join('-', subtags, start, count);

        var steps = 0;
        var builder = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            CountStep(ref steps);
            if (i > 0)
            {
                builder.Append('-');
            }

            builder.Append(subtags[start + i]);
        }

        EnsureCanAllocate((long)builder.Length * sizeof(char));
        return builder.ToString();
    }

    /// <summary>Gets the number of leading subtags of 3 to 8 characters.</summary>
    private static int CountTypeSubtags(string[] subtags, int start)
    {
        var steps = 0;
        var index = start;
        while (index < subtags.Length && subtags[index].Length is >= 3 and <= 8)
        {
            CountStep(ref steps);
            index++;
        }

        return index - start;
    }

    /// <summary>Sorts a list; the order of the items that are equal is not specified, as with <see cref="List{T}.Sort(Comparison{T})"/>.</summary>
    internal static void Sort<T>(List<T> items, Comparison<T> comparison)
    {
        const int RunLength = 4096;
        if (items.Count <= RunLength)
        {
            items.Sort(comparison);
            return;
        }

        // A merge sort of sorted runs: List.Sort cannot be stopped, and an exception of the comparison would be wrapped
        EnsureCanAllocate(2L * items.Count * Unsafe.SizeOf<T>());
        var steps = 0;
        var source = items.ToArray();
        for (var start = 0; start < source.Length; start += RunLength)
        {
            source.AsSpan(start, Math.Min(RunLength, source.Length - start)).Sort(comparison);
            for (var i = 0; i < RunLength; i++)
            {
                CountStep(ref steps);
            }
        }

        var buffer = new T[source.Length];
        for (long width = RunLength; width < source.Length; width *= 2)
        {
            for (long start = 0; start < source.Length; start += 2 * width)
            {
                var middle = (int)Math.Min(start + width, source.Length);
                var end = (int)Math.Min(start + (2 * width), source.Length);
                var left = (int)start;
                var right = middle;
                for (var output = left; output < end; output++)
                {
                    CountStep(ref steps);
                    buffer[output] = left < middle && (right >= end || comparison(source[left], source[right]) <= 0) ? source[left++] : source[right++];
                }
            }

            (source, buffer) = (buffer, source);
        }

        source.CopyTo(CollectionsMarshal.AsSpan(items));
    }

    /// <summary>Parses a language tag; returns null when it is not structurally valid.</summary>
    public static LanguageTag? Parse(string tag)
    {
        var subtags = SplitSubtags(tag);
        if (subtags is null)
            return null;

        var result = new LanguageTag();
        var index = 0;
        if (!ParseLanguageId(subtags, ref index, result, transformed: false))
            return null;

        Span<bool> singletons = stackalloc bool[36];
        while (index < subtags.Length)
        {
            var subtag = subtags[index];
            if (subtag.Length != 1)
                return null;

            var singleton = subtag[0];
            index++;
            if (singleton == 'x')
            {
                var start = index;
                index = subtags.Length;
                if (start == index)
                    return null;

                result.PrivateUse = Join(subtags, start, index - start);
                break;
            }

            var singletonIndex = char.IsAsciiDigit(singleton) ? singleton - '0' : singleton - 'a' + 10;
            if (singletons[singletonIndex])
                return null;

            singletons[singletonIndex] = true;
            switch (singleton)
            {
                case 'u':
                    if (!ParseUnicodeExtension(subtags, ref index, result))
                        return null;

                    break;

                case 't':
                    if (!ParseTransformedExtension(subtags, ref index, result))
                        return null;

                    break;

                default:
                    var start = index;
                    var steps = 0;
                    while (index < subtags.Length && subtags[index].Length >= 2)
                    {
                        CountStep(ref steps);
                        index++;
                    }

                    if (start == index)
                        return null;

                    result.OtherExtensions.Add(new(singleton, Join(subtags, start, index - start)));
                    break;
            }
        }

        return result;
    }

    private static bool ParseLanguageId(string[] subtags, ref int index, LanguageTag result, bool transformed)
    {
        if (index >= subtags.Length || !IsLanguageSubtag(subtags[index]))
            return false;

        result.Language = subtags[index++];
        if (index < subtags.Length && IsScriptSubtag(subtags[index]))
        {
            result.Script = transformed ? subtags[index] : ToTitle(subtags[index]);
            index++;
        }

        if (index < subtags.Length && IsRegionSubtag(subtags[index]))
        {
            result.Region = transformed ? subtags[index] : subtags[index].ToUpperInvariant();
            index++;
        }

        if (!ParseVariants(subtags, ref index, result))
            return false;

        // The next subtag must be a singleton
        return index >= subtags.Length || subtags[index].Length == 1;
    }

    // Returns false for a duplicate variant
    private static bool ParseVariants(string[] subtags, ref int index, LanguageTag result)
    {
        var start = index;
        var steps = 0;
        while (index < subtags.Length && IsVariantSubtag(subtags[index]))
        {
            CountStep(ref steps);
            result.Variants.Add(subtags[index]);
            index++;
        }

        // Nearly every tag has no variant, or a single one
        var count = index - start;
        return count < 2 || !HasDuplicates(result.Variants);
    }

    /// <summary>Determines whether a subtag is several times in a list.</summary>
    internal static bool HasDuplicates(List<string> subtags) => GetDistinctSubtags(subtags).Count != subtags.Count;

    private static HashSet<string> GetDistinctSubtags(List<string> subtags)
    {
        // An entry (24 bytes) and a bucket (4 bytes) per subtag
        EnsureCanAllocate(subtags.Count * 28L);
        var result = new HashSet<string>(subtags.Count, StringComparer.Ordinal);
        var steps = 0;
        foreach (var subtag in subtags)
        {
            CountStep(ref steps);
            result.Add(subtag);
        }

        return result;
    }

    private static bool ParseUnicodeExtension(string[] subtags, ref int index, LanguageTag result)
    {
        var start = index;
        result.HasUnicodeExtension = true;
        var attributeCount = CountTypeSubtags(subtags, index);
        result.Attributes.AddRange(subtags.AsSpan(index, attributeCount));
        index += attributeCount;

        var steps = 0;
        while (index < subtags.Length && subtags[index].Length == 2)
        {
            CountStep(ref steps);
            var key = subtags[index];
            if (!char.IsAsciiLetter(key[1]))
                return false;

            index++;
            var typeStart = index;
            index += CountTypeSubtags(subtags, index);

            result.Keywords.Add(new(key, Join(subtags, typeStart, index - typeStart)));
        }

        return index > start && (index >= subtags.Length || subtags[index].Length == 1);
    }

    private static bool ParseTransformedExtension(string[] subtags, ref int index, LanguageTag result)
    {
        var start = index;
        result.HasTransformedExtension = true;
        if (index < subtags.Length && IsLanguageSubtag(subtags[index]))
        {
            var tlang = new LanguageTag();
            var tlangIndex = index;
            if (!ParseTransformedLanguage(subtags, ref tlangIndex, tlang))
                return false;

            index = tlangIndex;
            result.TransformedLanguage = tlang;
        }

        var steps = 0;
        while (index < subtags.Length && subtags[index].Length == 2)
        {
            CountStep(ref steps);
            var key = subtags[index];
            if (!char.IsAsciiLetter(key[0]) || !char.IsAsciiDigit(key[1]))
                return false;

            index++;
            var valueStart = index;
            index += CountTypeSubtags(subtags, index);

            if (valueStart == index)
                return false;

            result.TransformedFields.Add(new(key, Join(subtags, valueStart, index - valueStart)));
        }

        return index > start && (index >= subtags.Length || subtags[index].Length == 1);
    }

    // tlang: the subtags of the language id, followed by a tfield or a singleton
    private static bool ParseTransformedLanguage(string[] subtags, ref int index, LanguageTag result)
    {
        result.Language = subtags[index++];
        if (index < subtags.Length && IsScriptSubtag(subtags[index]))
        {
            result.Script = subtags[index++];
        }

        if (index < subtags.Length && IsRegionSubtag(subtags[index]))
        {
            result.Region = subtags[index++];
        }

        if (!ParseVariants(subtags, ref index, result))
            return false;

        return index >= subtags.Length || subtags[index].Length == 1 || IsTransformedKey(subtags[index]);
    }

    private static bool IsTransformedKey(string value) => value.Length == 2 && char.IsAsciiLetter(value[0]) && char.IsAsciiDigit(value[1]);

    /// <summary>unicode_language_subtag: alpha{2,3} | alpha{5,8}</summary>
    public static bool IsLanguageSubtag(ReadOnlySpan<char> value) => value.Length is 2 or 3 or (>= 5 and <= 8) && IsAlpha(value);

    /// <summary>unicode_script_subtag: alpha{4}</summary>
    public static bool IsScriptSubtag(ReadOnlySpan<char> value) => value.Length == 4 && IsAlpha(value);

    /// <summary>unicode_region_subtag: alpha{2} | digit{3}</summary>
    public static bool IsRegionSubtag(ReadOnlySpan<char> value) => (value.Length == 2 && IsAlpha(value)) || (value.Length == 3 && IsDigit(value));

    /// <summary>unicode_variant_subtag: alphanum{5,8} | digit alphanum{3}</summary>
    public static bool IsVariantSubtag(ReadOnlySpan<char> value) => (value.Length is >= 5 and <= 8 && IsAlphaNumeric(value)) || (value.Length == 4 && char.IsAsciiDigit(value[0]) && IsAlphaNumeric(value));

    /// <summary>type (of a Unicode locale extension keyword): alphanum{3,8} (sep alphanum{3,8})*</summary>
    public static bool IsUnicodeType(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
            return false;

        var start = 0;
        var steps = 0;
        for (var i = 0; i <= value.Length; i++)
        {
            CountStep(ref steps);
            if (i == value.Length || value[i] == '-')
            {
                var length = i - start;
                if (length is < 3 or > 8)
                    return false;

                start = i + 1;
            }
            else if (!char.IsAsciiLetterOrDigit(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAlpha(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiLetter(c))
                return false;
        }

        return true;
    }

    private static bool IsDigit(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }

        return true;
    }

    private static bool IsAlphaNumeric(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c))
                return false;
        }

        return true;
    }

    internal static string ToTitle(string value) => value.Length == 0 ? value : string.Concat(value[..1].ToUpperInvariant(), value[1..].ToLowerInvariant());

    /// <summary>Gets the language id (language, script, region and variants), without the extensions.</summary>
    public string BaseName
    {
        get
        {
            var builder = new StringBuilder();
            AppendLanguageId(builder, this);
            return builder.ToString();
        }
    }

    /// <summary>Gets the value of a keyword of the Unicode locale extension, or null when it is absent.</summary>
    public string? GetKeyword(string key)
    {
        foreach (var keyword in Keywords)
        {
            if (keyword.Key == key)
                return keyword.Value;
        }

        return null;
    }

    /// <summary>Sets the value of a keyword of the Unicode locale extension (adds the extension when needed).</summary>
    public void SetKeyword(string key, string value)
    {
        HasUnicodeExtension = true;
        for (var i = 0; i < Keywords.Count; i++)
        {
            if (Keywords[i].Key == key)
            {
                Keywords[i] = new(key, value);
                return;
            }
        }

        Keywords.Add(new(key, value));
    }

    /// <summary>Removes the Unicode locale extension.</summary>
    public void RemoveUnicodeExtension()
    {
        HasUnicodeExtension = false;
        Attributes.Clear();
        Keywords.Clear();
    }

    public LanguageTag Clone()
    {
        var result = new LanguageTag
        {
            Language = Language,
            Script = Script,
            Region = Region,
            HasUnicodeExtension = HasUnicodeExtension,
            TransformedLanguage = TransformedLanguage?.Clone(),
            HasTransformedExtension = HasTransformedExtension,
            PrivateUse = PrivateUse,
        };
        result.Variants.AddRange(Variants);
        result.Attributes.AddRange(Attributes);
        result.Keywords.AddRange(Keywords);
        result.TransformedFields.AddRange(TransformedFields);
        result.OtherExtensions.AddRange(OtherExtensions);
        return result;
    }

    /// <summary>
    /// Applies the canonicalization of UTS 35 (CanonicalizeUnicodeLocaleId): the aliases of the language id and of the
    /// tlang, the values of the keywords and of the tfields, the order of the variants, extensions, keywords and tfields,
    /// and the removal of the "true" values of the keywords.
    /// </summary>
    public void Canonicalize()
    {
        LocaleCanonicalizer.CanonicalizeLanguageId(this, transformed: false);

        if (HasUnicodeExtension)
        {
            // Duplicate attributes and keywords: the first one is kept
            if (Attributes.Count > 1)
            {
                var attributes = new List<string>(GetDistinctSubtags(Attributes));
                Sort(attributes, string.CompareOrdinal);
                Attributes.Clear();
                Attributes.AddRange(attributes);
            }

            var keywords = new List<KeyValuePair<string, string>>(Keywords.Count);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var steps = 0;
            foreach (var keyword in Keywords)
            {
                CountStep(ref steps);
                if (keys.Add(keyword.Key))
                {
                    var value = LocaleCanonicalizer.CanonicalizeUnicodeValue(keyword.Key, keyword.Value);
                    keywords.Add(new(keyword.Key, value));
                }
            }

            keywords.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
            Keywords.Clear();
            Keywords.AddRange(keywords);
        }

        if (HasTransformedExtension)
        {
            if (TransformedLanguage is not null)
            {
                LocaleCanonicalizer.CanonicalizeLanguageId(TransformedLanguage, transformed: true);
            }

            var fields = new List<KeyValuePair<string, string>>(TransformedFields.Count);
            var steps = 0;
            foreach (var field in TransformedFields)
            {
                CountStep(ref steps);
                fields.Add(new(field.Key, LocaleCanonicalizer.CanonicalizeTransformedValue(field.Key, field.Value)));
            }

            // Duplicate tfields are kept, and sorted by value (as ICU does): List.Sort is not stable, so a sort by key
            // only would put them in an arbitrary order, which a second canonicalization could change
            Sort(fields, static (a, b) => string.CompareOrdinal(a.Key, b.Key) switch
            {
                0 => string.CompareOrdinal(a.Value, b.Value),
                var result => result,
            });
            TransformedFields.Clear();
            TransformedFields.AddRange(fields);
        }

        OtherExtensions.Sort(static (a, b) => a.Key.CompareTo(b.Key));
    }

    public override string ToString()
    {
        var builder = new StringBuilder();
        AppendLanguageId(builder, this);

        // The extensions in the order of their singleton: the digits, then the letters
        var unicodeWritten = !HasUnicodeExtension;
        var transformedWritten = !HasTransformedExtension;
        foreach (var extension in OtherExtensions)
        {
            if (!transformedWritten && extension.Key > 't')
            {
                AppendTransformed(builder);
                transformedWritten = true;
            }

            if (!unicodeWritten && extension.Key > 'u')
            {
                AppendUnicode(builder);
                unicodeWritten = true;
            }

            builder.Append('-').Append(extension.Key).Append('-').Append(extension.Value);
        }

        if (!transformedWritten)
        {
            AppendTransformed(builder);
        }

        if (!unicodeWritten)
        {
            AppendUnicode(builder);
        }

        if (PrivateUse is not null)
        {
            builder.Append("-x-").Append(PrivateUse);
        }

        EnsureCanAllocate((long)builder.Length * sizeof(char));
        return builder.ToString();
    }

    private void AppendUnicode(StringBuilder builder)
    {
        var steps = 0;
        builder.Append("-u");
        foreach (var attribute in Attributes)
        {
            CountStep(ref steps);
            builder.Append('-').Append(attribute);
        }

        foreach (var keyword in Keywords)
        {
            CountStep(ref steps);
            builder.Append('-').Append(keyword.Key);
            if (keyword.Value.Length > 0)
            {
                builder.Append('-').Append(keyword.Value);
            }
        }
    }

    private void AppendTransformed(StringBuilder builder)
    {
        builder.Append("-t");
        if (TransformedLanguage is not null)
        {
            builder.Append('-');
            AppendLanguageId(builder, TransformedLanguage);
        }

        var steps = 0;
        foreach (var field in TransformedFields)
        {
            CountStep(ref steps);
            builder.Append('-').Append(field.Key).Append('-').Append(field.Value);
        }
    }

    private static void AppendLanguageId(StringBuilder builder, LanguageTag tag)
    {
        builder.Append(tag.Language);
        if (tag.Script.Length > 0)
        {
            builder.Append('-').Append(tag.Script);
        }

        if (tag.Region.Length > 0)
        {
            builder.Append('-').Append(tag.Region);
        }

        var steps = 0;
        foreach (var variant in tag.Variants)
        {
            CountStep(ref steps);
            builder.Append('-').Append(variant);
        }
    }
}
