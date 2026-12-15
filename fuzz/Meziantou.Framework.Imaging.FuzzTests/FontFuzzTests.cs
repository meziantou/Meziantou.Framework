using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.TestHarness;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.TestHarness.Pixels;
using Meziantou.Framework.Imaging.TestHarness.Streams;
using Meziantou.Framework.Imaging.Tests;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.FuzzTests;

/// <summary>
/// Deterministic, bounded mutation fuzzing of fonts: every font of the corpus (TrueType and CFF outlines, collections,
/// WOFF and WOFF2 containers) is mutated, anywhere (<see cref="FuzzMutator"/>) or inside one of its tables so that the
/// table directory still leads to it, then loaded and read: names, metrics, character map, advances and outlines. A font
/// is untrusted input: loading it and decoding a glyph may only fail with the documented exceptions, a decoded outline
/// is made of well-formed contours with coordinates in range, and nothing hangs. The budget is set by
/// <see cref="FuzzSettings"/>.
/// </summary>
public sealed class FontFuzzTests
{
    // Small enough for a glyph that expands without end to be stopped quickly, large enough for the glyphs of the corpus.
    private static readonly FontLoadOptions Options = new()
    {
        // The bitmaps without colors of a font are read like its other tables.
        UseEmbeddedBitmaps = true,
        Configuration = new ImageConfiguration
        {
            Limits = new ImageResourceLimits { MaxFontBytes = 16 * 1024 * 1024, MaxGlyphComplexity = 50_000, MaxLiveAllocationBytes = 64 * 1024 * 1024 },
        },
    };

    // The same limits, with the outlines of the glyphs that have bitmaps without colors.
    private static readonly FontLoadOptions OptionsWithoutBitmaps = new() { UseEmbeddedBitmaps = false, Configuration = Options.Configuration };

    // Characters of the fonts of the corpus (with pairs that kern, ligatures, marks to compose and to attach, a
    // fraction), a character none of them has, a line break and a variation selector.
    private const string SampleText = "AVo fi\u00C9B\uFE00 e\u0301\u0302 ffl To. 1\u20442\n\u65E5\u306E \U0001F600";

    // The characters of the tests of the suites, each twice, and the feature their lookups belong to.
    private const string SuiteText = "\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u0012\u0013\u0011\u0014";
    private static readonly ShapingFeature[] SuiteFeatures = [new("test")];

    private static readonly SolidBrush TextBrush = new(new Rgba32(10, 20, 30, 200));
    private static readonly LinearGradientBrush ColorGradient = new(new PointD(0, 0), new PointD(60, 40), [new GradientStop(0, new Rgba32(255, 0, 0)), new GradientStop(1, new Rgba32(0, 0, 255, 80))]);
    private static readonly VectorPath ColorPath = new VectorPathBuilder().MoveTo(4, 40).QuadraticBezierTo(30, -10, 60, 30).Build();
    private static readonly Pen TextPen = new(new SolidBrush(new Rgba32(200, 100, 0)), 1.5);

    [Fact]
    public void MutatedFontsFailOnlyWithDocumentedErrors()
    {
        var seeds = GetSeeds();
        var spliceSources = seeds.Select(seed => seed.Data).ToList();
        var random = new FuzzRandom(FuzzSettings.Seed ^ FuzzSeeds.GetGroupSalt("font"));
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        var outcomes = new Dictionary<string, int>(StringComparer.Ordinal);
        var stopwatch = Stopwatch.StartNew();
        var slowest = TimeSpan.Zero;
        var executed = 0;
        var decodedGlyphs = 0L;
        var rejectedGlyphs = 0L;

        // The unchanged seeds first, then the mutations.
        for (var iteration = -seeds.Count; iteration < FuzzSettings.Iterations; iteration++)
        {
            if (FuzzSettings.Duration is { } budget && stopwatch.Elapsed > budget)
                break;

            var seed = seeds[(iteration + seeds.Count) % seeds.Count];
            var name = iteration < 0 ? seed.Id : $"{seed.Id} mutation {iteration}";
            var input = iteration < 0 ? seed.Data : random.Chance(60) ? MutateTable(random, seed.Data) : FuzzMutator.Mutate(random, seed.Data, spliceSources);

            var started = stopwatch.Elapsed;
            var failure = RunWithWatchdog(input, out var result);
            var elapsed = stopwatch.Elapsed - started;
            slowest = elapsed > slowest ? elapsed : slowest;
            executed++;
            outcomes[result.Outcome] = outcomes.GetValueOrDefault(result.Outcome) + 1;
            decodedGlyphs += result.DecodedGlyphs;
            rejectedGlyphs += result.RejectedGlyphs;
            // Every font of the corpus is read without error; a few fonts of the suites use formats that are not
            // supported, which is said with the documented exception.
            if (iteration < 0 && (failure is not null || (seed.Id.StartsWith("fonts/", StringComparison.Ordinal) && (result.Outcome != "loaded" || result.RejectedGlyphs != 0))))
            {
                Assert.Fail($"The font {seed.Id} of the corpus is not read without error: {failure?.Message ?? result.Outcome}");
            }

            if (failure is null || failures.ContainsKey(failure.Signature))
                continue;

            failures[failure.Signature] = Report(name, input, failure);
            if (failures.Count >= 4)
                break;
        }

        TestContext.Current.TestOutputHelper?.WriteLine(FormattableString.Invariant(
            $"font: {executed} fonts ({seeds.Count} seeds, base seed {FuzzSettings.Seed}) in {stopwatch.Elapsed.TotalSeconds:F1} s, slowest {slowest.TotalMilliseconds:F0} ms; {decodedGlyphs} glyphs decoded, {rejectedGlyphs} rejected; outcomes: {string.Join(", ", outcomes.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key}={pair.Value}"))}"));

        if (failures.Count > 0)
            Assert.Fail($"{failures.Count} distinct fuzz failure(s):{Environment.NewLine}{string.Join(Environment.NewLine + Environment.NewLine, failures.Values)}");

        // The campaign must reach the tables and the glyphs, not only the rejection of the table directory.
        if (FuzzSettings.Duration is null && FuzzSettings.Iterations >= FuzzSettings.DefaultIterations)
        {
            Assert.True(outcomes.GetValueOrDefault("loaded") > seeds.Count + (executed / 10), "Too few mutated fonts were loaded.");
            Assert.True(outcomes.GetValueOrDefault(nameof(InvalidImageContentException)) > 0, "No mutated font was rejected as invalid.");
            Assert.True(rejectedGlyphs > 0, "No glyph of a mutated font was rejected.");
            Assert.True(decodedGlyphs > 10_000, "Too few glyphs of mutated fonts were decoded.");
        }
    }

    [Fact]
    public void OracleReportsUndocumentedExceptionsAndMalformedOutlines()
    {
        // The self-test of the oracle: a font of the corpus passes, and a deliberate defect is reported with its signature.
        var seed = GetSeeds()[0].Data;
        Assert.Null(Check(seed, out var result));
        Assert.Equal("loaded", result.Outcome);
        Assert.True(result.DecodedGlyphs > 0);
        Assert.Null(Check([1, 2, 3], out result));
        Assert.Equal(nameof(UnknownImageFormatException), result.Outcome);

        var sink = new CheckingSink();
        sink.MoveTo(0, 0);
        sink.LineTo(1, 1);
        Assert.Equal("an outline ends inside a contour", sink.Finish());
        sink = new CheckingSink();
        sink.LineTo(1, 1);
        Assert.Equal("a segment is outside a contour", sink.Finish());
        sink = new CheckingSink();
        sink.MoveTo(0, double.NaN);
        sink.Close();
        Assert.Equal("a coordinate is out of range", sink.Finish());
        sink = new CheckingSink();
        sink.MoveTo(0, 0);
        sink.QuadraticTo(1, 1, 2, 0);
        sink.CubicTo(1, 1, 2, 2, 0, 0);
        sink.Close();
        Assert.Null(sink.Finish());
        Assert.StartsWith("exception:load:System.InvalidOperationException:", FuzzFailure.FromException("load", new InvalidOperationException()).Signature, StringComparison.Ordinal);
    }

    [Fact]
    public void MutatedAfmFilesFailOnlyWithDocumentedErrors()
    {
        // The AFM files of the 14 standard fonts, mutated byte by byte or line by line (lines removed, repeated, moved,
        // cut, and values replaced by edge cases), so that the mutations reach the sections and the values.
        // The AFM files of the 14 standard fonts, whose metrics Meziantou.Framework.Fonts embeds (the project embeds the files)
        var seeds = AfmFontMetrics.StandardFontNames.Select(name => new FuzzSeed("standard-fonts/" + name + ".afm", ReadStandardFontFile(name + ".afm"))).ToList();
        Assert.HasCount(14, seeds);
        var spliceSources = seeds.Select(seed => seed.Data).ToList();
        var random = new FuzzRandom(FuzzSettings.Seed ^ FuzzSeeds.GetGroupSalt("afm"));
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        var outcomes = new Dictionary<string, int>(StringComparer.Ordinal);
        var stopwatch = Stopwatch.StartNew();
        var executed = 0;
        for (var iteration = -seeds.Count; iteration < FuzzSettings.Iterations; iteration++)
        {
            if (FuzzSettings.Duration is { } budget && stopwatch.Elapsed > budget)
                break;

            var seed = seeds[(iteration + seeds.Count) % seeds.Count];
            var name = iteration < 0 ? seed.Id : $"{seed.Id} mutation {iteration}";
            var input = iteration < 0 ? seed.Data : random.Chance(60) ? MutateAfmLines(random, seed.Data) : FuzzMutator.Mutate(random, seed.Data, spliceSources);
            var failure = CheckAfmWithWatchdog(input, out var outcome);
            executed++;
            outcomes[outcome] = outcomes.GetValueOrDefault(outcome) + 1;
            if (iteration < 0 && (failure is not null || outcome != "loaded"))
            {
                Assert.Fail($"The AFM file {seed.Id} is not read without error: {failure?.Message ?? outcome}");
            }

            if (failure is null || failures.ContainsKey(failure.Signature))
                continue;

            var minimized = failure.Signature == "property:hang" ? input : FuzzMinimizer.Minimize(input, failure.Signature, candidate => CheckAfmWithWatchdog(candidate, out _));
            var path = TestArtifacts.GetDirectory("fuzz-afm") / (TestArtifacts.SanitizeFileName(failure.Signature)[..Math.Min(80, TestArtifacts.SanitizeFileName(failure.Signature).Length)] + ".afm");
            File.WriteAllBytes(path, minimized);
            failures[failure.Signature] = $"[{failure.Signature}] {name} ({input.Length} bytes, minimized to {minimized.Length} bytes: {path}){Environment.NewLine}{failure.Message}";
            if (failures.Count >= 4)
                break;
        }

        TestContext.Current.TestOutputHelper?.WriteLine(FormattableString.Invariant(
            $"afm: {executed} files ({seeds.Count} seeds, base seed {FuzzSettings.Seed}) in {stopwatch.Elapsed.TotalSeconds:F1} s; outcomes: {string.Join(", ", outcomes.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key}={pair.Value}"))}"));

        if (failures.Count > 0)
            Assert.Fail($"{failures.Count} distinct fuzz failure(s):{Environment.NewLine}{string.Join(Environment.NewLine + Environment.NewLine, failures.Values)}");

        // The campaign must reach the values, not only the rejection of the first line.
        if (FuzzSettings.Duration is null && FuzzSettings.Iterations >= FuzzSettings.DefaultIterations)
        {
            Assert.True(outcomes.GetValueOrDefault("loaded") > seeds.Count + (executed / 10), "Too few mutated AFM files were loaded.");
            Assert.True(outcomes.GetValueOrDefault(nameof(InvalidFontException)) > executed / 10, "Too few mutated AFM files were rejected as invalid.");
        }
    }

    private static readonly string[] AfmEdgeTokens =
    [
        "", "0", "-1", "-0", "1.5", ".5", "-.", "1e30", "1e-30", "16777217", "NaN", "Infinity", "2147483648", "-2147483649",
        "<>", "<0>", "<FFFFFFFF>", "<7FFFFFFF>", "<zz>", ";", ";;", "true", "false", "C", "N", "L", "StartCharMetrics",
        "EndCharMetrics", "StartKernData", "EndKernData", "StartKernPairs1", "EndKernPairs", "StartTrackKern", "EndTrackKern",
        "StartComposites", "EndComposites", "StartDirection", "EndDirection", "EndFontMetrics", "StartMasterFontMetrics",
    ];

    private static readonly string[] AfmEdgeLines =
    [
        "StartDirection 2", "EndDirection", "MetricsSets 2", "StartKernData", "EndKernData", "StartKernPairs1 2", "EndKernPairs",
        "StartTrackKern 1", "TrackKern -1 72 -1 6 0", "EndTrackKern", "StartComposites 1", "CC Aacute 2 ; PCC A 0 0 ; PCC acute 194 214 ;",
        "EndComposites", "KPH <41> <56> -70 0", "CH <41> ; W 1 2 ; W1 3 4 ; VV 5 6 ; N A ;", "VVector 500 880", "CharWidth 600 0", "EndFontMetrics",
    ];

    // Mutates the lines of an AFM file, which the byte mutations rarely keep readable up to the values.
    private static byte[] ReadStandardFontFile(string fileName)
    {
        using var stream = typeof(FontFuzzTests).Assembly.GetManifestResourceStream("StandardFonts/" + fileName) ?? throw new InvalidOperationException("The file " + fileName + " is not embedded");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static byte[] MutateAfmLines(FuzzRandom random, byte[] data)
    {
        var lines = Encoding.Latin1.GetString(data).Split("\r\n").ToList();
        var count = random.Next(1, 5);
        for (var i = 0; i < count && lines.Count > 1; i++)
        {
            var index = random.Next(1, lines.Count);
            switch (random.Next(6))
            {
                case 0:
                    lines.RemoveAt(index);
                    break;

                case 1:
                    lines.Insert(index, lines[random.Next(lines.Count)]);
                    break;

                case 2:
                    (lines[index], lines[random.Next(1, lines.Count)]) = (lines[random.Next(1, lines.Count)], lines[index]);
                    break;

                case 3:
                    lines[index] = lines[index][..random.Next(lines[index].Length + 1)];
                    break;

                case 4:
                    lines.Insert(index, random.Pick(AfmEdgeLines));
                    break;

                default:
                    var tokens = lines[index].Split(' ');
                    tokens[random.Next(tokens.Length)] = random.Pick(AfmEdgeTokens);
                    lines[index] = string.Join(' ', tokens);
                    break;
            }
        }

        return Encoding.Latin1.GetBytes(string.Join(random.Chance(80) ? "\r\n" : random.Pick(["\n", "\r", "\r\n\r\n", "\t\n"]), lines));
    }

    [Fact]
    public void MutatedSvgGlyphsFailOnlyWithDocumentedErrors()
    {
        // The documents of the SVG table of a font, mutated as text (with the tokens of SVG), compressed or not, then laid
        // out and drawn: the renderer of the SVG glyphs reads untrusted XML, paths, transformations, paints and images.
        var seeds = SvgSeedDocuments.Select((document, index) => new FuzzSeed("svg/" + index.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(document))).ToList();
        var spliceSources = seeds.Select(seed => seed.Data).ToList();
        var random = new FuzzRandom(FuzzSettings.Seed ^ FuzzSeeds.GetGroupSalt("svg-glyphs"));
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        var outcomes = new Dictionary<string, int>(StringComparer.Ordinal);
        var stopwatch = Stopwatch.StartNew();
        var executed = 0;
        var iterations = Math.Max(FuzzSettings.Iterations / 3, seeds.Count);
        for (var iteration = -seeds.Count; iteration < iterations; iteration++)
        {
            if (FuzzSettings.Duration is { } budget && stopwatch.Elapsed > budget)
                break;

            var seed = seeds[(iteration + seeds.Count) % seeds.Count];
            var name = iteration < 0 ? seed.Id : $"{seed.Id} mutation {iteration}";
            var input = iteration < 0 ? seed.Data : MutateSvgDocument(random, seed.Data, spliceSources);
            var failure = CheckSvgWithWatchdog(input, out var outcome);
            executed++;
            outcomes[outcome] = outcomes.GetValueOrDefault(outcome) + 1;
            if (iteration < 0 && (failure is not null || outcome != "drawn"))
            {
                Assert.Fail($"The SVG document {seed.Id} is not drawn without error: {failure?.Message ?? outcome}");
            }

            if (failure is null || failures.ContainsKey(failure.Signature))
                continue;

            var minimized = failure.Signature == "property:hang" ? input : FuzzMinimizer.Minimize(input, failure.Signature, candidate => CheckSvgWithWatchdog(candidate, out _));
            var path = TestArtifacts.GetDirectory("fuzz-svg-glyphs") / (TestArtifacts.SanitizeFileName(failure.Signature)[..Math.Min(80, TestArtifacts.SanitizeFileName(failure.Signature).Length)] + ".svg");
            File.WriteAllBytes(path, minimized);
            failures[failure.Signature] = $"[{failure.Signature}] {name} ({input.Length} bytes, minimized to {minimized.Length} bytes: {path}){Environment.NewLine}{failure.Message}";
            if (failures.Count >= 4)
                break;
        }

        TestContext.Current.TestOutputHelper?.WriteLine(FormattableString.Invariant(
            $"svg-glyphs: {executed} documents ({seeds.Count} seeds, base seed {FuzzSettings.Seed}) in {stopwatch.Elapsed.TotalSeconds:F1} s; outcomes: {string.Join(", ", outcomes.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key}={pair.Value}"))}"));

        if (failures.Count > 0)
            Assert.Fail($"{failures.Count} distinct fuzz failure(s):{Environment.NewLine}{string.Join(Environment.NewLine + Environment.NewLine, failures.Values)}");

        // The campaign must reach the drawing, not only the rejection of the font.
        if (FuzzSettings.Duration is null && FuzzSettings.Iterations >= FuzzSettings.DefaultIterations)
        {
            Assert.True(outcomes.GetValueOrDefault("drawn") > executed / 2, "Too few mutated SVG glyphs were drawn.");
        }
    }

    // The documents of the unit tests, and the features of the renderer: gradients, clips, uses, symbols, strokes, images
    private static readonly string[] SvgSeedDocuments =
    [
        """<svg version="1.1" xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink"><defs><rect id="half" x="64" y="0" width="384" height="256"/><linearGradient id="fade" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="#000"/><stop offset="100%" style="stop-color: rgb(0, 0, 255)"/></linearGradient></defs><g id="glyph2" fill="red"><rect x="128" y="-768" width="768" height="768"/><rect x="384" y="-512" width="256" height="256" fill="var(--color0, black)"/></g><g id="glyph3" transform="translate(0,-512)"><use xlink:href="#half" fill="var(--color1, yellow)"/><use xlink:href="#half" y="256" style="fill: url(#missing) #00ffff"/></g><path id="glyph4" d="M0 0V-512H512V0Z" fill="url(#fade)"/></svg>""",
        """<svg xmlns="http://www.w3.org/2000/svg" id="glyph2" viewBox="0 1024 1024 1024" preserveAspectRatio="xMinYMax slice"><clipPath id="left" transform="rotate(10 512 512)"><rect x="0" y="0" width="384" height="4096"/><circle cx="512" cy="512" r="100" clip-rule="evenodd"/></clipPath><rect x="0" y="192" width="768" height="1024" rx="32" fill="#0000ff" clip-path="url(#left)" opacity="0.5"/></svg>""",
        """<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink"><defs><radialGradient id="r" cx="50%" cy="50%" r="50%" fx="10%" fy="90%" spreadMethod="reflect" gradientTransform="skewX(20) scale(1.5)"><stop offset="0.2" stop-color="gold" stop-opacity="0.5"/><stop offset="0.1" stop-color="navy"/></radialGradient><radialGradient id="r2" xlink:href="#r" gradientUnits="userSpaceOnUse" r="300"/><symbol id="s"><ellipse cx="200" cy="-200" rx="150" ry="80" fill="url(#r2)"/></symbol></defs><g id="glyph2"><use xlink:href="#s" x="10"/><polyline points="0,0 100,-100 200,0 300" fill="none" stroke="url(#r)" stroke-width="40" stroke-dasharray="20 10" stroke-linecap="round" stroke-linejoin="bevel"/><polygon points="0,-800 500,-800 250,-400" fill-rule="evenodd" fill="currentColor" stroke="red" stroke-opacity="0.5" stroke-miterlimit="2"/><line x1="0" y1="0" x2="1000" y2="-1000" stroke="context-stroke"/></g></svg>""",
        """<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="2048" height="1024"><g id="glyph2" transform="matrix(1 0 0.2 1 0 0) translate(0 -800)"><image id="img" x="0" y="0" width="500" height="300" preserveAspectRatio="xMidYMid meet" xlink:href="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg=="/><g id="loop"><use xlink:href="#loop"/><use xlink:href="#glyph2"/></g><text>A</text><switch><rect width="10" height="10"/></switch></g></svg>""",
    ];

    // The markup of SVG the mutations insert: elements, attributes and values the renderer reads
    private static readonly string[] SvgTokens =
    [
        "<g>", "</g>", "<use href=\"#glyph2\"/>", "<use href=\"#img\"/>", "<use xlink:href=\"#loop\"/>", "<rect width=\"1e9\" height=\"-1\"/>", "<path d=\"M0 0L1e30 1e30Z\"/>",
        "transform=\"scale(0)\"", "transform=\"rotate(1e300)\"", "transform=\"skewX(90)\"", "fill=\"url(#r)\"", "stroke-width=\"1e308\"", "opacity=\"NaN\"",
        "clip-path=\"url(#left)\"", "viewBox=\"0 0 0 0\"", "r=\"-5\"", "offset=\"200%\"", "var(--color99)", "&#x1F600;", "<!DOCTYPE svg [<!ENTITY a \"&a;\">]>", "&a;",
        "\x1F\x8B\x08",
    ];

    private static byte[] MutateSvgDocument(FuzzRandom random, byte[] seed, List<byte[]> spliceSources)
    {
        if (!random.Chance(50))
            return FuzzMutator.Mutate(random, seed, spliceSources);

        // A token of SVG inserted at a random place, or the document truncated
        var text = Encoding.UTF8.GetString(seed);
        var position = random.Next(text.Length + 1);
        text = random.Chance(10) ? text[..position] : text.Insert(position, SvgTokens[random.Next(SvgTokens.Length)]);
        return Encoding.UTF8.GetBytes(text);
    }

    private static FuzzFailure? CheckSvgWithWatchdog(byte[] input, out string outcome)
    {
        var caseOutcome = "?";
        var task = Task.Run(() =>
        {
            var failure = CheckSvg(input, out var checkOutcome);
            caseOutcome = checkOutcome;
            return failure;
        });
        if (!task.Wait(FuzzSettings.CaseTimeout))
        {
            outcome = "hang";
            return FuzzFailure.Property("hang", $"The SVG glyph was not drawn within {FuzzSettings.CaseTimeout.TotalSeconds} s (infinite loop or unbounded work).");
        }

        outcome = caseOutcome;
        return task.Result;
    }

    private static readonly Lazy<SortedDictionary<uint, byte[]>> SvgBaseTables = new(() =>
    {
        var face = Font.Load(File.ReadAllBytes(FixtureRoot.GetDirectory() / "fonts" / "synthetic" / "boxes.ttf")).Face;
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in face.TableTags)
        {
            if (face.TryGetTable(tag, out var table))
            {
                tables[tag] = table.ToArray();
            }
        }

        // Two palettes, for the colors of the palette the documents use
        tables[FontTags.Cpal] = [0, 0, 0, 2, 0, 2, 0, 4, 0, 0, 0, 16, 0, 0, 0, 2, 255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 255, 255, 255, 255, 0];
        return tables;
    });

    // Lays out and draws the glyphs of a font whose SVG table has the document for A, B, C and D (ranges [2, 3] and
    // [4, 5]), as it is or compressed: only the documented exceptions may escape, and the box of the text is finite.
    private static FuzzFailure? CheckSvg(byte[] document, out string outcome)
    {
        outcome = "?";
        var compressed = document.Length > 0 && document[0] % 2 == 0 ? Gzip(document) : document;
        var table = new byte[10 + 2 + 24 + document.Length + compressed.Length];
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(2), 10);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(10), 2);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(14), 3);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(16), 26);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(20), (uint)document.Length);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(24), 4);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(26), 5);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(28), 26 + (uint)document.Length);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(32), (uint)compressed.Length);
        document.CopyTo(table, 36);
        compressed.CopyTo(table, 36 + document.Length);
        var tables = new SortedDictionary<uint, byte[]>(SvgBaseTables.Value) { [FontTags.Svg] = table };

        Font font;
        try
        {
            font = Font.Load(FontSubsetter.WriteSfnt(FontTags.TrueType, tables), Options);
        }
        catch (Exception exception)
        {
            return FuzzFailure.FromException("svg-load", exception);
        }

        TextLayout layout;
        try
        {
            layout = TextLayout.Create("ABCD", new TextStyle(font, 11.5) { ColorPaletteIndex = document.Length & 1 }, new TextLayoutOptions { MaxWidth = 60 });
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException)
        {
            outcome = exception.GetType().Name;
            return null;
        }
        catch (Exception exception)
        {
            return FuzzFailure.FromException("svg-layout", exception);
        }

        if (!double.IsFinite(layout.InkBounds.Width) || !double.IsFinite(layout.InkBounds.Height))
            return FuzzFailure.Property("svg-bounds", $"The layout of SVG glyphs has the ink bounds {layout.InkBounds}.");

        try
        {
            using var image = new Image<Rgba32>(64, 48);
            image.Draw((layout, font, TextBrush), static (canvas, state) =>
            {
                canvas.FillText(state.TextBrush, state.layout, new PointD(0.5, 1.25));
                canvas.Transform(AffineTransform.CreateRotation(30), state, static (canvas, state) => canvas.FillGlyphs(state.TextBrush, state.font, 23, [new PositionedGlyph(2, new PointD(10, 30)), new PositionedGlyph(4, new PointD(30, 30))]));
            });
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException)
        {
            outcome = exception.GetType().Name;
            return null;
        }
        catch (Exception exception)
        {
            return FuzzFailure.FromException("svg-draw", exception);
        }

        outcome = "drawn";
        return null;
    }

    private static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    private static FuzzFailure? CheckAfmWithWatchdog(byte[] input, out string outcome)
    {
        var caseOutcome = "?";
        var task = Task.Run(() =>
        {
            var failure = CheckAfm(input, out var checkOutcome);
            caseOutcome = checkOutcome;
            return failure;
        });
        if (!task.Wait(FuzzSettings.CaseTimeout))
        {
            outcome = "hang";
            return FuzzFailure.Property("hang", $"The AFM file was not read within {FuzzSettings.CaseTimeout.TotalSeconds} s (infinite loop or unbounded work).");
        }

        outcome = caseOutcome;
        return task.Result;
    }

    // Reads an AFM file and every value of it: only the documented exceptions may escape, every number is in range, and the
    // text and the stream of the file give what its bytes give.
    private static FuzzFailure? CheckAfm(byte[] input, out string outcome)
    {
        var limits = new FontResourceLimits { MaxEncodedBytes = 1024 * 1024 };
        var (metrics, loaded, failure) = LoadAfm("load", () => AfmFontMetrics.Load(input, limits));
        if (failure is not null)
        {
            outcome = "exception";
            return failure;
        }

        // The bytes above 127 are ISO-8859-1 characters
        var (_, parsed, parseFailure) = LoadAfm("parse", () => AfmFontMetrics.Parse(Encoding.Latin1.GetString(input)));
        if (parseFailure is not null)
        {
            outcome = "exception";
            return parseFailure;
        }

        var (_, streamed, streamFailure) = LoadAfm("load-stream", () =>
        {
            using var stream = new TestInputStream(input) { Seekable = (input.Length & 1) is 0, MaxBytesPerRead = 1 + (input.Length % 13) };
            return AfmFontMetrics.Load(stream, limits);
        });
        if (streamFailure is not null)
        {
            outcome = "exception";
            return streamFailure;
        }

        outcome = metrics is null ? loaded : "loaded";
        if (parsed != loaded)
            return FuzzFailure.Property("afm-parse-load", $"The text of the file and its bytes differ: {Difference(parsed, loaded)}.");

        if (streamed != loaded)
            return FuzzFailure.Property("afm-stream-load", $"The stream of the file and its bytes differ: {Difference(streamed, loaded)}.");

        if (metrics is null)
            return null;

        try
        {
            List<double> values = [metrics.CapHeight ?? 0, metrics.XHeight ?? 0, metrics.Ascender ?? 0, metrics.Descender ?? 0, metrics.StdHW ?? 0, metrics.StdVW ?? 0];
            foreach (var direction in (ReadOnlySpan<AfmWritingDirection?>)[metrics.Horizontal, metrics.Vertical])
            {
                values.AddRange([direction?.UnderlinePosition ?? 0, direction?.UnderlineThickness ?? 0, direction?.ItalicAngle ?? 0, direction?.CharWidth?.X ?? 0, direction?.CharWidth?.Y ?? 0]);
            }

            foreach (var character in metrics.CharacterMetrics)
            {
                var width = metrics.GetWidth(character);
                var verticalWidth = metrics.GetVerticalWidth(character);
                values.AddRange([width?.X ?? 0, width?.Y ?? 0, verticalWidth?.X ?? 0, verticalWidth?.Y ?? 0, character.VVector?.X ?? 0, character.BoundingBox?.Left ?? 0, character.BoundingBox?.Top ?? 0]);
                if (character.Name is not null && metrics.GetCharacter(character.Name) is null)
                    return FuzzFailure.Property("afm-lookup", $"The character '{character.Name}' is not found by its name.");

                if (character.Code >= 0 && metrics.GetCharacterByCode(character.Code) is null)
                    return FuzzFailure.Property("afm-lookup", $"The character {character.Code} is not found by its code.");
            }

            foreach (var pair in metrics.KerningPairs.Concat(metrics.VerticalKerningPairs))
            {
                values.AddRange([pair.X, pair.Y]);
                if (pair is { First: not null, Second: not null })
                    _ = metrics.GetKerning(pair.First, pair.Second);
            }

            foreach (var track in metrics.TrackKerning)
            {
                values.AddRange([metrics.GetTrackKerning(track.Degree, 1), metrics.GetTrackKerning(track.Degree, 12), metrics.GetTrackKerning(track.Degree, 1000), track.GetKerning((track.MinPointSize + track.MaxPointSize) / 2)]);
            }

            foreach (var composite in metrics.Composites)
            {
                values.AddRange(composite.Parts.SelectMany(part => (double[])[part.DeltaX, part.DeltaY]));
            }

            // The interpolation of a track can round past the largest value by a fraction of a unit; nothing else exceeds it.
            if (values.Exists(value => !(Math.Abs(value) <= FontErrors.MaxCoordinate + 1)))
                return FuzzFailure.Property("afm-value", "A metric of the AFM file is not a number in range.");
        }
        catch (Exception exception)
        {
            return FuzzFailure.FromException("read", exception);
        }

        return null;
    }

    // Reads an AFM file: its metrics and a description of everything they hold, or the name of the documented exception.
    private static (AfmFontMetrics? Metrics, string Outcome, FuzzFailure? Failure) LoadAfm(string operation, Func<AfmFontMetrics> load)
    {
        AfmFontMetrics metrics;
        try
        {
            metrics = load();
        }
        catch (Exception exception) when (exception is InvalidFontException or UnsupportedFontFeatureException or FontResourceLimitException)
        {
            return (null, exception.GetType().Name, null);
        }
        catch (Exception exception)
        {
            return (null, "exception", FuzzFailure.FromException(operation, exception));
        }

        var description = new StringBuilder();
        description.Append(CultureInfo.InvariantCulture, $"{metrics.FormatVersion}|{metrics.FontName}|{metrics.FullName}|{metrics.FamilyName}|{metrics.Weight}|{metrics.Version}|{metrics.Notice}|{metrics.EncodingScheme}|{metrics.CharacterSet}|{string.Join('/', metrics.Comments)}");
        description.Append(CultureInfo.InvariantCulture, $"|{metrics.MappingScheme}|{metrics.EscChar}|{metrics.CharacterCount}|{metrics.IsBaseFont}|{metrics.IsCIDFont}|{metrics.VVector}|{metrics.IsFixedV}|{metrics.FontBBox}");
        description.Append(CultureInfo.InvariantCulture, $"|{metrics.CapHeight}|{metrics.XHeight}|{metrics.Ascender}|{metrics.Descender}|{metrics.StdHW}|{metrics.StdVW}|{metrics.MetricsSets}");
        foreach (var direction in (ReadOnlySpan<AfmWritingDirection?>)[metrics.Horizontal, metrics.Vertical])
        {
            description.Append(CultureInfo.InvariantCulture, $"|{direction?.UnderlinePosition}|{direction?.UnderlineThickness}|{direction?.ItalicAngle}|{direction?.CharWidth}|{direction?.IsFixedPitch}");
        }

        foreach (var character in metrics.CharacterMetrics)
        {
            description.Append(CultureInfo.InvariantCulture, $"|C {character.Code} {character.Name} {character.Width} {character.VerticalWidth} {character.VVector} {character.BoundingBox} {string.Join('/', character.Ligatures)}");
        }

        foreach (var pair in metrics.KerningPairs.Concat(metrics.VerticalKerningPairs))
        {
            description.Append(CultureInfo.InvariantCulture, $"|K {pair}");
        }

        foreach (var track in metrics.TrackKerning)
        {
            description.Append(CultureInfo.InvariantCulture, $"|T {track}");
        }

        foreach (var composite in metrics.Composites)
        {
            description.Append(CultureInfo.InvariantCulture, $"|CC {composite.Name} {string.Join('/', composite.Parts)}");
        }

        return (metrics, description.ToString(), null);
    }

    // Where two descriptions start to differ, with a few characters of each.
    private static string Difference(string first, string second)
    {
        var index = first.AsSpan().CommonPrefixLength(second);
        return string.Create(CultureInfo.InvariantCulture, $"at character {index}, '{first[index..Math.Min(first.Length, index + 60)]}' and '{second[index..Math.Min(second.Length, index + 60)]}'");
    }

    private static List<FuzzSeed> GetSeeds()
    {
        var root = FixtureRoot.GetDirectory();
        var manifest = FixtureManifestLoader.Load(root / FixtureRoot.ManifestFileName);
        List<FuzzSeed> seeds = [.. (manifest.Fonts ?? []).OrderBy(font => font.Id, StringComparer.Ordinal).Select(font => new FuzzSeed(font.Id, File.ReadAllBytes(root / font.File.Path)))];

        // The fonts of the suites: one small font per format of the layout tables.
        foreach (var suite in manifest.FontSuites ?? [])
        {
            seeds.AddRange(Directory.EnumerateFiles(root / suite.Directory, "*.otf", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(file => new FuzzSeed(suite.Id + "/" + Path.GetFileName(file), File.ReadAllBytes(file))));
        }

        // The OCR-A and OCR-B fonts generated for Meziantou.Framework.Barcodes
        seeds.AddRange(Directory.EnumerateFiles(RepositoryPaths.Root / "src" / "Meziantou.Framework.Barcodes" / "Fonts", "*.ttf")
            .Order(StringComparer.Ordinal)
            .Select(file => new FuzzSeed("barcodes/" + Path.GetFileName(file), File.ReadAllBytes(file))));

        if (seeds.Count < 200)
            throw new InvalidOperationException("The corpus has no font.");

        // A campaign on one kind of font: the fonts whose identifier contains a text.
        if (FuzzSettings.SeedFilter is { } filter)
        {
            seeds.RemoveAll(seed => !seed.Id.Contains(filter, StringComparison.Ordinal));
            if (seeds.Count == 0)
                throw new InvalidOperationException($"No font of the corpus has an identifier that contains '{filter}'.");
        }

        return seeds;
    }

    /// <summary>
    /// Changes a few bytes inside one table of a font, so that the table directory is intact and the readers of the
    /// table are reached. A font in a compressed container is mutated as a whole.
    /// </summary>
    private static byte[] MutateTable(FuzzRandom random, byte[] seed)
    {
        var data = (byte[])seed.Clone();
        var directory = 0;
        if (data.Length >= 16 && BinaryPrimitives.ReadUInt32BigEndian(data) == FontTags.Collection)
        {
            var faceCount = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8)), 16);
            directory = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12 + (random.Next(Math.Max(faceCount, 1)) * 4)));
        }

        if (directory > data.Length - 12 || BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(directory)) is not (FontTags.TrueType or FontTags.OpenTypeCff))
            return FuzzMutator.Mutate(random, seed, [seed]);

        var tableCount = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(directory + 4));
        var record = data.AsSpan(directory + 12 + (random.Next(tableCount) * 16), 16);
        var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
        var length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
        if (length == 0)
            return data;

        var changes = random.Next(1, 5);
        for (var i = 0; i < changes; i++)
        {
            var position = offset + random.Next(length);
            switch (random.Next(4))
            {
                case 0:
                    data[position] = random.NextByte();
                    break;

                case 1:
                    data[position] ^= (byte)(1 << random.Next(8));
                    break;

                case 2:
                    data[position] = random.Chance(50) ? (byte)0xFF : (byte)0x00;
                    break;

                default:
                    data[position] = (byte)(data[position] + (random.Chance(50) ? 1 : -1));
                    break;
            }
        }

        return data;
    }

    internal static FuzzFailure? RunWithWatchdog(byte[] input, out CheckResult result)
    {
        CheckResult caseResult = default;
        var task = Task.Run(() =>
        {
            var failure = Check(input, out var checkResult);
            caseResult = checkResult;
            return failure;
        });
        if (!task.Wait(FuzzSettings.CaseTimeout))
        {
            result = new CheckResult("hang", 0, 0);
            return FuzzFailure.Property("hang", $"The font was not processed within {FuzzSettings.CaseTimeout.TotalSeconds} s (infinite loop or unbounded work).");
        }

        result = caseResult;
        return task.Result;
    }

    /// <summary>Checks one font file.</summary>
    private static FuzzFailure? Check(byte[] input, out CheckResult result)
    {
        result = new CheckResult("?", 0, 0);
        FontCollection? withBitmaps;
        string? bitmapLoadFailure = null;
        try
        {
            withBitmaps = FontCollection.Load(input, Options);
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or UnknownImageFormatException or ImageResourceLimitException)
        {
            withBitmaps = null;
            bitmapLoadFailure = exception.GetType().Name;
        }
        catch (Exception exception)
        {
            return FuzzFailure.FromException("load", exception);
        }

        // Without the bitmaps without colors, the font reads fewer tables: it loads whenever it loads with them, with the
        // same fonts, and the outlines of a font whose bitmaps are malformed are still read
        FontCollection outlinesOnly;
        try
        {
            outlinesOnly = FontCollection.Load(input, OptionsWithoutBitmaps);
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or UnknownImageFormatException or ImageResourceLimitException)
        {
            if (withBitmaps is not null)
                return FuzzFailure.Property("embedded-bitmaps-load", $"The font loads with its bitmaps but not without them: {exception.GetType().Name}: {exception.Message}");

            result = new CheckResult(bitmapLoadFailure!, 0, 0);
            return null;
        }
        catch (Exception exception)
        {
            return FuzzFailure.FromException("load-without-bitmaps", exception);
        }

        if (withBitmaps is not null && (withBitmaps.Count != outlinesOnly.Count || !withBitmaps.Select(font => font.GlyphCount).SequenceEqual(outlinesOnly.Select(font => font.GlyphCount))))
            return FuzzFailure.Property("embedded-bitmaps-fonts", $"The file has {withBitmaps.Count} font(s) with its bitmaps and {outlinesOnly.Count} without them, or their glyphs differ.");

        var collection = withBitmaps ?? outlinesOnly;

        // The instances of a variable font are fonts too: the ends of the axes, and a place between them.
        var fonts = new List<Font>(collection);
        foreach (var font in collection)
        {
            try
            {
                var axes = font.VariationAxes;
                if (axes.Count == 0)
                    continue;

                _ = font.NamedInstances.Count;
                fonts.Add(font.WithVariations([.. axes.Select(axis => new FontVariationSetting(axis.Tag, axis.Minimum))]));
                fonts.Add(font.WithVariations([.. axes.Select(axis => new FontVariationSetting(axis.Tag, axis.Maximum))]));
                fonts.Add(font.WithVariations([.. axes.Select((axis, index) => new FontVariationSetting(axis.Tag, axis.Minimum + ((axis.Maximum - axis.Minimum) * (index % 2 == 0 ? 0.37 : 0.81))))]));
                if (font.NamedInstances.Count > 0)
                {
                    fonts.Add(font.WithVariations(font.NamedInstances[^1]));
                }
            }
            catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException)
            {
                // A malformed variation table: the documented outcomes.
            }
            catch (Exception exception)
            {
                return FuzzFailure.FromException("instance", exception);
            }
        }

        var decoded = 0;
        var rejected = 0;
        using var scratch = new GlyphScratch(AllocationScope.Create(Options.Configuration, "FontFuzz"));
        foreach (var font in fonts)
        {
            var isInstance = font.Face.Instance is not null;
            try
            {
                _ = (font.FamilyName, font.SubfamilyName, font.PostScriptName, font.Weight, font.IsItalic, font.IsMonospaced);
                var metrics = font.GetMetrics(16);
                if (font.UnitsPerEm is < 16 or > 16384 || font.GlyphCount is < 1 or > 65535 || !double.IsFinite(metrics.LineHeight))
                    return FuzzFailure.Property("font-values", $"The font has {font.UnitsPerEm} units per em, {font.GlyphCount} glyphs and a line height of {metrics.LineHeight}.");

                // The character map never gives a glyph the font does not have.
                for (var codePoint = 0; codePoint < 0x3100; codePoint++)
                {
                    if ((uint)font.Face.MapCodePoint(codePoint) >= (uint)font.GlyphCount)
                        return FuzzFailure.Property("cmap-range", $"U+{codePoint:X4} maps to a glyph the font does not have.");
                }

                font.Face.MapVariation('A', 0xFE00, out var variationGlyph);
                if ((uint)variationGlyph >= (uint)font.GlyphCount)
                    return FuzzFailure.Property("cmap-range", "A variation sequence maps to a glyph the font does not have.");
            }
            catch (Exception exception)
            {
                return FuzzFailure.FromException("read", exception);
            }

            // Every glyph of a small font; a sample of the glyphs of a large one.
            var step = Math.Max(1, font.GlyphCount / 400);
            for (var glyph = 0; glyph < font.GlyphCount; glyph += step)
            {
                var sink = new CheckingSink();
                try
                {
                    // The advance of an instance is the one of the font and a delta, which can be anything.
                    if (font.Face.GetAdvanceWidth(glyph) is < 0 or > ushort.MaxValue && !isInstance)
                        return FuzzFailure.Property("advance-range", "An advance is not a 16-bit value.");

                    var budget = new GlyphBudget(font.Face.Data.Limits);
                    font.Face.DecodeOutline(glyph, sink, scratch, ref budget);
                    decoded++;
                }
                catch (Exception exception) when (exception is FontException or ImageResourceLimitException)
                {
                    // A malformed glyph: the documented outcomes. What was emitted before the error is still checked,
                    // except for the contour the error interrupted.
                    rejected++;
                    continue;
                }
                catch (Exception exception)
                {
                    return FuzzFailure.FromException("decode", exception);
                }

                if (sink.Finish() is { } defect)
                    return FuzzFailure.Property("outline", $"The outline of the glyph {glyph} is malformed: {defect}.");
            }
        }

        // Stroking is by far the slowest step: one font out of eight is stroked, chosen by the content of the file.
        if (CheckText(fonts, withStroke: (input.Length & 7) == 0) is { } textFailure)
            return textFailure;

        if (CheckShaping(fonts) is { } shapingFailure)
            return shapingFailure;

        result = new CheckResult(bitmapLoadFailure ?? "loaded", decoded, rejected);
        return null;
    }

    /// <summary>
    /// Shapes the characters the fonts of the suites map, with the feature their lookups are in: the shaper stops with a
    /// documented exception or gives glyphs of the font, with clusters that are characters of the text.
    /// </summary>
    private static FuzzFailure? CheckShaping(List<Font> collection)
    {
        foreach (var font in collection)
        {
            if (CheckShaping(font, SuiteText, UnicodeScript.Common, isRightToLeft: false, SuiteFeatures) is { } failure)
                return failure;

            // The scripts that have a shaping model of their own, for the fonts that have their letters.
            foreach (var (script, text) in ScriptTexts)
            {
                bool hasScript;
                try
                {
                    hasScript = font.Face.MapCodePoint(Rune.GetRuneAt(text, 0).Value) != 0;
                }
                catch (Exception exception) when (exception is FontException or ImageResourceLimitException)
                {
                    continue;
                }

                var isRightToLeft = script is UnicodeScript.Arabic or UnicodeScript.Hebrew or UnicodeScript.Syriac or UnicodeScript.Nko or UnicodeScript.Adlam;
                if (hasScript && CheckShaping(font, text, script, isRightToLeft, []) is { } scriptFailure)
                    return scriptFailure;
            }

            if (CheckAatShaping(font) is { } aatFailure)
                return aatFailure;
        }

        return null;
    }

    /// <summary>
    /// Shapes, with a font that has AAT tables, the characters it maps: the state machines of <c>morx</c> and
    /// <c>kerx</c> only run on the glyphs their classes have, which the texts of the other checks rarely give. The
    /// characters are shaped in both directions and in a vertical line, with features that select settings of
    /// <c>feat</c>, at a size below and a size above those of <c>trak</c>.
    /// </summary>
    private static FuzzFailure? CheckAatShaping(Font font)
    {
        var face = font.Face;
        if (face.Morx is null && face.Kerx is null && face.Trak is null)
            return null;

        string text;
        try
        {
            text = GetMappedText(face);
        }
        catch (Exception exception) when (exception is FontException or ImageResourceLimitException)
        {
            return null;
        }

        if (text.Length == 0)
            return null;

        return CheckShaping(font, text, UnicodeScript.Common, isRightToLeft: false, [])
            ?? CheckShaping(font, text, UnicodeScript.Arabic, isRightToLeft: true, [], pointSize: 9)
            ?? CheckShaping(font, text, UnicodeScript.Han, isRightToLeft: false, [], isVertical: true, pointSize: 48)
            ?? CheckShaping(font, text, UnicodeScript.Common, isRightToLeft: false, AatFeatures, pointSize: 1000);
    }

    // OpenType features that select settings of feat, and a feature that turns a setting the font has by default off.
    private static readonly ShapingFeature[] AatFeatures = [new("liga", 0), new("dlig"), new("smcp"), new("onum"), new("frac"), new("swsh"), new("ss01"), new("zero"), new("test")];

    /// <summary>
    /// Gets a text of the first characters the font maps: each of them in order, then each of them twice, in reverse
    /// order, so that the state machines see sequences of the same class and the transitions between classes.
    /// </summary>
    private static string GetMappedText(FontFace face)
    {
        const int MaxCharacters = 48;
        var characters = new List<int>(MaxCharacters);
        foreach (var (start, end) in (ReadOnlySpan<(int Start, int End)>)[(0x21, 0x3100), (0xE000, 0xF900), (0xFB00, 0x10000)])
        {
            for (var codePoint = start; codePoint < end && characters.Count < MaxCharacters; codePoint++)
            {
                if (face.MapCodePoint(codePoint) != 0)
                {
                    characters.Add(codePoint);
                }
            }
        }

        var text = new StringBuilder();
        foreach (var codePoint in characters)
        {
            text.Append((char)codePoint);
        }

        for (var i = characters.Count - 1; i >= 0; i--)
        {
            text.Append((char)characters[i]).Append((char)characters[i]);
        }

        return text.ToString();
    }

    private static FuzzFailure? CheckShaping(Font font, string text, UnicodeScript script, bool isRightToLeft, ShapingFeature[] features, bool isVertical = false, double pointSize = 0)
    {
        var buffer = new GlyphBuffer(Options.Configuration.FontEnvironment.Limits);
        try
        {
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, font.Face, script, languages: [], isRightToLeft, features, isVertical, pointSize: pointSize);
        }
        catch (Exception exception) when (exception is FontException or ImageResourceLimitException)
        {
            return null;
        }
        catch (Exception exception)
        {
            return FuzzFailure.FromException("shape", exception);
        }

        if (buffer.Positions.Length != buffer.Length)
            return FuzzFailure.Property("shape-positions", "The glyphs of a shaped run have no positions.");

        foreach (ref readonly var info in buffer.Info)
        {
            if ((uint)info.Glyph >= (uint)font.GlyphCount && info.Glyph > ushort.MaxValue)
                return FuzzFailure.Property("shape-glyph", $"The shaper gave the glyph {info.Glyph}.");

            if ((uint)info.Cluster >= (uint)text.Length)
                return FuzzFailure.Property("shape-cluster", $"The shaper gave the cluster {info.Cluster} for a text of {text.Length} characters.");
        }

        return null;
    }

    // A text per script: letters in each form, marks in an order that is not the one of shaping, joiners, a lam-alef,
    // a precomposed letter with a mark, the mark that stretches over a word; the vowel of Thai and Lao that is
    // decomposed, with and without marks above its consonant; the letters and syllables of Hangul, with tone marks; for
    // each Indic script, conjuncts, a reph, a vowel sign drawn before its syllable, joiners after a halant, a nukta, a
    // vowel letter followed by a vowel sign, and signs without a base; for Khmer, subscripts with the ro among them, the
    // vowels with two parts, a register shifter and what has no base; for Myanmar, a kinzi, medials, the vowel drawn
    // before the syllable, marks whose order changes, and what has no base; for scripts of the universal model, stacked
    // and subjoined consonants, a reph, vowels drawn before the cluster, marks in an order a cluster does not have,
    // joiners, what has no base, and letters that join with a variation selector or a mark between them.
    private static readonly (UnicodeScript Script, string Text)[] ScriptTexts =
    [
        (UnicodeScript.Arabic, "\u0628\u064E\u0651\u0633\u0654\u0650\u0645\u0020\u0644\u0627\u0020\u0644\u200D\u0627\u0020\u0628\u200C\u0628\u0640\u0622\u0655\u0020\u06AF\u0654\u064F"),
        (UnicodeScript.Hebrew, "\u05E9\u05BC\u05C1\u05B8\u05DC\u05D5\u05B9\u05DD\u0020\uFB2C\u05B7\u0020\u05D0\u05B7\u05B0\u05BD\u200D\u05B7"),
        (UnicodeScript.Devanagari, "\u0915\u094D\u0937\u093F \u0930\u094D\u0915\u094B\u0902 \u0915\u094D\u200D\u0924\u093F \u0915\u093C\u094D\u092F\u0941 \u0905\u093E \u093F\u094D \u0924\u094D\u0930\u094D\u092F\u093E \u0915\u094D\u200C\u0915\u094D"),
        (UnicodeScript.Bengali, "\u0995\u09CD\u09B7\u09BF \u09B0\u09CD\u0995\u09CB\u0982 \u0995\u09CD\u200D\u09A4\u09BF \u0995\u09BC\u09CD\u09AF\u09C1 \u0985\u09BE \u09BF\u09CD \u09A4\u09CD\u09B0\u09CD\u09AF\u09BE \u0995\u09CD\u200C\u0995\u09CD"),
        (UnicodeScript.Gurmukhi, "\u0A15\u0A4D\u0A37\u0A3F \u0A30\u0A4D\u0A15\u0A4B\u0A02 \u0A15\u0A4D\u200D\u0A24\u0A3F \u0A15\u0A3C\u0A4D\u0A2F\u0A41 \u0A05\u0A3E \u0A3F\u0A4D \u0A24\u0A4D\u0A30\u0A4D\u0A2F\u0A3E \u0A15\u0A4D\u200C\u0A15\u0A4D"),
        (UnicodeScript.Gujarati, "\u0A95\u0ACD\u0AB7\u0ABF \u0AB0\u0ACD\u0A95\u0ACB\u0A82 \u0A95\u0ACD\u200D\u0AA4\u0ABF \u0A95\u0ABC\u0ACD\u0AAF\u0AC1 \u0A85\u0ABE \u0ABF\u0ACD \u0AA4\u0ACD\u0AB0\u0ACD\u0AAF\u0ABE \u0A95\u0ACD\u200C\u0A95\u0ACD"),
        (UnicodeScript.Oriya, "\u0B15\u0B4D\u0B37\u0B3F \u0B30\u0B4D\u0B15\u0B4B\u0B02 \u0B15\u0B4D\u200D\u0B24\u0B3F \u0B15\u0B3C\u0B4D\u0B2F\u0B41 \u0B05\u0B3E \u0B3F\u0B4D \u0B24\u0B4D\u0B30\u0B4D\u0B2F\u0B3E \u0B15\u0B4D\u200C\u0B15\u0B4D"),
        (UnicodeScript.Tamil, "\u0B95\u0BCD\u0BB7\u0BBF \u0BB0\u0BCD\u0B95\u0BCB\u0B82 \u0B95\u0BCD\u200D\u0BA4\u0BBF \u0B95\u0BBC\u0BCD\u0BAF\u0BC1 \u0B85\u0BBE \u0BBF\u0BCD \u0BA4\u0BCD\u0BB0\u0BCD\u0BAF\u0BBE \u0B95\u0BCD\u200C\u0B95\u0BCD"),
        (UnicodeScript.Telugu, "\u0C15\u0C4D\u0C37\u0C3F \u0C30\u0C4D\u0C15\u0C4B\u0C02 \u0C15\u0C4D\u200D\u0C24\u0C3F \u0C15\u0C3C\u0C4D\u0C2F\u0C41 \u0C05\u0C3E \u0C3F\u0C4D \u0C24\u0C4D\u0C30\u0C4D\u0C2F\u0C3E \u0C15\u0C4D\u200C\u0C15\u0C4D"),
        (UnicodeScript.Kannada, "\u0C95\u0CCD\u0CB7\u0CBF \u0CB0\u0CCD\u0C95\u0CCB\u0C82 \u0C95\u0CCD\u200D\u0CA4\u0CBF \u0C95\u0CBC\u0CCD\u0CAF\u0CC1 \u0C85\u0CBE \u0CBF\u0CCD \u0CA4\u0CCD\u0CB0\u0CCD\u0CAF\u0CBE \u0C95\u0CCD\u200C\u0C95\u0CCD"),
        (UnicodeScript.Malayalam, "\u0D15\u0D4D\u0D37\u0D3F \u0D30\u0D4D\u0D15\u0D4B\u0D02 \u0D15\u0D4D\u200D\u0D24\u0D3F \u0D15\u0D3C\u0D4D\u0D2F\u0D41 \u0D05\u0D3E \u0D3F\u0D4D \u0D24\u0D4D\u0D30\u0D4D\u0D2F\u0D3E \u0D15\u0D4D\u200C\u0D15\u0D4D"),
        (UnicodeScript.Khmer, "\u179F\u17D2\u178F\u17D2\u179A\u17B8 \u1780\u17BE\u1784\u17C4 \u179F\u17CA\u17B8 \u1784\u17D2\u179A\u17D2\u1782\u17C6 \u17C1\u17D2 \u17D2\u1780 \u1780\u200C\u17D2\u1780\u17C7"),
        (UnicodeScript.Myanmar, "\u1021\u1004\u103A\u1039\u1002\u101C\u102D\u1015\u103A \u1000\u103C\u103D\u1031\u102C \u1000\u102F\u1036\u1037 \u1015\u1005\u1039\u1005\u100A\u103A\u1038 \u1031\u103A \u1039\u1000 \u1040\u102D\u200D\u1031"),
        (UnicodeScript.Tibetan, "\u0F66\u0F92\u0FB2\u0F74\u0F56\u0F0B \u0F40\u0F72\u0F71\u0F39 \u0F20\u0F3F \u0F72\u0F84 \u0F40\u200D\u0F7A\u0FC6 \u0F43\u0F73"),
        (UnicodeScript.Sinhala, "\u0DC1\u0DCA\u200D\u0DBB\u0DD3 \u0DBB\u0DCA\u200D\u0D9A\u0DDC \u0D9A\u0DD9\u0DCA \u0DD9\u0DCA \u0D85\u0DCF \u0D9A\u200C\u0DCA"),
        (UnicodeScript.Javanese, "\uA98F\uA9C0\uA9A0\uA9BA\uA9B4 \uA98F\uA9BF\uA9BA \uA98F\uA9B6\uA9BA \uA9BA\uA9C0 \uA98F\uA982\u200D\uA983"),
        (UnicodeScript.TaiTham, "\u1A20\u1A75\u1A60\u1A20\u1A6E \u1A20\u1A55\u1A6E\u1A63 \u1A60\u1A6E \u1A20\u200C\u1A60\u1A65"),
        (UnicodeScript.Mongolian, "\u182E\u1823\u1829\u182D\u1823\u182F \u182D\u180B\u1820\u180E\u1820 \u1820\u200D\u180D \u1887\u1885\u18A9 \u180B\u1820"),
        (UnicodeScript.Nko, "\u07D2\u07DE\u07CF \u07D3\u07EC\u07D3\u07F2\u07FA \u07D3\u200D\u07C1\u07D3 \u07EC\u200C\u07D3"),
        (UnicodeScript.Adlam, "\U0001E900\U0001E923\U0001E924\U0001E922\U0001E925 \U0001E922\U0001E944\U0001E94A\U0001E922 \U0001E94B\u0640\U0001E922\u200D \U0001E944"),
        (UnicodeScript.Kaithi, "\U000110A9\U000110B9\U0001108D\U000110B1 \U0001108D\U000110B9\u200D\U000110A9 \U000110BD\u0967 \U000110B1\U000110B9 \U0001108D\U000110BA\U00011081\U000110B3"),
        (UnicodeScript.Thai, "\u0E01\u0E48\u0E33 \u0E19\u0E49\u0E33\u0E33 \u0E1B\u0E38\u0E3A\u0E48 \u0E33"),
        (UnicodeScript.Lao, "\u0E81\u0EC8\u0EB3 \u0E99\u0EC9\u0EB3 \u0EAB\u0EBC\u0EB8\u0EC8 \u0EB3"),
        (UnicodeScript.Hangul, "\u1100\u1161\u11A8 \uAC00\u11A8\u302E \u1113\u1161\u11C3\u302F \u302E \uAC01\u11EB\u115F\u1160"),
        (UnicodeScript.Syriac, "\u0712\u0710\u0712\u0020\u0715\u0710\u0020\u070F\u072B\u0718\u0712\u0730\u0020\u0717\u200D\u0710\u0710"),
    ];

    /// <summary>
    /// Lays out a text with each font and draws it: a layout is refused with a documented exception or is created, and
    /// a layout that was created is drawn, filled, stroked and converted to a path, without any exception.
    /// </summary>
    private static FuzzFailure? CheckText(List<Font> collection, bool withStroke)
    {
        // Each font as it is, then slanted and thickened, in a language, at the sizes the bitmaps of the corpus are made for.
        var styles = new List<TextStyle>();
        foreach (var font in collection)
        {
            styles.Add(new TextStyle(font, 13.5));
            styles.Add(new TextStyle(font, 16) { Synthesis = FontSynthesis.Bold | FontSynthesis.Oblique, Language = "sr" });
            styles.Add(new TextStyle(font, 12) { Synthesis = FontSynthesis.Bold, Language = "zh-Hant" });
        }

        foreach (var style in styles)
        {
            var font = style.Fonts.Primary;
            TextLayout layout;
            try
            {
                layout = TextLayout.Create(SampleText, style);
            }
            catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException)
            {
                continue;
            }
            catch (Exception exception)
            {
                return FuzzFailure.FromException("layout", exception);
            }

            if (!double.IsFinite(layout.Width) || layout.Width < 0 || layout.LineCount != 2 || !double.IsFinite(layout.InkBounds.Width) || !double.IsFinite(layout.InkBounds.Height))
                return FuzzFailure.Property("layout-values", $"The layout is {layout.Width} wide, has {layout.LineCount} lines and the ink bounds {layout.InkBounds}.");

            try
            {
                using var image = new Image<Rgba32>(40, 28);
                image.Draw((layout, TextBrush, TextPen, withStroke), static (canvas, state) =>
                {
                    canvas.FillText(state.TextBrush, state.layout, new PointD(1.5, 2));
                    if (state.withStroke)
                    {
                        canvas.StrokeText(state.TextPen, state.layout, new PointD(-3, 1.25));
                    }
                });
                // A color glyph, or a glyph that is an image, can draw something without having an outline of its own.
                var path = layout.ToPath(new PointD(1.5, 2));
                if (path.IsEmpty != layout.InkBounds.IsEmpty && path.IsEmpty && !font.HasColorGlyphs && !font.Face.HasBitmapGlyphs)
                    return FuzzFailure.Property("layout-path", "The layout has ink bounds and an empty path.");
            }
            catch (Exception exception)
            {
                return FuzzFailure.FromException("draw", exception);
            }

            if (font.HasColorGlyphs && CheckColorGlyphs(font) is { } failure)
                return failure;
        }

        return null;
    }

    /// <summary>
    /// Lays out and draws characters a font draws with its own colors, at a point and along a path, with a solid brush
    /// and with a gradient as the color of the text: a layout is refused with a documented exception or is drawn
    /// without any.
    /// </summary>
    private static FuzzFailure? CheckColorGlyphs(Font font)
    {
        var text = new StringBuilder();
        var count = 0;
        try
        {
            _ = font.ColorPalettes.Count;
            foreach (var (first, last) in ((int, int)[])[(0x21, 0x7E), (0x263A, 0x263A), (0x1F600, 0x1F64F), (0x1F970, 0x1F970), (0xF0100, 0xF1500)])
            {
                for (var codePoint = first; codePoint <= last && count < 14; codePoint += first == 0xF0100 ? 0x51 : 1)
                {
                    var glyph = font.Face.MapCodePoint(codePoint);
                    if (font.Face.IsColorGlyph(glyph) || font.Face.TryGetBitmapGlyph(glyph, 11.5, out _))
                    {
                        text.Append(char.ConvertFromUtf32(codePoint));
                        count++;
                    }
                }
            }
        }
        catch (Exception exception) when (exception is FontException or ImageResourceLimitException)
        {
            return null;
        }
        catch (Exception exception)
        {
            return FuzzFailure.FromException("color-read", exception);
        }

        if (count == 0)
            return null;

        TextLayout layout;
        try
        {
            layout = TextLayout.Create(text.ToString(), new TextStyle(font, 11.5) { ColorPaletteIndex = count & 1 }, new TextLayoutOptions { MaxWidth = 60 });
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException)
        {
            return null;
        }
        catch (Exception exception)
        {
            return FuzzFailure.FromException("color-layout", exception);
        }

        if (!double.IsFinite(layout.InkBounds.Width) || !double.IsFinite(layout.InkBounds.Height))
            return FuzzFailure.Property("color-bounds", $"The layout of color glyphs has the ink bounds {layout.InkBounds}.");

        try
        {
            using var image = new Image<Rgba32>(64, 48);
            image.Draw((layout, TextBrush, Gradient: ColorGradient, Path: ColorPath), static (canvas, state) =>
            {
                canvas.FillText(state.TextBrush, state.layout, new PointD(0.5, 1.25));
                canvas.FillText(state.Gradient, state.layout, state.Path);
            });
        }
        catch (Exception exception)
        {
            return FuzzFailure.FromException("color-draw", exception);
        }

        return null;
    }

    private static string Report(string name, byte[] input, FuzzFailure failure)
    {
        var minimized = failure.Signature == "property:hang" ? input : FuzzMinimizer.Minimize(input, failure.Signature, candidate => RunWithWatchdog(candidate, out _));
        var minimizedFailure = RunWithWatchdog(minimized, out _) ?? failure;
        var directory = TestArtifacts.GetDirectory("fuzz-font");
        var fileName = TestArtifacts.SanitizeFileName(failure.Signature);
        if (fileName.Length > 80)
        {
            fileName = fileName[..80];
        }

        var path = directory / (fileName + ".font");
        File.WriteAllBytes(path, minimized);
        File.WriteAllBytes(directory / (fileName + ".original.font"), input);
        return string.Create(CultureInfo.InvariantCulture, $"""
            [{failure.Signature}] {name} ({input.Length} bytes, minimized to {minimized.Length} bytes: {path})
            {minimizedFailure.Message}
            minimized (base64): {(minimized.Length <= 4096 ? Convert.ToBase64String(minimized) : "(see the file)")}
            """);
    }

    internal readonly record struct CheckResult(string Outcome, int DecodedGlyphs, int RejectedGlyphs);

    /// <summary>Checks the structure of an outline: contours that are opened, drawn and closed, with coordinates in range.</summary>
    private sealed class CheckingSink : OutlineSink
    {
        private bool _isOpen;
        private string? _defect;

        public override void MoveTo(double x, double y)
        {
            if (_isOpen)
            {
                _defect ??= "a contour starts inside another one";
            }

            _isOpen = true;
            Check(x, y);
        }

        public override void LineTo(double x, double y)
        {
            EnsureOpen();
            Check(x, y);
        }

        public override void QuadraticTo(double controlX, double controlY, double x, double y)
        {
            EnsureOpen();
            Check(controlX, controlY);
            Check(x, y);
        }

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y)
        {
            EnsureOpen();
            Check(control1X, control1Y);
            Check(control2X, control2Y);
            Check(x, y);
        }

        public override void Close()
        {
            EnsureOpen();
            _isOpen = false;
        }

        /// <summary>Gets the first defect of the outline, or <see langword="null"/>.</summary>
        public string? Finish() => _defect ?? (_isOpen ? "an outline ends inside a contour" : null);

        private void EnsureOpen()
        {
            if (!_isOpen)
            {
                _defect ??= "a segment is outside a contour";
            }
        }

        private void Check(double x, double y)
        {
            if (!(Math.Abs(x) <= FontErrors.MaxCoordinate && Math.Abs(y) <= FontErrors.MaxCoordinate))
            {
                _defect ??= "a coordinate is out of range";
            }
        }
    }
}
