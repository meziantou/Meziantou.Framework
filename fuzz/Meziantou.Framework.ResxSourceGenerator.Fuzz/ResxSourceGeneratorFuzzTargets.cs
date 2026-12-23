using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Meziantou.Framework.Collections;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.ResxSourceGenerator.Fuzz;

/// <summary>
/// The texts of the resx files, the names of the files and the metadata are data: whatever they are, the generator gives code that compiles
/// and that only has the expected members, or reports a diagnostic. The number of arguments of a <c>Format</c> method is
/// <see cref="CompositeFormat.MinimumArgumentCount"/>, so it never throws when it is called.
/// </summary>
public static partial class ResxSourceGeneratorFuzzTargets
{
    private const byte Separator = 0xFF;
    private const string ProjectDirName = "fuzz-project-dir";

    private static readonly string[] FormatTokens =
    [
        "{", "}", "{{", "}}", "{0}", "{1}", "{99}", "{100}", "{0,10}", "{0,-10:N2}", "{0:{{N}}}", ":N2}", ",", "-", ":", " ", "0", "9", "999999", "1000000",
    ];

    private static readonly string[] CodeTokens =
    [
        "\r", "\n", "\u0085", "\u2028", "\u2029", "\u200D", "\u00A0", "\0", "///", "//", "/*", "*/", "\"", "\\", "@", "$", ";", ".", "+", "-", "_", " ",
        "class", "record", "namespace", "public static int Injected;", "}", "ToString", "Culture", "GetString", "ResourceManager", "resourceMan",
        "Format", "__Format", "__compositeFormats", "System.Byte[], mscorlib", "System.Environment+SpecialFolder", "[", "]", "[,]", "`1", "caf\u0065\u0301",
    ];

    private static readonly string[] XmlTokens =
    [
        "<root>", "</root>", "<data name=\"", "<data", "</data>", "<value>", "</value>", "<comment>", "</comment>", " type=\"", " mimetype=\"", " comment=\"",
        "System.Resources.ResXFileRef, System.Windows.Forms", "System.Resources.ResXNullRef, System.Windows.Forms", "a.txt;System.String, mscorlib;utf-8",
        "&#x2028;", "&#x85;", "&#xD;", "&lt;", "<!--", "-->", "<![CDATA[", "]]>", "xmlns:mfrg=\"https://meziantou.net/meziantou.framework/resxgenerator\"",
        "<mfrg:parameter name=\"", "\" />", "\">",
    ];

    private static readonly MetadataReference[] References = [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)];

    /// <summary>The number of arguments is the one of the framework.</summary>
    [FuzzTarget("resx-format-string")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(FormatTokens))]
    internal static void FormatString(string text)
    {
        CompositeFormat? expected = null;
        try
        {
            expected = CompositeFormat.Parse(text);
        }
        catch (FormatException)
        {
        }

        var actual = FormatStringParser.Parse(text, isNetFramework: false);
        if (expected is null)
        {
            FuzzAssert.True(actual.Kind is not FormatStringKind.Valid, $"{FuzzAssert.Format(text)} is not a valid format");
        }
        else if (actual.Kind is FormatStringKind.InvalidFormat or FormatStringKind.NotAFormat)
        {
            // string.Format limits the alignment, CompositeFormat does not
            FuzzAssert.True(TooLargeAlignmentRegex().IsMatch(text), $"{FuzzAssert.Format(text)} is a valid format");
        }
        else if (actual.Kind is FormatStringKind.TooManyArguments)
        {
            // CompositeFormat does not detect the overflow of an index, so its number of arguments can be low. string.Format rejects these indexes.
            FuzzAssert.True(expected.MinimumArgumentCount > FormatStringParser.MaxArgumentCount || TooLargeIndexRegex().IsMatch(text), $"{FuzzAssert.Format(text)} does not have too many arguments");
        }
        else
        {
            FuzzAssert.Equal(new FormatStringInfo(FormatStringKind.Valid, expected.MinimumArgumentCount), actual, $"The arguments of {FuzzAssert.Format(text)}");
        }

        if (actual.Kind is not FormatStringKind.Valid)
        {
            FuzzAssert.Equal(0, actual.ArgumentCount, $"{FuzzAssert.Format(text)} has no Format method");
        }

        // .NET Framework only adds the escaped braces in the format of a placeholder
        var netFramework = FormatStringParser.Parse(text, isNetFramework: true);
        if (actual.Kind is FormatStringKind.Valid or FormatStringKind.TooManyArguments)
        {
            FuzzAssert.Equal(actual, netFramework, $"The arguments of {FuzzAssert.Format(text)} on .NET Framework");
        }
        else
        {
            FuzzAssert.True(netFramework.Kind == actual.Kind || EscapedBraceInFormatRegex().IsMatch(text), $"{FuzzAssert.Format(text)} is not a valid format on .NET Framework");
        }
    }

    /// <summary>The first byte is the options of the compilation, the rest is the text of a resx file.</summary>
    [FuzzTarget("resx-file", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetFileSeeds))]
    [FuzzDictionary(nameof(XmlTokens))]
    [FuzzDictionary(nameof(CodeTokens))]
    [FuzzDictionary(nameof(FormatTokens))]
    internal static void File(byte options, string content)
    {
        CheckFiles(options, [("test.resx", content)]);
    }

    /// <summary>
    /// The first byte is the options, then the texts of a resource: name, value, comment, type, mimetype, name of the parameter, name of
    /// another resource, and value of the first one in a localized file.
    /// </summary>
    [FuzzTarget("resx-resource")]
    [FuzzSeedSource(nameof(GetResourceSeeds))]
    [FuzzDictionary(nameof(CodeTokens))]
    [FuzzDictionary(nameof(FormatTokens))]
    internal static void Resource(ReadOnlySpan<byte> data)
    {
        var options = FuzzReader.ReadByte(ref data);
        var name = ReadXmlText(ref data);
        var value = ReadXmlText(ref data);
        var comment = ReadXmlText(ref data);
        var type = ReadXmlText(ref data);
        var mimeType = ReadXmlText(ref data);
        var parameterName = ReadXmlText(ref data);
        var otherName = ReadXmlText(ref data);
        var localizedValue = ReadXmlText(ref data);

        XNamespace generatorNamespace = "https://meziantou.net/meziantou.framework/resxgenerator";
        var parameter = new XElement(generatorNamespace + "parameter", new XAttribute("name", parameterName), new XAttribute("comment", comment));
        var neutral = new XElement("root",
            new XElement("data",
                new XAttribute("name", name),
                (options & 12) switch
                {
                    0 => null,
                    4 => new XAttribute("type", type),
                    _ => new XAttribute("type", "System.Resources.ResXFileRef, System.Windows.Forms"),
                },
                (options & 16) != 0 ? new XAttribute("mimetype", mimeType) : null,
                new XElement("value", value),
                new XElement("comment", comment),
                parameter),
            new XElement("data", new XAttribute("name", otherName), new XElement("value", localizedValue)));
        var localized = new XElement("root", new XElement("data", new XAttribute("name", name), new XElement("value", localizedValue), new XElement("comment", value)));

        CheckFiles(options, [("test.fr.resx", ToXml(localized)), ("test.resx", ToXml(neutral))]);
    }

    /// <summary>The first byte is the options, then the path of the file, the root namespace, the namespace and the name of the class.</summary>
    [FuzzTarget("resx-names")]
    [FuzzSeedSource(nameof(GetNameSeeds))]
    [FuzzDictionary(nameof(CodeTokens))]
    internal static void Names(ReadOnlySpan<byte> data)
    {
        var options = FuzzReader.ReadByte(ref data);
        var path = ReadText(ref data).Replace("\0", "", StringComparison.Ordinal);
        var rootNamespace = ReadText(ref data);
        var ns = ReadText(ref data);
        var className = ReadText(ref data);

        var projectDir = Path.Combine(Path.GetTempPath(), ProjectDirName);
        var fileOptions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["build_metadata.AdditionalFiles.Namespace"] = (options & 4) != 0 ? ns : "",
            ["build_metadata.AdditionalFiles.ClassName"] = (options & 8) != 0 ? className : "",
            ["build_property.RootNamespace"] = rootNamespace,
            ["build_property.ProjectDir"] = projectDir,
        };
        var file = new InMemoryAdditionalText(projectDir + Path.DirectorySeparatorChar + path + ".resx", "<root><data name=\"Sample\"><value>{0}</value></data></root>");

        // The driver also checks the name of the generated file
        var compilation = CSharpCompilation.Create("fuzz", syntaxTrees: null, References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create([new ResxGenerator().AsSourceGenerator()], [file], optionsProvider: new InMemoryOptionsProvider(fileOptions))
            .RunGenerators(compilation);
        var result = driver.GetRunResult().Results[0];
        FuzzAssert.True(result.Exception is null, $"The generator throws {result.Exception}");

        // An invalid metadata is reported, but the names of the files and of the project are always converted
        var input = new ResxInput(ResxFile.Load(file, includePositions: false, CancellationToken.None), ResxGeneratorCommon.GetFileOptions(new InMemoryOptions(fileOptions)));
        var diagnostics = new List<string>();
        var group = ResxGeneratorCommon.GetResxGroups([input], ResxGeneratorCommon.GetGlobalOptions(new InMemoryOptions(fileOptions)))[0];
        _ = ResxGeneratorCommon.GetSettings(group, "fuzz", (descriptor, _, _, _) => diagnostics.Add(descriptor.Id));
        FuzzAssert.Equal(diagnostics.Count == 0 ? 1 : 0, result.GeneratedSources.Length, "An error is reported when nothing is generated");
        FuzzAssert.True((options & 12) != 0 || diagnostics.Count == 0, "The names of the files are not reported");
        if (diagnostics.Count > 0)
        {
            FuzzAssert.True(diagnostics.TrueForAll(id => id is "MFRG0007"), "Only the names are invalid");
            return;
        }

        var code = result.GeneratedSources[0].SourceText.ToString();
        var isDirectoryInInput = ((string[])[path, rootNamespace, ns, className]).Any(value => value.Contains(ProjectDirName, StringComparison.Ordinal));
        foreach (var absolutePath in isDirectoryInInput ? [] : (string[])[projectDir, projectDir.Replace('\\', '/'), projectDir.Replace("\\", "\\\\", StringComparison.Ordinal)])
        {
            FuzzAssert.False(code.Contains(absolutePath, StringComparison.Ordinal), $"The code contains an absolute path:\n{code}");
        }

        var root = ParseCode(code);
        FuzzAssert.Equal(2, GetClasses(root).Length, "The number of classes");
        Compile(root.SyntaxTree);
    }

    private static void CheckFiles(byte options, (string Path, string Content)[] files)
    {
        var fileOptions = ResxGeneratorCommon.GetFileOptions(new InMemoryOptions([]));
        var globalOptions = new ResxGlobalOptions("Fuzz", ProjectDir: null, DefaultResourcesNamespace: null, DefaultResourcesVisibility: "public");
        var groups = ResxGeneratorCommon.GetResxGroups(files.Select(file => new ResxInput(ResxFile.Parse(file.Path, file.Content, includePositions: true), fileOptions)), globalOptions);
        FuzzAssert.Equal(1, groups.Length, "The number of groups");
        var group = groups[0];

        var diagnostics = new List<(string Id, string Name)>();
        void Report(DiagnosticDescriptor descriptor, string path, ResxPosition position, params object[] messageArgs)
        {
            // The XML reader gives no position when the document is empty
            FuzzAssert.True(position is { Line: > 0, Column: > 0 } || (descriptor.Id is "MFRG0001" && position == default), $"The position of {descriptor.Id} is not known");
            diagnostics.Add((descriptor.Id, descriptor.Id switch { "MFRG0005" => (string)messageArgs[0], "MFRG0006" => (string)messageArgs[1], _ => "" }));
        }

        var isNetFramework = (options & 32) != 0;
        var settings = ResxGeneratorCommon.GetSettings(group, "fuzz", Report);
        var code = ResxGenerator.GenerateCode(group, new CompilationInfo("fuzz", SupportNullableReferenceTypes: (options & 1) == 0, SupportCompositeFormat: (options & 2) == 0, isNetFramework));
        if (settings is null)
        {
            FuzzAssert.True(code is null, "No code is generated for an invalid file");
            FuzzAssert.True(diagnostics.Count > 0 && diagnostics.TrueForAll(diagnostic => diagnostic.Id is "MFRG0001"), "An invalid file is reported");
            return;
        }

        FuzzAssert.True(code is not null, "The code of a valid file is generated");
        var entries = group.Files.SelectMany(file => file.Content.Entries).ToArray();

        // The type of a parameter is C# code by design
        if (entries.Any(entry => entry.Parameters.Any(parameter => parameter.TypeName is not null)))
            return;

        var resources = ResxGeneratorCommon.GetResources(group, isNetFramework, Report);
        var names = entries.Select(entry => entry.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        FuzzAssert.Equal(string.Join('\0', names), string.Join('\0', resources.Select(resource => resource.Entry.Name)), "The names of the resources");

        var root = ParseCode(code);
        var classes = GetClasses(root);
        FuzzAssert.Equal("test,testNames", string.Join(',', classes.Select(type => type.Identifier.ValueText)), "The classes");

        // Each resource has a constant that has its name
        var constants = classes[1].Members.Cast<FieldDeclarationSyntax>().Select(field => ((LiteralExpressionSyntax)field.Declaration.Variables.Single().Initializer!.Value).Token.ValueText);
        FuzzAssert.Equal(string.Join('\0', names), string.Join('\0', constants), "The constants of the names class");

        // Each resource has a property that reads it, unless its type is reported
        var unsupportedNames = diagnostics.Where(diagnostic => diagnostic.Id is "MFRG0006").Select(diagnostic => diagnostic.Name).ToHashSet(StringComparer.Ordinal);
        var properties = classes[0].Members.OfType<PropertyDeclarationSyntax>().Skip(2).ToArray();
        FuzzAssert.Equal(
            string.Join('\0', names.Where(name => !unsupportedNames.Contains(name))),
            string.Join('\0', properties.Select(property => property.DescendantNodes().OfType<ArgumentSyntax>().Select(argument => ((LiteralExpressionSyntax)argument.Expression).Token.ValueText).Single())),
            "The properties of the resource class");

        // No text of the resource needs more arguments than its Format method has
        var formatMethods = classes[0].Members.OfType<MethodDeclarationSyntax>()
            .Where(method => method.Modifiers.Any(SyntaxKind.PublicKeyword) && method.Identifier.ValueText.StartsWith("Format", StringComparison.Ordinal))
            .ToArray();
        var formattedResources = resources.Where(resource => resource.HasFormatMethod).ToArray();
        FuzzAssert.Equal(formattedResources.Length * 2, formatMethods.Length, "The number of Format methods");
        for (var i = 0; i < formattedResources.Length; i++)
        {
            var resource = formattedResources[i];
            FuzzAssert.Equal(resource.ArgumentCount + 1, formatMethods[i * 2].ParameterList.Parameters.Count, "The parameters of the method with a culture");
            FuzzAssert.Equal(resource.ArgumentCount, formatMethods[(i * 2) + 1].ParameterList.Parameters.Count, "The parameters of the method without a culture");
            foreach (var entry in entries.Where(entry => entry.Name == resource.Entry.Name && entry.IsText && !entry.IsFileRef && entry.Value is not null))
            {
                if (!diagnostics.Contains(("MFRG0005", entry.Name)))
                {
                    var argumentCount = isNetFramework ? FormatStringParser.Parse(entry.Value!, isNetFramework).ArgumentCount : CompositeFormat.Parse(entry.Value!).MinimumArgumentCount;
                    FuzzAssert.True(argumentCount <= resource.ArgumentCount, $"The method has too few arguments for {FuzzAssert.Format(entry.Value)}");
                }
            }
        }

        var otherMembers = classes[0].Members.Count(member => member is not (PropertyDeclarationSyntax or MethodDeclarationSyntax or ConstructorDeclarationSyntax or FieldDeclarationSyntax));
        FuzzAssert.Equal(0, otherMembers, "The members of the resource class");

        // The declared types can be missing, static, generic...
        if (resources.TrueForAll(resource => resource.Entry.IsText))
        {
            Compile(root.SyntaxTree);
        }
    }

    private static CompilationUnitSyntax ParseCode(string code)
    {
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.CSharp8, DocumentationMode.Diagnose));
        var root = tree.GetCompilationUnitRoot();
        var error = root.GetDiagnostics().FirstOrDefault(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error);
        FuzzAssert.True(error is null, $"The code has a syntax error: {error}\n{code}");
        FuzzAssert.Equal(code, root.ToFullString(), "The code round-trips");
        FuzzAssert.True(root.DescendantNodes().All(node => node is not GlobalStatementSyntax), $"The code has top-level statements:\n{code}");
        return root;
    }

    private static ClassDeclarationSyntax[] GetClasses(CompilationUnitSyntax root) => [.. root.DescendantNodes().OfType<ClassDeclarationSyntax>()];

    private static void Compile(SyntaxTree tree)
    {
        var compilation = CSharpCompilation.Create("fuzz", [tree], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, concurrentBuild: false));
        var error = compilation.GetDiagnostics().FirstOrDefault(diagnostic => diagnostic.DefaultSeverity is not DiagnosticSeverity.Hidden);
        FuzzAssert.True(error is null, $"The code does not compile: {error}\n{tree}");
    }

    private static string ReadText(ref ReadOnlySpan<byte> data) => FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));

    // The characters that a XML file cannot contain are removed
    private static string ReadXmlText(ref ReadOnlySpan<byte> data) => string.Concat(ReadText(ref data).Where(XmlConvert.IsXmlChar));

    private static string ToXml(XElement element)
    {
        var sb = new StringBuilder();
        using (var writer = XmlWriter.Create(sb, new XmlWriterSettings { NewLineHandling = NewLineHandling.Entitize, OmitXmlDeclaration = true }))
        {
            element.WriteTo(writer);
        }

        return sb.ToString();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        return GetTestTexts().Concat(FormatTokens).Select((text, index) => FuzzSeed.FromText(CreateName("text", index), text));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFileSeeds()
    {
        var assembly = typeof(ResxSourceGeneratorFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Resx/", StringComparison.Ordinal)))
        {
            yield return FuzzSeed.FromText(name.Replace('/', '-'), [0], FuzzResources.ReadText(assembly, name));
        }

        var index = 0;
        foreach (var text in GetTestTexts())
        {
            var element = new XElement("root", new XElement("data", new XAttribute("name", text), new XElement("value", text), new XElement("comment", text)));
            yield return FuzzSeed.FromText(CreateName("file", index++), [(byte)(index % 4)], ToXml(element));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetResourceSeeds()
    {
        var index = 0;
        foreach (var text in GetTestTexts().Concat(CodeTokens))
        {
            // The text as the name and the value, as a type, as the type of a file, and as an object without a type
            foreach (var options in (byte[])[0, 3, 4, 8, 16])
            {
                yield return CreateSeed(CreateName("resource", index++), options, text, options == 8 ? "a.txt;" + text : text, text, text, text, text, text, "{0} " + text);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNameSeeds()
    {
        var index = 0;
        foreach (var text in GetTestTexts().Concat(CodeTokens))
        {
            foreach (var options in (byte[])[0, 4, 8])
            {
                yield return CreateSeed(CreateName("names", index++), options, text + "/" + text, text, text, text);
            }
        }
    }

    private static (string Name, byte[] Data) CreateSeed(string name, byte options, params string[] texts)
    {
        var data = new List<byte> { options };
        foreach (var text in texts)
        {
            data.AddRange(FuzzText.Encode(text));
            data.Add(Separator);
        }

        return (name, [.. data]);
    }

    private static string CreateName(string prefix, int index) => string.Create(CultureInfo.InvariantCulture, $"{prefix}-{index:D4}");

    /// <summary>Gets the strings of the <c>InlineData</c> attributes of the unit tests: values, names, types, folders...</summary>
    private static IEnumerable<string> GetTestTexts()
    {
        var source = FuzzResources.ReadText(typeof(ResxSourceGeneratorFuzzTargets).Assembly, "ResxGeneratorTest.cs");
        return InlineDataRegex().Matches(source)
            .Select(match => Regex.Unescape(match.Groups["value"].Value))
            .Distinct(StringComparer.Ordinal);
    }

    [GeneratedRegex(@"InlineData\(""(?<value>(?:[^""\\]|\\.)*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex InlineDataRegex();

    [GeneratedRegex(", *-?0*[1-9][0-9]{7}", RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex TooLargeAlignmentRegex();

    [GeneratedRegex(@"\{0*[1-9][0-9]{7}", RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex TooLargeIndexRegex();

    [GeneratedRegex(@":[^{}]*(?:\{\{|\}\})", RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex EscapedBraceInFormatRegex();

    private sealed class InMemoryAdditionalText(string path, string text) : AdditionalText
    {
        private readonly SourceText _text = SourceText.From(text);

        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }

    private sealed class InMemoryOptions(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }

    private sealed class InMemoryOptionsProvider(Dictionary<string, string> values) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new InMemoryOptions(values);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }
}
