using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Fonts.Fuzz;

/// <summary>
/// An AFM file must only fail to load with <see cref="InvalidFontException"/>, <see cref="UnsupportedFontFeatureException"/>
/// or <see cref="FontResourceLimitException"/>; its bytes, its text and a stream of its bytes give the same metrics, and
/// every value of the metrics is a number in range.
/// </summary>
public static class AfmFuzzTargets
{
    private static readonly FontResourceLimits Limits = new() { MaxEncodedBytes = 1024 * 1024 };

    // The keywords of the sections and of the values, and the edge cases of the numbers, the hexadecimal codes and the
    // booleans
    private static readonly string[] AfmTokens =
    [
        "StartFontMetrics 4.1", "EndFontMetrics", "StartCharMetrics", "EndCharMetrics", "StartKernData", "EndKernData", "StartKernPairs",
        "StartKernPairs0", "StartKernPairs1", "EndKernPairs", "StartTrackKern", "EndTrackKern", "StartComposites", "EndComposites",
        "StartDirection", "EndDirection", "StartMasterFontMetrics", "MetricsSets", "IsBaseFont", "IsCIDFont", "IsFixedV", "IsFixedPitch",
        "VVector", "CharWidth", "FontBBox", "CapHeight", "XHeight", "Ascender", "Descender", "StdHW", "StdVW", "UnderlinePosition",
        "UnderlineThickness", "ItalicAngle", "MappingScheme", "EscChar", "Characters", "Comment", "FontName", "EncodingScheme",
        "C ", "CH ", "WX ", "W0X ", "W1X ", "WY ", "W ", "W0 ", "W1 ", "VV ", "N ", "B ", "L ", "KP ", "KPX ", "KPY ", "KPH ", "TrackKern ",
        "CC ", "PCC ", "; ", "\r\n", "\n", "\r", "0", "-1", "-0", "1.5", ".5", "-.", "1e30", "1e-30", "16777217", "NaN", "Infinity", "2147483648",
        "-2147483649", "<>", "<0>", "<FFFFFFFF>", "<7FFFFFFF>", "<zz>", "true", "false",
        "StartDirection 2", "MetricsSets 2", "StartKernPairs1 2", "StartTrackKern 1", "TrackKern -1 72 -1 6 0", "StartComposites 1",
        "CC Aacute 2 ; PCC A 0 0 ; PCC acute 194 214 ;", "KPH <41> <56> -70 0", "CH <41> ; W 1 2 ; W1 3 4 ; VV 5 6 ; N A ;", "VVector 500 880", "CharWidth 600 0",
    ];

    /// <summary>
    /// Reads an AFM file from its bytes, from its text (its bytes as ISO-8859-1 characters) and from a stream that gives a
    /// few bytes at a time and can be seekable or not: the three give the same outcome, and the same metrics. Every value
    /// of the metrics is a number within the largest coordinate (the interpolation of a track kerning can round past it by a
    /// fraction), and each character is found by its name and by its code. The text is the file without its byte order
    /// mark of UTF-8, which the bytes skip. The input is a byte of the reads of the stream
    /// (bit 0: seekable, bits 1 to 4: the most bytes of a read, 1 to 16), then the file.
    /// </summary>
    [FuzzTarget("fonts-afm", MaxLength = 96 * 1024)]
    [FuzzSeedSource(nameof(GetAfmSeeds))]
    [FuzzDictionary(nameof(AfmTokens))]
    internal static void Afm(byte streamOptions, ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        var (metrics, loaded) = LoadAfm(() => AfmFontMetrics.Load(input, Limits));
        // The bytes skip a byte order mark of UTF-8, which is not a character of the text
        var text = Encoding.Latin1.GetString(input.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? input.AsSpan(3) : input);
        var (_, parsed) = LoadAfm(() => AfmFontMetrics.Parse(text));
        var (_, streamed) = LoadAfm(() =>
        {
            using var stream = new ChunkedStream(input, (streamOptions & 1) != 0, 1 + ((streamOptions >> 1) & 15));
            return AfmFontMetrics.Load(stream, Limits);
        });
        FuzzAssert.Equal(loaded, parsed, "The text of the file and its bytes give other metrics");
        FuzzAssert.Equal(loaded, streamed, "A stream of the file and its bytes give other metrics");
        if (metrics is null)
            return;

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
            FuzzAssert.True(character.Name is null || metrics.GetCharacter(character.Name) is not null, $"The character '{character.Name}' is not found by its name");
            FuzzAssert.True(character.Code < 0 || metrics.GetCharacterByCode(character.Code) is not null, $"The character {character.Code} is not found by its code");
        }

        CheckKerning(metrics.KerningPairs, metrics.GetKerning, metrics.GetKerning, values);
        CheckKerning(metrics.VerticalKerningPairs, metrics.GetVerticalKerning, metrics.GetVerticalKerning, values);

        foreach (var track in metrics.TrackKerning)
        {
            values.AddRange([metrics.GetTrackKerning(track.Degree, 1), metrics.GetTrackKerning(track.Degree, 12), metrics.GetTrackKerning(track.Degree, 1000), track.GetKerning((track.MinPointSize + track.MaxPointSize) / 2)]);
        }

        foreach (var composite in metrics.Composites)
        {
            values.AddRange(composite.Parts.SelectMany(part => (double[])[part.DeltaX, part.DeltaY]));
        }

        foreach (var value in values)
        {
            FuzzAssert.True(Math.Abs(value) <= FontErrors.MaxCoordinate + 1, $"A metric of the AFM file is {value}");
        }
    }

    /// <summary>Checks that each pair of names and of codes has the vector of the first pair of the file that has them.</summary>
    private static void CheckKerning(IReadOnlyList<AfmKerningPair> pairs, Func<string, string, AfmVector> getByName, Func<int, int, AfmVector> getByCode, List<double> values)
    {
        var names = new HashSet<(string, string)>();
        var codes = new HashSet<(int, int)>();
        foreach (var pair in pairs)
        {
            values.AddRange([pair.X, pair.Y]);
            if (pair is { First: { } first, Second: { } second } && names.Add((first, second)))
            {
                FuzzAssert.Equal(new AfmVector(pair.X, pair.Y), getByName(first, second), $"The pair '{first}' '{second}' has another kerning");
            }

            if (pair is { FirstCode: { } firstCode, SecondCode: { } secondCode } && codes.Add((firstCode, secondCode)))
            {
                FuzzAssert.Equal(new AfmVector(pair.X, pair.Y), getByCode(firstCode, secondCode), $"The pair of the codes {firstCode} and {secondCode} has another kerning");
            }
        }
    }

    /// <summary>Reads an AFM file: its metrics and a description of everything they hold, or the name of the documented exception.</summary>
    private static (AfmFontMetrics? Metrics, string Description) LoadAfm(Func<AfmFontMetrics> load)
    {
        AfmFontMetrics metrics;
        try
        {
            metrics = load();
        }
        catch (Exception exception) when (exception is InvalidFontException or UnsupportedFontFeatureException or FontResourceLimitException)
        {
            return (null, exception.GetType().Name);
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

        return (metrics, description.ToString());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAfmSeeds()
    {
        // The AFM files of the 14 standard fonts, whose metrics the library embeds, read through streams of each kind
        var assembly = typeof(AfmFuzzTargets).Assembly;
        var index = 0;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Seeds/afm/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name["Seeds/afm/".Length..], [(byte)(index++ * 7), .. memory.ToArray()]);
        }

        // The sections the standard files do not have: vertical metrics, track kerning, composites, a second direction
        yield return FuzzSeed.FromText("sections", [0x0B], """
            StartFontMetrics 4.1
            FontName Test
            IsCIDFont false
            MetricsSets 2
            StartDirection 0
            UnderlinePosition -100
            UnderlineThickness 50
            ItalicAngle -12.5
            CharWidth 600 0
            IsFixedPitch true
            EndDirection
            StartDirection 1
            CharWidth 0 1000
            EndDirection
            VVector 500 880
            IsFixedV true
            StartCharMetrics 3
            C 65 ; W 1 2 ; W1 3 4 ; VV 5 6 ; N A ; B 0 0 600 700 ; L B AB ;
            CH <42> ; WX 600 ; N B ;
            C -1 ; WX 250 ; N acute ;
            EndCharMetrics
            StartKernData
            StartKernPairs1 2
            KPY A B 20
            KPH <41> <42> -70 0
            EndKernPairs
            StartTrackKern 1
            TrackKern -1 6 -0.5 72 -3
            EndTrackKern
            EndKernData
            StartComposites 1
            CC Aacute 2 ; PCC A 0 0 ; PCC acute 194 214 ;
            EndComposites
            EndFontMetrics
            """);

        // The same pairs twice, of names and of codes, in both directions, and a character of a code only
        yield return FuzzSeed.FromText("pairs-twice", [0x0B], """
            StartFontMetrics 4.1
            FontName Test
            StartCharMetrics 3
            C 65 ; WX 600 ; N A ; L B AB ; L C AC ;
            C 66 ; WX 600 ; N B ;
            C 67
            EndCharMetrics
            StartKernData
            StartKernPairs0 4
            KPX A B 20
            KPX A B 30
            KPH <41> <42> -70 0
            KPX B C 5
            EndKernPairs
            StartKernPairs1 2
            KPY A B 20
            KPY A B 40
            EndKernPairs
            EndKernData
            EndFontMetrics
            """);
    }

    /// <summary>A stream of bytes that gives at most a few of them at each read, and that can be seekable or not.</summary>
    private sealed class ChunkedStream(byte[] data, bool canSeek, int maxBytesPerRead) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => canSeek;

        public override bool CanWrite => false;

        public override long Length => canSeek ? data.Length : throw new NotSupportedException();

        public override long Position
        {
            get => canSeek ? _position : throw new NotSupportedException();
            set => _position = canSeek ? (int)Math.Clamp(value, 0, data.Length) : throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = Math.Min(Math.Min(buffer.Length, maxBytesPerRead), data.Length - _position);
            data.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            if (!canSeek)
                throw new NotSupportedException();

            Position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => data.Length + offset,
            };
            return _position;
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
