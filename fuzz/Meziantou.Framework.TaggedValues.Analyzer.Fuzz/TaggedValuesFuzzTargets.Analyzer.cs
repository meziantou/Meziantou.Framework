using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using ChangeValueTagCodeFixProviderType = Meziantou.Framework.TaggedValues.CodeFix.ChangeValueTagCodeFixProvider;
using RemoveValueTagCodeFixProviderType = Meziantou.Framework.TaggedValues.CodeFix.RemoveValueTagCodeFixProvider;

namespace Meziantou.Framework.TaggedValues.Analyzer.Fuzz;

public static partial class TaggedValuesFuzzTargets
{
    // Each fix compiles the source again
    private const int MaxFixes = 8;

    private const string GlobalUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        global using System.Threading.Tasks;
        global using Meziantou.Framework.TaggedValues;
        """;

    internal static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Preview);

    private static readonly string[] SourceTokens =
    [
        "[ValueTag(\"OrderId\")]", "[return: ValueTag(\"OrderId\")]", "[ValueTag(Key = \"OrderId\", Value = \"ProjectId\")]", "[ValueTag(\"\")]", "[Obsolete]", "/* ValueTag=OrderId */", "/* ValueTag= */", "// ValueTag=OrderId\n",
        "/* a */", "// b\n", "/// c\n", "#region R\n", "#endregion\n", "#if true\n", "#endif\n", "class ", "record ", "struct ", "static ", "partial ", "override ", "extension(", "field", "var ", "Guid ", "string ", "object ", "dynamic ",
        "List<Guid>", "Dictionary<Guid, Guid>", "return ", "=> ", "==", "is ", "switch", "case ", "from ", "let ", "join ", "in ", "select ", "into ", "[^1]", "[1..]", "orderId", "OrderId", "Id", "projectId",
    ];

    private static readonly Lazy<Project> EmptyProject = new(CreateEmptyProject);

    /// <summary>
    /// Runs the analyzer and its code fixes on a C# source, which compiles or not. The analyzer throws no exception, and reports the same
    /// diagnostics with and without concurrent execution. When the source compiles, the result of each fix, and of Fix All, compiles too,
    /// and has the same comments and directives, except the value tags.
    /// </summary>
    /// <param name="options">The options of the analyzer (strict mode, naming conventions), then the first diagnostic to fix.</param>
    /// <param name="source">The C# source.</param>
    [FuzzTarget("taggedvalues-analyzer", MaxLength = 12 * 1024)]
    [FuzzSeedSource(nameof(GetSourceSeeds))]
    [FuzzDictionary(nameof(SourceTokens))]
    [FuzzMutator(typeof(SourceMutator))]
    internal static void AnalyzeSource(byte options, string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, ParseOptions);
        if (IsUnsupportedByRoslyn(tree.GetRoot()))
            return;

        AnalyzeSourceAsync(options, source).GetAwaiter().GetResult();
    }

    private static async Task AnalyzeSourceAsync(byte options, string source)
    {
        var config = string.Create(CultureInfo.InvariantCulture, $"""
            root = true

            [*.cs]
            taggedvalues.strict = {((options & 1) is 0 ? "false" : "true")}
            taggedvalues.infer_tags_from_names = {((options & 2) is 0 ? "false" : "true")}
            """);
        var document = EmptyProject.Value
            .AddAnalyzerConfigDocument(".editorconfig", SourceText.From(config), filePath: "/.editorconfig").Project
            .AddDocument("Test.cs", SourceText.From(source), filePath: "/Test.cs");

        var diagnostics = await GetDiagnosticsAsync(document.Project, concurrentAnalysis: true).ConfigureAwait(false);
        var sequentialDiagnostics = await GetDiagnosticsAsync(document.Project, concurrentAnalysis: false).ConfigureAwait(false);
        FuzzAssert.Equal(Format(sequentialDiagnostics), Format(diagnostics), "The diagnostics of the concurrent analysis");

        // The code fixes of an editor also run on code that does not compile
        var compiles = await GetErrorAsync(document.Project).ConfigureAwait(false) is null;
        var trivia = compiles ? await GetContentTriviaAsync(document).ConfigureAwait(false) : null;

        var remainingFixes = MaxFixes;
        foreach (var provider in (CodeFixProvider[])[new RemoveValueTagCodeFixProviderType(), new ChangeValueTagCodeFixProviderType()])
        {
            var fixableDiagnostics = diagnostics.Where(diagnostic => provider.FixableDiagnosticIds.Contains(diagnostic.Id, StringComparer.Ordinal)).ToImmutableArray();
            var fixAllAction = default(CodeAction);
            for (var i = 0; i < fixableDiagnostics.Length && remainingFixes > 0; i++)
            {
                var actions = new List<CodeAction>();
                var diagnostic = fixableDiagnostics[(i + (options >> 2)) % fixableDiagnostics.Length];
                await provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None)).ConfigureAwait(false);
                foreach (var action in actions)
                {
                    remainingFixes--;
                    fixAllAction ??= action;
                    await CheckFixAsync(document, action, trivia, "The fix of " + diagnostic).ConfigureAwait(false);
                }
            }

            if (fixAllAction is not null && provider.GetFixAllProvider() is { } fixAllProvider)
            {
                var context = new FixAllContext(document, provider, FixAllScope.Document, fixAllAction.EquivalenceKey, provider.FixableDiagnosticIds, new DocumentDiagnosticProvider(fixableDiagnostics), CancellationToken.None);
                if (await fixAllProvider.GetFixAsync(context).ConfigureAwait(false) is { } action)
                {
                    await CheckFixAsync(document, action, trivia, "Fix All of " + provider.GetType().Name).ConfigureAwait(false);
                }
            }
        }
    }

    /// <param name="document">The document before the fix.</param>
    /// <param name="action">The fix.</param>
    /// <param name="expectedTrivia">The trivia of the document, or <see langword="null"/> when it does not compile.</param>
    /// <param name="name">The name of the fix, for the messages.</param>
    private static async Task CheckFixAsync(Document document, CodeAction action, List<string>? expectedTrivia, string name)
    {
        var operations = await action.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        var newDocument = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(document.Id)!;
        if (expectedTrivia is null)
            return;

        // The compiler reads the text of the file, not the tree that the fix creates
        var text = (await newDocument.GetTextAsync().ConfigureAwait(false)).ToString();
        newDocument = document.WithText(SourceText.From(text));

        var error = await GetErrorAsync(newDocument.Project).ConfigureAwait(false);
        FuzzAssert.True(error is null, $"{name} does not compile: {error}\n{text}");

        var newTrivia = await GetContentTriviaAsync(newDocument).ConfigureAwait(false);
        FuzzAssert.True(expectedTrivia.SequenceEqual(newTrivia, StringComparer.Ordinal), $"{name} changes the comments or the directives:\n{string.Join('\n', expectedTrivia)}\n=>\n{string.Join('\n', newTrivia)}\n{text}");
    }

    private static async Task<ImmutableArray<Diagnostic>> GetDiagnosticsAsync(Project project, bool concurrentAnalysis)
    {
        var compilation = await project.GetCompilationAsync().ConfigureAwait(false);
        var exceptions = new ConcurrentQueue<Exception>();
        var options = new CompilationWithAnalyzersOptions(project.AnalyzerOptions, (exception, _, _) => exceptions.Enqueue(exception), concurrentAnalysis, logAnalyzerExecutionTime: false);
        var diagnostics = await compilation!.WithAnalyzers([new ValueTagAnalyzer()], options).GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);
        if (exceptions.TryDequeue(out var exception))
        {
            ExceptionDispatchInfo.Throw(exception);
        }

        return [.. diagnostics.OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start).ThenBy(diagnostic => diagnostic.Location.SourceSpan.End).ThenBy(diagnostic => diagnostic.ToString(), StringComparer.Ordinal)];
    }

    private static string Format(ImmutableArray<Diagnostic> diagnostics) => string.Join('\n', diagnostics);

    private static async Task<Diagnostic?> GetErrorAsync(Project project)
    {
        var compilation = await project.GetCompilationAsync().ConfigureAwait(false);
        return compilation!.GetDiagnostics().FirstOrDefault(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error);
    }

    /// <summary>Gets the comments, the directives, and the disabled text of a document, except the value tags and the trivia inside the attributes that the fixes remove.</summary>
    private static async Task<List<string>> GetContentTriviaAsync(Document document)
    {
        var root = (await document.GetSyntaxRootAsync().ConfigureAwait(false))!;
        var result = new List<string>();
        foreach (var trivia in root.DescendantTrivia())
        {
            if (trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia))
                continue;

            var text = trivia.ToString().Trim();
            if (ValueTagComment.Parse(text, out _) is not ValueTagCommentKind.NotValueTag)
                continue;

            if (trivia.Token.Parent?.FirstAncestorOrSelf<AttributeListSyntax>() is { } list && list.Span.Contains(trivia.Span) &&
                (list.Attributes.All(IsValueTagAttribute) || list.Attributes.Any(attribute => IsValueTagAttribute(attribute) && attribute.Span.Contains(trivia.Span))))
            {
                continue;
            }

            result.Add(text);
        }

        return result;
    }

    private static bool IsValueTagAttribute(AttributeSyntax attribute) => attribute.Name.ToString().Contains(Keyword, StringComparison.Ordinal);

    /// <summary>Returns whether Roslyn itself overflows the stack on the source: some invalid attributes of the assembly that contain a lambda.</summary>
    private static bool IsUnsupportedByRoslyn(SyntaxNode root)
    {
        return root is CompilationUnitSyntax unit && unit.AttributeLists.Any(list => list.DescendantNodes().Any(node => node is AnonymousFunctionExpressionSyntax));
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The project uses the services of the workspace for the lifetime of the process.")]
    private static Project CreateEmptyProject()
    {
        // The assemblies of the application are not references of the source, except the attributes
        var frameworkDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetDirectoryName(path) == frameworkDirectory)
            .Append(typeof(ValueTagAttribute).Assembly.Location)
            .Select(path => MetadataReference.CreateFromFile(path));

        return new AdhocWorkspace().CurrentSolution
            .AddProject("Test", "Test", LanguageNames.CSharp)
            .WithParseOptions(ParseOptions)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable))
            .WithMetadataReferences(references)
            .AddDocument("GlobalUsings.cs", GlobalUsings).Project;
    }

    /// <summary>Gets the sources that the unit tests analyze, without the markup of the expected diagnostics.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetSourceSeeds()
    {
        var assembly = typeof(TaggedValuesFuzzTargets).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(name => name.EndsWith("Tests.cs", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(FuzzResources.ReadText(assembly, resourceName), ParseOptions).GetRoot();
            foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                var index = 0;
                foreach (var literal in method.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(literal => literal.Token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken)))
                {
                    var invocation = literal.FirstAncestorOrSelf<InvocationExpressionSyntax>()?.ToString() ?? "";
                    var isStrict = invocation.StartsWith("VerifyStrict", StringComparison.Ordinal) || invocation.Contains("strict: true", StringComparison.Ordinal);
                    var options = (isStrict ? 1 : 0) | (invocation.Contains("inferTagsFromNames: true", StringComparison.Ordinal) ? 2 : 0);
                    var source = literal.Token.ValueText.ReplaceLineEndings("\n");
                    source = MarkupStartRegex().Replace(source, "").Replace("|}", "", StringComparison.Ordinal);
                    yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileNameWithoutExtension(resourceName)}.{method.Identifier.ValueText}-{index}"), [(byte)options], source);
                    index++;
                }
            }
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\{\|[#A-Z0-9]+:", System.Text.RegularExpressions.RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial System.Text.RegularExpressions.Regex MarkupStartRegex();

    private sealed class DocumentDiagnosticProvider(ImmutableArray<Diagnostic> diagnostics) : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken) => GetAllDiagnosticsAsync(document.Project, cancellationToken);

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken) => Task.FromResult<IEnumerable<Diagnostic>>([]);

        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken) => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);
    }
}
