using System.Globalization;
using System.Xml;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.VectorGraphics.Fuzz;

public static partial class VectorGraphicsFuzzTargets
{
    private static string[] FontFiles => ["LiberationSans-Regular.woff2", "LiberationSans-Bold.woff2", "LiberationMono-Regular.woff2", "NotoSansThai-Regular.ttf"];

    private static string[] FontFileTokens => ["wOF2", "wOFF", "OTTO", "true", "ttcf", "\0\u0001\0\0", "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "glyf", "loca", "CFF ", "GSUB", "GPOS", "fvar"];

    private static string[] FontFamilyTokens => ["Liberation Sans", "liberation mono", "Noto Sans Thai", ",", "\"", "'", "\\", " ", "serif", "monospace", "<", "&", "]]>", "ส", "ั", "中", "\U0001F600", "‍", "️", "́", "a", "i"];

    private static readonly Lazy<SceneFontCollection> Fonts = new(() => new SceneFontCollection(FontFiles.SelectMany(file => SceneFontFace.Load(ReadResource(file)))));

    // A measurer that measured the texts of the previous inputs, and keeps what their shaping computed from the faces
    private static readonly Lazy<FontFaceTextMeasurer> SharedMeasurer = new(() => new FontFaceTextMeasurer(Fonts.Value));

    private static byte[] ReadResource(string name)
    {
        using var stream = FuzzResources.Open(typeof(VectorGraphicsFuzzTargets).Assembly, name);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>
    /// <see cref="SceneFontFace.Load(ReadOnlySpan{byte})"/> gives the faces of a font file, numbered in order and keeping
    /// the bytes of the file, or throws a <see cref="FontException"/>.
    /// </summary>
    [FuzzTarget("vectorgraphics-fontface", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetFontFaceSeeds))]
    [FuzzDictionary(nameof(FontFileTokens))]
    internal static void FontFaceTarget(ReadOnlySpan<byte> data)
    {
        IReadOnlyList<SceneFontFace> faces;
        try
        {
            faces = SceneFontFace.Load(data);
        }
        catch (FontException)
        {
            return;
        }

        FuzzAssert.True(faces.Count > 0, "A font file has no face");
        for (var i = 0; i < faces.Count; i++)
        {
            FuzzAssert.Equal(i, faces[i].Index, "The faces are not numbered in order");
            FuzzAssert.True(faces[i].Data.Span.SequenceEqual(data), "A face does not keep the bytes of the file");
            FuzzAssert.True(faces[i].Weight is >= 1 and <= 1000, $"The weight {faces[i].Weight} is out of range");
            FuzzAssert.True(faces[i].FamilyName is not null, "A face has no family name");
        }
    }

    /// <summary>
    /// The input is a byte of options (bold, italic, embedded fonts, size), the family of the text up to a NUL byte, and the
    /// text. The fonts resolve the family to a face of the collection, the faces of the other families follow it once each,
    /// and a family the collection does not have resolves to the default one. The width of a text is the sum of the widths
    /// of its runs, each measured with its face alone; a measurer with a family measures the texts that name none with it.
    /// A measurer that measured the texts of the previous inputs measures a text, spaced or not, as a new one does.
    /// The SVG of a scene that uses the family is a well-formed document and is deterministic.
    /// </summary>
    [FuzzTarget("vectorgraphics-fonts")]
    [FuzzSeedSource(nameof(GetFontsSeeds))]
    [FuzzDictionary(nameof(FontFamilyTokens))]
    internal static void FontsTarget(byte options, ReadOnlySpan<byte> data)
    {
        var family = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var text = FuzzText.Decode(data);
        var fonts = Fonts.Value;
        var font = new SceneFont(1 + (options >> 3), Weight: (options & 1) != 0 ? 100 * (1 + ((options >> 3) % 9)) : SceneFont.NormalWeight, Italic: (options & 2) != 0, Family: family);

        var faces = fonts.GetFaces(font);
        FuzzAssert.True(ReferenceEquals(fonts.GetFace(font), faces[0]), "GetFace is not the first face of GetFaces");
        FuzzAssert.Equal(fonts.Families.Count, faces.Count, "GetFaces does not have one face per family");
        FuzzAssert.Equal(fonts.Families.Count, faces.Select(face => face.FamilyName).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "GetFaces has a family twice");
        FuzzAssert.True(faces.All(face => fonts.Faces.Contains(face)), "GetFaces returned a face of another collection");
        // The names of a list are its words: a family none of them can name resolves to the default family. A name with
        // escapes can name any family (CSS escapes, such as \20 for a space), so it is not checked
        var words = string.Join(' ', family.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (!family.Contains('\\', StringComparison.Ordinal) && !fonts.Families.Any(name => words.Contains(name, StringComparison.OrdinalIgnoreCase)))
        {
            FuzzAssert.Equal(fonts.DefaultFamily, faces[0].FamilyName, $"The unknown family {FuzzAssert.Format(family)} does not resolve to the default family");
        }

        var measurer = new FontFaceTextMeasurer(fonts);
        var metrics = measurer.Measure(text, font);
        FuzzAssert.True(double.IsFinite(metrics.Width) && metrics.Width >= 0, $"The width {metrics.Width} is not a finite positive number");
        FuzzAssert.True(metrics.Ascent >= 0 && metrics.Descent >= 0 && double.IsFinite(metrics.Height), "The ascent or the descent is negative");
        FuzzAssert.Equal(metrics, SharedMeasurer.Value.Measure(text, font), "A measurer that measured other texts measures differently");
        var spacing = 1 + (options >> 6);
        FuzzAssert.Equal(new FontFaceTextMeasurer(fonts).Measure(text, font, spacing, spacing), SharedMeasurer.Value.Measure(text, font, spacing, spacing), "A measurer that measured other texts measures a spaced text differently");

        var expected = 0.0;
        var position = 0;
        // The measurer and the renderers draw each tab and each line break as a space
        var line = TextPlacement.NormalizeWhiteSpace(text);
        foreach (var run in fonts.GetRuns(line, font))
        {
            FuzzAssert.Equal(position, run.Start, "The runs do not cover the text in order");
            position += run.Length;
            FuzzAssert.True(run.Length > 0, "A run is empty");
            FuzzAssert.True(faces.Contains(run.Face), "A run is drawn with a face that does not draw the text");
            expected += new FontFaceTextMeasurer(new SceneFontCollection(run.Face)).Measure(line.Substring(run.Start, run.Length), font with { Family = null }).Width;
        }

        FuzzAssert.Equal(line.Length, position, "The runs do not cover the text");
        FuzzAssert.True(Math.Abs(expected - metrics.Width) <= 1e-9 * (1 + expected), $"The width {metrics.Width} is not the sum {expected} of the widths of the runs");
        if (family.Length > 0)
        {
            FuzzAssert.Equal(metrics, measurer.WithFontFamily(family).Measure(text, font with { Family = null }), "WithFontFamily does not measure with the family");
        }

        var scene = new Scene(100, 100, measurer.FontFamily) { Fonts = fonts };
        scene.Root.Add(new SceneText(0, 50, text, font, SceneColor.Black));
        scene.Root.Add(new SceneText(0, 80, text, font with { Family = null }, SceneColor.Black));
        var svgOptions = new SvgRenderOptions { EmbedFonts = (options & 4) != 0 };
        var svg = SvgSceneRenderer.Render(scene, svgOptions);
        FuzzAssert.Equal(svg, SvgSceneRenderer.Render(scene, svgOptions), "Rendering the scene twice gives different outputs");
        try
        {
            var document = new XmlDocument { XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document.Load(reader);
        }
        catch (XmlException exception)
        {
            FuzzAssert.Fail($"The SVG is not well-formed: {exception.Message}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFontFaceSeeds()
    {
        foreach (var file in FontFiles)
        {
            var bytes = ReadResource(file);
            yield return ("font-" + Path.GetFileNameWithoutExtension(file), bytes);
            yield return ("truncated-" + Path.GetFileNameWithoutExtension(file), bytes[..(bytes.Length / 2)]);
        }

        yield return ("empty", Array.Empty<byte>());
        yield return FuzzSeed.FromText("text", "not a font");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFontsSeeds()
    {
        (byte Options, string Family, string Text)[] seeds =
        [
            (10 << 3, "", "The quick brown fox"),
            ((12 << 3) | 1, "Liberation Mono", "var x = 1;"),
            ((20 << 3) | 2 | 4, "'Unknown', \"liberation mono\", monospace", "code"),
            (16 << 3, "Noto Sans Thai", "ab สวัสดี"),
            ((8 << 3) | 4, "Arial, sans-serif", "中文 \U0001F600 é ש"),
            (5 << 3, "\"</style><x>&amp;\"", "<tag> & \"quotes\""),
            (0, "Liberation Sans", ""),
        ];
        for (var i = 0; i < seeds.Length; i++)
        {
            yield return FuzzSeed.FromText("fonts-" + i.ToString(CultureInfo.InvariantCulture), [seeds[i].Options, .. FuzzText.Encode(seeds[i].Family), 0], seeds[i].Text);
        }

        // The texts the unit tests measure
        var source = FuzzResources.ReadText(typeof(VectorGraphicsFuzzTargets).Assembly, "TextMeasurerTests.cs");
        var index = 0;
        foreach (System.Text.RegularExpressions.Match match in StringLiteral().Matches(source))
        {
            yield return FuzzSeed.FromText("test-" + index.ToString(CultureInfo.InvariantCulture), [(byte)((12 << 3) | (index & 3)), .. "Liberation Mono"u8, 0], Unescape(match.Groups["value"].Value));
            index++;
        }
    }
}
