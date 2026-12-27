using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.EmbeddedConstantsGenerator.Fuzz;

/// <summary>
/// The content and the names of the files are data: whatever they are, the generator gives code that compiles with the version of C# of
/// the project, whose values are the ones of the files, or reports an error.
/// </summary>
public static class EmbeddedConstantsGeneratorFuzzTargets
{
    private const byte Separator = 0xFF;
    private const string ProjectDirName = "fuzz-project-dir";

    private static readonly string[] LanguageVersions = ["7.3", "8.0", "10.0", "11.0", "14", "15.0", "", "invalid"];

    private static readonly string[] ContentTokens =
    [
        "\"", "\\", "\0", "\a", "\b", "\f", "\n", "\r\n", "\r", "\t", "\v", "\u001B", "\u007F", "\u0085", "\u2028", "\u2029", "\uFEFF", "\u200D", "\u202E",
        "\u00E9", "\U0001F600", "{", "}", "\"u8", "\"\"\"", "//", "/*", "\\u0041", "\\x41", "0123456789", "Hello, \"World\"!", "{ \"name\": \"demo\" }",
    ];

    private static readonly string[] NameTokens =
    [
        "Generated", "MyApp.Generated", "EmbeddedConstants", "EmbeddedFiles", "FooText", "Foo.txt", "Assets/hello.txt", "Assets/config.json", "../outside/shared.txt",
        "shared.txt", "hello-world.txt", "appsettings.Development.json", "2024-report.csv", "Same", "internal", "public", "Public", "class", "namespace", "file", "required",
        "scoped", "extension", "closed", "record", "var", "dynamic", "partial", "global", "field", "_", "Text", "Bytes", ".", "..", "/", "\\", "-", " ", "@", "0",
        "\u00E9", "e\u0301", "\u0301", "\u200D", "fi\u200Dle", "\u01C6", "\u00DF", "\u2167", "\U0001D49C", "\uFEFF", "caf\u00E9",
    ];

    private static readonly MetadataReference[] References = [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)];

    /// <summary>The first byte is the options, the rest is the content of the file.</summary>
    [FuzzTarget("embedded-constants-content")]
    [FuzzSeedSource(nameof(GetContentSeeds))]
    [FuzzDictionary(nameof(ContentTokens))]
    internal static void Content(byte options, ReadOnlySpan<byte> content)
    {
        var languageVersion = LanguageVersions[options & 7];
        var kind = (options & 0x18) switch { 0 => "Text", 8 => "Binary", _ => "Both" };
        var bytes = content.ToArray();
        var generatorOptions = CreateOptions("Generated", "EmbeddedConstants", "internal", "public", languageVersion);
        var file = new EmbeddedConstantsGeneratorTask.InputFile("sample.dat", kind, explicitName: null, GetProjectDirectory());
        var result = EmbeddedConstantsGeneratorTask.Create(generatorOptions, [file], _ => bytes);

        var expectedText = DecodeText(bytes);
        if (expectedText is null && kind is not "Binary")
        {
            FuzzAssert.Equal("MFECG0007", string.Join(',', result.Errors.Select(static error => error.Code)), "A text file must be valid UTF-8");
            return;
        }

        FuzzAssert.False(result.HasErrors, "The file is valid");
        var code = EmbeddedConstantsGeneratorTask.GenerateSource(result.Options, result.Entries);
        var members = Compile(code, languageVersion).Members;

        var hasText = false;
        var hasBytes = false;
        foreach (var member in members)
        {
            switch (member)
            {
                case FieldDeclarationSyntax field:
                    FuzzAssert.False(hasText, "There is one text member");
                    FuzzAssert.Equal("SampleText", field.Declaration.Variables.Single().Identifier.ValueText, "The name of the text member");
                    FuzzAssert.Equal(expectedText, GetString(field.Declaration.Variables.Single().Initializer!.Value), "The value of the text member");
                    hasText = true;
                    break;

                case PropertyDeclarationSyntax property:
                    FuzzAssert.False(hasBytes, "There is one byte member");
                    FuzzAssert.Equal("SampleBytes", property.Identifier.ValueText, "The name of the byte member");
                    FuzzAssert.True(bytes.AsSpan().SequenceEqual(GetBytes(property.ExpressionBody!.Expression)), $"The bytes are not the ones of the file:\n{code}");
                    hasBytes = true;
                    break;

                default:
                    FuzzAssert.True(false, $"An unexpected member is generated:\n{code}");
                    break;
            }
        }

        FuzzAssert.Equal(kind is not "Binary", hasText, "The text member");
        FuzzAssert.Equal(kind is not "Text", hasBytes, "The byte member");
    }

    /// <summary>
    /// The writer that the package shares with the generators of the repository: the first byte is the number of bytes per line and the detection of the texts,
    /// the rest is the bytes.
    /// </summary>
    [FuzzTarget("csharp-byte-literal")]
    [FuzzSeedSource(nameof(GetContentSeeds))]
    [FuzzDictionary(nameof(ContentTokens))]
    internal static void ByteLiteral(byte options, ReadOnlySpan<byte> content)
    {
        var bytes = content.ToArray();
        var bytesPerLine = (options & 0x3F) + 1;
        var detectText = (options & 0x40) is 0;
        var sb = new StringBuilder("namespace N\n{\n    class C\n    {\n        static global::System.ReadOnlySpan<byte> P =>");
        CSharpByteLiteral.AppendExpression(sb, bytes, "            ", bytesPerLine, detectText);
        sb.Append(";\n    }\n}\n");

        var code = sb.ToString();
        var property = (PropertyDeclarationSyntax)Compile(code, "14").Members.Single();
        var lines = GetLines(property.ExpressionBody!.Expression);
        FuzzAssert.True(bytes.AsSpan().SequenceEqual([.. lines.SelectMany(static line => line)]), $"The bytes are not the same:\n{code}");
        FuzzAssert.True(detectText || property.ExpressionBody.Expression is CollectionExpressionSyntax, $"The format is not the requested one:\n{code}");

        // A line only exceeds the limit when it has a single character, or to limit the depth of the concatenation
        if (property.ExpressionBody.Expression is CollectionExpressionSyntax || bytes.Length < 100)
        {
            FuzzAssert.True(lines.All(line => line.Length <= Math.Max(bytesPerLine, 4)), $"A line is too long:\n{code}");
        }
        else
        {
            FuzzAssert.True(lines.Count <= 128, $"There are too many literals:\n{code}");
        }
    }

    /// <summary>
    /// The first byte is the options, then the namespace, the name of the class, the visibility of the class and of the members, then the path and
    /// the name of each file.
    /// </summary>
    [FuzzTarget("embedded-constants-names")]
    [FuzzSeedSource(nameof(GetNameSeeds))]
    [FuzzDictionary(nameof(NameTokens))]
    internal static void Names(ReadOnlySpan<byte> data)
    {
        var options = FuzzReader.ReadByte(ref data);
        var languageVersion = LanguageVersions[options & 7];
        var kind = (options & 0x18) switch { 0 => "text", 8 => "BINARY", _ => "Both" };
        var ns = ReadText(ref data);
        var className = ReadText(ref data);
        var classVisibility = ReadText(ref data);
        var memberVisibility = ReadText(ref data);

        var files = new List<EmbeddedConstantsGeneratorTask.InputFile>();
        while (!data.IsEmpty)
        {
            // The operating system does not allow a null character in a path
            var path = ReadText(ref data).Replace("\0", "", StringComparison.Ordinal);
            var name = ReadText(ref data);
            files.Add(new(path, kind, name, GetProjectDirectory()));
        }

        var generatorOptions = CreateOptions(ns, className, classVisibility, memberVisibility, languageVersion);
        var result = EmbeddedConstantsGeneratorTask.Create(generatorOptions, files, static _ => "a"u8.ToArray());
        foreach (var error in result.Errors)
        {
            FuzzAssert.True(error.Code is "MFECG0001" or "MFECG0002" or "MFECG0005" or "MFECG0009" or "MFECG0010", $"{error.Code} is not about a name");
        }

        // A name is not rejected without a reason
        if (result.Errors.Any(static error => error.Code is "MFECG0002"))
        {
            FuzzAssert.False(IsValidTypeName(className, languageVersion), $"{FuzzAssert.Format(className)} is a valid name");
        }

        if (result.HasErrors)
            return;

        var code = EmbeddedConstantsGeneratorTask.GenerateSource(result.Options, result.Entries);
        if (!ns.Contains(ProjectDirName, StringComparison.Ordinal))
        {
            FuzzAssert.False(code.Contains(ProjectDirName, StringComparison.Ordinal) && !files.Exists(static file => file.OriginalPath.Contains(ProjectDirName, StringComparison.Ordinal)), $"A name comes from an absolute path:\n{code}");
        }

        var type = Compile(code, languageVersion);
        var expectedCount = files.Count * (kind is "Both" ? 2 : 1);
        FuzzAssert.Equal(expectedCount, type.Members.Count, "The number of members");
    }

    private static ClassDeclarationSyntax Compile(string code, string languageVersion)
    {
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(GetLanguageVersion(languageVersion), DocumentationMode.Diagnose));
        var root = tree.GetCompilationUnitRoot();
        FuzzAssert.Equal(code, root.ToFullString(), "The code round-trips");

        var compilation = CSharpCompilation.Create("fuzz", [tree], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, concurrentBuild: false, checkOverflow: true));
        var error = compilation.GetDiagnostics().FirstOrDefault(static diagnostic => diagnostic.Severity is not DiagnosticSeverity.Hidden);
        FuzzAssert.True(error is null, $"The code does not compile with C# {languageVersion}: {error}\n{code}");

        var ns = (NamespaceDeclarationSyntax)root.Members.Single();
        return (ClassDeclarationSyntax)ns.Members.Single();
    }

    // The generator uses the oldest version it supports when it does not know the version
    private static LanguageVersion GetLanguageVersion(string value) => LanguageVersionFacts.TryParse(value, out var result) && value.Length > 0 ? result : LanguageVersion.CSharp7_3;

    private static bool IsValidTypeName(string name, string languageVersion)
    {
        if (!SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) is not SyntaxKind.None || name.Any(static ch => char.GetUnicodeCategory(ch) is UnicodeCategory.Format))
            return false;

        var tree = CSharpSyntaxTree.ParseText($"internal static partial class {name} {{ }}", new CSharpParseOptions(GetLanguageVersion(languageVersion)));
        var compilation = CSharpCompilation.Create("fuzz", [tree], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, concurrentBuild: false));
        return compilation.GetDiagnostics().All(static diagnostic => diagnostic.Severity is not DiagnosticSeverity.Error);
    }

    private static string? GetString(ExpressionSyntax expression) => ((LiteralExpressionSyntax)expression).Token.Value as string;

    private static byte[] GetBytes(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.Utf8StringLiteralExpression):
                return Encoding.UTF8.GetBytes(literal.Token.ValueText);

            case ArrayCreationExpressionSyntax array:
                return [.. array.Initializer!.Expressions.Select(static value => (byte)(int)((LiteralExpressionSyntax)value).Token.Value!)];

            default:
                FuzzAssert.Equal("global::System.ReadOnlySpan<byte>.Empty", expression.ToString(), "The bytes");
                return [];
        }
    }

    /// <summary>Gets the bytes of each literal of a concatenation, or of each line of a collection expression.</summary>
    private static List<byte[]> GetLines(ExpressionSyntax expression)
    {
        if (expression is CollectionExpressionSyntax collection)
        {
            return [.. collection.Elements
                .GroupBy(static element => element.GetLocation().GetLineSpan().StartLinePosition.Line)
                .Select(static line => line.Select(static element => (byte)(int)((LiteralExpressionSyntax)((ExpressionElementSyntax)element).Expression).Token.Value!).ToArray())];
        }

        var lines = new List<byte[]>();
        while (expression is BinaryExpressionSyntax binary)
        {
            lines.Add(GetBytes(binary.Right));
            expression = binary.Left;
        }

        lines.Add(GetBytes(expression));
        lines.Reverse();
        return lines;
    }

    private static string? DecodeText(byte[] bytes)
    {
        try
        {
            var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
            return text.Length > 0 && text[0] is '\uFEFF' ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static EmbeddedConstantsGeneratorTask.GeneratorOptions CreateOptions(string ns, string className, string classVisibility, string memberVisibility, string languageVersion)
    {
        return new(ns, className, classVisibility, memberVisibility, GetProjectDirectory(), languageVersion, supportReadOnlySpan: true);
    }

    private static string GetProjectDirectory() => Path.Combine(Path.GetTempPath(), ProjectDirName);

    private static string ReadText(ref ReadOnlySpan<byte> data) => FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));

    private static IEnumerable<(string Name, byte[] Data)> GetContentSeeds()
    {
        // The files of the unit tests, and each character that needs an escape sequence
        byte[][] contents =
        [
            [],
            [0x89, 0x50, 0x4E, 0x47],
            [0x89, 0x50, 0x4E, 0x47, .. Enumerable.Range(0, 16).Select(static i => (byte)i)],
            [0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}'],
            [0xEF, 0xBB, 0xBF],
            [0xED, 0xA0, 0x80],
            [0xFF],
            FuzzText.Encode("{}"),
            FuzzText.Encode("Hello"),
            FuzzText.Encode(string.Concat(ContentTokens)),
            .. ContentTokens.Select(FuzzText.Encode),
        ];

        var index = 0;
        foreach (var content in contents)
        {
            // Text and bytes with C# 7.3 and 11
            foreach (var options in (byte[])[0x10, 0x13, 0x08, 0x0B])
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"content-{index++:D4}"), [options, .. content]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNameSeeds()
    {
        yield return CreateNameSeed("example", 0x13, "MyApp.Generated", "EmbeddedFiles", "internal", "public", "Assets/hello.txt", "", "Assets/logo.bin", "", "Assets/config.json", "ConfigJson");
        yield return CreateNameSeed("duplicate", 0x10, "Generated", "EmbeddedConstants", "internal", "public", "Assets/first.txt", "Same", "Assets/second.txt", "Same");
        yield return CreateNameSeed("path-based", 0x10, "Generated", "EmbeddedConstants", "public", "internal", "Folder1/data.json", "", "Folder2/data.json", "");
        yield return CreateNameSeed("outside", 0x00, "Generated", "EmbeddedConstants", "internal", "public", "shared.txt", "", "../outside/shared.txt", "");
        yield return CreateNameSeed("member-matches-class", 0x00, "Generated", "FooText", "internal", "public", "Assets/Foo.txt", "");
        yield return CreateNameSeed("format-character", 0x00, "Generated", "EmbeddedConstants", "internal", "public", "caf\u200De.txt", "", "cafe.txt", "");

        var index = 0;
        foreach (var token in NameTokens)
        {
            foreach (var options in (byte[])[0x10, 0x14, 0x15])
            {
                yield return CreateNameSeed(string.Create(CultureInfo.InvariantCulture, $"class-{index:D4}"), options, "Generated", token, "internal", "public", "a.txt", "");
                yield return CreateNameSeed(string.Create(CultureInfo.InvariantCulture, $"namespace-{index:D4}"), options, "A." + token, "EmbeddedConstants", "Public", "Internal", "a.txt", "");
                yield return CreateNameSeed(string.Create(CultureInfo.InvariantCulture, $"file-{index:D4}"), options, "Generated", "EmbeddedConstants", "internal", "public", token, "", "a/" + token, "", "b.txt", token);
                index++;
            }
        }
    }

    private static (string Name, byte[] Data) CreateNameSeed(string name, byte options, params string[] texts)
    {
        var data = new List<byte> { options };
        foreach (var text in texts)
        {
            data.AddRange(FuzzText.Encode(text));
            data.Add(Separator);
        }

        return (name, [.. data]);
    }
}
