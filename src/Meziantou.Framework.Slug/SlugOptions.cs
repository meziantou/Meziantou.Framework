using System.Collections.Concurrent;
using System.Text.Unicode;

namespace Meziantou.Framework;

/// <summary>
/// Provides options for customizing slug generation.
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Slug.Tests/SlugTests.cs" ref:region="SlugOptions_Example" ref:dedent="true">
/// var options = new SlugOptions
/// {
///     MaximumLength = 20,
///     CasingTransformation = CasingTransformation.ToLowerCase,
/// };
/// var slug = Slug.Create("This is a text", options);
/// Assert.Equal("this-is-a-text", slug);
/// </code>
/// </example>
/// </summary>
public class SlugOptions
{
    internal static SlugOptions Default { get; } = new SlugOptions();

    /// <summary>Caches, per derived type, whether <see cref="Replace(Rune)"/> is still the one declared here.</summary>
    private static readonly ConcurrentDictionary<Type, bool> UsesDefaultReplaceByType = new();

    /// <summary>The default maximum length for generated slugs (80 characters).</summary>
    public const int DefaultMaximumLength = 80;

    /// <summary>The default separator used between words ("-").</summary>
    public const string DefaultSeparator = "-";

    /// <summary>Gets the list of allowed Unicode character ranges in the generated slug.</summary>
    /// <remarks>
    /// An <b>empty</b> list allows every character instead of none, so the slug is returned unfiltered. The list has no
    /// setter: add to it, or call <see cref="ICollection{T}.Clear"/> and then add, to change which characters are kept.
    /// Clearing it and adding nothing is what makes the generation permissive.
    /// <para>When the list is not empty, an allowed combining mark is only kept after a character that is kept too: a mark at
    /// the start of the text, or after a removed character, is removed. When the list is empty, the marks at the start of the
    /// text are kept.</para>
    /// </remarks>
    public IList<UnicodeRange> AllowedRanges { get; }

    /// <summary>
    /// Gets or sets the maximum length of the generated slug. Default is 80. A value less than or equal to zero means the slug is not truncated.
    /// </summary>
    /// <remarks>
    /// The limit applies to the returned slug and is never exceeded. A slug is only cut between characters, so it never
    /// ends with an incomplete surrogate pair, a partial <see cref="Separator"/>, or a character stripped of the combining
    /// marks that follow it. Because those units are kept whole, a slug can end up slightly shorter than the limit.
    /// <para>
    /// Truncation makes slugs lossy: two different inputs that agree up to the limit produce the same slug, as do inputs
    /// that differ only by characters this class removes. A slug is therefore never unique. Callers that key on one must
    /// enforce uniqueness themselves, and must not use it as a security boundary.
    /// </para>
    /// </remarks>
    public int MaximumLength { get; set; }

    /// <summary>Gets or sets the separator string used between words. Default is "-".</summary>
    /// <remarks>The separator should be made of characters that <see cref="IsAllowed(Rune)"/> rejects. When a separator character
    /// can also come from the input, a trailing occurrence of it is indistinguishable from a separator this class emitted.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public string Separator
    {
        get => field;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>Gets or sets the culture to use for case transformations. When null, uses invariant culture.</summary>
    /// <remarks>
    /// With a Turkish or Azerbaijani culture, the case transformation can write a letter that is outside <see cref="AllowedRanges"/>,
    /// because the ranges are checked before it. The lower case of <c>I</c> is <c>ı</c> (U+0131), so <c>ISPARTA</c> gives
    /// <c>ısparta</c>, and the upper case of <c>i</c> is <c>İ</c> (U+0130). The lower case of <c>İ</c> is <c>i</c>, so
    /// <c>İstanbul</c> gives <c>istanbul</c>. Keep <see langword="null"/> to get <c>isparta</c> and <c>istanbul</c>.
    /// <para>The culture does not change the case of the other accented letters: the lower case of <c>Î</c> is <c>î</c>, so
    /// <c>MİLLÎ</c> gives <c>milli</c>, and the upper case of <c>millî</c> gives <c>MİLLI</c>.</para>
    /// </remarks>
    public CultureInfo? Culture { get; set; }

    /// <summary>Gets or sets a value indicating whether the generated slug can end with a separator.</summary>
    public bool CanEndWithSeparator { get; set; }

    /// <summary>Gets or sets the case transformation to apply to the slug.</summary>
    public CasingTransformation CasingTransformation { get; set; }

    /// <summary>Initializes a new instance of the <see cref="SlugOptions"/> class with default settings.</summary>
    public SlugOptions()
    {
        MaximumLength = DefaultMaximumLength;
        Separator = DefaultSeparator;
        AllowedRanges = new List<UnicodeRange>
        {
            UnicodeRange.Create('a', 'z'),
            UnicodeRange.Create('A', 'Z'),
            UnicodeRange.Create('0', '9'),
        };
    }

    /// <summary>Determines whether the specified character is allowed in the slug.</summary>
    /// <param name="character">The character to check.</param>
    /// <returns><see langword="true"/> if the character is allowed; otherwise, <see langword="false"/>.</returns>
    /// <remarks>Every character is allowed when <see cref="AllowedRanges"/> is empty. The check runs on the character read from
    /// the input, before <see cref="Replace(Rune)"/> and <see cref="CasingTransformation"/> are applied to it.</remarks>
    public virtual bool IsAllowed(Rune character)
    {
        var ranges = AllowedRanges;
        if (ranges.Count == 0)
            return true;

        // Avoid the closure allocated by LINQ: this runs for every rune of the input.
        for (var i = 0; i < ranges.Count; i++)
        {
            if (IsInRange(ranges[i], character))
                return true;
        }

        return false;
    }

    private static bool IsInRange(UnicodeRange range, Rune rune)
    {
        return rune.Value >= range.FirstCodePoint && rune.Value < (range.FirstCodePoint + range.Length);
    }

    /// <summary>Replaces a rune with its transformed version based on the configured casing transformation.</summary>
    /// <param name="rune">The rune to replace.</param>
    /// <returns>The transformed string representation of the rune.</returns>
    /// <remarks>The text is decomposed, so a letter and its marks are separate runes. When <see cref="Culture"/> is Turkish or
    /// Azerbaijani, the case of <c>I</c> and <c>i</c> depends on their marks, so this method receives an accented one in its final
    /// case: <c>i</c> for <c>İ</c>, whose dot is not received, and for <c>Î</c> with <see cref="CasingTransformation.ToLowerCase"/>,
    /// and <c>I</c> for <c>î</c> with <see cref="CasingTransformation.ToUpperCase"/>.</remarks>
    public virtual string Replace(Rune rune)
    {
        return Transform(rune).ToString();
    }

    /// <summary>
    /// Applies <see cref="CasingTransformation"/> to a rune without allocating the string <see cref="Replace(Rune)"/> returns.
    /// Only used when <see cref="Replace(Rune)"/> is known not to be overridden.
    /// </summary>
    internal Rune Transform(Rune rune)
    {
        return CasingTransformation switch
        {
            CasingTransformation.ToLowerCase => Culture is null ? Rune.ToLowerInvariant(rune) : Rune.ToLower(rune, Culture),
            CasingTransformation.ToUpperCase => Culture is null ? Rune.ToUpperInvariant(rune) : Rune.ToUpper(rune, Culture),
            _ => rune,
        };
    }

    /// <summary>
    /// Gets the letter whose case is not the same with and without marks, or <see langword="null"/> when there is none. In Turkish
    /// and Azerbaijani, the lower case of <c>I</c> is <c>ı</c> but the one of <c>Î</c> is <c>î</c>, and the upper case of <c>i</c> is
    /// <c>İ</c> but the one of <c>î</c> is <c>Î</c>.
    /// </summary>
    internal Rune? LetterWithTurkicCasing
    {
        get
        {
            if (Culture is null)
                return null;

            return CasingTransformation switch
            {
                // The lower case of U+0049 (LATIN CAPITAL LETTER I) is U+0131 (LATIN SMALL LETTER DOTLESS I)
                CasingTransformation.ToLowerCase when Transform(new Rune('I')).Value is '\u0131' => new Rune('I'),

                // The upper case of U+0069 (LATIN SMALL LETTER I) is U+0130 (LATIN CAPITAL LETTER I WITH DOT ABOVE)
                CasingTransformation.ToUpperCase when Transform(new Rune('i')).Value is '\u0130' => new Rune('i'),

                _ => null,
            };
        }
    }

    /// <summary>
    /// Gets a value indicating whether <see cref="Replace(Rune)"/> still has its default implementation, in which case
    /// <see cref="Transform(Rune)"/> produces the same result without allocating a string for every rune.
    /// </summary>
    internal bool UsesDefaultReplace
    {
        get
        {
            var type = GetType();
            if (type == typeof(SlugOptions))
                return true;

            return UsesDefaultReplaceByType.GetOrAdd(type, _ =>
            {
                // Binding the delegate resolves the virtual call, so its target is the override that would run.
                // Reading the method off a delegate keeps this trimmer-friendly, unlike looking the override up
                // by name on a type that is only known at run time.
                Func<Rune, string> replace = Replace;
                return replace.Method.DeclaringType == typeof(SlugOptions);
            });
        }
    }
}
