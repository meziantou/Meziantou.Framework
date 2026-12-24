using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using Meziantou.Framework.Analyzers.FullPath;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.Tests;

/// <summary>Compiles and runs a snippet before and after its code fix, and compares the results.</summary>
public sealed class CodeFixBehaviorTests
{
    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is var name && (name.StartsWith("System.", StringComparison.Ordinal) || name is "netstandard.dll" or "Meziantou.Framework.FullPath.dll"))
            .Select(path => MetadataReference.CreateFromFile(path)),
    ];

    [Theory]
    // Precedence
    [InlineData("MFFP0004", """return ((object)Path.Combine(root, "a")).ToString();""", null)]
    [InlineData("MFFP0004", """return (string)Path.Combine(root, "a");""", """return (string)(root / "a");""")]
    [InlineData("MFFP0004", """return Path.Combine(root, "a", "b").Replace("/", "_");""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "abc").Substring(1);""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "abc")[1].ToString();""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "abc")[^1..];""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "a") switch { "a" => "1", _ => "2" };""", null)]
    [InlineData("MFFP0004", """switch (Path.Combine(root, "a")) { case "a": return "1"; default: return "2"; }""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "a")!;""", """return (root / "a")!;""")]
    [InlineData("MFFP0004", """return $"{Path.Combine(root, "a"),30}|";""", """return $"{root / "a",30}|";""")]
    [InlineData("MFFP0004", """return "x" + Path.Combine(root, "a");""", """return "x" + root / "a";""")]
    [InlineData("MFFP0003", """return Path.GetFullPath("My File", root).ToUpper();""", null)]
    [InlineData("MFFP0003", """return Path.GetFullPath("My File", root);""", """return root / "My File";""")]
    [InlineData("MFFP0001", """string s = Path.GetFullPath(c ? root : other) + ".x"; return s;""", """string s = (c ? root : other) + ".x"; return s;""")]
    [InlineData("MFFP0001", """return $"{Path.GetFullPath(c ? root : other)}";""", """return $"{(c ? root : other)}";""")]
    [InlineData("MFFP0002", """return root / (c ? root : other) / "x";""", """return (c ? root : other) / "x";""")]
    [InlineData("MFFP0019", """return FullPath.FromPath(c ? root : other) / "x";""", """return (c ? root : other) / "x";""")]
    [InlineData("MFFP0018", """return Path.IsPathRooted(root).ToString();""", """return (!root.IsEmpty).ToString();""")]

    // Named arguments
    [InlineData("MFFP0004", """return Path.Combine(path1: root, path2: "a");""", """return root / "a";""")]
    [InlineData("MFFP0004", """return Path.Combine(path2: "a", path1: root);""", """return root / "a";""")]
    [InlineData("MFFP0004", """return Path.Combine(path2: root, path1: "a");""", """return root;""")]
    [InlineData("MFFP0004", """return Path.Combine(path2: Log("a"), path1: LogPath(root));""", null)]
    [InlineData("MFFP0001", """return Path.GetFullPath(basePath: root, path: "x.txt");""", "")]
    [InlineData("MFFP0001", """return Path.GetFullPath(basePath: other, path: root);""", """return root;""")]
    [InlineData("MFFP0003", """return Path.GetFullPath(basePath: root, path: "x.txt");""", """return root / "x.txt";""")]
    [InlineData("MFFP0003", """return Path.GetFullPath(path: "x.txt", basePath: root);""", """return root / "x.txt";""")]
    [InlineData("MFFP0009", """return Path.ChangeExtension(extension: ".x", path: file);""", """return file.WithExtension(".x");""")]
    [InlineData("MFFP0009", """return Path.ChangeExtension(path: file, extension: ".x");""", """return file.WithExtension(".x");""")]
    [InlineData("MFFP0010", """return Path.GetRelativePath(path: root / "a", relativeTo: root);""", """return (root / "a").MakePathRelativeTo(root);""")]
    [InlineData("MFFP0010", """return Path.GetRelativePath(relativeTo: root, path: root / "a");""", """return (root / "a").MakePathRelativeTo(root);""")]
    [InlineData("MFFP0019", """return FullPath.FromPath(Path.Combine(path1: "/a", path2: "b"));""", """return FullPath.Combine("/a", "b");""")]
    [InlineData("MFFP0019", """return FullPath.FromPath(Path.Combine(path2: "b", path1: "/a"));""", null)]
    [InlineData("MFFP0019", """return FullPath.FromPath(Path.GetFullPath(path: "a"));""", """return FullPath.FromPath("a");""")]

    // Trailing separator
    [InlineData("MFFP0004", """string s = Path.Combine(root, "dir") + "/"; return s;""", null)]
    [InlineData("MFFP0004", """string s = Path.Combine(root, "dir") + "\\"; return s;""", null)]
    [InlineData("MFFP0004", """return secret.StartsWith(Path.Combine(root, "dir") + "/").ToString();""", null)]
    [InlineData("MFFP0004", """return secret.StartsWith(Path.Combine(root, "dir") + value).ToString();""", null)]
    [InlineData("MFFP0004", """return secret.StartsWith(Path.Combine(root, "dir/")).ToString();""", null)]
    [InlineData("MFFP0004", """return secret.StartsWith(Path.Combine(root, value + Path.DirectorySeparatorChar)).ToString();""", null)]
    [InlineData("MFFP0004", """return secret.StartsWith(Path.Combine(root, $"{value}/")).ToString();""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "dir") + ".bak" + "/";""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, value) + ".bak";""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "dir") + ".bak";""", """return root / "dir" + ".bak";""")]
    [InlineData("MFFP0004", """return Path.Combine(root, "dir") + Path.DirectorySeparatorChar;""", """return root / "dir" + Path.DirectorySeparatorChar;""")]
    [InlineData("MFFP0003", """return secret.StartsWith(Path.GetFullPath("dir", root) + "/").ToString();""", null)]
    [InlineData("MFFP0001", """return secret.StartsWith(Path.GetFullPath(root) + "/").ToString();""", null)]
    [InlineData("MFFP0001", """return Path.GetFullPath(root.Value) + "/";""", """return root.Value + "/";""")]
    [InlineData("MFFP0008", """return secret.StartsWith(Path.GetDirectoryName(root / "x") + "/").ToString();""", null)]
    [InlineData("MFFP0009", """return Path.ChangeExtension(file, ".x") + "/";""", null)]
    [InlineData("MFFP0024", """return Path.GetTempPath() + "a";""", null)]

    // Trailing dot or space
    [InlineData("MFFP0004", """return Path.Combine(root, "report.") + "pdf";""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "report ") + "pdf";""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "report.");""", null)]
    [InlineData("MFFP0004", """return $"{Path.Combine(root, "report.")}pdf";""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "..") + "pdf";""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "a/..") + 1;""", null)]
    [InlineData("MFFP0004", """return $"{Path.Combine(root, "..")}pdf";""", null)]
    [InlineData("MFFP0004", """return $"/b{Path.Combine(root, "a")}/c";""", """return $"/b{root / "a"}/c";""")]
    [InlineData("MFFP0003", """return Path.GetFullPath("report.", root) + "pdf";""", null)]
    [InlineData("MFFP0009", """return Path.ChangeExtension(file, "tar.") + "gz";""", null)]

    // The type of the expression matters
    [InlineData("MFFP0008", """return Path.GetDirectoryName(file) ?? "x";""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "a") ?? "x";""", null)]
    [InlineData("MFFP0009", """return Path.ChangeExtension(file, ".x") ?? "x";""", null)]
    [InlineData("MFFP0008", """return nothing ?? Path.GetDirectoryName(file);""", """return nothing ?? file.Parent;""")]
    [InlineData("MFFP0008", """return (Path.GetDirectoryName(file)?.Length).ToString();""", null)]
    [InlineData("MFFP0008", """return (Path.GetDirectoryName(file) is null).ToString();""", null)]
    [InlineData("MFFP0008", """return (Path.GetDirectoryName(drive) == null).ToString();""", null)]
    [InlineData("MFFP0008", """return (null != Path.GetDirectoryName(drive)).ToString();""", null)]
    [InlineData("MFFP0008", """return (Path.GetDirectoryName(file) == other).ToString();""", null)]
    [InlineData("MFFP0008", """return (Path.GetDirectoryName(file) == value).ToString();""", """return (file.Parent == value).ToString();""")]
    [InlineData("MFFP0001", """return Path.GetFullPath(root) is string s ? s : "";""", null)]
    [InlineData("MFFP0024", """return Path.GetTempPath().TrimEnd('/');""", null)]
    [InlineData("MFFP0024", """string s = Path.GetTempPath(); return s == "" ? "" : "x";""", """string s = FullPath.GetTempPath(); return s == "" ? "" : "x";""")]
    [InlineData("MFFP0009", """return Path.ChangeExtension(file, null).ToUpper();""", null)]
    [InlineData("MFFP0004", """var x = Path.Combine(root, "abc"); return x.Length.ToString();""", null)]
    [InlineData("MFFP0003", """var x = Path.GetFullPath("abc", root); return x.Length.ToString();""", null)]
    [InlineData("MFFP0009", """var x = Path.ChangeExtension(file, "abc"); return x.Length.ToString();""", null)]
    [InlineData("MFFP0024", """var x = Path.GetTempPath(); return x.Length.ToString();""", null)]
    [InlineData("MFFP0004", """var x = new { Path = Path.Combine(root, "abc") }; return x.Path.Substring(1);""", null)]
    [InlineData("MFFP0004", """var x = (Path.Combine(root, "abc"), 1); return x.Item1.Substring(1);""", null)]
    [InlineData("MFFP0004", """var x = new[] { Path.Combine(root, "abc") }; return x[0].Substring(1);""", null)]
    [InlineData("MFFP0004", """var x = new string[] { Path.Combine(root, "abc") }; return x[0].Substring(1);""", """var x = new string[] { root / "abc" }; return x[0].Substring(1);""")]
    [InlineData("MFFP0004", """List<string> x = [Path.Combine(root, "abc")]; return x[0].Substring(1);""", """List<string> x = [(root / "abc")]; return x[0].Substring(1);""")]
    [InlineData("MFFP0004", """var x = new List<string> { Path.Combine(root, "abc") }; return x[0].Substring(1);""", """var x = new List<string> { root / "abc" }; return x[0].Substring(1);""")]
    [InlineData("MFFP0004", """return Identity(Path.Combine(root, "abc")).Substring(1);""", null)]
    [InlineData("MFFP0004", """return First([Path.Combine(root, "abc")]).Substring(1);""", null)]
    [InlineData("MFFP0004", """return First(Path.Combine(root, "abc")).Substring(1);""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, "abc").Quote();""", null)]
    [InlineData("MFFP0004", """return Extensions.Quote(Path.Combine(root, "abc"));""", """return Extensions.Quote(root / "abc");""")]
    [InlineData("MFFP0004", """return new[] { "a" }.Select(x => Path.Combine(root, x)).First().Substring(1);""", null)]
    [InlineData("MFFP0004", """Func<string> x = () => Path.Combine(root, "a"); return x();""", """Func<string> x = () => root / "a"; return x();""")]
    [InlineData("MFFP0004", """var x = () => Path.Combine(root, "a"); return x().Substring(1);""", null)]
    [InlineData("MFFP0004", """string x = c ? Path.Combine(root, "a") : null; return x;""", null)]
    [InlineData("MFFP0004", """var x = c ? Path.Combine(root, "a") : other; return x.Length.ToString();""", null)]
    [InlineData("MFFP0004", """string x = c ? Path.Combine(root, "a") : "b"; return x;""", """string x = c ? root / "a" : "b"; return x;""")]
    [InlineData("MFFP0004", """return value switch { "a" => "b", _ => Path.Combine(root, "a") };""", """return value switch { "a" => "b", _ => root / "a" };""")]
    [InlineData("MFFP0004", """return value switch { "a" => null, _ => Path.Combine(root, "a") };""", null)]
    [InlineData("MFFP0004", """ReadOnlySpan<char> x = Path.Combine(root, "a"); return x.ToString();""", null)]
    [InlineData("MFFP0004", """FormattableString x = $"{Path.Combine(root, "a")}"; return x.GetArgument(0) is string ? "1" : "2";""", null)]
    [InlineData("MFFP0004", """Path.Combine(root, "a"); return "";""", null)]
    [InlineData("MFFP0005", """Path.GetFileName(root); return "";""", null)]
    [InlineData("MFFP0022", """Directory.CreateDirectory(file.Parent.Parent); return "";""", """file.Parent.CreateParentDirectory(); return "";""")]

    // Empty path
    [InlineData("MFFP0002", """return root / FullPath.Empty;""", null)]
    [InlineData("MFFP0004", """return Path.Combine(root, FullPath.Empty, "b");""", null)]

    // Paths relative to a drive
    [InlineData("MFFP0003", """return Path.GetFullPath("D:foo", root);""", null)]
    [InlineData("MFFP0003", """return Path.GetFullPath("/foo", root);""", null)]
    [InlineData("MFFP0003", """return Path.GetFullPath("C:/foo", root);""", """return root / "C:/foo";""")]

    // Comments
    [InlineData("MFFP0004", """return Path.Combine(root, /* the name */ "a");""", null)]
    [InlineData("MFFP0004", """return /* before */ Path.Combine(root, "a") /* after */;""", """return /* before */ root / "a" /* after */;""")]
    [InlineData("MFFP0004", """return Path.Combine(root, c ? "a" : /* other */ "b");""", """return root / (c ? "a" : /* other */ "b");""")]
    [InlineData("MFFP0005", """return Path.GetFileName(/* file */ file);""", null)]
    [InlineData("MFFP0002", """return root / /* right */ other;""", null)]

    // Dropped or reordered side effects
    [InlineData("MFFP0001", """return Path.GetFullPath(root, Log(other));""", null)]
    [InlineData("MFFP0002", """return LogPath(other) / root;""", null)]
    [InlineData("MFFP0002", """var x = other; return (x = root) / file;""", null)]
    [InlineData("MFFP0002", """return FullPath.FromPath("/a").Parent / root;""", """return root;""")]
    [InlineData("MFFP0003", """return Path.GetFullPath(Log("a"), LogPath(root));""", null)]
    [InlineData("MFFP0003", """return Path.GetFullPath(value, LogPath(root));""", """return LogPath(root) / value;""")]
    [InlineData("MFFP0003", """return Path.GetFullPath(Log("a"), root);""", """return root / Log("a");""")]
    [InlineData("MFFP0003", """return Path.GetFullPath(basePath: LogPath(root), path: Log("a"));""", """return LogPath(root) / Log("a");""")]
    [InlineData("MFFP0010", """return Path.GetRelativePath(LogPath(root), LogPath(file));""", null)]
    [InlineData("MFFP0010", """return Path.GetRelativePath(root, LogPath(file));""", """return LogPath(file).MakePathRelativeTo(root);""")]
    [InlineData("MFFP0010", """return Path.GetRelativePath(path: LogPath(file), relativeTo: LogPath(root));""", """return LogPath(file).MakePathRelativeTo(LogPath(root));""")]
    public async Task CodeFix_KeepsTheResult(string ruleId, string statements, string? fixedStatements)
    {
        var (analyzer, codeFixProvider) = CreateRule(ruleId);
        var source = CreateSource(statements);

        using var workspace = new AdhocWorkspace();
        var document = workspace.AddProject(ProjectInfo.Create(
                ProjectId.CreateNewId(),
                VersionStamp.Default,
                name: "Sample",
                assemblyName: "Sample",
                LanguageNames.CSharp,
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
                metadataReferences: References))
            .AddDocument("Sample.cs", source);

        // An empty string means that the rule does not report the code
        var diagnostics = await GetDiagnosticsAsync(document, analyzer);
        if (fixedStatements is "")
        {
            Assert.Empty(diagnostics);
            return;
        }

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, Assert.Single(diagnostics), (action, _) => actions.Add(action), XunitCancellationToken);
        await codeFixProvider.RegisterCodeFixesAsync(context);
        if (fixedStatements is null)
        {
            Assert.Empty(actions);

            // The code must be valid, so that the fix is not offered for the expected reason
            if (!statements.StartsWith("Path.", StringComparison.Ordinal))
            {
                _ = Run(source);
            }

            return;
        }

        var operations = await Assert.Single(actions).GetOperationsAsync(XunitCancellationToken);
        var changedSolution = Assert.IsType<ApplyChangesOperation>(Assert.Single(operations)).ChangedSolution;

        // Compile the text, because a syntax tree can hold expressions that the text does not express
        var fixedSource = (await changedSolution.GetDocument(document.Id)!.GetTextAsync(XunitCancellationToken)).ToString();
        Assert.Equal(CreateSource(fixedStatements), fixedSource);
        Assert.Equal(Run(source), Run(fixedSource));
        Assert.Empty(await GetDiagnosticsAsync(document.WithText(SourceText.From(fixedSource)), analyzer));
    }

    private static string CreateSource(string statements) => $$"""
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Linq;
        using Meziantou.Framework;

        public static class Program
        {
            private static readonly FullPath root = FullPath.FromPath("/r");
            private static readonly FullPath other = FullPath.FromPath("/o");
            private static readonly FullPath file = FullPath.FromPath("/r/file.txt");
            private static readonly FullPath drive = FullPath.FromPath("/");
            private static readonly bool c = true;
            private static readonly string value = "value";
            private static readonly string nothing = null;
            private static readonly string secret = "/r/dir-secret";

            public static string Log(string value) => value;
            public static FullPath LogPath(FullPath value) => value;
            public static T Identity<T>(T value) => value;
            public static T First<T>(params T[] values) => values[0];

            public static string Run()
            {
                {{statements}}
            }
        }

        public static class Extensions
        {
            public static string Quote(this string value) => "'" + value + "'";
        }
        """.ReplaceLineEndings("\n");

    private static (DiagnosticAnalyzer Analyzer, CodeFixProvider CodeFixProvider) CreateRule(string ruleId) => ruleId switch
    {
        "MFFP0001" => (new PathGetFullPathOnFullPathAnalyzer(), new PathGetFullPathOnFullPathCodeFixProvider()),
        "MFFP0002" => (new FullPathDivisionWithFullPathRightAnalyzer(), new FullPathDivisionWithFullPathRightCodeFixProvider()),
        "MFFP0003" => (new PathGetFullPathWithFullPathBaseAnalyzer(), new PathGetFullPathWithFullPathBaseCodeFixProvider()),
        "MFFP0004" => (new PathCombineWithFullPathAnalyzer(), new PathCombineWithFullPathCodeFixProvider()),
        "MFFP0005" => (new PathGetFileNameWithFullPathAnalyzer(), new PathGetFileNameWithFullPathCodeFixProvider()),
        "MFFP0008" => (new PathGetDirectoryNameWithFullPathAnalyzer(), new PathGetDirectoryNameWithFullPathCodeFixProvider()),
        "MFFP0009" => (new PathChangeExtensionWithFullPathAnalyzer(), new PathChangeExtensionWithFullPathCodeFixProvider()),
        "MFFP0010" => (new PathGetRelativePathWithFullPathAnalyzer(), new PathGetRelativePathWithFullPathCodeFixProvider()),
        "MFFP0018" => (new RedundantPathPredicateAnalyzer(), new RedundantPathPredicateCodeFixProvider()),
        "MFFP0019" => (new RedundantFromPathAnalyzer(), new RedundantFromPathCodeFixProvider()),
        "MFFP0022" => (new UseCreateParentDirectoryAnalyzer(), new UseCreateParentDirectoryCodeFixProvider()),
        "MFFP0024" => (new UseFullPathFactoryAnalyzer(), new UseFullPathFactoryCodeFixProvider()),
        _ => throw new ArgumentOutOfRangeException(nameof(ruleId), ruleId, "The rule is not supported"),
    };

    private static async Task<ImmutableArray<Diagnostic>> GetDiagnosticsAsync(Document document, DiagnosticAnalyzer analyzer)
    {
        var compilation = await document.Project.GetCompilationAsync(XunitCancellationToken);
        Assert.NotNull(compilation);
        return await compilation.WithAnalyzers([analyzer]).GetAnalyzerDiagnosticsAsync(XunitCancellationToken);
    }

    private static string? Run(string source)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source, cancellationToken: XunitCancellationToken);
        var compilation = CSharpCompilation.Create("Sample", [syntaxTree], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: XunitCancellationToken);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics) + "\n" + source);

        stream.Position = 0;
        var loadContext = new AssemblyLoadContext(name: "Sample", isCollectible: true);
        try
        {
            var method = loadContext.LoadFromStream(stream).GetType("Program")!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;
            return (string?)method.Invoke(obj: null, parameters: null);
        }
        finally
        {
            loadContext.Unload();
        }
    }
}
