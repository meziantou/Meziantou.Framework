using System.Buffers;
using System.Collections.Frozen;
using Meziantou.Framework.UrlPatternInternal;

namespace Meziantou.Framework;

/// <summary>
/// Provides access to an embedded snapshot of the <see href="https://publicsuffix.org/list/">Public Suffix List</see>,
/// which describes the part of a domain name that is not under the control of an individual registrant.
/// </summary>
/// <remarks>
/// The list is compiled into the assembly, so no network access is performed. It is refreshed when a new version of the package is released.
/// </remarks>
public static class PublicSuffixList
{
    // A domain name can contain at most 127 labels
    private const int MaxLabelCount = 128;

    // A fully-qualified domain name can contain at most 253 characters
    private const int MaxDomainLength = 253;

    // The ASCII form of a label can contain at most 63 characters
    private const int MaxLabelLength = 63;

    // The code points that Unicode ToASCII (UTS #46) maps to a dot, and the dot itself
    private static readonly SearchValues<char> Dots = SearchValues.Create(".\u3002\uFF0E\uFF61");

    private static readonly FrozenDictionary<string, RuleEntry>.AlternateLookup<ReadOnlySpan<char>> RulesLookup = LoadRules().GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>The number of rules of the embedded list.</summary>
    public static int RuleCount => PublicSuffixRules.RuleCount;

    /// <summary>The date of the version of the embedded list.</summary>
    public static DateTimeOffset LastUpdated => new(PublicSuffixRules.LastUpdatedTicks, TimeSpan.Zero);

    /// <summary>
    /// Determines whether the domain is a public suffix, that is whether it matches a rule of the list.
    /// </summary>
    /// <remarks>Returns <see langword="false"/> for an unlisted top-level domain, even though the implicit <c>*</c> rule makes it a public suffix.</remarks>
    public static bool IsPublicSuffix(string? domain, PublicSuffixRuleSources sources = PublicSuffixRuleSources.All) => IsPublicSuffix(domain.AsSpan(), sources);

    /// <inheritdoc cref="IsPublicSuffix(string?, PublicSuffixRuleSources)"/>
    public static bool IsPublicSuffix(ReadOnlySpan<char> domain, PublicSuffixRuleSources sources = PublicSuffixRuleSources.All)
    {
        Span<char> buffer = stackalloc char[MaxDomainLength];
        Span<ushort> labelStarts = stackalloc ushort[MaxLabelCount];
        return TryDecompose(domain, sources, buffer, labelStarts, out _, out var suffixIndex, out _, out var isKnownPublicSuffix) && isKnownPublicSuffix && suffixIndex is 0;
    }

    /// <summary>
    /// Gets the public suffix (eTLD) of the domain, or <see langword="null"/> when the domain is not a valid domain name.
    /// </summary>
    /// <remarks>When the domain matches no rule, the implicit <c>*</c> rule applies and the top-level domain is returned.</remarks>
    public static string? GetPublicSuffix(string? domain, PublicSuffixRuleSources sources = PublicSuffixRuleSources.All) => GetPublicSuffix(domain.AsSpan(), sources);

    /// <inheritdoc cref="GetPublicSuffix(string?, PublicSuffixRuleSources)"/>
    public static string? GetPublicSuffix(ReadOnlySpan<char> domain, PublicSuffixRuleSources sources = PublicSuffixRuleSources.All)
    {
        Span<char> buffer = stackalloc char[MaxDomainLength];
        Span<ushort> labelStarts = stackalloc ushort[MaxLabelCount];
        if (!TryDecompose(domain, sources, buffer, labelStarts, out var normalized, out var suffixIndex, out _, out _))
            return null;

        return normalized[labelStarts[suffixIndex]..].ToString();
    }

    /// <summary>
    /// Gets the registrable domain (eTLD+1) of the domain, or <see langword="null"/> when the domain is not a valid domain name or is itself a public suffix.
    /// </summary>
    public static string? GetRegistrableDomain(string? domain, PublicSuffixRuleSources sources = PublicSuffixRuleSources.All) => GetRegistrableDomain(domain.AsSpan(), sources);

    /// <inheritdoc cref="GetRegistrableDomain(string?, PublicSuffixRuleSources)"/>
    public static string? GetRegistrableDomain(ReadOnlySpan<char> domain, PublicSuffixRuleSources sources = PublicSuffixRuleSources.All)
    {
        Span<char> buffer = stackalloc char[MaxDomainLength];
        Span<ushort> labelStarts = stackalloc ushort[MaxLabelCount];
        if (!TryDecompose(domain, sources, buffer, labelStarts, out var normalized, out var suffixIndex, out _, out _) || suffixIndex is 0)
            return null;

        return normalized[labelStarts[suffixIndex - 1]..].ToString();
    }

    /// <summary>
    /// Decomposes the domain into its public suffix, registrable domain, and subdomain.
    /// </summary>
    /// <returns><see langword="false"/> when the domain is not a valid domain name, such as an IP address.</returns>
    public static bool TryGetDomainInfo(string? domain, out DomainInfo domainInfo, PublicSuffixRuleSources sources = PublicSuffixRuleSources.All)
        => TryGetDomainInfo(domain.AsSpan(), out domainInfo, sources);

    /// <summary>
    /// Decomposes the host of the URI into its public suffix, registrable domain, and subdomain.
    /// </summary>
    /// <returns><see langword="false"/> when the URI is relative, or when its host is not a domain name, such as an IP address.</returns>
    public static bool TryGetDomainInfo(Uri uri, out DomainInfo domainInfo, PublicSuffixRuleSources sources = PublicSuffixRuleSources.All)
    {
        ArgumentNullException.ThrowIfNull(uri);

        // HostNameType throws for a relative URI
        if (!uri.IsAbsoluteUri || uri.HostNameType is not UriHostNameType.Dns)
        {
            domainInfo = default;
            return false;
        }

        return TryGetDomainInfo(uri.Host.AsSpan(), out domainInfo, sources);
    }

    /// <inheritdoc cref="TryGetDomainInfo(string?, out DomainInfo, PublicSuffixRuleSources)"/>
    public static bool TryGetDomainInfo(ReadOnlySpan<char> domain, out DomainInfo domainInfo, PublicSuffixRuleSources sources = PublicSuffixRuleSources.All)
    {
        Span<char> buffer = stackalloc char[MaxDomainLength];
        Span<ushort> labelStarts = stackalloc ushort[MaxLabelCount];
        if (!TryDecompose(domain, sources, buffer, labelStarts, out var normalizedSpan, out var suffixIndex, out var source, out var isKnownPublicSuffix))
        {
            domainInfo = default;
            return false;
        }

        var normalized = normalizedSpan.ToString();
        var publicSuffix = normalized[labelStarts[suffixIndex]..];
        string? registrableDomain = null;
        string? subdomain = null;
        if (suffixIndex > 0)
        {
            registrableDomain = normalized[labelStarts[suffixIndex - 1]..];
            if (suffixIndex > 1)
            {
                // labelStarts[i] is the index right after the dot separating it from the previous label
                subdomain = normalized[..(labelStarts[suffixIndex - 1] - 1)];
            }
        }

        domainInfo = new DomainInfo(normalized, publicSuffix, registrableDomain, subdomain, source, isKnownPublicSuffix);
        return true;
    }

    /// <summary>Validates and normalizes the domain, and finds its public suffix, without allocating for an ASCII domain.</summary>
    /// <param name="domain">The domain to decompose.</param>
    /// <param name="sources">The sections of the list to use.</param>
    /// <param name="buffer">The buffer that receives the normalized domain. It must contain at least <see cref="MaxDomainLength"/> characters.</param>
    /// <param name="labelStarts">The start index of each label in <paramref name="normalized"/>. It must contain at least <see cref="MaxLabelCount"/> items.</param>
    /// <param name="normalized">The lower-cased domain, without the trailing dot. It is a slice of <paramref name="buffer"/>.</param>
    /// <param name="suffixIndex">The index of the first label of the public suffix.</param>
    /// <param name="source">The section of the list that contains the matching rule.</param>
    /// <param name="isKnownPublicSuffix"><see langword="false"/> when the public suffix comes from the implicit <c>*</c> rule.</param>
    /// <returns><see langword="false"/> when the domain is not a valid domain name.</returns>
    private static bool TryDecompose(ReadOnlySpan<char> domain, PublicSuffixRuleSources sources, Span<char> buffer, scoped Span<ushort> labelStarts, out ReadOnlySpan<char> normalized, out int suffixIndex, out PublicSuffixRuleSources source, out bool isKnownPublicSuffix)
    {
        normalized = default;
        suffixIndex = -1;
        source = PublicSuffixRuleSources.None;
        isKnownPublicSuffix = false;

        if (sources is PublicSuffixRuleSources.None)
            return false;

        // Accept fully-qualified domain names such as "www.example.com."
        if (domain.Length > 0 && Dots.Contains(domain[^1]))
            domain = domain[..^1];

        if (domain.IsEmpty || domain.Length > MaxDomainLength)
            return false;

        // The invariant lower-casing does not change the number of UTF-16 code units
        var normalizedBuffer = buffer[..domain.ToLowerInvariant(buffer)];

        // A browser reads "example\u3002com" as "example.com"
        if (!Ascii.IsValid(normalizedBuffer))
        {
            normalizedBuffer.ReplaceAny(Dots, '.');
        }

        normalized = normalizedBuffer;

        var labelCount = GetLabelStarts(normalized, labelStarts);
        if (labelCount < 0)
            return false;

        Span<ushort> asciiLabelStarts = stackalloc ushort[MaxLabelCount];
        if (!TryGetAsciiForm(normalized, labelStarts[..labelCount], asciiLabelStarts, out var ascii))
            return false;

        if (ascii.Length > MaxDomainLength || !AreLabelLengthsValid(ascii, asciiLabelStarts[..labelCount]))
            return false;

        // Such a host is an IPv4 address or is not valid, and no top-level domain is a number. A number starts with a digit,
        // even in hexadecimal ("0x7f")
        if (char.IsAsciiDigit(ascii[asciiLabelStarts[labelCount - 1]]) && HostParser.EndsInANumber(ascii))
            return false;

        suffixIndex = FindPublicSuffixIndex(ascii, asciiLabelStarts[..labelCount], sources, out source);
        isKnownPublicSuffix = suffixIndex >= 0;
        if (!isKnownPublicSuffix)
        {
            // No rule matched, so the prevailing rule is "*"
            suffixIndex = labelCount - 1;
        }

        return true;
    }

    /// <summary>Returns the index of the first label of the public suffix, or -1 when no rule matches.</summary>
    private static int FindPublicSuffixIndex(ReadOnlySpan<char> ascii, ReadOnlySpan<ushort> asciiLabelStarts, PublicSuffixRuleSources sources, out PublicSuffixRuleSources source)
    {
        var allowIcann = (sources & PublicSuffixRuleSources.Icann) is not PublicSuffixRuleSources.None;
        var allowPrivate = (sources & PublicSuffixRuleSources.Private) is not PublicSuffixRuleSources.None;
        var labelCount = asciiLabelStarts.Length;

        var bestIndex = -1;
        var bestLabelCount = -1;
        var bestIsException = false;
        var bestSource = PublicSuffixRuleSources.None;

        void Consider(int suffixIndex, int ruleLabelCount, bool isException, PublicSuffixRuleSources ruleSource)
        {
            if (suffixIndex >= labelCount)
                return;

            if (bestIndex >= 0)
            {
                if (bestIsException != isException)
                {
                    // An exception rule takes priority over any other matching rule
                    if (bestIsException)
                        return;
                }
                else if (ruleLabelCount <= bestLabelCount)
                {
                    return;
                }
            }

            bestIndex = suffixIndex;
            bestLabelCount = ruleLabelCount;
            bestIsException = isException;
            bestSource = ruleSource;
        }

        for (var i = 0; i < labelCount; i++)
        {
            if (!RulesLookup.TryGetValue(ascii[asciiLabelStarts[i]..], out var entry))
                continue;

            var flags = entry.Flags;

            var exceptionSource = GetSource(flags, PublicSuffixRuleFlags.IcannException, PublicSuffixRuleFlags.PrivateException, allowIcann, allowPrivate);
            if (exceptionSource is not PublicSuffixRuleSources.None)
            {
                // The public suffix of an exception rule is the rule minus its leftmost label
                Consider(i + 1, labelCount - i, isException: true, exceptionSource);
            }

            var ruleSource = GetSource(flags, PublicSuffixRuleFlags.IcannRule, PublicSuffixRuleFlags.PrivateRule, allowIcann, allowPrivate);
            if (ruleSource is not PublicSuffixRuleSources.None)
            {
                Consider(i, labelCount - i, isException: false, ruleSource);
            }

            if (i > 0)
            {
                // A "*.suffix" rule makes the label before the suffix part of the public suffix
                var wildcardSource = GetSource(flags, PublicSuffixRuleFlags.IcannWildcard, PublicSuffixRuleFlags.PrivateWildcard, allowIcann, allowPrivate);
                if (wildcardSource is not PublicSuffixRuleSources.None)
                {
                    Consider(i - 1, labelCount - i + 1, isException: false, wildcardSource);
                }
            }
        }

        source = bestSource;
        return bestIndex;
    }

    private static PublicSuffixRuleSources GetSource(PublicSuffixRuleFlags flags, PublicSuffixRuleFlags icannFlag, PublicSuffixRuleFlags privateFlag, bool allowIcann, bool allowPrivate)
    {
        if (allowIcann && (flags & icannFlag) is not PublicSuffixRuleFlags.None)
            return PublicSuffixRuleSources.Icann;

        if (allowPrivate && (flags & privateFlag) is not PublicSuffixRuleFlags.None)
            return PublicSuffixRuleSources.Private;

        return PublicSuffixRuleSources.None;
    }

    private static bool TryGetAsciiForm(ReadOnlySpan<char> normalized, scoped ReadOnlySpan<ushort> labelStarts, scoped Span<ushort> asciiLabelStarts, out ReadOnlySpan<char> ascii)
    {
        if (Ascii.IsValid(normalized))
        {
            ascii = normalized;
            labelStarts.CopyTo(asciiLabelStarts);
            return true;
        }

        if (!HostParser.TryDomainToAscii(normalized.ToString(), out var result))
        {
            ascii = default;
            return false;
        }

        ascii = result;

        // The conversion must not change the number of labels
        return GetLabelStarts(ascii, asciiLabelStarts) == labelStarts.Length;
    }

    /// <summary>Returns the number of labels and their start index, or -1 when the value is not a valid domain name.</summary>
    // The ASCII form of a domain of at most 253 characters is far shorter than 65,535 characters, so a start index fits in a ushort.
    // It makes the stack buffers of the callers, which are zeroed on each call, smaller.
    private static int GetLabelStarts(ReadOnlySpan<char> value, Span<ushort> labelStarts)
    {
        var count = 0;
        var start = 0;
        for (var i = 0; i <= value.Length; i++)
        {
            if (i != value.Length && value[i] is not '.')
            {
                if (!IsValidLabelChar(value[i]))
                    return -1;

                continue;
            }

            if (i == start || count == labelStarts.Length)
                return -1;

            labelStarts[count] = (ushort)start;
            count++;
            start = i + 1;
        }

        return count;
    }

    private static bool AreLabelLengthsValid(ReadOnlySpan<char> ascii, ReadOnlySpan<ushort> labelStarts)
    {
        for (var i = 0; i < labelStarts.Length; i++)
        {
            // The label ends before the dot that precedes the next label
            var end = i + 1 < labelStarts.Length ? labelStarts[i + 1] - 1 : ascii.Length;
            if (end - labelStarts[i] > MaxLabelLength)
                return false;
        }

        return true;
    }

    // Non-ASCII characters are validated by the conversion to ASCII
    private static bool IsValidLabelChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || !Ascii.IsValid(c);

    private static FrozenDictionary<string, RuleEntry> LoadRules()
    {
        // A suffix can be the target of several rules ("foo" and "*.foo"), so the flags are merged before the entries are created
        var flagsBySuffix = new Dictionary<string, RuleEntry>(PublicSuffixRules.RuleCount, StringComparer.Ordinal);
        var entries = new RuleEntry?[(int)PublicSuffixRuleFlags.PrivateException << 1];
        AddRules(flagsBySuffix, entries, PublicSuffixRules.Icann, PublicSuffixRuleFlags.IcannRule, PublicSuffixRuleFlags.IcannWildcard, PublicSuffixRuleFlags.IcannException);
        AddRules(flagsBySuffix, entries, PublicSuffixRules.Private, PublicSuffixRuleFlags.PrivateRule, PublicSuffixRuleFlags.PrivateWildcard, PublicSuffixRuleFlags.PrivateException);
        return flagsBySuffix.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>
    /// Adds the rules of a section of the list, generated in the syntax of the list (<c>*.suffix</c> for a wildcard rule,
    /// <c>!suffix</c> for an exception rule) and separated by a space or a line break.
    /// </summary>
    private static void AddRules(Dictionary<string, RuleEntry> flagsBySuffix, RuleEntry?[] entries, ReadOnlySpan<byte> rules, PublicSuffixRuleFlags ruleFlag, PublicSuffixRuleFlags wildcardFlag, PublicSuffixRuleFlags exceptionFlag)
    {
        while (true)
        {
            var start = rules.IndexOfAnyExcept((byte)' ', (byte)'\r', (byte)'\n');
            if (start < 0)
                return;

            rules = rules[start..];
            var length = rules.IndexOfAny((byte)' ', (byte)'\r', (byte)'\n');
            if (length < 0)
            {
                length = rules.Length;
            }

            var rule = rules[..length];
            rules = rules[length..];

            PublicSuffixRuleFlags flag;
            if (rule[0] is (byte)'!')
            {
                rule = rule[1..];
                flag = exceptionFlag;
            }
            else if (rule.StartsWith("*."u8))
            {
                rule = rule[2..];
                flag = wildcardFlag;
            }
            else
            {
                flag = ruleFlag;
            }

            var suffix = Encoding.ASCII.GetString(rule);
            if (flagsBySuffix.TryGetValue(suffix, out var existing))
            {
                flag |= existing.Flags;
            }

            flagsBySuffix[suffix] = entries[(int)flag] ??= new RuleEntry(flag);
        }
    }

    /// <summary>
    /// The flags of a suffix. They are wrapped in a class because the framework ships precompiled code for the dictionaries
    /// of reference types only: a dictionary of an enum would be compiled at startup, which takes about 10 ms.
    /// </summary>
    private sealed class RuleEntry(PublicSuffixRuleFlags flags)
    {
        public PublicSuffixRuleFlags Flags { get; } = flags;
    }
}
