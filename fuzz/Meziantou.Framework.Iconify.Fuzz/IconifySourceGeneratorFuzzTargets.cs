using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.IconifySourceGeneration;
using Meziantou.Framework.Internals;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.IconifyFuzz;

/// <summary>
/// The icon sets are data: whatever they contain, the generator gives code that compiles and that only has the expected members, or reports a diagnostic.
/// </summary>
public static class IconifySourceGeneratorFuzzTargets
{
    private const byte Separator = 0xFF;

    private static readonly string[] CodeTokens =
    [
        "\r", "\n", "\u0085", "\u2028", "\u2029", "\u200D", "\u00A0", "\0", "\uFFFE", "///", "//", "/*", "*/", "\"", "\\", "@", "$", ";", ",", "*", ".", "-", "_", " ", "&", "<", ">", "</summary>",
        "#error", "#pragma", "class", "namespace", "public static int Injected;", "}", "home", "Home", "ho-me", "123", "load", "Equals", "to-string", "iconify-a-icons", "caf\u0065\u0301", "\uD83D\uDE00", "\uD83D",
    ];

    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Preview, DocumentationMode.Diagnose);

    private static readonly CSharpCompilation Compilation = CSharpCompilation.Create(
        "fuzz",
        syntaxTrees: null,
        [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(typeof(Iconify).Assembly.Location),
        ],
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, concurrentBuild: false));

    /// <summary>The input is the text of an icon set.</summary>
    [FuzzTarget("iconify-generator-file", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetFileSeeds))]
    [FuzzDictionary(nameof(CodeTokens))]
    internal static void File(string json)
    {
        Check([new Input("a.json", json, className: "", icons: "")]);
    }

    /// <summary>
    /// The texts of two icon sets: for each one, the name of the class, the filter of the icons, the prefix, the name, the names of two icons and of an alias, and a body.
    /// </summary>
    [FuzzTarget("iconify-generator-names")]
    [FuzzSeedSource(nameof(GetNameSeeds))]
    [FuzzDictionary(nameof(CodeTokens))]
    internal static void Names(ReadOnlySpan<byte> data)
    {
        var inputs = new Input[2];
        for (var i = 0; i < inputs.Length; i++)
        {
            var className = ReadText(ref data);
            var icons = ReadText(ref data);
            var prefix = ReadText(ref data);
            var name = ReadText(ref data);
            var icon1 = ReadText(ref data);
            var icon2 = ReadText(ref data);
            var alias = ReadText(ref data);
            var body = ReadText(ref data);
            var json = $$"""
                {
                  "prefix": {{ToJson(prefix)}},
                  "info": { "name": {{ToJson(name)}}, "author": {{ToJson(name)}}, "version": {{ToJson(body)}} },
                  "icons": { {{ToJson(icon1)}}: { "body": {{ToJson(body)}} }, {{ToJson(icon2)}}: { "body": {{ToJson(name)}}, "hidden": true } },
                  "aliases": { {{ToJson(alias)}}: { "parent": {{ToJson(icon1)}}, "rotate": 1 } }
                }
                """;
            inputs[i] = new Input(i == 0 ? "a.json" : "b.json", json, className, icons);
        }

        Check(inputs);
    }

    private static void Check(Input[] inputs)
    {
        var driver = CSharpGeneratorDriver.Create(
                [new IconifySourceGenerator().AsSourceGenerator()],
                inputs,
                ParseOptions,
                new InputOptionsProvider())
            .RunGeneratorsAndUpdateCompilation(Compilation, out var compilation, out _);
        var result = driver.GetRunResult().Results[0];
        FuzzAssert.True(result.Exception is null, $"The generator throws {result.Exception}");

        var generatedCount = 0;
        foreach (var input in inputs)
        {
            IconifyIconSetData? data = null;
            try
            {
                data = IconifyIconSetReader.Read(IconifyJsonParser.Parse(input.Content));
            }
            catch (FormatException)
            {
            }

            // An icon set is generated, or an error is reported
            var error = result.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error && diagnostic.Location.GetLineSpan().Path == input.Path);
            FuzzAssert.Equal(data is null, error?.Id is "MFICONIFY001", $"The validity of {FuzzAssert.Format(input.Content)}");
            FuzzAssert.True(error?.Id is null or "MFICONIFY001" or "MFICONIFY003", $"The error {error} is not expected");
            if (error is not null || data is null)
                continue;

            var source = result.GeneratedSources[generatedCount++].SourceText.ToString();
            CheckSource(source, data, isFiltered: input.Icons.Trim().Length > 0);
        }

        FuzzAssert.Equal(generatedCount, result.GeneratedSources.Length, "The number of generated files");

        var compilationDiagnostic = compilation.GetDiagnostics().FirstOrDefault(diagnostic => diagnostic.DefaultSeverity is not DiagnosticSeverity.Hidden);
        FuzzAssert.True(compilationDiagnostic is null, $"The code does not compile: {compilationDiagnostic}\n{compilationDiagnostic?.Location.SourceTree}");
    }

    private static void CheckSource(string source, IconifyIconSetData data, bool isFiltered)
    {
        var root = CSharpSyntaxTree.ParseText(source, ParseOptions).GetCompilationUnitRoot();
        FuzzAssert.False(root.DescendantTrivia(descendIntoTrivia: false).Any(trivia => trivia.IsDirective && !trivia.IsKind(SyntaxKind.NullableDirectiveTrivia)), $"The code has a directive:\n{source}");

        var types = ((NamespaceDeclarationSyntax)root.Members.Single()).Members;
        FuzzAssert.Equal("ClassDeclaration,StructDeclaration,StructDeclaration", string.Join(',', types.Select(type => type.Kind())), "The types");
        FuzzAssert.Equal(1, ((TypeDeclarationSyntax)types[0]).Members.Count, "The members of the class");
        FuzzAssert.Equal("Prefix,Info,Icons", string.Join(',', ((TypeDeclarationSyntax)types[1]).Members.Cast<PropertyDeclarationSyntax>().Select(property => property.Identifier.ValueText)), "The members of the icon set");

        // Each icon has a property, with its values
        var icons = data.Icons.ToDictionary(icon => icon.Name, StringComparer.Ordinal);
        var properties = ((TypeDeclarationSyntax)types[2]).Members.Cast<PropertyDeclarationSyntax>().ToArray();
        FuzzAssert.True(isFiltered || properties.Length == icons.Count, $"{properties.Length} icons are generated instead of {icons.Count}");
        foreach (var property in properties)
        {
            var arguments = ((ImplicitObjectCreationExpressionSyntax)property.ExpressionBody!.Expression).ArgumentList.Arguments;
            var name = ((LiteralExpressionSyntax)arguments[1].Expression).Token.ValueText;
            FuzzAssert.True(icons.Remove(name, out var icon), $"The icon {FuzzAssert.Format(name)} is not expected, or is generated twice");
            FuzzAssert.Equal(data.Prefix, ((LiteralExpressionSyntax)arguments[0].Expression).Token.ValueText, "The prefix");
            FuzzAssert.Equal(icon.CreateTransformedBody(), arguments[2].DescendantNodes().OfType<LiteralExpressionSyntax>().Single().Token.ValueText, "The body");
            FuzzAssert.Equal(icon.Hidden ? 8 : 7, arguments.Count, "The number of arguments");
        }
    }

    private static string ReadText(ref ReadOnlySpan<byte> data) => FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));

    // JsonSerializer replaces the lone surrogates
    private static string ToJson(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_')
            {
                sb.Append(c);
            }
            else
            {
                sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }
        }

        return sb.Append('"').ToString();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFileSeeds() => IconifyFuzzTargets.GetTestTexts().Select(seed => FuzzSeed.FromText(seed.Name, seed.Text));

    private static IEnumerable<(string Name, byte[] Data)> GetNameSeeds()
    {
        yield return CreateSeed("names", "", "", "foo-bar", "Foo & <Bar>", "home", "account-circle", "house", "<path d=\"M0 0\"/>", "", "home*;b", "foobar", "", "home", "b", "", "");
        yield return CreateSeed("class-names", "A", "home;missing", "mdi", "", "home", "", "", "", "a", "", "mdi", "", "a", "b", "c", "");
        yield return CreateSeed("identifiers", "", "", "load", "", "1-2-3", "123", "_1232", "", "", "", "123", "", "get-hash-code", "---", "a.b_c", "");
        for (var i = 0; i < CodeTokens.Length; i++)
        {
            var text = "a" + CodeTokens[i] + "b";
            yield return CreateSeed(string.Create(CultureInfo.InvariantCulture, $"token-{i:D2}"), "", "", text, text, text, CodeTokens[i], "c" + CodeTokens[i], text, text, text, "z" + text, text, text, text, text, text);
        }
    }

    private static (string Name, byte[] Data) CreateSeed(string name, params string[] texts)
    {
        var data = new List<byte>();
        foreach (var text in texts)
        {
            data.AddRange(FuzzText.Encode(text));
            data.Add(Separator);
        }

        return (name, [.. data]);
    }

    private sealed class Input(string path, string content, string className, string icons) : AdditionalText
    {
        public override string Path => path;
        public string Content => content;
        public string ClassName => className;
        public string Icons => icons;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }

    private sealed class InputOptionsProvider : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options([]);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile)
        {
            var input = (Input)textFile;
            return new Options(new(StringComparer.Ordinal)
            {
                ["build_metadata.AdditionalFiles.IconifyIconSet"] = "true",
                ["build_metadata.AdditionalFiles.IconifyClassName"] = input.ClassName,
                ["build_metadata.AdditionalFiles.IconifyIcons"] = input.Icons,
            });
        }
    }

    private sealed class Options(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
