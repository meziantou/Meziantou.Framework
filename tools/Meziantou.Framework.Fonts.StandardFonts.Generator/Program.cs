using Meziantou.Framework;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Fonts.StandardFonts.Generator;

// Encodes the metrics of the 14 standard fonts of PDF, read from the AFM files of Core14_AFMs.zip
// (src/Meziantou.Framework.Fonts/Afm/StandardFonts/*.afm), into src/Meziantou.Framework.Fonts/Afm/StandardFonts.bin, the
// resource that AfmFontMetrics.GetStandardFont reads. The layout of the file is described in AfmStandardFontsReader.
//
//   dotnet run --project tools/Meziantou.Framework.Fonts.StandardFonts.Generator

if (!FullPath.CurrentDirectory().TryFindGitRepositoryRoot(out var root))
    throw new InvalidOperationException("Cannot find git root from " + FullPath.CurrentDirectory());

var afmDirectory = root / "src" / "Meziantou.Framework.Fonts" / "Afm" / "StandardFonts";
var outputPath = root / "src" / "Meziantou.Framework.Fonts" / "Afm" / "StandardFonts.bin";

var fonts = new List<AfmFontMetrics>();
foreach (var name in AfmFontMetrics.StandardFontNames)
{
    var path = afmDirectory / (name + ".afm");
    using var stream = File.OpenRead(path);
    var metrics = AfmFontMetrics.Load(stream);
    if (metrics.FontName != name)
        throw new InvalidOperationException($"'{path}' is the AFM file of '{metrics.FontName}', not of '{name}'");

    fonts.Add(metrics);
}

var content = StandardFontsEncoder.Encode(fonts);
if (File.Exists(outputPath) && File.ReadAllBytes(outputPath).AsSpan().SequenceEqual(content))
{
    Console.WriteLine($"'{outputPath}' is up to date ({content.Length} bytes)");
    return 0;
}

File.WriteAllBytes(outputPath, content);
Console.WriteLine($"'{outputPath}' has been updated ({content.Length} bytes)");
return 1;
