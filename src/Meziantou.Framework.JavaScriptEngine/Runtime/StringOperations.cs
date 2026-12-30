using System.Buffers;
using System.Globalization;
using System.Text;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The operations on strings used by the built-ins: code points, case mappings, normalization, trimming.</summary>
internal static class StringOperations
{
    /// <summary>Throws the RangeError of a string longer than <see cref="JsString.MaxLength"/>.</summary>
    public static void ThrowInvalidLength() => ThrowHelper.ThrowRangeError("Invalid string length");

    /// <summary>
    /// Appends a part of a string built by a built-in function: throws a RangeError when the string becomes too long, and
    /// counts the work, so that the limits of the running script are checked while it grows (<see cref="JsEngine.CountWork"/>).
    /// </summary>
    public static void Append(StringBuilder builder, ReadOnlySpan<char> value)
    {
        CheckLength((long)builder.Length + value.Length);
        JsEngine.EnsureCurrentCanAllocate((long)value.Length * sizeof(char));
        builder.Append(value);
        JsEngine.CountCurrentWork(value.Length + 1);
    }

    /// <summary>Appends <paramref name="value"/> <paramref name="repeatCount"/> times to a string built by a built-in function (see <see cref="Append(StringBuilder, ReadOnlySpan{char})"/>).</summary>
    public static void Append(StringBuilder builder, ReadOnlySpan<char> value, long repeatCount)
    {
        CheckLength(builder.Length + (repeatCount * value.Length));
        if (value.IsEmpty)
            return;

        if (value.Length == 1)
        {
            // A single allocation: the string builder can grow to the maximum length of a string
            JsEngine.EnsureCurrentCanAllocate(repeatCount * sizeof(char));
            JsEngine.CountCurrentWork(repeatCount);
            builder.Append(value[0], (int)repeatCount);
            return;
        }

        for (long i = 0; i < repeatCount; i++)
        {
            Append(builder, value);
        }
    }

    /// <summary>Creates the string built by a built-in function, after a check of the memory limit of the script: the string is a copy of the characters of the builder.</summary>
    public static string ToString(StringBuilder builder)
    {
        CheckLength(builder.Length);
        JsEngine.EnsureCurrentCanAllocate((long)builder.Length * sizeof(char));
        return builder.ToString();
    }

    /// <summary>Throws a RangeError when a string of this length cannot be created.</summary>
    public static void CheckLength(long length)
    {
        if (length > JsString.MaxLength)
        {
            ThrowInvalidLength();
        }
    }

    /// <summary>Concatenates two strings, or throws a RangeError when the result is too long.</summary>
    public static JsString Concat(JsString left, JsString right)
    {
        if (!JsString.CanConcat(left, right))
        {
            ThrowInvalidLength();
        }

        return JsString.Concat(left, right);
    }

    /// <summary>Compares the code units of two strings.</summary>
    public static int Compare(string x, string y)
    {
        JsEngine.CountCurrentLongWork(Math.Min(x.Length, y.Length));
        return string.CompareOrdinal(x, y);
    }

    /// <summary>SymbolDescriptiveString(sym)</summary>
    public static JsValue GetDescriptiveString(JsSymbol symbol)
    {
        return Concat(JsString.Create("Symbol("), JsString.Create(symbol.Description ?? ""), JsString.Create(")"));
    }

    /// <summary>Concatenates three strings: the long strings are not copied.</summary>
    public static JsValue Concat(JsString x, JsString y, JsString z)
    {
        if ((long)x.Length + y.Length + z.Length < MaxCopiedLength)
            return x.ToString() + y.ToString() + z.ToString();

        return JsValue.FromJsString(Concat(Concat(x, y), z));
    }

    // A shorter string is copied by the concatenations that build a string of a few parts
    private const int MaxCopiedLength = 1024;

    /// <summary>CodePointAt(string, position): the code point at the position and its length in code units (a lone surrogate is a code point).</summary>
    public static int CodePointAt(string value, int position, out int codeUnitCount)
    {
        var first = value[position];
        if (char.IsHighSurrogate(first) && position + 1 < value.Length)
        {
            var second = value[position + 1];
            if (char.IsLowSurrogate(second))
            {
                codeUnitCount = 2;
                return char.ConvertToUtf32(first, second);
            }
        }

        codeUnitCount = 1;
        return first;
    }

    /// <summary>The code point that ends just before the position (a lone surrogate is a code point).</summary>
    private static int CodePointBefore(string value, int position, out int codeUnitCount)
    {
        var last = value[position - 1];
        if (char.IsLowSurrogate(last) && position >= 2)
        {
            var first = value[position - 2];
            if (char.IsHighSurrogate(first))
            {
                codeUnitCount = 2;
                return char.ConvertToUtf32(first, last);
            }
        }

        codeUnitCount = 1;
        return last;
    }

    /// <summary>IsStringWellFormedUnicode(string): the string has no lone surrogate.</summary>
    public static bool IsWellFormed(string value)
    {
        JsEngine.CountCurrentLongWork(value.Length);
        return IndexOfLoneSurrogate(value, 0) < 0;
    }

    /// <summary>The index of the first lone surrogate at or after the position, or -1.</summary>
    public static int IndexOfLoneSurrogate(string value, int start)
    {
        for (var i = start; i < value.Length; i++)
        {
            var c = value[i];
            if (!char.IsSurrogate(c))
                continue;

            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }

            return i;
        }

        return -1;
    }

    /// <summary>String.prototype.toWellFormed: the lone surrogates are replaced by U+FFFD.</summary>
    public static string ToWellFormed(string value)
    {
        JsEngine.CountCurrentLongWork(value.Length);
        var index = IndexOfLoneSurrogate(value, 0);
        if (index < 0)
            return value;

        // The characters, and the string
        JsEngine.EnsureCurrentCanAllocate(value.Length * 2L * sizeof(char));
        var chars = value.ToCharArray();
        while (index >= 0)
        {
            chars[index] = '\uFFFD';
            index = IndexOfLoneSurrogate(value, index + 1);
        }

        return new string(chars);
    }

    /// <summary>TrimString(string, where) with the WhiteSpace and LineTerminator code points.</summary>
    public static JsString Trim(JsString str, bool start, bool end)
    {
        var value = str.AsSpan();
        var first = 0;
        var steps = 0;
        if (start)
        {
            while (first < value.Length && NumberParsing.IsWhiteSpaceOrLineTerminator(value[first]))
            {
                JsEngine.CountCurrentStep(ref steps);
                first++;
            }
        }

        var last = value.Length;
        if (end)
        {
            while (last > first && NumberParsing.IsWhiteSpaceOrLineTerminator(value[last - 1]))
            {
                JsEngine.CountCurrentStep(ref steps);
                last--;
            }
        }

        return str.Slice(first, last - first);
    }

    /// <summary>Normalizes a string (NFC, NFD, NFKC or NFKD) with the normalization of Meziantou.Framework.Unicode.</summary>
    public static string Normalize(string value, NormalizationForm form)
    {
        // The ASCII characters are in every normalization form
        var asciiPrefixLength = value.AsSpan().IndexOfAnyExceptInRange((char)0, (char)0x7F);
        if (asciiPrefixLength < 0)
            return value;

        // The compatibility decompositions can make the string 18 times longer, and the normalization works on a buffer
        // of code points (after the ASCII prefix): the memory needed by a long string is checked before it is normalized
        const int MaxExpansion = 18;
        long maxLength = value.Length;
        if ((long)value.Length * MaxExpansion * (sizeof(int) + sizeof(char)) >= JsEngine.LargeAllocationBytes)
        {
            maxLength = GetDecomposedLength(value, form);
            JsEngine.EnsureCurrentCanAllocate((maxLength * sizeof(char)) + ((maxLength - asciiPrefixLength) * sizeof(int)));
        }

        // A long string is normalized in chunks: the limits of the running entry are checked between them
        if (value.Length > NormalizationChunkLength)
            return NormalizeInChunks(value, form);

        if (UnicodeNormalization.IsNormalized(value, form))
            return value;

        if (maxLength > JsString.MaxLength)
        {
            CheckLength(UnicodeNormalization.GetNormalizedLength(value, form));
        }

        return UnicodeNormalization.Normalize(value, form);
    }

    private const int NormalizationChunkLength = 1 << 16;

    // The starters that are the second code point of a canonical composition (they combine with the code point before them)
    private static HashSet<int>? s_composableStarters;

    /// <summary>
    /// Normalizes a long string in chunks of about <see cref="NormalizationChunkLength"/> UTF-16 code units, which end before a
    /// normalization boundary (<see cref="IsNormalizationBoundary"/>): the normalization of the string is the concatenation of
    /// the normalizations of its chunks.
    /// </summary>
    private static string NormalizeInChunks(string value, NormalizationForm form)
    {
        StringBuilder? builder = null;
        var start = 0;
        while (start < value.Length)
        {
            var end = start + NormalizationChunkLength;
            var steps = 0;
            while (end < value.Length && !IsNormalizationBoundary(value, end))
            {
                JsEngine.CountCurrentStep(ref steps);
                end++;
            }

            end = Math.Min(end, value.Length);

            // A chunk is much longer when it has no boundary: its copy, the lists of its code points and the result take up to
            // 24 bytes per code unit
            if (end - start > 2 * NormalizationChunkLength)
            {
                JsEngine.EnsureCurrentCanAllocate((end - start) * 24L);
            }

            var chunk = value.Substring(start, end - start);
            var normalized = UnicodeNormalization.Normalize(chunk, form);
            JsEngine.CountCurrentWork(end - start);
            if (builder is null && !ReferenceEquals(normalized, chunk))
            {
                builder = new StringBuilder(value.Length);
                builder.Append(value, 0, start);
            }

            if (builder is not null)
            {
                builder.Append(normalized);
                if (builder.Length > JsString.MaxLength)
                {
                    CheckLength(builder.Length + (long)(value.Length - end));
                }
            }

            start = end;
        }

        return builder?.ToString() ?? value;
    }

    /// <summary>
    /// Whether the normalization of a string can be split before the code point at <paramref name="index"/>, in every
    /// normalization form: the code point is a starter, the first code point of its decompositions is a starter that
    /// does not combine with the code points before it. The code points before it then never reorder nor compose with
    /// the code points from it.
    /// </summary>
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "FormKC and FormKD are unsupported by string.Normalize on the browser; UnicodeNormalization implements every form itself")]
    private static bool IsNormalizationBoundary(string value, int index)
    {
        var c = value[index];
        if (char.IsAscii(c))
            return true;

        if (char.IsLowSurrogate(c))
            return false;

        var codePoint = char.IsHighSurrogate(c) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]) ? char.ConvertToUtf32(c, value[index + 1]) : c;
        if (char.IsSurrogate(c) && codePoint == c)
            return false;

        if (UnicodeProperties.GetCanonicalCombiningClass(codePoint) != 0)
            return false;

        var text = char.ConvertFromUtf32(codePoint);
        return IsNonComposableStarter(UnicodeNormalization.Normalize(text, NormalizationForm.FormD)) && IsNonComposableStarter(UnicodeNormalization.Normalize(text, NormalizationForm.FormKD));

        static bool IsNonComposableStarter(string decomposition)
        {
            if (decomposition.Length == 0)
                return false;

            var first = char.ConvertToUtf32(decomposition, 0);
            return UnicodeProperties.GetCanonicalCombiningClass(first) == 0 && !GetComposableStarters().Contains(first);
        }
    }

    private static HashSet<int> GetComposableStarters()
    {
        if (s_composableStarters is { } result)
            return result;

        result = [];
        for (var codePoint = 0; codePoint <= 0x10FFFF; codePoint++)
        {
            if (codePoint is >= 0xD800 and <= 0xDFFF)
                continue;

            if (UnicodeNormalization.TryDecomposeCanonical(codePoint, out _, out var second) && second >= 0 && UnicodeProperties.GetCanonicalCombiningClass(second) == 0)
            {
                result.Add(second);
            }
        }

        s_composableStarters = result;
        return result;
    }

    /// <summary>
    /// The length of the string in the decomposition form of <paramref name="form"/> (NFD or NFKD): the decomposition is
    /// done code point by code point, and the composition (NFC, NFKC) only makes it shorter, so it bounds the length of
    /// the normalized string.
    /// </summary>
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "FormKC and FormKD are unsupported by string.Normalize on the browser; UnicodeNormalization implements every form itself")]
    private static long GetDecomposedLength(string value, NormalizationForm form)
    {
        var decomposition = form is NormalizationForm.FormC or NormalizationForm.FormD ? NormalizationForm.FormD : NormalizationForm.FormKD;
        Dictionary<int, int>? lengths = null;
        long length = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if ((i & 0xFFFF) == 0)
            {
                JsEngine.CountCurrentWork(0x10000);
            }

            var c = value[i];
            if (char.IsAscii(c))
            {
                length++;
                continue;
            }

            int codePoint = c;
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                codePoint = char.ConvertToUtf32(c, value[i + 1]);
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                // A lone surrogate is not changed
                length++;
                continue;
            }

            lengths ??= [];
            if (!lengths.TryGetValue(codePoint, out var codePointLength))
            {
                codePointLength = UnicodeNormalization.Normalize(char.ConvertFromUtf32(codePoint), decomposition).Length;
                lengths.Add(codePoint, codePointLength);
            }

            length += codePointLength;
        }

        return length;
    }

    // The conversions count their work by chunks of this length
    private const int CaseConversionChunkLength = 1 << 12;

    // The ASCII characters that the conversions do not change
    private static readonly SearchValues<char> UnchangedByLowerCase = CreateAsciiSearchValues(static c => !char.IsAsciiLetterUpper(c));
    private static readonly SearchValues<char> UnchangedByUpperCase = CreateAsciiSearchValues(static c => !char.IsAsciiLetterLower(c));

    private static SearchValues<char> CreateAsciiSearchValues(Func<char, bool> predicate) => SearchValues.Create([.. Enumerable.Range(0, 0x80).Select(c => (char)c).Where(predicate)]);

    /// <summary>
    /// Converts the case of a string with the mappings of a language (SpecialCasing.txt). A long string is converted by chunks,
    /// so that the limits of the running entry are checked between them.
    /// </summary>
    public static string ConvertCase(string value, string language, bool upper)
    {
        if (value.Length <= LocaleCaseConversionChunkLength)
            return ConvertChunk(value);

        JsEngine.EnsureCurrentCanAllocate(value.Length * 2L * sizeof(char));
        var hasSigma = value.Contains('\u03A3', StringComparison.Ordinal);
        StringBuilder? builder = null;
        var start = 0;
        while (start < value.Length)
        {
            var end = Math.Min(start + LocaleCaseConversionChunkLength, value.Length);
            while (end < value.Length && !IsCaseConversionBoundary(value, end, hasSigma))
            {
                end++;
            }

            // The conversion of a character with a language costs much more than a unit of work
            JsEngine.CountCurrentWork((end - start) * 4L);
            var chunk = value[start..end];
            var converted = ConvertChunk(chunk);
            if (builder is null && !ReferenceEquals(converted, chunk))
            {
                builder = new StringBuilder(value.Length);
                builder.Append(value, 0, start);
            }

            if (builder is not null)
            {
                builder.Append(converted);
                CheckLength((long)builder.Length + (value.Length - end));
            }

            start = end;
        }

        return builder?.ToString() ?? value;

        string ConvertChunk(string text) => upper ? UnicodeCaseMapping.ToUpper(text, language) : UnicodeCaseMapping.ToLower(text, language);
    }

    private const int LocaleCaseConversionChunkLength = 1 << 14;

    /// <summary>
    /// Whether the case conversion of a string can be split at <paramref name="index"/>: no mapping of a character depends on a
    /// character of the other side. The conditions of SpecialCasing.txt read the combining marks that follow or precede a
    /// letter (the dots of the Turkish and Lithuanian i), and the letters around a capital sigma, ignoring the case-ignorable
    /// characters between them.
    /// </summary>
    private static bool IsCaseConversionBoundary(string value, int index, bool hasSigma)
    {
        var next = value[index];
        if (char.IsLowSurrogate(next) && char.IsHighSurrogate(value[index - 1]))
            return false;

        var nextCodePoint = CodePointAt(value, index, out _);
        if (nextCodePoint >= 0x80 && UnicodeProperties.GetCanonicalCombiningClass(nextCodePoint) != 0)
            return false;

        if (!hasSigma)
            return true;

        var previousCodePoint = CodePointBefore(value, index, out _);
        return previousCodePoint != 0x03A3 && nextCodePoint != 0x03A3 && !UnicodeProperties.IsCaseIgnorable(previousCodePoint) && !UnicodeProperties.IsCaseIgnorable(nextCodePoint);
    }

    /// <summary>Converts a string to lower case with the full, locale-insensitive mappings of the Unicode Character Database (including Final_Sigma).</summary>
    public static string ToLowerCase(string value)
    {
        var i = value.AsSpan().IndexOfAnyExcept(UnchangedByLowerCase);
        JsEngine.CountCurrentVectorizedWork((i < 0 ? value.Length : i) * (long)sizeof(char));
        if (i < 0)
            return value;

        // The builder, and its string
        JsEngine.EnsureCurrentCanAllocate(value.Length * 2L * sizeof(char));
        var nextCount = i + CaseConversionChunkLength;
        var builder = new StringBuilder(value.Length);
        builder.Append(value, 0, i);
        Span<int> mapping = stackalloc int[UnicodeProperties.MaxCaseMappingLength];
        while (i < value.Length)
        {
            if (i >= nextCount)
            {
                JsEngine.CountCurrentWork(CaseConversionChunkLength);
                nextCount += CaseConversionChunkLength;
            }

            var c = value[i];
            if (c < 0x80)
            {
                builder.Append(c is >= 'A' and <= 'Z' ? (char)(c + 32) : c);
                i++;
                continue;
            }

            var codePoint = CodePointAt(value, i, out var codeUnitCount);
            if (codePoint == 0x03A3)
            {
                // GREEK CAPITAL LETTER SIGMA: the only language-insensitive conditional mapping of SpecialCasing.txt
                builder.Append(IsFinalSigma(value, i) ? '\u03C2' : '\u03C3');
            }
            else if (char.IsSurrogate(c) && codeUnitCount == 1)
            {
                builder.Append(c);
            }
            else
            {
                var count = UnicodeProperties.GetLowercaseMapping(codePoint, mapping);
                AppendCodePoints(builder, mapping[..count]);
            }

            i += codeUnitCount;
        }

        CheckLength(builder.Length);
        return builder.ToString();
    }

    /// <summary>Converts a string to upper case with the full, locale-insensitive mappings of the Unicode Character Database.</summary>
    public static string ToUpperCase(string value)
    {
        var i = value.AsSpan().IndexOfAnyExcept(UnchangedByUpperCase);
        JsEngine.CountCurrentVectorizedWork((i < 0 ? value.Length : i) * (long)sizeof(char));
        if (i < 0)
            return value;

        // The builder, and its string
        JsEngine.EnsureCurrentCanAllocate(value.Length * 2L * sizeof(char));
        var nextCount = i + CaseConversionChunkLength;
        var builder = new StringBuilder(value.Length);
        builder.Append(value, 0, i);
        Span<int> mapping = stackalloc int[UnicodeProperties.MaxCaseMappingLength];
        while (i < value.Length)
        {
            if (i >= nextCount)
            {
                JsEngine.CountCurrentWork(CaseConversionChunkLength);
                nextCount += CaseConversionChunkLength;
            }

            var c = value[i];
            if (c < 0x80)
            {
                builder.Append(c is >= 'a' and <= 'z' ? (char)(c - 32) : c);
                i++;
                continue;
            }

            var codePoint = CodePointAt(value, i, out var codeUnitCount);
            if (char.IsSurrogate(c) && codeUnitCount == 1)
            {
                builder.Append(c);
            }
            else
            {
                var count = UnicodeProperties.GetUppercaseMapping(codePoint, mapping);
                AppendCodePoints(builder, mapping[..count]);
                if (count > 1 && builder.Length > JsString.MaxLength)
                {
                    ThrowInvalidLength();
                }
            }

            i += codeUnitCount;
        }

        CheckLength(builder.Length);
        return builder.ToString();
    }

    private static void AppendCodePoints(StringBuilder builder, ReadOnlySpan<int> codePoints)
    {
        foreach (var codePoint in codePoints)
        {
            AppendCodePoint(builder, codePoint);
        }
    }

    /// <summary>Appends UTF16EncodeCodePoint(codePoint).</summary>
    public static void AppendCodePoint(StringBuilder builder, int codePoint)
    {
        if (codePoint < 0x10000)
        {
            builder.Append((char)codePoint);
        }
        else
        {
            codePoint -= 0x10000;
            builder.Append((char)(0xD800 + (codePoint >> 10)));
            builder.Append((char)(0xDC00 + (codePoint & 0x3FF)));
        }
    }

    /// <summary>
    /// The Final_Sigma condition (Unicode 3.13): the sigma is preceded by a cased letter and zero or more case-ignorable
    /// characters, and it is not followed by zero or more case-ignorable characters and a cased letter. As in ICU, a
    /// character that is both cased and case-ignorable (e.g. U+0345) is case-ignorable.
    /// </summary>
    private static bool IsFinalSigma(string value, int index)
    {
        var position = index;
        var precededByCased = false;
        while (position > 0)
        {
            var codePoint = CodePointBefore(value, position, out var length);
            position -= length;
            if (IsCaseIgnorable(codePoint))
                continue;

            precededByCased = IsCased(codePoint);
            break;
        }

        if (!precededByCased)
            return false;

        position = index + 1;
        while (position < value.Length)
        {
            var codePoint = CodePointAt(value, position, out var length);
            position += length;
            if (IsCaseIgnorable(codePoint))
                continue;

            return !IsCased(codePoint);
        }

        return true;
    }

    /// <summary>Case_Ignorable (DerivedCoreProperties.txt): Word_Break is MidLetter, MidNumLet or Single_Quote, or the general category is Mn, Me, Cf, Lm or Sk.</summary>
    private static bool IsCaseIgnorable(int codePoint)
    {
        if (codePoint is 0x27 or 0x2E or 0x3A)
            return true;

        if (codePoint < 0x80)
            return codePoint == 0x5E || codePoint == 0x60;

        var category = UnicodeProperties.GetGeneralCategory(codePoint);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format or UnicodeCategory.ModifierLetter or UnicodeCategory.ModifierSymbol)
            return true;

        return UnicodeProperties.GetWordBreak(codePoint) is UnicodeWordBreak.MidLetter or UnicodeWordBreak.MidNumLet or UnicodeWordBreak.SingleQuote;
    }

    /// <summary>
    /// Cased (DerivedCoreProperties.txt): Lowercase, Uppercase or Lt. Other_Lowercase and Other_Uppercase are mostly
    /// modifier letters and marks, which are case-ignorable (and so never tested as cased); the other ones are listed here.
    /// </summary>
    private static bool IsCased(int codePoint)
    {
        var category = UnicodeProperties.GetGeneralCategory(codePoint);
        if (category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter)
            return true;

        return codePoint is 0x00AA or 0x00BA
            or (>= 0x2160 and <= 0x217F)
            or (>= 0x24B6 and <= 0x24E9)
            or (>= 0x1F130 and <= 0x1F149)
            or (>= 0x1F150 and <= 0x1F169)
            or (>= 0x1F170 and <= 0x1F189);
    }
}
