using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Benchmarks;

/// <summary>Quoted-printable of a text body, compared with the scalar implementation it replaced (the baseline of each category).</summary>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class QuotedPrintableBenchmarks
{
    private byte[] _text = [];
    private byte[] _quotedPrintable = [];

    [Params(1024, 64 * 1024, 1024 * 1024)]
    public int Size { get; set; }

    /// <summary>English: long runs of ASCII between the soft line breaks. French: accents (UTF-8) escaped every few bytes.</summary>
    [Params("en", "fr")]
    public string Language { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        var builder = new StringBuilder();
        while (Encoding.UTF8.GetByteCount(builder.ToString()) < Size)
        {
            if (Language == "fr")
            {
                builder.Append("Bonjour, voici le compte rendu de la réunion de mardi à Zürich : le budget = 1 200 €. \r\n");
                builder.Append("Les prochaines étapes sont décrites dans le document joint, merci de le relire avant vendredi.\r\n");
            }
            else
            {
                builder.Append("Hello, here are the minutes of the Tuesday meeting in Zurich: the budget is 1,200 USD, as agreed with the team. \r\n");
                builder.Append("The next steps are described in the attached document, please review it before Friday.\r\n");
            }
        }

        _text = Encoding.UTF8.GetBytes(builder.ToString()).AsSpan(0, Size).ToArray();
        _quotedPrintable = MimeEncodingReference.EncodeQuotedPrintable(_text);
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Decode")]
    public byte[] Decode_Scalar() => MimeEncodingReference.DecodeQuotedPrintable(_quotedPrintable);

    [Benchmark]
    [BenchmarkCategory("Decode")]
    public byte[] Decode() => MimeEncoding.DecodeQuotedPrintable(_quotedPrintable);

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Encode")]
    public byte[] Encode_Scalar() => MimeEncodingReference.EncodeQuotedPrintable(_text);

    [Benchmark]
    [BenchmarkCategory("Encode")]
    public byte[] Encode() => MimeEncoding.EncodeQuotedPrintable(_text);
}
