using System.Text.Unicode;
using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public class SlugTests
{
    [Fact]
    public void ReadmeExample_Create()
    {
        #region Slug_Create
        var result = Slug.Create("This is a text");
        Assert.Equal("This-is-a-text", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_CustomOptions()
    {
        #region Slug_CustomOptions
        var options = new SlugOptions
        {
            MaximumLength = 20,
            Separator = "-",
            CanEndWithSeparator = false,
            CasingTransformation = CasingTransformation.ToLowerCase,
        };

        // AllowedRanges is read-only, so change the list in place instead of assigning a new one.
        // It already contains a-z, A-Z and 0-9, so clear it first to replace that set.
        options.AllowedRanges.Clear();
        options.AllowedRanges.Add(UnicodeRange.Create('a', 'z'));
        options.AllowedRanges.Add(UnicodeRange.Create('A', 'Z'));
        options.AllowedRanges.Add(UnicodeRange.Create('0', '9'));

        var result = Slug.Create("This is a text", options);
        Assert.Equal("this-is-a-text", result);
        #endregion
    }

    [Fact]
    public void SlugExample()
    {
        #region Slug_Example
        var slug = Slug.Create("This is a test!");
        Assert.Equal("This-is-a-test", slug);

        var lowerSlug = Slug.Create("Hello World", new SlugOptions { CasingTransformation = CasingTransformation.ToLowerCase });
        Assert.Equal("hello-world", lowerSlug);
        #endregion
    }

    [Fact]
    public void SlugOptionsExample()
    {
        #region SlugOptions_Example
        var options = new SlugOptions
        {
            MaximumLength = 20,
            CasingTransformation = CasingTransformation.ToLowerCase,
        };
        var slug = Slug.Create("This is a text", options);
        Assert.Equal("this-is-a-text", slug);
        #endregion
    }

    // Removing diacritics normalizes the text
    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Documentation_DefaultRules()
    {
        #region Slug_DefaultRules
        // Diacritics are removed
        Assert.Equal("Creme-brulee-a-la-francaise", Slug.Create("Crème brûlée à la française"));

        // Other characters become a single separator, never at the start or the end
        Assert.Equal("Hello-World-2024", Slug.Create("  Hello, World! (2024)  "));

        // Text written outside the allowed ranges gives an empty slug
        Assert.Equal("", Slug.Create("Привет, мир"));
        #endregion
    }

    [Fact]
    public void Documentation_MaximumLength()
    {
        #region Slug_MaximumLength
        var options = new SlugOptions
        {
            MaximumLength = 10,
            CasingTransformation = CasingTransformation.ToLowerCase,
        };

        // "the-quick-" is cut to 10 characters, then the trailing separator is removed
        Assert.Equal("the-quick", Slug.Create("The quick brown fox", options));

        // The slug is cut between characters, not between words
        options.MaximumLength = 12;
        Assert.Equal("the-quick-br", Slug.Create("The quick brown fox", options));
        #endregion
    }

    [Fact]
    public void Documentation_Separator()
    {
        #region Slug_Separator
        var options = new SlugOptions
        {
            Separator = "_",
            CasingTransformation = CasingTransformation.ToUpperCase,
        };
        Assert.Equal("RELEASE_NOTES_V2", Slug.Create("Release notes: v2!", options));

        options.CanEndWithSeparator = true;
        Assert.Equal("RELEASE_NOTES_V2_", Slug.Create("Release notes: v2!", options));
        #endregion
    }

    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Documentation_AllowedRanges()
    {
        #region Slug_AllowedRanges
        var options = new SlugOptions { CasingTransformation = CasingTransformation.ToLowerCase };

        // Keep Cyrillic letters in addition to a-z, A-Z and 0-9
        options.AllowedRanges.Add(UnicodeRanges.Cyrillic);
        Assert.Equal("привет-мир", Slug.Create("Привет, мир!", options));
        #endregion
    }

    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Documentation_Culture()
    {
        #region Slug_Culture
        var options = new SlugOptions
        {
            CasingTransformation = CasingTransformation.ToLowerCase,
            Culture = CultureInfo.GetCultureInfo("tr-TR"),
        };

        // In Turkish, the lower case of 'İ' is 'i', and the lower case of 'I' is 'ı' (dotless i)
        Assert.Equal("istanbul", Slug.Create("İstanbul", options));
        Assert.Equal("ısparta", Slug.Create("ISPARTA", options));

        // The invariant casing rules give 'i' for the two letters
        options.Culture = null;
        Assert.Equal("istanbul", Slug.Create("İstanbul", options));
        Assert.Equal("isparta", Slug.Create("ISPARTA", options));
        #endregion
    }

    [Fact]
    public void Documentation_CustomOptions()
    {
        #region Slug_CustomOptionsUsage
        Assert.Equal("Tom-and-Jerry", Slug.Create("Tom & Jerry", new AmpersandSlugOptions()));
        #endregion
    }

    #region Slug_CustomOptionsClass
    private sealed class AmpersandSlugOptions : SlugOptions
    {
        // Keep '&' instead of turning it into a separator...
        public override bool IsAllowed(Rune character) => character.Value is '&' || base.IsAllowed(character);

        // ...and write it as "and"
        public override string Replace(Rune rune) => rune.Value is '&' ? "and" : base.Replace(rune);
    }
    #endregion

    [Theory]
    [InlineData("a", "a")]
    [InlineData("z", "z")]
    [InlineData("A", "A")]
    [InlineData("Z", "Z")]
    [InlineData("0", "0")]
    [InlineData("9", "9")]
    [InlineData("test", "test")]
    [InlineData("TeSt", "TeSt")]
    [InlineData("teste\u0301", "teste")]
    [InlineData("TeSt test", "TeSt-test")]
    [InlineData("TeSt test ", "TeSt-test")]
    [InlineData("TeSt:test ", "TeSt-test")]
    [InlineData(" test", "test")]
    [InlineData(":test", "test")]
    [InlineData("  ::  a b", "a-b")]
    [InlineData("a\u093Eb", "ab")]
    [InlineData("a\u20DDb", "ab")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("!!!", "")]
    public void Slug_WithDefaultOptions(string text, string expected)
    {
        var slug = Slug.Create(text);
        Assert.Equal(expected, slug);
    }

    [Theory]
    [InlineData("test", "test")]
    [InlineData("TeSt", "test")]
    public void Slug_Lowercase(string text, string expected)
    {
        var options = new SlugOptions
        {
            CasingTransformation = CasingTransformation.ToLowerCase,
        };
        var slug = Slug.Create(text, options);
        Assert.Equal(expected, slug);
    }

    [Theory]
    [InlineData(1, "a")]
    [InlineData(2, "a")]
    [InlineData(3, "a\U0001F600")]
    [InlineData(4, "a\U0001F600b")]
    public void Slug_MaximumLength_DoesNotSplitSurrogatePairs(int maximumLength, string expected)
    {
        var options = new SlugOptions { MaximumLength = maximumLength };
        options.AllowedRanges.Clear();

        var slug = Slug.Create("a\U0001F600b", options);

        Assert.Equal(expected, slug);
    }

    [Theory]
    [InlineData(2, "ab")]
    [InlineData(3, "ab")]
    [InlineData(4, "ab")]
    [InlineData(5, "ab__c")]
    [InlineData(6, "ab__cd")]
    public void Slug_MaximumLength_DoesNotSplitMultiCharacterSeparator(int maximumLength, string expected)
    {
        var options = new SlugOptions { Separator = "__", MaximumLength = maximumLength };
        var slug = Slug.Create("ab cdef", options);
        Assert.Equal(expected, slug);
    }

    [Fact]
    public void Slug_MaximumLength_IsNeverExceeded()
    {
        var options = new SlugOptions { MaximumLength = 5 };
        var slug = Slug.Create("hello world this is long", options);
        Assert.Equal("hello", slug);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Slug_MaximumLength_ZeroOrNegativeMeansUnlimited(int maximumLength)
    {
        var options = new SlugOptions { MaximumLength = maximumLength };
        var slug = Slug.Create("hello world this is long", options);
        Assert.Equal("hello-world-this-is-long", slug);
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData(1, "\uAC00")]
    [InlineData(2, "\uAC00\uAC01")]
    [InlineData(3, "\uAC00\uAC01\uAC02")]
    [InlineData(4, "\uAC00\uAC01\uAC02")]
    [InlineData(5, "\uAC00\uAC01\uAC02")]
    public void Slug_MaximumLength_DoesNotSplitHangulSyllables(int maximumLength, string expected)
    {
        var options = new SlugOptions { MaximumLength = maximumLength };
        options.AllowedRanges.Clear();

        var slug = Slug.Create("\uAC00\uAC01\uAC02", options);

        Assert.Equal(expected, slug);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Slug_MaximumLength_NeverLeavesALoneHangulJamo()
    {
        string[] texts = ["\uD55C\uAD6D\uC5B4 \uC81C\uBAA9", "\uAC00\uAC01\uAC02", "a\uAC00b\uAC01", "\uD55C a \uAD6D"];
        foreach (var text in texts)
        {
            foreach (var separator in new[] { "-", "__", "" })
            {
                for (var maximumLength = 1; maximumLength <= 20; maximumLength++)
                {
                    var options = new SlugOptions { MaximumLength = maximumLength, Separator = separator };
                    options.AllowedRanges.Clear();

                    var slug = Slug.Create(text, options);

                    Assert.DoesNotContain(slug, c => c is >= '\u1100' and <= '\u11FF');
                }
            }
        }
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("!\u0301b", "b")]
    [InlineData("\u0301abc", "abc")]
    [InlineData("!\u0301", "")]
    [InlineData("\u20AC\u0301x", "x")]
    [InlineData("a\u0301b", "\u00E1b")]
    public void Slug_AllowedCombiningMark_WithNoBaseCharacter_IsDropped(string text, string expected)
    {
        var options = new SlugOptions();
        options.AllowedRanges.Add(UnicodeRange.Create('\u0300', '\u036F'));

        var slug = Slug.Create(text, options);

        Assert.Equal(expected, slug);
    }

    [Theory]
    [InlineData("\u0301a", 0, "\u0301a")]
    [InlineData("\u0301", 0, "\u0301")]
    [InlineData("\u0301 \u0301a", 0, "\u0301 \u0301a")]
    [InlineData("\u0301\u0302a", 1, "")] // The marks are only cut together
    [InlineData("\u0301\u0302a", 2, "\u0301\u0302")]
    [InlineData("\u0301\u0302a", 3, "\u0301\u0302a")]
    public void Slug_EmptyAllowedRanges_KeepsLeadingCombiningMarks(string text, int maximumLength, string expected)
    {
        var options = new SlugOptions { MaximumLength = maximumLength };
        options.AllowedRanges.Clear();

        Assert.Equal(expected, Slug.Create(text, options));
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("a\u0301", "\u00E1")]
    [InlineData("\u0301\u0327a", "\u0327\u0301a")] // In canonical order
    public void Slug_EmptyAllowedRanges_NormalizesCombiningMarks(string text, string expected)
    {
        var options = new SlugOptions { MaximumLength = 0 };
        options.AllowedRanges.Clear();

        Assert.Equal(expected, Slug.Create(text, options));
    }

    [Theory]
    [InlineData("!\u0301b", "b")]
    [InlineData("a!\u0301b", "a-b")]
    [InlineData("\u0301!\u0301b", "\u0301-b")]
    public void Slug_EmptyAllowedRanges_OverriddenIsAllowed_DropsTheMarksOfRemovedCharacters(string text, string expected)
    {
        var options = new NoExclamationMarkSlugOptions();
        options.AllowedRanges.Clear();

        Assert.Equal(expected, Slug.Create(text, options));
    }

    private sealed class NoExclamationMarkSlugOptions : SlugOptions
    {
        public override bool IsAllowed(Rune character) => character.Value is not '!' && base.IsAllowed(character);
    }

    [Fact]
    public void Slug_Separator_CannotBeSetToNull()
    {
        var options = new SlugOptions();
        Assert.Throws<ArgumentNullException>(() => options.Separator = null!);
    }

    [Fact]
    public void Slug_EmptySeparator_JoinsWords()
    {
        var options = new SlugOptions { Separator = "" };
        var slug = Slug.Create("a b", options);
        Assert.Equal("ab", slug);
    }

    [Theory]
    [InlineData("Ajax", "x", "Ajax")]
    [InlineData("version 10", "0", "version010")]
    [InlineData("ax b", "x", "axxb")]
    public void Slug_SeparatorCharacterFromTheInput_IsContentAndIsNotTrimmed(string text, string separator, string expected)
    {
        var options = new SlugOptions { Separator = separator };
        var slug = Slug.Create(text, options);
        Assert.Equal(expected, slug);
    }

    [Theory]
    [InlineData("hello-world-", "hello-world-")]
    [InlineData("end-", "end-")]
    [InlineData("a-", "a-")]
    [InlineData("wrap-up -", "wrap-up--")]
    public void Slug_AllowedSeparatorCharacter_IsKeptEvenWhenItEndsTheSlug(string text, string expected)
    {
        var options = new SlugOptions();
        options.AllowedRanges.Add(UnicodeRange.Create('-', '-'));
        var slug = Slug.Create(text, options);
        Assert.Equal(expected, slug);
    }

    [Theory]
    [InlineData("\u1100__")]
    [InlineData("_b\u00C1\u11A8--__a!")]
    public void Slug_MaximumLength_RaisingTheLimitNeverShortensTheSlug_WhenTheInputContainsTheSeparator(string text)
    {
        var previousLength = 0;
        for (var maximumLength = 1; maximumLength <= 16; maximumLength++)
        {
            var options = new SlugOptions { Separator = "__", MaximumLength = maximumLength };
            options.AllowedRanges.Clear();

            var slug = Slug.Create(text, options);

            Assert.HasCountGreaterThanOrEqual(previousLength, slug, $"limit {maximumLength} produced fewer characters than limit {maximumLength - 1}");
            previousLength = slug.Length;
        }
    }

    [Fact]
    public void Slug_CanEndWithSeparator_KeepsTrailingSeparator()
    {
        var options = new SlugOptions { CanEndWithSeparator = true };
        var slug = Slug.Create("a b ", options);
        Assert.Equal("a-b-", slug);
    }

    [Fact]
    public void Slug_Uppercase()
    {
        var options = new SlugOptions { CasingTransformation = CasingTransformation.ToUpperCase };
        var slug = Slug.Create("Hello World", options);
        Assert.Equal("HELLO-WORLD", slug);
    }

    [Fact]
    public void Slug_EmptyAllowedRanges_AllowsEveryCharacter()
    {
        var options = new SlugOptions();
        options.AllowedRanges.Clear();
        var slug = Slug.Create("a b", options);
        Assert.Equal("a b", slug);
    }

    [Fact]
    public void Slug_NullText_ReturnsNull()
    {
        Assert.Null(Slug.Create(text: null));
    }

    [Theory]
    [InlineData("a\uD800b", "a-b")]
    [InlineData("a\uDC00b", "a-b")]
    [InlineData("\uD800", "")]
    [InlineData("\uDFFF\uD800", "")]
    [InlineData("My great post \uD83C", "My-great-post")]
    [InlineData("a\uFFFEb", "a-b")]
    [InlineData("a\uFFFFb", "a-b")]
    [InlineData("a\uFDD0b", "a-b")]
    public void Slug_IllFormedText_IsAcceptedAsReplacementCharacters(string text, string expected)
    {
        var slug = Slug.Create(text);
        Assert.Equal(expected, slug);
    }

    // string.Normalize only rejects ill-formed text when ICU is available, so the substitution the separator
    // relies on does not happen in invariant globalization mode.
    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Slug_IllFormedSeparator_DoesNotThrow()
    {
        var options = new SlugOptions { Separator = "\uD800" };
        var slug = Slug.Create("a!b", options);
        Assert.Equal("a\uFFFDb", slug);
    }

    [Fact]
    public void Slug_OverriddenReplace_IsUsed()
    {
        var options = new UpperCaseVowelSlugOptions();
        var slug = Slug.Create("hello world", options);
        Assert.Equal("hEllO-wOrld", slug);
    }

    [Fact]
    public void Slug_OverriddenReplace_IsUsedWhenItReturnsMultipleCharacters()
    {
        var options = new ExpandingSlugOptions();
        var slug = Slug.Create("ab c", options);
        Assert.Equal("aabb-cc", slug);
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(2, "aa")]
    [InlineData(3, "aa")]
    [InlineData(4, "aabb")]
    [InlineData(5, "aabb")]
    [InlineData(6, "aabb")]
    [InlineData(7, "aabb-cc")]
    [InlineData(8, "aabb-cc")]
    public void Slug_OverriddenReplace_IsNeverSplitByMaximumLength(int maximumLength, string expected)
    {
        var options = new ExpandingSlugOptions { MaximumLength = maximumLength };
        var slug = Slug.Create("ab c", options);
        Assert.Equal(expected, slug);
    }

    [Fact]
    public void Slug_OverriddenIsAllowed_IsUsed()
    {
        var options = new NoVowelSlugOptions();
        var slug = Slug.Create("hello world", options);
        Assert.Equal("h-ll-w-rld", slug);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Slug_Culture_IsUsedForCasing()
    {
        var options = new SlugOptions
        {
            CasingTransformation = CasingTransformation.ToLowerCase,
            Culture = CultureInfo.GetCultureInfo("tr-TR"),
        };
        var slug = Slug.Create("II", options);
        Assert.Equal("\u0131\u0131", slug);
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("\u0130stanbul", "istanbul")]
    [InlineData("I\u0307stanbul", "istanbul")]
    [InlineData("\u0130\u0130 \u0130", "ii-i")]
    [InlineData("D\u0130YARBAKIR", "diyarbak\u0131r")]
    [InlineData("\u0130\u0301a", "ia")]
    [InlineData("I\u0323\u0307a", "ia")]
    [InlineData("I\u0328\u0323\u0307a", "ia")]
    [InlineData("I\u0331\u0307a", "ia")] // The macron below does not separate the letter from its dot
    [InlineData("I\u0305\u0307a", "\u0131a")] // The overline does: this is not the letter U+0130
    [InlineData("I\u0331a", "\u0131a")] // No letter is made of I and a macron below
    [InlineData("M\u0130LL\u00CE", "milli")]
    [InlineData("I\u0301\u0307a", "ia")]
    [InlineData("I\u0323a", "ia")]
    [InlineData("I\u0307", "i")]
    [InlineData("I a\u0307", "\u0131-a")]
    public void Slug_TurkicCulture_LowerCaseOfDottedCapitalI(string text, string expected)
    {
        foreach (var cultureName in new[] { "tr-TR", "tr", "az-Latn-AZ" })
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            Assert.Equal(expected, Slug.Create(text, new SlugOptions { CasingTransformation = CasingTransformation.ToLowerCase, Culture = culture }));
            Assert.Equal(expected, Slug.Create(text, new BaseReplaceSlugOptions { CasingTransformation = CasingTransformation.ToLowerCase, Culture = culture }));
        }
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("\u0130a", "ia")]
    [InlineData("I\u0307\u0307a", "i\u0307a")]
    [InlineData("\u0130\u0301a", "\u00EDa")]
    [InlineData("I\u0323\u0307a", "\u1ECBa")]
    [InlineData("I\u0301\u0307a", "\u00ED\u0307a")]
    [InlineData("I\u0305\u0307a", "\u0131\u0305\u0307a")]
    [InlineData("I\u0327\u0328a", "\u0131\u0327\u0328a")] // The cedilla separates the letter from the ogonek
    [InlineData("M\u0130LL\u00CE", "mill\u00EE")]
    [InlineData("a\u0307I", "\u0227\u0131")]
    public void Slug_TurkicCulture_LowerCaseOfDottedCapitalI_KeepsTheOtherMarks(string text, string expected)
    {
        var options = new SlugOptions { CasingTransformation = CasingTransformation.ToLowerCase, Culture = CultureInfo.GetCultureInfo("tr-TR") };
        options.AllowedRanges.Clear();

        Assert.Equal(expected, Slug.Create(text, options));
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("tr-TR", CasingTransformation.PreserveCase, "\u0130")]
    [InlineData("tr-TR", CasingTransformation.ToUpperCase, "\u0130")]
    [InlineData("en-US", CasingTransformation.ToLowerCase, "i\u0307")]
    [InlineData(null, CasingTransformation.ToLowerCase, "i\u0307")]
    public void Slug_DottedCapitalI_KeepsItsDotWithTheOtherOptions(string? cultureName, CasingTransformation casingTransformation, string expected)
    {
        var options = new SlugOptions
        {
            CasingTransformation = casingTransformation,
            Culture = cultureName is null ? null : CultureInfo.GetCultureInfo(cultureName),
        };
        options.AllowedRanges.Clear();

        Assert.Equal(expected, Slug.Create("\u0130", options));
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("istanbul \u0131sparta", "\u0130STANBUL-SPARTA", "\u0130STANBUL ISPARTA")]
    [InlineData("mill\u00EE", "M\u0130LLI", "M\u0130LL\u00CE")]
    [InlineData("i\u0331a", "\u0130A", "\u0130\u0331A")]
    public void Slug_TurkicCulture_UpperCaseOfI(string text, string expected, string expectedWithEveryCharacter)
    {
        var options = new SlugOptions { CasingTransformation = CasingTransformation.ToUpperCase, Culture = CultureInfo.GetCultureInfo("tr-TR") };
        Assert.Equal(expected, Slug.Create(text, options));

        options.AllowedRanges.Clear();
        Assert.Equal(expectedWithEveryCharacter.Normalize(NormalizationForm.FormC), Slug.Create(text, options));
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("tr-TR")]
    [InlineData("az-Latn-AZ")]
    public void Slug_TurkicCulture_AccentedIHasTheCaseOfTheComposedLetter(string cultureName)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var lowerCase = new SlugOptions { CasingTransformation = CasingTransformation.ToLowerCase, Culture = culture };
        lowerCase.AllowedRanges.Clear();
        var upperCase = new SlugOptions { CasingTransformation = CasingTransformation.ToUpperCase, Culture = culture };
        upperCase.AllowedRanges.Clear();

        var count = 0;
        for (var c = '\u00C0'; c <= '\u1EFF'; c++)
        {
            var text = c.ToString();
            if (text.Normalize(NormalizationForm.FormD)[0] is not ('I' or 'i') || !text.IsNormalized(NormalizationForm.FormC))
                continue;

            Assert.Equal(text.ToLower(culture), Slug.Create(text, lowerCase));
            Assert.Equal(text.ToUpper(culture), Slug.Create(text, upperCase));
            count++;
        }

        Assert.Equal(31, count);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Slug_TurkicCulture_OverriddenReplace_ReceivesAnAllowedLetter()
    {
        var culture = CultureInfo.GetCultureInfo("tr-TR");
        Assert.Equal("istanbul-milli", Slug.Create("\u0130stanbul M\u0130LL\u00CE", new InvariantLowerCaseSlugOptions { CasingTransformation = CasingTransformation.ToLowerCase, Culture = culture }));
    }

    private sealed class BaseReplaceSlugOptions : SlugOptions
    {
        public override string Replace(Rune rune) => base.Replace(rune);
    }

    private sealed class InvariantLowerCaseSlugOptions : SlugOptions
    {
        public override string Replace(Rune rune) => rune.ToString().ToLowerInvariant();
    }

    [Fact]
    public void Slug_Replace_DefaultImplementationAppliesCasing()
    {
        var options = new SlugOptions { CasingTransformation = CasingTransformation.ToUpperCase };
        Assert.Equal("A", options.Replace(new Rune('a')));
    }

    [Fact]
    public void Slug_LongText_Unlimited_IsNotTruncated()
    {
        var options = new SlugOptions { MaximumLength = 0 };
        var slug = Slug.Create(string.Join(' ', Enumerable.Repeat("word", 200)), options);
        Assert.Equal(string.Join('-', Enumerable.Repeat("word", 200)), slug);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Slug_LongAccentedText_Unlimited_IsComposed()
    {
        var text = string.Concat(Enumerable.Repeat("été ", 200));
        Assert.Equal(string.Join('-', Enumerable.Repeat("ete", 200)), Slug.Create(text, new SlugOptions { MaximumLength = 0 }));

        var options = new SlugOptions { MaximumLength = 0 };
        options.AllowedRanges.Clear();
        Assert.Equal(text, Slug.Create(text, options));
    }

    // U+1F82 decomposes into 4 characters, the largest growth of any character
    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(5000)]
    public void Slug_TextThatGrowsFourTimesWhenDecomposed(int count)
    {
        var options = new SlugOptions { MaximumLength = 0 };
        options.AllowedRanges.Clear();

        var text = new string('ᾂ', count);
        Assert.Equal(text, Slug.Create(text, options));
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData(100, 0)]
    [InlineData(101, 101)]
    [InlineData(102, 102)]
    public void Slug_MaximumLength_CharacterWithManyCombiningMarks(int maximumLength, int expectedLength)
    {
        var options = new SlugOptions { MaximumLength = maximumLength };
        options.AllowedRanges.Clear();

        // "e" composes with the first mark only, so the character has 101 characters once composed
        var slug = Slug.Create("e" + new string('́', 101) + "b", options);

        Assert.Equal(("é" + new string('́', 100) + "b")[..expectedLength], slug);
    }

    [Fact]
    public void Slug_OverriddenReplace_LongerThanTheText()
    {
        var options = new ExpandingSlugOptions { MaximumLength = 0 };
        var slug = Slug.Create(new string('a', 200), options);
        Assert.Equal(new string('a', 400), slug);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Slug_OverriddenReplace_IllFormedText_IsReplaced()
    {
        var slug = Slug.Create("ab", new IllFormedSlugOptions());
        Assert.Equal("��", slug);
    }

    private sealed class IllFormedSlugOptions : SlugOptions
    {
        public override string Replace(Rune rune) => "\uD800";
    }
    private sealed class UpperCaseVowelSlugOptions : SlugOptions
    {
        public override string Replace(Rune rune)
        {
            return "aeiou".Contains(rune.ToString(), StringComparison.Ordinal) ? rune.ToString().ToUpperInvariant() : base.Replace(rune);
        }
    }

    private sealed class ExpandingSlugOptions : SlugOptions
    {
        public override string Replace(Rune rune)
        {
            return new string((char)rune.Value, count: 2);
        }
    }

    [Theory]
    [InlineData(CasingTransformation.PreserveCase)]
    [InlineData(CasingTransformation.ToLowerCase)]
    [InlineData(CasingTransformation.ToUpperCase)]
    public void Slug_SubclassNotOverridingReplace_MatchesTheBaseClass(CasingTransformation casingTransformation)
    {
        string[] texts = ["Hello World", "Caf\u00E9 cr\u00E8me br\u00FBl\u00E9e", "a\U0001F600b", "TeSt:test ", "!!!"];
        foreach (var text in texts)
        {
            foreach (var maximumLength in new[] { 0, 1, 3, 8, 80 })
            {
                var expected = Slug.Create(text, new SlugOptions { CasingTransformation = casingTransformation, MaximumLength = maximumLength });
                var actual = Slug.Create(text, new PassThroughSlugOptions { CasingTransformation = casingTransformation, MaximumLength = maximumLength });
                Assert.Equal(expected, actual);
            }
        }
    }

    private sealed class PassThroughSlugOptions : SlugOptions
    {
        public override bool IsAllowed(Rune character)
        {
            return base.IsAllowed(character);
        }
    }

    private sealed class NoVowelSlugOptions : SlugOptions
    {
        public override bool IsAllowed(Rune character)
        {
            return base.IsAllowed(character) && !"aeiou".Contains(character.ToString(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData(1, "\u00E9")]
    [InlineData(2, "\u00E9\u00E9")]
    [InlineData(3, "\u00E9\u00E9\u00E9")]
    [InlineData(5, "\u00E9\u00E9\u00E9\u00E9")]
    [InlineData(9, "\u00E9\u00E9\u00E9\u00E9")]
    public void Slug_MaximumLength_AppliesToTheComposedSlug(int maximumLength, string expected)
    {
        var options = new SlugOptions { MaximumLength = maximumLength };
        options.AllowedRanges.Clear();

        var slug = Slug.Create("\u00E9\u00E9\u00E9\u00E9", options);

        Assert.Equal(expected, slug);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Slug_MaximumLength_FillsTheLimitWhenComposingFreesRoom()
    {
        var options = new SlugOptions { MaximumLength = 17 };
        options.AllowedRanges.Clear();

        var slug = Slug.Create("caf\u00E9 cr\u00E8me br\u00FBl\u00E9e", options);

        Assert.Equal("caf\u00E9 cr\u00E8me br\u00FBl\u00E9e", slug);
        Assert.HasCount(17, slug);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Slug_MaximumLength_NeverStripsCombiningMarksFromTheLastCharacter()
    {
        var options = new SlugOptions { MaximumLength = 4 };
        options.AllowedRanges.Clear();

        var slug = Slug.Create("\u00E9\u00E9\u00E9\u00E9\u00E9", options);

        Assert.DoesNotContain('e', slug);
        Assert.Equal("\u00E9\u00E9\u00E9\u00E9", slug);
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("\u00E9\u00E9\u00E9\u00E9", "\u00E9\u00E9\u00E9\u00E9")]
    [InlineData("caf\u00E9 cr\u00E8me br\u00FBl\u00E9e", "caf\u00E9 cr\u00E8me br\u00FBl\u00E9e")]
    [InlineData("\uAC00\uAC01\uAC02", "\uAC00\uAC01\uAC02")]
    [InlineData("a\u0301\u0302\u0303\u0304b", "\u00E1\u0302\u0303\u0304b")]
    [InlineData("  \u00E9 \u00E9  ", "  \u00E9 \u00E9  ")]
    [InlineData("\U0001F600\u00E9\U0001F600", "\U0001F600\u00E9\U0001F600")]
    [InlineData("Ti\u1EBFng Vi\u1EC7t", "Ti\u1EBFng Vi\u1EC7t")]
    [InlineData("a-b--c", "a-b--c")]
    public void Slug_MaximumLength_Unlimited_KeepsEveryAllowedCharacter(string text, string expected)
    {
        var options = new SlugOptions { MaximumLength = 0 };
        options.AllowedRanges.Clear();

        var slug = Slug.Create(text, options);

        Assert.Equal(expected, slug);
    }

    [Fact]
    public void Slug_MaximumLength_Properties_WithoutNormalization()
    {
        // Normalization is a no-op under InvariantGlobalization, so these inputs keep the limit logic covered in
        // both modes. The cases that depend on composing are in Slug_MaximumLength_Properties.
        string[] texts = ["hello world this is long", "a-b--c", "a  b", "!!!", "A", "ab cdef"];

        foreach (var text in texts)
        {
            foreach (var separator in new[] { "-", "__", "" })
            {
                foreach (var canEndWithSeparator in new[] { true, false })
                {
                    SlugOptions CreateOptions(int maximumLength)
                        => new() { MaximumLength = maximumLength, Separator = separator, CanEndWithSeparator = canEndWithSeparator };

                    var context = $"[{text}] separator '{separator}' canEndWithSeparator={canEndWithSeparator}";
                    var unlimited = Slug.Create(text, CreateOptions(0));
                    var previous = "";

                    for (var maximumLength = 1; maximumLength <= 24; maximumLength++)
                    {
                        var slug = Slug.Create(text, CreateOptions(maximumLength));

                        Assert.HasCountLessThanOrEqual(maximumLength, slug, $"{context} with limit {maximumLength} exceeded the limit");
                        Assert.StartsWith(previous, slug, message: $"{context}: limit {maximumLength} does not extend the slug from limit {maximumLength - 1}");

                        if (maximumLength >= unlimited.Length)
                        {
                            Assert.Equal(unlimited, slug);
                        }

                        previous = slug;
                    }
                }
            }
        }
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Slug_MaximumLength_Properties()
    {
        string[] texts =
        [
            "\u00E9\u00E9\u00E9\u00E9",
            "caf\u00E9 cr\u00E8me br\u00FBl\u00E9e",
            "\uAC00\uAC01\uAC02",
            "a\u0301\u0302\u0303\u0304b",
            "  \u00E9 \u00E9  ",
            "\U0001F600\u00E9\U0001F600",
            "Ti\u1EBFng Vi\u1EC7t",
            "a-b--c",
            "_b\u00C1\u11A8--__a!",
        ];

        foreach (var text in texts)
        {
            foreach (var separator in new[] { "-", "__", "" })
            {
                foreach (var clearAllowedRanges in new[] { true, false })
                {
                    foreach (var canEndWithSeparator in new[] { true, false })
                    {
                        SlugOptions CreateOptions(int maximumLength)
                        {
                            var options = new SlugOptions { MaximumLength = maximumLength, Separator = separator, CanEndWithSeparator = canEndWithSeparator };
                            if (clearAllowedRanges)
                            {
                                options.AllowedRanges.Clear();
                            }

                            return options;
                        }

                        var context = $"[{text}] separator '{separator}' cleared={clearAllowedRanges} canEndWithSeparator={canEndWithSeparator}";
                        var unlimited = Slug.Create(text, CreateOptions(0));
                        var previous = "";

                        for (var maximumLength = 1; maximumLength <= 24; maximumLength++)
                        {
                            var slug = Slug.Create(text, CreateOptions(maximumLength));

                            Assert.HasCountLessThanOrEqual(maximumLength, slug, $"{context} with limit {maximumLength} exceeded the limit");
                            Assert.Equal(slug, slug.Normalize(NormalizationForm.FormC));

                            // Raising the limit only ever appends, so the shorter slug is a prefix of the longer one.
                            Assert.StartsWith(previous, slug, message: $"{context}: limit {maximumLength} does not extend the slug from limit {maximumLength - 1}");

                            // A limit that can hold the whole slug produces exactly it, so truncation is the only
                            // thing the limit ever does.
                            if (maximumLength >= unlimited.Length)
                            {
                                Assert.Equal(unlimited, slug);
                            }

                            previous = slug;
                        }
                    }
                }
            }
        }
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Slug_MaximumLength_IsFilled_NotMerelyRespected()
    {
        string[] texts =
        [
            "\u00E9\u00E9\u00E9\u00E9\u00E9\u00E9",
            "\u1EC7\u1EC7\u1EC7\u1EC7",
            "Ti\u1EBFng Vi\u1EC7t",
            "\uAC00\uAC01\uAC02",
            "caf\u00E9 cr\u00E8me br\u00FBl\u00E9e",
        ];

        foreach (var text in texts)
        {
            for (var maximumLength = 1; maximumLength <= 20; maximumLength++)
            {
                var options = new SlugOptions { MaximumLength = maximumLength };
                options.AllowedRanges.Clear();

                var slug = Slug.Create(text, options);

                // The longest prefix of the input whose composed form still fits the limit.
                var longestThatFits = "";
                for (var take = 1; take <= text.Length; take++)
                {
                    var candidate = text[..take].Normalize(NormalizationForm.FormC);
                    if (candidate.Length > maximumLength)
                        break;

                    longestThatFits = candidate;
                }

                Assert.HasCountLessThanOrEqual(maximumLength, slug, $"[{text}] with limit {maximumLength} exceeded the limit");
                Assert.Equal(longestThatFits, slug);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_LongRunOfMarks_IsLinear(bool allowsMarks)
    {
        Assert.True(ThreadCpuStopwatch.IsLinear(Measure, 25_000, TimeSpan.FromMilliseconds(100), out var message), message);

        TimeSpan Measure(int count)
        {
            // The marks are in the opposite of the canonical order
            var text = "a" + string.Concat(Enumerable.Repeat("\u0301\u0327", count / 2));
            var stopwatch = ThreadCpuStopwatch.StartNew();
            var options = new SlugOptions { MaximumLength = allowsMarks ? 0 : 80 };
            if (allowsMarks)
            {
                options.AllowedRanges.Clear();
            }

            var slug = Slug.Create(text, options);
            var elapsed = stopwatch.Elapsed;
            Assert.HasCountGreaterThanOrEqual(allowsMarks ? count - 1 : 1, slug);
            return elapsed;
        }
    }

    [Fact]
    public void Create_LongRunOfMarks_IsNormalized()
    {
        var options = new SlugOptions { MaximumLength = 0 };
        options.AllowedRanges.Clear();
        foreach (var marks in new[] { "\u0301\u0327", "\u0344\u0F73\u0323", "\U0001E8D0\u0345\u0334\u20DD\u0301", "\u0301\u05B0\u3099" })
        {
            var text = "e" + string.Concat(Enumerable.Repeat(marks, 100)) + "e\u0301";
            Assert.Equal(text.Normalize(NormalizationForm.FormD).Normalize(NormalizationForm.FormC), Slug.Create(text, options));
        }
    }
}
