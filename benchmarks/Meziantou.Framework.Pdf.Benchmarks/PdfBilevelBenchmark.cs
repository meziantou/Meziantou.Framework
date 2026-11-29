using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Decodes the image of a scanned page of text, a letter page at 300 dpi of rows of glyph-like strokes, as the encoders of
/// the library write it: JBIG2 (a generic region coded with the arithmetic coder, template 0 and typical prediction) and
/// CCITT Group 4.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded benchmark data.")]
public class PdfBilevelBenchmark
{
    private const int Width = 2550;
    private const int Height = 3300;

    private PdfStream _image = null!;

    [Params(PdfBilevelCompression.Jbig2, PdfBilevelCompression.CcittGroup4)]
    public PdfBilevelCompression Compression { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var stride = (Width + 7) / 8;
        var pixels = new byte[stride * Height];
        var random = new Random(42);
        for (var line = 0; line < 60; line++)
        {
            var top = 150 + (line * 50);
            for (var x = 150; x < Width - 150;)
            {
                // A word: glyphs of a few strokes, then a space
                var letters = random.Next(2, 9);
                for (var letter = 0; letter < letters && x < Width - 150; letter++)
                {
                    var glyphWidth = random.Next(14, 26);
                    for (var stroke = 0; stroke < 3; stroke++)
                    {
                        var strokeX = x + random.Next(glyphWidth - 4);
                        var strokeTop = top + random.Next(0, 10);
                        var strokeBottom = top + 30 - random.Next(0, 6);
                        for (var y = strokeTop; y < strokeBottom; y++)
                        {
                            for (var dx = 0; dx < 4; dx++)
                            {
                                var px = strokeX + dx;
                                pixels[(y * stride) + (px >> 3)] |= (byte)(0x80 >> (px & 7));
                            }
                        }
                    }

                    x += glyphWidth;
                }

                x += random.Next(18, 30);
            }
        }

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.Letter).CreateContentBuilder().DrawImage(PdfImage.FromBilevel(pixels, Width, Height, Compression), 0, 0, 612, 792);
        var page = PdfDocument.Open(document.ToByteArray()).Pages[0];
        var images = page.Resources!.Get<PdfDictionary>(PdfName.Create("XObject"))!;
        foreach (var (name, _) in images)
        {
            _image = images.Get<PdfStream>(name)!;
        }
    }

    [Benchmark]
    public int Decode() => _image.GetDecodedData().Length;
}
