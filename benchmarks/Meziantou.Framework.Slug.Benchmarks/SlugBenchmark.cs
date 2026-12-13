using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.SlugBenchmarks;

[MemoryDiagnoser]
public class SlugBenchmark
{
    private const string AccentedTitle = "Crème brûlée à la française et gâteau à la cerise";

    private readonly SlugOptions _lowerCaseOptions = new() { CasingTransformation = CasingTransformation.ToLowerCase };
    private readonly SlugOptions _unlimitedOptions = new() { MaximumLength = 0 };
    private string _text = "";

    [Params("Ascii", "Accented", "Long")]
    public string Text { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _text = Text switch
        {
            "Ascii" => "How to generate a URL-friendly slug in .NET 11?!",
            "Accented" => AccentedTitle,
            _ => string.Join(". ", Enumerable.Repeat(AccentedTitle, 18)),
        };
    }

    [Benchmark]
    public string Default() => Slug.Create(_text);

    [Benchmark]
    public string LowerCase() => Slug.Create(_text, _lowerCaseOptions);

    [Benchmark]
    public string Unlimited() => Slug.Create(_text, _unlimitedOptions);
}
