using System.Globalization;
using System.Text;
using System.Text.Unicode;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.SlugFuzz;

#pragma warning disable MFGS0001 // Every text is normalized in invariant globalization mode, so the check passes without ICU

/// <summary>
/// <see cref="Slug.Create(string?, SlugOptions?)"/> accepts any text, returns the slug a reference implementation returns,
/// composed (normalization form C) and no longer than the maximum length.
/// </summary>
public static class SlugFuzzTargets
{
    private static readonly int[] MaximumLengths = [80, 0, 1, 2, 3, 5, 10, 255, 256, 300];

    // The last one is a combining mark, which changes the character before it
    private static readonly string[] Separators = ["-", "", "_.", "é", "́"];

    private static readonly string[] Tokens =
    [
        "-", "_.", " ", "&", "a", "Z", "0", "é", "é", "́", "̣", "ͅ", "ा", "⃝", "ệ", "ᾂ", "שּׁ", "ﬃ", "İ", "ß",
        "각", "ᄀ", "ᅡ", "ᆨ", "\U0001D160", "\U0001F600", "�", "￾", "﷐", "\uD800", "\uDC00",
    ];

    private static readonly string[] Examples =
    [
        "", "   ", "!!!", "This is a text", "TeSt:test ", "  ::  a b", "aाb", "a⃝b", "testé", "Tom & Jerry", "a-b--c",
        "Crème brûlée à la française", "Tiếng Việt", "Привет, мир", "한국어 제목", "_bÁᆨ--__a!",
        "á̂̃̄b", "!́b", "́abc", "a\U0001F600b", "a\uD800b", "\uDFFF\uD800", "My great post \uD83C", "a￾b", "a﷐b",
        string.Concat(Enumerable.Repeat("ᾂ", 100)), "e" + new string('́', 50) + "a", string.Concat(Enumerable.Repeat("été ", 100)),
    ];

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("slug-create", Create) { Seeds = GetSeeds, Dictionary = Tokens },
    ];

    /// <summary>The input is a byte of flags, a byte that selects the maximum length and the separator, then the text.</summary>
    private static void Create(ReadOnlySpan<byte> data)
    {
        var flags = FuzzInput.ReadByte(ref data);
        var limits = FuzzInput.ReadByte(ref data);
        var text = FuzzInput.ReadText(data);

        var isReplaceOverridden = (flags & 0b1000_0000) != 0;
        var options = isReplaceOverridden ? new ExpandingSlugOptions() : new SlugOptions();
        options.CasingTransformation = (flags & 0b11) switch
        {
            1 => CasingTransformation.ToLowerCase,
            2 => CasingTransformation.ToUpperCase,
            _ => CasingTransformation.PreserveCase,
        };
        options.CanEndWithSeparator = (flags & 0b100) != 0;
        options.MaximumLength = FuzzInput.Pick(MaximumLengths, (byte)(limits & 0xF));
        options.Separator = FuzzInput.Pick(Separators, (byte)(limits >> 4));
        if ((flags & 0b1000) != 0)
        {
            // Allows every character
            options.AllowedRanges.Clear();
        }
        else if ((flags & 0b1_0000) != 0)
        {
            options.AllowedRanges.Add(UnicodeRanges.CombiningDiacriticalMarks);
            options.AllowedRanges.Add(UnicodeRanges.HangulJamo);
        }

        var slug = Slug.Create(text, options);
        FuzzAssert.Equal(FuzzText.Escape(ReferenceSlug.Create(text, options)), FuzzText.Escape(slug), "The slug is not the one of the reference implementation");
        FuzzAssert.True(slug.IsNormalized(NormalizationForm.FormC), "The slug is not composed");

        // A separator that is a combining mark can prevent the marks before it from composing
        if (options.MaximumLength > 0 && options.Separator is not "́")
        {
            FuzzAssert.True(slug.Length <= options.MaximumLength, $"The slug has {slug.Length.ToString(CultureInfo.InvariantCulture)} characters, more than the maximum length");
        }
    }

    private static IEnumerable<FuzzSeed> GetSeeds()
    {
        // Default options, every character with a short limit, marks without limit, and a replacement of several characters
        (string Name, byte[] Prefix)[] prefixes = [("default", [0, 0]), ("all", [0b1001, 0x25]), ("marks", [0b1_0110, 0x31]), ("replace", [0b1000_1000, 0x01])];
        foreach (var (name, prefix) in prefixes)
        {
            for (var i = 0; i < Examples.Length; i++)
            {
                yield return FuzzSeed.FromText(name + "-" + i.ToString(CultureInfo.InvariantCulture), prefix, Examples[i]);
            }
        }
    }

    private sealed class ExpandingSlugOptions : SlugOptions
    {
        public override string Replace(Rune rune) => rune.Value switch
        {
            '&' => "and",
            '!' => "",
            _ => base.Replace(rune) + "x",
        };
    }
}
