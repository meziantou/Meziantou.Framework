using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.PdfRendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the emojis printed to PDF: each character of the input adds an emoji, a part of an emoji sequence or a letter,
/// or starts a paragraph with another style. Whether an emoji is shown with a font or drawn as an image, its text is extracted.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int PdfEmojiMaxLength = 40;

    // (the characters of the font; the last ones are parts of sequences)
    private static readonly string[] PdfEmojiTexts =
    [
        "\U0001F600", "\U0001F308", "\U0001F680", "\U0001F44D", "\U0001F468", "\U0001F469", "\U0001F467", "\u2764", "\U0001F3F3", "\U0001F3F4",
        "\U0001F44D\U0001F3FD", "\U0001F468\u200D\U0001F469\u200D\U0001F467", "\U0001F469\u200D\U0001F680", "\U0001F3F3\uFE0F\u200D\U0001F308",
        "\u2764\uFE0F", "\U0001F3FD", "\uFE0F", "\u200D", " ", "a", "fi",
    ];

    private const int PdfEmojiFirstPart = 15;
    private const int PdfEmojiFirstText = 18;
    private const char PdfEmojiShadowStyle = '5';

    private static readonly string[] PdfEmojiStyles =
    [
        "", "font-weight: bold", "font-style: italic", "opacity: 0.5", "color: rgb(0 0 0 / 0.5)", "text-shadow: 2px 2px red", "letter-spacing: 3px", "font-size: 60px",
        "transform: rotate(10deg)", "filter: grayscale(1)",
    ];

    private static readonly byte[] PdfEmojiFont = ReadPdfEmojiFont();

    private static string[] PdfEmojiTokens => [.. Enumerable.Range(0, PdfEmojiTexts.Length).Select(static i => ((char)('a' + i)).ToString()), .. Enumerable.Range(0, PdfEmojiStyles.Length).Select(static i => ((char)('0' + i)).ToString())];

    [FuzzTarget("webplatform-pdf-emoji")]
    [FuzzSeedSource(nameof(GetPdfEmojiSeeds))]
    [FuzzDictionary(nameof(PdfEmojiTokens))]
    public static void PdfEmoji(string input)
    {
        if (input.Length > PdfEmojiMaxLength)
        {
            input = input[..PdfEmojiMaxLength];
        }

        // (each paragraph is a stacking context: they are painted in their order, as the ones with an opacity or a filter)
        var html = new StringBuilder("<!DOCTYPE html><style>@page { size: 600px 800px; margin: 10px } @font-face { font-family: ColorEmoji; src: url(/emoji.ttf) } p { font: 20px/1.2 sans-serif, ColorEmoji; margin: 0; position: relative; z-index: 0 }</style><p>");
        var expected = new StringBuilder();
        var isAfterEmoji = false;
        var isShadowed = false;
        foreach (var c in input)
        {
            if (c is >= '0' and <= '9')
            {
                isAfterEmoji = false;
                isShadowed = c == PdfEmojiShadowStyle;
                html.Append("</p><p style='").Append(PdfEmojiStyles[c - '0']).Append("'>");
            }
            else if (c >= 'a' && c - 'a' < PdfEmojiTexts.Length)
            {
                // A modifier after a letter is in the grapheme of the letter, whose glyphs are then those of two fonts: its text
                // is not extracted as it is
                var index = c - 'a';
                if (index is >= PdfEmojiFirstPart and < PdfEmojiFirstText && !isAfterEmoji)
                    continue;

                // The shadow of the letters is a text too, and is extracted. The shadow of an emoji is an image.
                if (index >= PdfEmojiFirstText && isShadowed)
                    continue;

                isAfterEmoji = index < PdfEmojiFirstText;
                html.Append(PdfEmojiTexts[index]);
                expected.Append(PdfEmojiTexts[index]);
            }
        }

        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            TimeProvider = FrozenTimeProvider.Instance,
            DocumentLoader = PdfEmojiFontLoader.Instance,
            RenderingBackend = new ImagingRenderingBackend(new ImagingRenderingBackendOptions { MaxDegreeOfParallelism = 1 }),
        });
        context.Navigate("https://example.com/", _ => html.ToString());
        context.EventLoop.RunUntilIdle();

        var bytes = context.PrintToPdf().ToByteArray();
        FuzzAssert.True(bytes.AsSpan().SequenceEqual(context.PrintToPdf().ToByteArray()), $"Printing the document again gives another file: {html}");

        // The spaces depend on the places of the glyphs, and a joiner or a variation selector that changes no glyph has no place
        var text = string.Concat(PdfDocument.Open(bytes).Pages.Select(page => page.ExtractText()));
        FuzzAssert.Equal(GetVisible(expected.ToString()), GetVisible(text), $"The text extracted is not the text printed: {html}");

        static string GetVisible(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c) && c is not ('\u200D' or '\uFE0F')));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPdfEmojiSeeds()
    {
        yield return ("one", "tsa"u8.ToArray());
        yield return ("line", "asbsc"u8.ToArray());
        yield return ("sequences", "kslsmsnso"u8.ToArray());
        yield return ("adjacent-sequences", "klmn"u8.ToArray());
        yield return ("two-texts", "hoin"u8.ToArray());
        yield return ("styles", "a1a2a3a4a5a6a7a8a9a"u8.ToArray());
        yield return ("modifiers", "dpaqbr"u8.ToArray());
        yield return ("mixed", "tatsub"u8.ToArray());
    }

    private static byte[] ReadPdfEmojiFont()
    {
        using var stream = typeof(WebPlatformFuzzTargets).Assembly.GetManifestResourceStream("PdfEmoji/Noto-COLRv1.subset.ttf")!;
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return data.ToArray();
    }

    private sealed class PdfEmojiFontLoader : DocumentLoader
    {
        public static PdfEmojiFontLoader Instance { get; } = new();

        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult<DocumentResource?>(new DocumentResource(PdfEmojiFont) { Headers = [new("Content-Type", "font/ttf")] });
    }
}
