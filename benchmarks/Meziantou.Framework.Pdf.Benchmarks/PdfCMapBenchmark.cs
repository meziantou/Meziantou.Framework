using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Extracts the text of a page whose composite font has a ToUnicode CMap of the size of the CMaps of the fonts of large
/// character collections (Chinese, Japanese, Korean): blocks of 100 codes mapped one by one, and ranges. The CMap is read
/// each time the document is opened.
/// </summary>
[MemoryDiagnoser]
public class PdfCMapBenchmark
{
    private byte[] _data = [];

    [Params(2_000, 20_000)]
    public int CodeCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var cmap = new StringBuilder("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Bench def 1 begincodespacerange <0000> <FFFF> endcodespacerange\n");
        for (var block = 0; block < CodeCount / 100; block++)
        {
            cmap.Append("100 beginbfchar\n");
            for (var i = 0; i < 100; i++)
            {
                var code = (block * 100) + i;
                cmap.Append(CultureInfo.InvariantCulture, $"<{code:X4}> <{0x4E00 + code:X4}>\n");
            }

            cmap.Append("endbfchar\n");
        }

        cmap.Append("1 beginbfrange <F000> <F0FF> <0041> endbfrange endcmap CMapName currentdict /CMap defineresource pop end end");
        _data = WriteFile(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type0 /BaseFont /X /Encoding /Identity-H /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /X /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> >>] /ToUnicode 6 0 R >>",
            Stream("BT /F1 12 Tf 72 720 Td <0001 0002 0003 F010> Tj ET"),
            Stream(cmap.ToString()));
    }

    [Benchmark]
    public int ExtractText() => PdfDocument.Open(_data).Pages[0].ExtractText().Length;

    private static string Stream(string content) => "<< /Length " + Encoding.Latin1.GetByteCount(content).ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + content + "\nendstream";

    private static byte[] WriteFile(params string[] objects)
    {
        var builder = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(builder.Length);
            builder.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = builder.Length;
        builder.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            builder.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        builder.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(builder.ToString());
    }
}
