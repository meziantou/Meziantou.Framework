using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.PublicApiGenerator.Fuzz;

/// <summary>
/// <list type="bullet">
/// <item>Reading an assembly only throws <see cref="BadImageFormatException"/>, or <see cref="InvalidOperationException"/> for a file without metadata. Everything that is read can be formatted, twice with the same result, and the names of the metadata cannot write a control character to the files.</item>
/// <item>Merging the sources of a type gives a source whose directives, evaluated for a target framework, give the source of this target framework.</item>
/// <item>The condition of a target framework is only true for the preprocessor symbols of this target framework.</item>
/// <item>The names written to the files are C# identifiers, and the name of a referenced assembly is only used as a file name when it is not a path.</item>
/// </list>
/// </summary>
public static partial class PublicApiAssemblyFuzzTargets
{
    private static readonly string[] Conditions = ["NET10_0 && !WINDOWS", "NET10_0 && WINDOWS", "NET8_0", "NET9_0"];

    private static readonly string[] MemberSources =
    [
        "public void Method() { }",
        "public int Property { get => throw null; [Marker(new string[] { \"}\", \"{\" })] set { } }",
        "[System.Obsolete(\"a; } \\\" b\")]\npublic char Separator = '{';",
        "#nullable disable\npublic string Field;\n#nullable restore",
        "public const char Quote = '\\'';",
        "[Marker(new string[] { \"a\" }, ';')]\n[Marker2]\npublic event System.Action Event;",
        "public delegate int Function(int a, string b = \",\");",
        "public void Oblivious(\n#nullable disable\n    string a,\n#nullable restore\n    string b\n    ) { }",
        "public ref int Reference => throw null;",
        "[Marker(/* The arguments cannot be read */)]\npublic fixed int Buffer[4];",
        "int IInterface<int, string>.Property { get => throw null; }",
        "public static Sample operator <(Sample a, Sample b) => throw null;",
    ];

    private static readonly string[] EnumMemberSources =
    [
        "A = 0,",
        "B = 1,",
        "[Marker(new string[] { \"a,b\", \"}\" }, ',')]\nB = 1,",
        "[System.Obsolete(\"c\")]\n[Marker2]\nC = 2,",
        "C = 2,",
    ];

    private static readonly string[] TypeSources =
    [
        "public class Nested",
        "public class Nested<T, U> where T : class",
        "public class Nested<T, U> : Base<T, U>, IInterface where T : class",
        "public class Nested<T, U> : Base<T, U> where T : class",
        "public sealed class Nested",
        "[Marker(new string[] { \"{\" })]\npublic struct Value : IInterface",
        "public struct Value",
        "public interface INested : IInterface<(int A, string B)>",
        "public enum Kind",
        "[System.Flags]\npublic enum Kind",
        "public enum Kind : byte",
        "public union Union(int, string)",
        "extension(string text)",
        "extension<T>(T[] values) where T : class",
    ];

    private static readonly string[] TargetFrameworkTokens =
    [
        "\n", "net", "netstandard2.0", "netcoreapp3.1", "net48", "net472", "net8.0", "net10.0", ".NETCoreApp,Version=v10.0", "-", ".", ".0",
        "windows", "windows7.0", "windows10.0.19041.0", "android", "android35.0", "ios", "browser", "WINDOWS", "10", "0",
    ];

    [FuzzTarget("publicapi-read-assembly", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetAssemblySeeds))]
    internal static void ReadAssembly(ReadOnlySpan<byte> data)
    {
        var content = data.ToArray();
        PublicApiAssembly assembly;
        try
        {
            assembly = Read(includeInternalSymbols: false);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException)
        {
            return;
        }

        var text = GenerateFiles(assembly);
        var sameAssembly = Read(includeInternalSymbols: false);
        FuzzAssert.Equal(text, GenerateFiles(sameAssembly), "Reading the same assembly twice gives different files");
        FuzzAssert.Equal(FormatSymbols(assembly), FormatSymbols(sameAssembly), "Reading the same assembly twice gives different declarations");
        var invalidCharacterIndex = text.AsSpan().IndexOfAnyExcept(ValidCharacters);
        while (invalidCharacterIndex >= 0 && text[invalidCharacterIndex] >= ' ' && text[invalidCharacterIndex] is not ('\u007F' or '\u0085' or '\u2028' or '\u2029'))
        {
            var next = text.AsSpan(invalidCharacterIndex + 1).IndexOfAnyExcept(ValidCharacters);
            invalidCharacterIndex = next < 0 ? -1 : invalidCharacterIndex + 1 + next;
        }

        FuzzAssert.True(invalidCharacterIndex < 0, $"The files have a control character at the index {invalidCharacterIndex}");

        // Merging the sources with and without all the attributes parses every declaration that the formatter writes
        var models = new[] { PublicApiModelReader.CreateModel(assembly, includeAllAttributes: false), PublicApiModelReader.CreateModel(assembly, includeAllAttributes: true) };
        foreach (var (first, second) in models[0].Types.Zip(models[1].Types))
        {
            AssertMerge(new Dictionary<string, string>(StringComparer.Ordinal) { [Conditions[2]] = first.Source, [Conditions[3]] = second.Source });
        }

        try
        {
            FormatSymbols(Read(includeInternalSymbols: true));
        }
        catch (BadImageFormatException)
        {
            // The internal symbols can be invalid
        }

        PublicApiAssembly Read(bool includeInternalSymbols)
        {
            using var stream = new MemoryStream(content, writable: false);
            return PublicApi.ReadAssembly(stream, new PublicApiReadOptions { IncludeInternalSymbols = includeInternalSymbols });
        }
    }

    private static readonly System.Buffers.SearchValues<char> ValidCharacters = System.Buffers.SearchValues.Create("\r\n" + string.Concat(Enumerable.Range(' ', '~' - ' ' + 1).Select(static value => (char)value)));

    private static string GenerateFiles(PublicApiAssembly assembly)
    {
        var sb = new StringBuilder();
        foreach (var includeAllAttributes in new[] { false, true })
        {
            var model = PublicApiModelReader.CreateModel(assembly, includeAllAttributes);
            foreach (var file in PublicApiEmitter.Generate(model, new PublicApiOptions { FileLayout = PublicApiFileLayout.SingleFile }, ["net10.0"], assembly.AssemblyReferences))
            {
                sb.AppendLine(file.Content);
            }
        }

        return sb.ToString();
    }

    private static string FormatSymbols(PublicApiAssembly assembly)
    {
        var sb = new StringBuilder();
        foreach (var symbol in assembly.GetAllSymbols())
        {
            sb.AppendLine(symbol.DocumentationId);
            foreach (var style in Enum.GetValues<PublicApiDeclarationStyle>())
            {
                sb.AppendLine(PublicApiFormatter.Format(symbol, new PublicApiFormattingOptions { Style = style }).Text);
            }
        }

        return sb.ToString();
    }

    // Each pair of bytes adds a member, or opens or closes a type, in the target frameworks selected by the second byte
    [FuzzTarget("publicapi-merge")]
    [FuzzSeedSource(nameof(GetMergeSeeds))]
    internal static void Merge(ReadOnlySpan<byte> data)
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < Conditions.Length; i++)
        {
            var source = CreateSource(data, 1 << i);
            if (source is not null)
            {
                sources.Add(Conditions[i], source);
            }
        }

        if (sources.Count > 0)
        {
            AssertMerge(sources);
        }
    }

    private static string? CreateSource(ReadOnlySpan<byte> data, int mask)
    {
        // The first byte selects the target frameworks that declare the type
        if (data.IsEmpty || (data[0] & mask) == 0)
            return null;

        var sb = new StringBuilder();
        var types = new Stack<bool>();
        OpenType((data[0] & (mask << 4)) == 0 ? "public class Sample" : "[Marker]\n[Marker2]\npublic class Sample : IInterface", isEnum: false);
        for (var i = 1; i + 1 < data.Length; i += 2)
        {
            var isIncluded = (data[i + 1] & mask) != 0;
            var isEnum = types.Peek();
            switch (data[i] >> 6)
            {
                // The declaration can differ, but every target framework opens the type, so that the members are in the same type
                case 2 when !isEnum && types.Count < 8:
                    var source = TypeSources[((data[i] & 0x3F) + (isIncluded ? 1 : 0)) % TypeSources.Length];
                    OpenType(source, source.Contains(" enum ", StringComparison.Ordinal));
                    break;

                case 3 when types.Count > 1:
                    CloseType();
                    break;

                default:
                    if (isIncluded)
                    {
                        var members = isEnum ? EnumMemberSources : MemberSources;
                        Append(members[(data[i] & 0x3F) % members.Length]);
                    }

                    break;
            }
        }

        while (types.Count > 0)
        {
            CloseType();
        }

        return sb.ToString();

        void OpenType(string declaration, bool isEnum)
        {
            Append(declaration);
            Append("{");
            types.Push(isEnum);
        }

        void CloseType()
        {
            types.Pop();
            Append("}");
        }

        void Append(string text)
        {
            PublicApiEmitter.AppendIndented(sb, text, types.Count, Environment.NewLine);
        }
    }

    private static void AssertMerge(Dictionary<string, string> sources)
    {
        var merged = PublicApiMultiTargetModelMerger.MergeTypeSources(sources);
        foreach (var (condition, source) in sources)
        {
            var symbols = condition.Split(" && ").Where(static symbol => symbol[0] != '!').ToHashSet(StringComparer.Ordinal);
            FuzzAssert.Equal(RemoveWhiteSpaces(source), RemoveWhiteSpaces(EvaluateDirectives(merged, symbols)), $"The merged source evaluated for {condition} is not the source of this target framework");
        }

        var reversed = PublicApiMultiTargetModelMerger.MergeTypeSources(sources.Reverse().ToDictionary(StringComparer.Ordinal));
        FuzzAssert.Equal(merged, reversed, "The merged source depends on the order of the target frameworks");
    }

    private static string RemoveWhiteSpaces(string text) => string.Concat(text.Where(static character => !char.IsWhiteSpace(character)));

    private static string EvaluateDirectives(string text, HashSet<string> symbols)
    {
        var sb = new StringBuilder();
        var blocks = new Stack<(bool IsIncluded, bool IsDone)>();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var directive = line.Trim();
            if (directive.StartsWith("#if ", StringComparison.Ordinal))
            {
                var isIncluded = EvaluateCondition(directive[4..], symbols);
                blocks.Push((isIncluded, isIncluded));
            }
            else if (directive.StartsWith("#elif ", StringComparison.Ordinal))
            {
                var isDone = blocks.Pop().IsDone;
                var isIncluded = !isDone && EvaluateCondition(directive[6..], symbols);
                blocks.Push((isIncluded, isDone || isIncluded));
            }
            else if (directive is "#endif")
            {
                blocks.Pop();
            }
            else if (blocks.All(static block => block.IsIncluded))
            {
                sb.Append(line).Append('\n');
            }
        }

        FuzzAssert.Equal(0, blocks.Count, "A conditional block is not closed");
        return sb.ToString();
    }

    private static bool EvaluateCondition(string condition, HashSet<string> symbols)
    {
        return condition.Split(" || ").Any(term => term.Trim('(', ')').Split(" && ").All(symbol => symbol[0] == '!' ? !symbols.Contains(symbol[1..]) : symbols.Contains(symbol)));
    }

    // Each line is a target framework
    [FuzzTarget("publicapi-target-frameworks", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetTargetFrameworkSeeds))]
    [FuzzDictionary(nameof(TargetFrameworkTokens))]
    internal static void TargetFrameworks(ReadOnlySpan<byte> data)
    {
        var targetFrameworks = Encoding.UTF8.GetString(data).Split('\n');
        string[] normalizedTargetFrameworks;
        IReadOnlyList<string> conditions;
        try
        {
            normalizedTargetFrameworks = [.. targetFrameworks.Select(PublicApiTargetFramework.ToTargetFramework)];
            conditions = PublicApiTargetFramework.GetPreprocessorConditions(targetFrameworks, "targetFrameworks");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return;
        }

        // The symbol of such a platform is the one of a version (e.g. net10.0-netstandard2.0). No platform has such a name.
        if (normalizedTargetFrameworks.Any(static targetFramework => targetFramework.Contains("-net", StringComparison.Ordinal)))
            return;

        FuzzAssert.Equal(targetFrameworks.Length, conditions.Count, "A target framework has no condition");
        FuzzAssert.Equal(targetFrameworks.Length, normalizedTargetFrameworks.Distinct(StringComparer.Ordinal).Count(), "The same target framework is accepted twice");
        for (var i = 0; i < targetFrameworks.Length; i++)
        {
            FuzzAssert.Equal(normalizedTargetFrameworks[i], PublicApiTargetFramework.ToTargetFramework(normalizedTargetFrameworks[i]), "Normalizing a normalized target framework changes it");
            var symbols = GetSymbols(normalizedTargetFrameworks[i]);
            if (symbols is null)
                continue;

            for (var j = 0; j < targetFrameworks.Length; j++)
            {
                FuzzAssert.Equal(i == j, EvaluateCondition(conditions[j], symbols), $"The value of the condition {FuzzAssert.Format(conditions[j])} is not the expected one for {FuzzAssert.Format(normalizedTargetFrameworks[i])}");
            }
        }
    }

    /// <summary>Gets the symbols that the .NET SDK defines for .NET 5 and later, or <see langword="null"/> for the other target frameworks.</summary>
    private static HashSet<string>? GetSymbols(string targetFramework)
    {
        var match = ModernTargetFrameworkRegex().Match(targetFramework);
        if (!match.Success || !int.TryParse(match.Groups["major"].Value, CultureInfo.InvariantCulture, out var major) || !int.TryParse(match.Groups["minor"].Value, CultureInfo.InvariantCulture, out var minor) || major < 5)
            return null;

        var symbols = new HashSet<string>(StringComparer.Ordinal) { string.Create(CultureInfo.InvariantCulture, $"NET{major}_{minor}") };
        if (match.Groups["platform"].Success)
        {
            var platform = match.Groups["platform"].Value.ToUpperInvariant();
            symbols.Add(platform);
            var version = match.Groups["version"].Value;
            if (version.Length == 0 && platform is "WINDOWS")
            {
                version = "7.0";
            }

            if (version.Length > 0)
            {
                symbols.Add(platform + version.Replace('.', '_'));
            }
        }

        return symbols;
    }

    [GeneratedRegex(@"\Anet(?<major>[0-9]+)\.(?<minor>[0-9]+)(-(?<platform>[a-z]+)(?<version>[0-9.]*))?\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: -1)]
    private static partial Regex ModernTargetFrameworkRegex();

    [FuzzTarget("publicapi-names", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetNameSeeds))]
    internal static void Names(ReadOnlySpan<byte> data)
    {
        var name = Encoding.UTF8.GetString(data);
        AssertIdentifier(name, CSharpIdentifierHelper.GetValidIdentifier(name));
        AssertIdentifier(name, CSharpIdentifierHelper.GetValidTypeName(name));

        var @namespace = CSharpIdentifierHelper.GetValidNamespace(name);
        FuzzAssert.Equal(name.Count(static character => character == '.'), @namespace.Count(static character => character == '.'), "The number of segments of the namespace changes");
        if (name.Length > 0)
        {
            FuzzAssert.True(@namespace.Split('.').All(static segment => CSharpIdentifierHelper.IsValidIdentifier(segment.TrimStart('@'))), $"The namespace {FuzzAssert.Format(@namespace)} is not valid");
        }

        if (ReferencedAssemblyResolver.IsValidFileName(name))
        {
            var directory = Path.GetFullPath("directory");
            FuzzAssert.Equal(directory, Path.GetDirectoryName(Path.GetFullPath(Path.Combine(directory, name + ".dll"))), $"The assembly {FuzzAssert.Format(name)} is not in the directory");
        }

        static void AssertIdentifier(string name, string identifier)
        {
            FuzzAssert.True(CSharpIdentifierHelper.IsValidIdentifier(identifier.StartsWith('@', StringComparison.Ordinal) ? identifier[1..] : identifier), $"{FuzzAssert.Format(identifier)} is not an identifier");
            if (CSharpIdentifierHelper.IsValidIdentifier(name))
            {
                FuzzAssert.Equal(name, identifier.TrimStart('@'), "A valid name is changed");
            }
        }
    }

    /// <summary>Small assemblies, compiled from the sources that are next to them in the Seeds folder.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetAssemblySeeds()
    {
        foreach (var name in new[] { "generics.dll", "members.dll" })
        {
            using var stream = typeof(PublicApiAssemblyFuzzTargets).Assembly.GetManifestResourceStream(name)!;
            var content = new byte[stream.Length];
            stream.ReadExactly(content);
            yield return (name, content);
        }

        yield return FuzzSeed.FromText("not-an-assembly", "MZ This is not an assembly");
    }

    /// <summary>A member in one target framework, nested types and enums that differ, base types that differ, and a type that only some target frameworks declare.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetMergeSeeds()
    {
        yield return ("members", [0x0F, 0x00, 0x0F, 0x01, 0x03, 0x03, 0x08, 0x05, 0x0F]);
        yield return ("nested-enum", [0x0F, 0x88, 0x00, 0x00, 0x0F, 0x01, 0x0F, 0x03, 0x04, 0xC0, 0x00, 0x06, 0x0F]);
        yield return ("nested-class", [0x0F, 0x81, 0x05, 0x00, 0x0F, 0x87, 0x00, 0x01, 0x03, 0xC0, 0x00, 0x07, 0x0C, 0xC0, 0x00, 0x03, 0x0F]);
        yield return ("extension", [0x0F, 0x8C, 0x00, 0x00, 0x07, 0x01, 0x0F, 0xC0, 0x00, 0x8C, 0x0F, 0x00, 0x0F]);
        yield return ("not-everywhere", [0x57, 0x00, 0x0F, 0x01, 0x03]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTargetFrameworkSeeds()
    {
        yield return FuzzSeed.FromText("versions", "netstandard2.0\nnet48\nnetcoreapp3.1\nnet10.0");
        yield return FuzzSeed.FromText("platforms", "net9.0\nnet10.0\nnet10.0-windows\nnet10.0-windows10.0.19041\nnet10.0-android\nnet10.0-android35.0\nnet10.0-ios");
        yield return FuzzSeed.FromText("same-platform", "net10.0-windows\nnet10.0-windows7.0");
        yield return FuzzSeed.FromText("moniker", ".NETCoreApp,Version=v10.0\nnet40-client");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNameSeeds()
    {
        yield return FuzzSeed.FromText("namespace", "Demo.class.record");
        yield return FuzzSeed.FromText("invalid", "<Clone>$ { }\n1a..b");
        yield return FuzzSeed.FromText("unicode", "\u00C9t\u00E9_a\u0301\u200D\u2028");
        yield return FuzzSeed.FromText("path", "../secret");
        yield return FuzzSeed.FromText("dots", "..");
    }
}
