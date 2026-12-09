using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.InlineSnapshotTesting.Tests;
public sealed class FileEditorTests
{
    [Fact]
    public void DetectEndOfLine_SingleLine_Default() => Assert.Equal(Environment.NewLine, FileEditor.DetectEndOfLine(SourceText.From("test")));

    [Fact]
    public void DetectEndOfLine_Lf() => Assert.Equal("\n", FileEditor.DetectEndOfLine(SourceText.From("test\n")));

    [Fact]
    public void DetectEndOfLine_CrLf() => Assert.Equal("\r\n", FileEditor.DetectEndOfLine(SourceText.From("test\r\n")));

    [Fact]
    public void DetectIndentation_FirstLineIndented() => Assert.Equal("  ", FileEditor.DetectIndentation(SourceText.From("  dummy")));

    [Fact]
    public void DetectIndentation_SecondLineIndented() => Assert.Equal("  ", FileEditor.DetectIndentation(SourceText.From("dummy\n  dummy")));

    // A text ending with a line break has a trailing empty line. Indexing it used to throw IndexOutOfRangeException
    // whenever no earlier line was indented, which is the shape of a top-level-statements file.
    [Fact]
    public void DetectIndentation_NoLineIndented_TrailingLineBreak() => Assert.Equal("    ", FileEditor.DetectIndentation(SourceText.From("dummy\ndummy\n")));

    [Fact]
    public void DetectIndentation_Empty() => Assert.Equal("    ", FileEditor.DetectIndentation(SourceText.From("")));

    [Fact]
    public void UpdateFile_SnapshotDiffers_UpdatesTheFile()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "InlineSnapshot.Validate(1, \"\");\n");
        var strategy = new RecordingStrategy();

        FileEditor.UpdateFile(CreateContext(path), CreateSettings(strategy), existingValue: "", newValue: "1");

        Assert.Equal(1, strategy.UpdateCount);
    }

    [Fact]
    public void UpdateFile_MergeToolChangesTheFile_TracksTheLineShift()
    {
        // The second and third calls hold the same snapshot, so the second one is only found from its line, which the
        // first update moved down. The merge tool also changes the file, so it is parsed again to find the updated call.
        // The temporary file is kept between the updates, so the second update also overwrites it.
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "InlineSnapshot.Validate(1, \"\");\nInlineSnapshot.Validate(2, \"\");\nInlineSnapshot.Validate(3, \"\");\n");
        var settings = new InlineSnapshotSettings
        {
            SnapshotUpdateStrategy = new AppendingMergeStrategy(),
            AllowedStringFormats = CSharpStringFormats.Raw,
            Indentation = "    ",
            EndOfLine = "\n",
        };

        FileEditor.UpdateFile(CreateContext(path), settings, existingValue: "", newValue: "a\nb");
        FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 2 }, settings, existingValue: "", newValue: "c\nd");

        Assert.Equal(""""
            InlineSnapshot.Validate(1, """
                a
                b
                """);
            InlineSnapshot.Validate(2, """
                c
                d
                """);
            InlineSnapshot.Validate(3, "");
            // merged
            // merged

            """".ReplaceLineEndings("\n"), File.ReadAllText(path));
    }

    [Fact]
    public void UpdateFile_SnapshotAlreadyHoldsTheNewValue_DoesNotUpdateTheFile()
    {
        // Another test process, or a previous execution of the same call, already updated the snapshot. This used to throw.
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "InlineSnapshot.Validate(1, \"1\");\n");
        var strategy = new RecordingStrategy();

        FileEditor.UpdateFile(CreateContext(path), CreateSettings(strategy), existingValue: "", newValue: "1");

        Assert.Equal(0, strategy.UpdateCount);
    }

    [Fact]
    public void UpdateFile_SnapshotAlreadyWrittenThePreferredWay_DoesNotUpdateTheFile()
    {
        // ForceUpdateSnapshots used to rewrite the file, or open a merge tool, for a snapshot that was already formatted
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "InlineSnapshot.Validate(1, \"1\");\n");
        var strategy = new RecordingStrategy();

        FileEditor.UpdateFile(CreateContext(path), CreateSettings(strategy), existingValue: "1", newValue: "1");

        Assert.Equal(0, strategy.UpdateCount);
    }

    [Fact]
    public void UpdateFile_ForceUpdateOfSnapshotNotWrittenThePreferredWay_UpdatesTheFile()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "InlineSnapshot.Validate(1, @\"1\");\n");
        var strategy = new RecordingStrategy();

        FileEditor.UpdateFile(CreateContext(path), CreateSettings(strategy), existingValue: "1", newValue: "1");

        Assert.Equal(1, strategy.UpdateCount);
    }

    [Fact]
    public void UpdateFile_SeveralUpdatesInTheSameFile_ReusesTheTreeOfTheWrittenText()
    {
        // Raw string literals are written, which SyntaxFactory.Literal and the parser do not represent with the same tokens
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "InlineSnapshot.Validate(1, \"\");\n#if !UNDEFINED\nInlineSnapshot.Validate(2, \"\");\n#endif\nInlineSnapshot.Validate(3, \"\");\n");
        var settings = CreateRawStringSettings(SnapshotUpdateStrategy.OverwriteWithoutFailure);

        FileEditor.UpdateFile(CreateContext(path), settings, existingValue: "", newValue: "a\nb");
        AssertCachedTreeIsEquivalentToFullParse(path, path, File.ReadAllText(path));
        FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 3 }, settings, existingValue: "", newValue: "c\nd");
        AssertCachedTreeIsEquivalentToFullParse(path, path, File.ReadAllText(path));
        FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 5 }, settings, existingValue: "", newValue: "e");
        AssertCachedTreeIsEquivalentToFullParse(path, path, File.ReadAllText(path));

        Assert.Equal(""""
            InlineSnapshot.Validate(1, """
                a
                b
                """);
            #if !UNDEFINED
            InlineSnapshot.Validate(2, """
                c
                d
                """);
            #endif
            InlineSnapshot.Validate(3, "e");

            """".ReplaceLineEndings("\n"), File.ReadAllText(path));
    }

    [Fact]
    public void UpdateFile_FileEditedBetweenTwoUpdates_ParsesTheFileAgain()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "InlineSnapshot.Validate(1, \"\");\nInlineSnapshot.Validate(2, \"x\");\n");
        var settings = CreateRawStringSettings(SnapshotUpdateStrategy.OverwriteWithoutFailure);

        FileEditor.UpdateFile(CreateContext(path), settings, existingValue: "", newValue: "a");
        File.WriteAllText(path, "// edited\n" + File.ReadAllText(path));
        Assert.Null(FileEditor.ParsedTrees.TryGet(path, SourceText.From(File.ReadAllText(path)), new CSharpParseOptions(), path));

        FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 2 }, settings, existingValue: "x", newValue: "b");

        Assert.Equal("// edited\nInlineSnapshot.Validate(1, \"a\");\nInlineSnapshot.Validate(2, \"b\");\n", File.ReadAllText(path));
        AssertCachedTreeIsEquivalentToFullParse(path, path, File.ReadAllText(path));
    }

    [Fact]
    public void UpdateFile_TemporaryFileReused_ReusesTheTreeOfTheTemporaryFile()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "InlineSnapshot.Validate(1, \"\");\nInlineSnapshot.Validate(2, \"\");\n");
        var strategy = new RecordingStrategy(reuseTemporaryFile: true);
        var settings = CreateRawStringSettings(strategy);

        FileEditor.UpdateFile(CreateContext(path), settings, existingValue: "", newValue: "a");
        FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 2 }, settings, existingValue: "", newValue: "b");

        Assert.Equal("InlineSnapshot.Validate(1, \"a\");\nInlineSnapshot.Validate(2, \"b\");\n", strategy.Content);
        AssertCachedTreeIsEquivalentToFullParse(path, FullPath.FromPath(strategy.TempFile!), strategy.Content!);
    }

    [Fact]
    public void SyntaxTreeCache_DifferentParseOptions_ReturnsNull()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.FullPath / "Sample.cs";
        var text = SourceText.From("#if DEBUG\nclass A { }\n#endif\n");
        var debugOptions = new CSharpParseOptions(preprocessorSymbols: ["DEBUG"]);
        var cache = new SyntaxTreeCache(capacity: 4);
        cache.Set(path, debugOptions, CSharpSyntaxTree.ParseText(text, debugOptions, path));

        Assert.Null(cache.TryGet(path, text, new CSharpParseOptions(), path));
        Assert.Null(cache.TryGet(path, text, new CSharpParseOptions(preprocessorSymbols: ["RELEASE"]), path));
        Assert.NotNull(cache.TryGet(path, text, new CSharpParseOptions(preprocessorSymbols: ["DEBUG"]), path));
    }

    [Fact]
    public void SyntaxTreeCache_MoreFilesThanTheCapacity_EvictsTheLeastRecentlyUsedFile()
    {
        using var directory = TemporaryDirectory.Create();
        var text = SourceText.From("class A { }");
        var options = new CSharpParseOptions();
        var paths = new[] { directory.FullPath / "A.cs", directory.FullPath / "B.cs", directory.FullPath / "C.cs" };
        var cache = new SyntaxTreeCache(capacity: 2);
        cache.Set(paths[0], options, CSharpSyntaxTree.ParseText(text, options, paths[0]));
        cache.Set(paths[1], options, CSharpSyntaxTree.ParseText(text, options, paths[1]));
        Assert.NotNull(cache.TryGet(paths[0], text, options, paths[0]));

        cache.Set(paths[2], options, CSharpSyntaxTree.ParseText(text, options, paths[2]));

        Assert.NotNull(cache.TryGet(paths[0], text, options, paths[0]));
        Assert.Null(cache.TryGet(paths[1], text, options, paths[1]));
        Assert.NotNull(cache.TryGet(paths[2], text, options, paths[2]));
    }

    [Fact]
    public void SyntaxTreeCache_ChangedText_ReturnsTheTreeOfAFullParse()
    {
        var text = SourceText.From("class A\n{\n    string M() => \"\"\"\n        a\n        \"\"\";\n}\n");
        var options = new CSharpParseOptions();
        var path = FullPath.GetTempPath() / "Sample.cs";
        var tree = CSharpSyntaxTree.ParseText(text, options, path);
        var literal = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax>().Single();
        var newText = text.WithChanges(new TextChange(literal.Span, "\"\"\"\n        b\n        c\n        \"\"\""));
        var cache = new SyntaxTreeCache(capacity: 1);
        cache.Set(path, options, tree, newText);

        var cachedTree = cache.TryGet(path, SourceText.From(newText.ToString()), options, path);

        Assert.NotNull(cachedTree);
        Assert.Same(newText, cachedTree.GetText());
        Assert.Equal(DescribeTree(CSharpSyntaxTree.ParseText(newText.ToString(), options, path)), DescribeTree(cachedTree));
    }

    [Fact]
    public void DeleteStaleTemporaryFiles_DeletesOnlyTheOldDirectories()
    {
        using var directory = TemporaryDirectory.Create();
        var oldFile = directory.CreateTextFile("old/Sample.cs", "");
        var recentFile = directory.CreateTextFile("recent/Sample.cs", "");
        var oldDate = DateTime.UtcNow.AddDays(-2);
        File.SetLastWriteTimeUtc(oldFile, oldDate);
        new FileInfo(oldFile).IsReadOnly = true;
        Directory.SetLastWriteTimeUtc(oldFile.Parent, oldDate);

        FileEditor.DeleteStaleTemporaryFiles(directory.FullPath);

        Assert.False(Directory.Exists(oldFile.Parent));
        Assert.True(File.Exists(recentFile));
    }

    [Fact]
    public void UpdateFile_StaleLineInAnotherMember_UpdatesTheCallerMember()
    {
        // The line was recorded when the opening brace was on the line of the class. It now points to the call in A,
        // which has the same snapshot. This used to update A.
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", """
            class Sample
            {
                void A() { InlineSnapshot.Validate(1, ""); }
                void B() { InlineSnapshot.Validate(2, ""); }
            }
            """);
        var strategy = new RecordingStrategy();

        FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 3, CallerMemberName = "B", CallerTypeName = "Sample", CallerParameterCount = 0 }, CreateSettings(strategy), existingValue: "", newValue: "2");

        Assert.Equal("""
            class Sample
            {
                void A() { InlineSnapshot.Validate(1, ""); }
                void B() { InlineSnapshot.Validate(2, "2"); }
            }
            """, strategy.Content);
    }

    [Fact]
    public void UpdateFile_StaleLineInMemberOfAnotherType_UpdatesTheCallerMember()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", """
            class A { void Test() { InlineSnapshot.Validate(1, ""); } }
            class B { void Test() { InlineSnapshot.Validate(2, ""); } }
            """);
        var strategy = new RecordingStrategy();

        FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 1, CallerMemberName = "Test", CallerTypeName = "B", CallerParameterCount = 0 }, CreateSettings(strategy), existingValue: "", newValue: "2");

        Assert.Equal("""
            class A { void Test() { InlineSnapshot.Validate(1, ""); } }
            class B { void Test() { InlineSnapshot.Validate(2, "2"); } }
            """, strategy.Content);
    }

    [Fact]
    public void UpdateFile_StaleLineInOverloadWithTheSameIdentity_Throws()
    {
        // Both overloads have one parameter, so the line cannot be checked against the caller
        using var directory = TemporaryDirectory.Create();
        const string Source = """
            class Sample
            {
                void B(int value) { InlineSnapshot.Validate(1, ""); }
                void B(string value) { InlineSnapshot.Validate(2, ""); }
            }
            """;
        var path = directory.CreateTextFile("Sample.cs", Source);
        var strategy = new RecordingStrategy();

        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 3, CallerMemberName = "B", CallerTypeName = "Sample", CallerParameterCount = 1 }, CreateSettings(strategy), existingValue: "", newValue: "2"));

        Assert.Contains("several members named 'B'", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, strategy.UpdateCount);
        Assert.Equal(Source, File.ReadAllText(path));
    }

    [Fact]
    public void UpdateFile_SnapshotChangedSinceTheBuild_ReportsBothSnapshots()
    {
        using var directory = TemporaryDirectory.Create();
        const string Source = "InlineSnapshot.Validate(1, \"edited\");\n";
        var path = directory.CreateTextFile("Sample.cs", Source);
        var strategy = new RecordingStrategy();

        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateContext(path), CreateSettings(strategy), existingValue: "built", newValue: "1"));

        Assert.Contains($"Cannot update the snapshot of the call to 'Validate' at {path}:line 1", exception.Message, StringComparison.Ordinal);
        Assert.Contains("  - Snapshot the test ran with: <built>", exception.Message, StringComparison.Ordinal);
        Assert.Contains("  - Snapshot in the source file: <edited>", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Rebuild the project and run the test again.", exception.Message, StringComparison.Ordinal);
        Assert.Equal(Source, File.ReadAllText(path));
    }

    [Fact]
    public void UpdateFile_NoCallInTheFile_ReportsTheLocation()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "var value = 1;\n");
        var strategy = new RecordingStrategy();

        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateContext(path), CreateSettings(strategy), existingValue: "", newValue: "1"));

        Assert.Contains($"Cannot find the call to 'Validate' at {path}:line 1 whose snapshot is <>.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Rebuild the project and run the test again.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateFile_SeveralCallsOnTheLineWithTheSameSnapshot_AsksForOneCallPerLine()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "InlineSnapshot.Validate(1, \"\"); InlineSnapshot.Validate(2, \"\");\n");
        var strategy = new RecordingStrategy();

        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateContext(path), CreateSettings(strategy), existingValue: "", newValue: "1"));

        Assert.Contains($"Cannot tell which call to 'Validate' to update in {path}: several calls near line 1 have the snapshot <>.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Write each call on its own line.", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, strategy.UpdateCount);
    }

    [Fact]
    public void UpdateFile_OverloadsWithDifferentSnapshots_UpdatesTheCallOnTheLine()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", """
            class Sample
            {
                void B(int value) { InlineSnapshot.Validate(1, ""); }
                void B(string value) { InlineSnapshot.Validate(2, "2"); }
            }
            """);
        var strategy = new RecordingStrategy();

        FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 3, CallerMemberName = "B", CallerTypeName = "Sample", CallerParameterCount = 1 }, CreateSettings(strategy), existingValue: "", newValue: "1");

        Assert.Equal("""
            class Sample
            {
                void B(int value) { InlineSnapshot.Validate(1, "1"); }
                void B(string value) { InlineSnapshot.Validate(2, "2"); }
            }
            """, strategy.Content);
    }

    // The receiver argument and the snapshot hold the same value: only the snapshot may change
    [Theory]
    [InlineData("using Alias = HelperExtensions;\nAlias.Check(\"old\", \"old\");", "Check", "using Alias = HelperExtensions;\nAlias.Check(\"old\", \"new\");")]
    [InlineData("using Alias = global::Sample.HelperExtensions;\nAlias.Check(\"old\", \"old\");", "Check", "using Alias = global::Sample.HelperExtensions;\nAlias.Check(\"old\", \"new\");")]
    [InlineData("\nHelperExtensions.Check(\"old\", \"old\");", "Check", "\nHelperExtensions.Check(\"old\", \"new\");")]
    [InlineData("\nSample.HelperExtensions.Check(\"old\", \"old\");", "Check", "\nSample.HelperExtensions.Check(\"old\", \"new\");")]
    [InlineData("\nHelperExtensions.CheckWithMessage(\"old\", \"old\", \"old\");", "CheckWithMessage", "\nHelperExtensions.CheckWithMessage(\"old\", \"new\", \"old\");")]
    [InlineData("\n\"old\".CheckWithMessage(\"old\", \"old\");", "CheckWithMessage", "\n\"old\".CheckWithMessage(\"new\", \"old\");")]
    [InlineData("var subject = \"old\";\nsubject.CheckWithMessage(\"old\", \"old\");", "CheckWithMessage", "var subject = \"old\";\nsubject.CheckWithMessage(\"new\", \"old\");")]
    [InlineData("using Alias = HelperExtensions;\nAlias.CheckWithMessage(\"old\", message: \"old\", expected: \"old\");", "CheckWithMessage", "using Alias = HelperExtensions;\nAlias.CheckWithMessage(\"old\", message: \"old\", expected: \"new\");")]
    public void UpdateFile_ExtensionMethodWithIdenticalArguments_UpdatesTheSnapshot(string source, string methodName, string expected)
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", source);
        var strategy = new RecordingStrategy();

        FileEditor.UpdateFile(CreateExtensionMethodContext(path, methodName), CreateSettings(strategy), existingValue: "old", newValue: "new");

        Assert.Equal(expected, strategy.Content);
    }

    [Fact]
    public void UpdateFile_ExtensionMethodCalledThroughUnknownName_Throws()
    {
        // Alias may be a value, or an alias declared in another file, such as a global using
        using var directory = TemporaryDirectory.Create();
        const string Source = "\nAlias.Check(\"old\", \"old\");";
        var path = directory.CreateTextFile("Sample.cs", Source);
        var strategy = new RecordingStrategy();

        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateExtensionMethodContext(path, "Check"), CreateSettings(strategy), existingValue: "old", newValue: "new"));

        Assert.Contains("Name the argument (expected: ...)", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, strategy.UpdateCount);
        Assert.Equal(Source, File.ReadAllText(path));
    }

    [Fact]
    public void UpdateFile_ExtensionMethodCalledThroughUnknownName_AddsANamedArgument()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "\nAlias.Check(\"old\");");
        var strategy = new RecordingStrategy();

        FileEditor.UpdateFile(CreateExtensionMethodContext(path, "Check"), CreateSettings(strategy), existingValue: null, newValue: "new");

        Assert.Equal("\nAlias.Check(\"old\", expected: \"new\");", strategy.Content);
    }

    [Fact]
    public void GetSourceTypeName_Lambda_ReturnsTheTypeDeclaringTheMember()
    {
        Func<int> lambda = () => 1;

        Assert.Equal(nameof(FileEditorTests), CallerContext.GetSourceTypeName(lambda.Method));
        Assert.Equal(-1, CallerContext.GetSourceParameterCount(lambda.Method));
    }

    [Fact]
    public void GetSourceTypeName_GenericType_ReturnsTheNameWithoutArity()
    {
        var method = typeof(GenericType<int>).GetMethod(nameof(GenericType<>.Method), BindingFlags.Static | BindingFlags.Public)!;

        Assert.Equal("GenericType", CallerContext.GetSourceTypeName(method));
        Assert.Equal(2, CallerContext.GetSourceParameterCount(method));
    }

    [Fact]
    public void GetSourceMemberName_ExplicitInterfaceImplementation_ReturnsTheMemberName()
    {
        var method = typeof(GenericType<int>).GetMethod("System.IDisposable.Dispose", BindingFlags.Instance | BindingFlags.NonPublic)!;

        Assert.Equal("Dispose", CallerContext.GetSourceMemberName(method));
    }

    private static CallerContext CreateContext(FullPath path) => new(
        path,
        LineNumber: 1,
        SequencePointLineNumber: 0,
        SequencePointColumnNumber: 0,
        MethodName: nameof(InlineSnapshot.Validate),
        ParameterName: "expected",
        ParameterIndex: 1,
        ParameterDefaultValue: null,
        IsExtensionMethod: false,
        DeclaringTypeName: nameof(InlineSnapshot),
        CallerMemberName: null,
        CallerTypeName: null,
        CallerParameterCount: -1,
        AssemblyLocation: null);

    private static CallerContext CreateExtensionMethodContext(FullPath path, string methodName) => CreateContext(path) with
    {
        LineNumber = 2,
        MethodName = methodName,
        IsExtensionMethod = true,
        DeclaringTypeName = "HelperExtensions",
    };

    private static InlineSnapshotSettings CreateSettings(SnapshotUpdateStrategy strategy) => new()
    {
        SnapshotUpdateStrategy = strategy,
        AllowedStringFormats = CSharpStringFormats.Quoted,
    };

    private static InlineSnapshotSettings CreateRawStringSettings(SnapshotUpdateStrategy strategy) => new()
    {
        SnapshotUpdateStrategy = strategy,
        AllowedStringFormats = CSharpStringFormats.Quoted | CSharpStringFormats.Raw,
        Indentation = "    ",
        EndOfLine = "\n",
    };

    /// <summary>The cache must hold the tree the parser builds for the file, or the next update could miss the call to update.</summary>
    private static void AssertCachedTreeIsEquivalentToFullParse(FullPath sourcePath, FullPath readPath, string content)
    {
        var text = SourceText.From(content);
        var options = new CSharpParseOptions();
        var cachedTree = FileEditor.ParsedTrees.TryGet(sourcePath, text, options, readPath);

        Assert.NotNull(cachedTree);
        Assert.Equal(DescribeTree(CSharpSyntaxTree.ParseText(text, options, readPath)), DescribeTree(cachedTree));
    }

    private static List<string> DescribeTree(SyntaxTree tree)
    {
        var root = tree.GetRoot();
        var result = new List<string> { tree.FilePath, root.ToFullString() };
        foreach (var item in root.DescendantNodesAndTokensAndSelf(descendIntoTrivia: true))
        {
            result.Add($"{item.Kind()} {item.FullSpan}");
            if (item.IsToken)
            {
                var token = item.AsToken();
                result.Add($"  {token.ValueText}");
                foreach (var trivia in token.LeadingTrivia.Concat(token.TrailingTrivia))
                {
                    result.Add($"  {trivia.Kind()} {trivia.FullSpan}");
                }
            }
        }

        result.AddRange(tree.GetDiagnostics().Select(diagnostic => diagnostic.ToString()));
        return result;
    }

    private sealed class GenericType<T> : IDisposable
    {
        public static string Method(T value, int count) => $"{value}{count}";

        void IDisposable.Dispose()
        {
        }
    }

    /// <summary>Writes the new file, and adds a line to its end, like a merge tool where the user also edits the file.</summary>
    private sealed class AppendingMergeStrategy : SnapshotUpdateStrategy
    {
        public override bool ReuseTemporaryFile => false;

        public override bool CanUpdateSnapshot(InlineSnapshotSettings settings, string path, string? expectedSnapshot, string? actualSnapshot) => true;

        public override bool MustReportError(InlineSnapshotSettings settings, string path) => false;

        public override void UpdateFile(InlineSnapshotSettings settings, string targetFile, string tempFile)
        {
            File.WriteAllText(targetFile, File.ReadAllText(tempFile) + "// merged\n");
        }
    }

    private sealed class RecordingStrategy(bool reuseTemporaryFile = false) : SnapshotUpdateStrategy
    {
        public int UpdateCount { get; private set; }

        public string? Content { get; private set; }

        public string? TempFile { get; private set; }

        public override bool ReuseTemporaryFile => reuseTemporaryFile;

        public override bool CanUpdateSnapshot(InlineSnapshotSettings settings, string path, string? expectedSnapshot, string? actualSnapshot) => true;

        public override bool MustReportError(InlineSnapshotSettings settings, string path) => true;

        public override void UpdateFile(InlineSnapshotSettings settings, string targetFile, string tempFile)
        {
            UpdateCount++;
            Content = File.ReadAllText(tempFile);
            TempFile = tempFile;
        }
    }
}
