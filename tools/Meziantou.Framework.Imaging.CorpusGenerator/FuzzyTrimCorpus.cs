using System.Globalization;
using System.Text;
using Meziantou.Framework.Imaging.CorpusGenerator.Infrastructure;
using Meziantou.Prebuilt;

namespace Meziantou.Framework.Imaging.CorpusGenerator;

/// <summary>
/// Computes the expected results of the trim corpus of <c>AutoCropGoldenTests</c> with the command-line <c>-trim -fuzz</c>
/// that the trim of the library (<c>AutoCropOptions.Fuzz</c>) reproduces.
/// </summary>
/// <remarks>
/// <para>
/// Each line of <see cref="CasesFile"/> is one case: a name, the PAM tuple type and depth (gray8, ga8, rgb8, rgba8,
/// gray16, ga16, rgb16, rgba16), the size, the fuzz in percent, the samples in hexadecimal (row by row, big-endian 16-bit
/// samples), then what <c>image.pam -fuzz &lt;fuzz&gt;% -trim</c> gives: the rectangle kept (<c>WxH+X+Y</c>, the
/// whole canvas when the image is unchanged), or <c>empty</c> for the single transparent pixel of an image that is all
/// background.
/// </para>
/// <para>
/// The images are handwritten cases (the corner targets, degenerate canvases, the limits of the fuzz, alpha) and random
/// images of a Lehmer generator, which does not depend on the version of .NET.
/// </para>
/// <para>
/// Requirements: the Q16-HDRI build of the tool of the meziantou/prebuilt release pinned by the Meziantou.Prebuilt
/// package (downloaded on first use). Any OS. A new version of the tool comes with an update of the package; the check
/// then reports the cases it changes.
/// </para>
/// </remarks>
internal static class FuzzyTrimCorpus
{
    private const string CasesFile = "tests/Meziantou.Framework.Imaging.Processing.Tests/FuzzyTrim/trim-cases.txt";
    private const int RandomCaseCount = 500;

    private static readonly Dictionary<string, (string TupleType, int Depth, int MaxValue)> Formats = new(StringComparer.Ordinal)
    {
        ["gray8"] = ("GRAYSCALE", 1, 255),
        ["ga8"] = ("GRAYSCALE_ALPHA", 2, 255),
        ["rgb8"] = ("RGB", 3, 255),
        ["rgba8"] = ("RGB_ALPHA", 4, 255),
        ["gray16"] = ("GRAYSCALE", 1, 65535),
        ["ga16"] = ("GRAYSCALE_ALPHA", 2, 65535),
        ["rgb16"] = ("RGB", 3, 65535),
        ["rgba16"] = ("RGB_ALPHA", 4, 65535),
    };

    public static int Run(GeneratorOptions options)
    {
        var tool = PrebuiltTools.Magick.GetOrDownloadAsync(CancellationToken.None).GetAwaiter().GetResult();
        var version = PrebuiltTools.Magick.Version;

        var banner = Proc.RunText([tool, "-version"]);
        if (!banner.Contains("Q16-HDRI", StringComparison.Ordinal))
            throw new FatalException("The trim corpus needs the Q16-HDRI build of the trim tool: " + banner.Split('\n')[0]);

        var scratch = Directory.CreateTempSubdirectory("fuzzy-trim-");
        var text = new StringBuilder();
        try
        {
            foreach (var (name, format, width, height, fuzz, pixels) in Handwritten().Concat(RandomCases(RandomCaseCount)))
            {
                var expected = Trim(tool, scratch.FullName, format, width, height, fuzz, pixels);
                text.Append(CultureInfo.InvariantCulture, $"{name} {format} {width}x{height} {fuzz} {Convert.ToHexStringLower(Encode(format, pixels))} {expected}\n");
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }

        var content = text.ToString();
        var count = RandomCaseCount + Handwritten().Count();
        var target = CorpusDriver.RepoRoot / CasesFile;
        if (options.Output is { } output)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, Path.GetFileName(CasesFile)), content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        if (File.Exists(target) && string.Equals(File.ReadAllText(target, Encoding.UTF8), content, StringComparison.Ordinal))
        {
            Console.WriteLine($"{CasesFile} is reproducible ({count} cases, trim tool {version}).");
            return 0;
        }

        if (options.Write)
        {
            File.WriteAllText(target, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Console.WriteLine($"{CasesFile} written ({count} cases, trim tool {version}). Review the diff before committing.");
            return 0;
        }

        Console.WriteLine($"{CasesFile} differs from the generator output. Review, then rerun with --write.");
        return 1;
    }

    private static byte[] Encode(string format, IReadOnlyList<int[]> pixels)
    {
        var sixteenBit = Formats[format].MaxValue > 255;
        var bytes = new List<byte>();
        foreach (var pixel in pixels)
        {
            foreach (var sample in pixel)
            {
                if (sixteenBit)
                {
                    bytes.Add((byte)(sample >> 8));
                }

                bytes.Add((byte)sample);
            }
        }

        return [.. bytes];
    }

    private static string Trim(string tool, string directory, string format, int width, int height, string fuzz, IReadOnlyList<int[]> pixels)
    {
        var (tupleType, depth, maxValue) = Formats[format];
        var path = Path.Combine(directory, "case.pam");
        var header = Encoding.ASCII.GetBytes($"P7\nWIDTH {width}\nHEIGHT {height}\nDEPTH {depth}\nMAXVAL {maxValue}\nTUPLTYPE {tupleType}\nENDHDR\n");
        File.WriteAllBytes(path, [.. header, .. Encode(format, pixels)]);
        var result = Proc.RunText([tool, path, "-fuzz", fuzz + "%", "-trim", "-format", "%wx%h%O", "info:"]).Trim();
        return result.EndsWith("-1-1", StringComparison.Ordinal) ? "empty" : result;
    }

    /// <summary>A pixel of the format from an 8-bit level (gray formats) or an (r, g, b) triplet, widened to 16 bits by 257.</summary>
    private static int[] Color(string format, (int R, int G, int B) value, int alpha = 255)
    {
        var (_, depth, maxValue) = Formats[format];
        var scale = maxValue == 255 ? 1 : 257;
        int[] samples = depth switch
        {
            1 => [value.R],
            2 => [value.R, alpha],
            3 => [value.R, value.G, value.B],
            _ => [value.R, value.G, value.B, alpha],
        };
        return [.. samples.Select(sample => sample * scale)];
    }

    private static int[] Color(string format, int level, int alpha = 255) => Color(format, (level, level, level), alpha);

    private static int[][] Canvas(int width, int height, int[] background, params IEnumerable<(int X, int Y, int[] Pixel)> marks)
    {
        var pixels = Enumerable.Repeat(background, width * height).ToArray();
        foreach (var (x, y, pixel) in marks)
        {
            pixels[(y * width) + x] = pixel;
        }

        return pixels;
    }

    private static IEnumerable<(string Name, string Format, int Width, int Height, string Fuzz, int[][] Pixels)> Handwritten()
    {
        var white = Color("rgba8", (255, 255, 255));
        var black = Color("rgba8", (0, 0, 0));
        var red = Color("rgba8", (255, 0, 0));
        IEnumerable<(int, int, int[])> Column(int x, int height, int[] pixel) => Enumerable.Range(0, height).Select(y => (x, y, pixel));
        IEnumerable<(int, int, int[])> Row(int y, int width, int[] pixel) => Enumerable.Range(0, width).Select(x => (x, y, pixel));

        // The targets: each corner that differs, a band of another color along each edge, and the bottom-right rule
        yield return ("corner-top-left", "rgba8", 6, 4, "4", Canvas(6, 4, white, (0, 0, black)));
        yield return ("corner-top-right", "rgba8", 6, 4, "4", Canvas(6, 4, white, (5, 0, black)));
        yield return ("corner-bottom-left", "rgba8", 6, 4, "4", Canvas(6, 4, white, (0, 3, black)));
        yield return ("corner-bottom-right", "rgba8", 6, 4, "4", Canvas(6, 4, white, (5, 3, black)));
        yield return ("center", "rgba8", 7, 7, "4", Canvas(7, 7, white, (3, 2, black)));
        yield return ("band-right", "rgba8", 8, 6, "4", Canvas(8, 6, white, [(3, 2, black), .. Column(7, 6, red)]));
        yield return ("band-bottom", "rgba8", 8, 6, "4", Canvas(8, 6, white, [(3, 2, black), .. Row(5, 8, red)]));
        yield return ("band-top", "rgba8", 8, 6, "4", Canvas(8, 6, white, [(3, 2, black), .. Row(0, 8, red)]));
        yield return ("band-left", "rgba8", 8, 6, "4", Canvas(8, 6, white, [(3, 2, black), .. Column(0, 6, red)]));
        yield return ("band-right-bottom", "rgba8", 8, 6, "4", Canvas(8, 6, white, [(3, 2, black), .. Column(7, 6, red), .. Row(5, 8, red)]));
        yield return ("bottom-right-rule", "rgba8", 6, 5, "4", Canvas(6, 5, white, (5, 4, red), (1, 1, black), (2, 3, red)));
        yield return ("crossed-bounds", "rgba8", 6, 4, "4", Canvas(6, 4, white, (5, 0, black), (0, 3, black), (5, 3, black)));

        // Degenerate canvases, and uniform images
        yield return ("single-pixel", "rgb8", 1, 1, "4", [Color("rgb8", (10, 20, 30))]);
        yield return ("single-row", "rgb8", 5, 1, "4", Canvas(5, 1, Color("rgb8", 200), (3, 0, Color("rgb8", 0))));
        yield return ("single-row-uniform", "rgb8", 3, 1, "4", Canvas(3, 1, Color("rgb8", 200)));
        yield return ("single-column", "gray8", 1, 5, "4", Canvas(1, 5, Color("gray8", 200), (0, 2, Color("gray8", 0))));
        yield return ("single-column-uniform", "gray8", 1, 3, "4", Canvas(1, 3, Color("gray8", 200)));
        yield return ("uniform", "rgba16", 5, 4, "0", Canvas(5, 4, Color("rgba16", (10, 20, 30))));
        yield return ("uniform-within-fuzz", "gray8", 4, 4, "4", [.. Enumerable.Range(0, 16).Select(i => Color("gray8", 200 + (i * 7 % 11) - 5))]);

        // The fuzz: 2 fuzz² for alpha, 6 fuzz² for the alpha-weighted color distance, so a gray level is within sqrt(2) fuzz
        // (14.4 levels at 4%) and a single channel within sqrt(6) fuzz (62.5 levels at 10%)
        foreach (var level in (int[])[241, 240])
        {
            foreach (var format in (string[])["gray8", "gray16", "rgb8", "rgba16"])
            {
                yield return ($"gray-{level}-{format}", format, 5, 5, "4", Canvas(5, 5, Color(format, 255), (3, 2, Color(format, level))));
            }
        }

        foreach (var redLevel in (int[])[193, 192, 160])
        {
            yield return ($"red-{redLevel}", "rgb8", 5, 5, "10", Canvas(5, 5, Color("rgb8", 255), (1, 3, Color("rgb8", (redLevel, 255, 255)))));
        }

        yield return ("fuzz-zero", "rgb16", 5, 4, "0", Canvas(5, 4, [1000, 2000, 3000], (4, 3, [1000, 2000, 3001])));
        yield return ("fuzz-fraction", "gray16", 3, 3, "50", Canvas(3, 3, [0], (1, 1, [46341])));
        yield return ("fuzz-fraction-background", "gray16", 3, 3, "50", Canvas(3, 3, [0], (1, 1, [46340])));

        // Alpha: transparent pixels, hidden colors, translucent pixels within and beyond the fuzz
        var clear = Color("rgba8", (0, 0, 0), 0);
        yield return ("transparent-hidden-colors", "rgba8", 6, 5, "4", Canvas(6, 5, clear, (1, 1, Color("rgba8", (255, 0, 0), 0)), (4, 1, Color("rgba8", (255, 0, 0), 5)), (2, 3, Color("rgba8", (255, 0, 0), 20))));
        yield return ("translucent-on-opaque", "rgba8", 6, 5, "4", Canvas(6, 5, white, (1, 1, Color("rgba8", (255, 255, 255), 240)), (4, 3, Color("rgba8", (0, 0, 0), 250))));
        yield return ("gray-alpha", "ga16", 5, 5, "4", Canvas(5, 5, Color("ga16", 128, 0), (2, 2, Color("ga16", 0, 30)), (3, 3, Color("ga16", 255, 0))));
    }

    private static IEnumerable<(string Name, string Format, int Width, int Height, string Fuzz, int[][] Pixels)> RandomCases(int count)
    {
        var random = new LehmerRandom(20261211);
        string[] names = [.. Formats.Keys];
        for (var index = 0; index < count; index++)
        {
            var format = random.Choice(names);
            var (_, depth, maxValue) = Formats[format];
            var width = 1 + random.Next(10);
            var height = 1 + random.Next(10);
            if (width == 1 && height == 1)
            {
                width = 2;
            }

            var fuzz = random.Choice((string[])["0", "1", "2", "3.5", "4", "5", "7.25", "10", "20", "40"]);
            var percent = double.Parse(fuzz, CultureInfo.InvariantCulture) / 100;

            int[] PickColor()
            {
                var alpha = depth is 2 or 4 ? random.Choice((int[])[0, 128, 255, 255, 255, 250]) : 255;
                var r = random.Next(256);
                var g = random.Next(256);
                var b = random.Next(256);
                return Color(format, (r, g, b), alpha);
            }

            // A difference around the fuzz: within it, at its edge or beyond
            int[] Near(int[] pixel)
            {
                var spread = Math.Max(1, (int)(maxValue * percent * random.Choice((double[])[0.5, 1.0, 1.4, 1.5, 2.0])));
                return [.. pixel.Select(sample => Math.Clamp(sample + random.Next((2 * spread) + 1) - spread, 0, maxValue))];
            }

            var background = PickColor();
            var corners = new int[3][];
            for (var i = 0; i < corners.Length; i++)
            {
                corners[i] = random.Next(4) == 0 ? PickColor() : background;
            }

            var palette = new int[1 + random.Next(3)][];
            for (var i = 0; i < palette.Length; i++)
            {
                palette[i] = PickColor();
            }

            var pixels = new int[width * height][];
            for (var i = 0; i < pixels.Length; i++)
            {
                var roll = random.Next(10);
                pixels[i] = roll < 5 ? background : roll < 8 ? Near(background) : random.Choice(palette);
            }

            // A content rectangle, and other colors in some corners
            if (random.Next(2) == 0)
            {
                var left = random.Next(width);
                var top = random.Next(height);
                var right = left + random.Next(width - left);
                var bottom = top + random.Next(height - top);
                var content = random.Choice(palette);
                for (var y = top; y <= bottom; y++)
                {
                    for (var x = left; x <= right; x++)
                    {
                        pixels[(y * width) + x] = content;
                    }
                }
            }

            pixels[width - 1] = corners[0];
            pixels[(height - 1) * width] = corners[1];
            pixels[(height * width) - 1] = corners[2];
            yield return ($"random-{index:000}", format, width, height, fuzz, pixels);
        }
    }

    /// <summary>The Lehmer generator of the cases (multiplier 48271, modulus 2^31 - 1).</summary>
    private sealed class LehmerRandom(long seed)
    {
        private long _state = seed;

        public int Next(int bound)
        {
            _state = _state * 48271 % 2147483647;
            return (int)(_state % bound);
        }

        public T Choice<T>(T[] items) => items[Next(items.Length)];
    }
}
