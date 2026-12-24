using System.Reflection;
using System.Runtime.CompilerServices;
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
    public void DetectIndentation_FirstLineIndented() => Assert.Equal("  ", FileEditor.DetectIndentation(CSharpSyntaxTree.ParseText("  dummy").GetRoot(TestContext.Current.CancellationToken)));

    [Fact]
    public void DetectIndentation_SecondLineIndented() => Assert.Equal("  ", FileEditor.DetectIndentation(CSharpSyntaxTree.ParseText("dummy\n  dummy").GetRoot(TestContext.Current.CancellationToken)));

    // A text ending with a line break has a trailing empty line. Indexing it used to throw IndexOutOfRangeException
    // whenever no earlier line was indented, which is the shape of a top-level-statements file.
    [Fact]
    public void DetectIndentation_NoLineIndented_TrailingLineBreak() => Assert.Equal("    ", FileEditor.DetectIndentation(CSharpSyntaxTree.ParseText("dummy\ndummy\n").GetRoot(TestContext.Current.CancellationToken)));

    [Fact]
    public void DetectIndentation_Empty() => Assert.Equal("    ", FileEditor.DetectIndentation(CSharpSyntaxTree.ParseText("").GetRoot(TestContext.Current.CancellationToken)));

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

    [Theory]
    [InlineData("/*\n * License\n */\nclass Sample\n{\n\tint a;\n}\n", "\t")]
    [InlineData("/**\n * Documentation\n */\nclass Sample\n{\n  int a;\n}\n", "  ")]
    [InlineData("var a = @\"\n line\";\nif (true)\n    a = null;\n", "    ")]
    [InlineData("#if Symbol\n disabled\n#endif\nif (true)\n  a = null;\n", "  ")]
    [InlineData("class Sample\n{\n    /// <summary>Text</summary>\n    int a;\n}\n", "    ")]
    [InlineData("class Sample\n{\n   // Comment\n    int a;\n}\n", "    ")]
    [InlineData("/* Comment */ class Sample\n{\n    int a;\n}\n", "    ")]
    public void DetectIndentation_IgnoresTheLinesThatAreNotCode(string source, string expected)
    {
        Assert.Equal(expected, FileEditor.DetectIndentation(CSharpSyntaxTree.ParseText(source).GetRoot(TestContext.Current.CancellationToken)));
    }

    [Fact]
    public void UpdateFile_FileIsNotValidUtf8_DoesNotUpdateTheFile()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("Sample.cs");
        var content = Encoding.Latin1.GetBytes("// caf\u00E9\nInlineSnapshot.Validate(1, \"old\");\n");
        File.WriteAllBytes(path, content);

        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 2 }, CreateOverwriteSettings(), existingValue: "old", newValue: "new"));

        Assert.Contains("the file cannot be read as 'utf-8' without losing characters", exception.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(InlineSnapshotSettings.FileEncoding), exception.Message, StringComparison.Ordinal);
        Assert.Equal(content, File.ReadAllBytes(path));
    }

    [Fact]
    public void UpdateFile_FileWithByteOrderMarkIsNotValidUtf8_DoesNotUpdateTheFile()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("Sample.cs");
        byte[] content = [.. Encoding.UTF8.GetPreamble(), .. Encoding.Latin1.GetBytes("InlineSnapshot.Validate(1, \"old\"); // caf\u00E9\n")];
        File.WriteAllBytes(path, content);

        Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateContext(path), CreateOverwriteSettings(), existingValue: "old", newValue: "new"));

        Assert.Equal(content, File.ReadAllBytes(path));
    }

    [Fact]
    public void UpdateFile_FileEncodingIsSet_KeepsTheOtherCharacters()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("Sample.cs");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes("// caf\u00E9\nInlineSnapshot.Validate(1, \"old\");\n"));
        var settings = CreateOverwriteSettings();
        settings.FileEncoding = Encoding.Latin1;

        FileEditor.UpdateFile(CreateContext(path) with { LineNumber = 2 }, settings, existingValue: "old", newValue: "\u00E0");

        Assert.Equal(Encoding.Latin1.GetBytes("// caf\u00E9\nInlineSnapshot.Validate(1, \"\u00E0\");\n"), File.ReadAllBytes(path));
    }

    [Fact]
    public void UpdateFile_FileEncodingCannotRepresentTheSnapshot_DoesNotUpdateTheFile()
    {
        // The encoder used to write '?', so the snapshot was wrong
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("Sample.cs");
        var content = Encoding.Latin1.GetBytes("InlineSnapshot.Validate(1, \"old\");\n");
        File.WriteAllBytes(path, content);
        var settings = CreateOverwriteSettings();
        settings.FileEncoding = Encoding.Latin1;

        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateContext(path), settings, existingValue: "old", newValue: "\u20AC"));

        Assert.Contains("cannot represent the character U+20AC", exception.Message, StringComparison.Ordinal);
        Assert.Equal(content, File.ReadAllBytes(path));
    }

    [Fact]
    public void UpdateFile_FileEncodingIsSet_KeepsTheByteOrderMark()
    {
        // The setting applies to all the files of a project, and some of them may have a byte order mark
        const string Source = "InlineSnapshot.Validate(1, \"old\"); // caf\u00E9\n";
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("Sample.cs");
        foreach (var (fileEncoding, encoding, preamble) in new[]
        {
            (Encoding.Latin1, Encoding.UTF8, Encoding.UTF8.GetPreamble()),
            (Encoding.UTF8, Encoding.Unicode, Encoding.Unicode.GetPreamble()),
            (Encoding.UTF8, Encoding.UTF8, []),
        })
        {
            File.WriteAllBytes(path, [.. preamble, .. encoding.GetBytes(Source)]);
            var settings = CreateOverwriteSettings();
            settings.FileEncoding = fileEncoding;

            FileEditor.UpdateFile(CreateContext(path), settings, existingValue: "old", newValue: "new");

            byte[] expected = [.. preamble, .. encoding.GetBytes(Source.Replace("old", "new", StringComparison.Ordinal))];
            Assert.Equal(expected, File.ReadAllBytes(path));
        }
    }

    [Fact]
    public void UpdateFile_FileEncodingThrowsOnInvalidBytes_ReportsTheEncoding()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("Sample.cs");
        var content = Encoding.Latin1.GetBytes("InlineSnapshot.Validate(1, \"old\"); // caf\u00E9\n");
        File.WriteAllBytes(path, content);
        var settings = CreateOverwriteSettings();
        settings.FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateContext(path), settings, existingValue: "old", newValue: "new"));

        Assert.Contains("the file cannot be read as 'utf-8' without losing characters", exception.Message, StringComparison.Ordinal);
        Assert.Equal(content, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    public void UpdateFile_FileWithByteOrderMark_KeepsTheEncoding(string encodingName)
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("Sample.cs");
        var encoding = Encoding.GetEncoding(encodingName);
        File.WriteAllText(path, "InlineSnapshot.Validate(1, \"old\"); // caf\u00E9\r\n", encoding);

        FileEditor.UpdateFile(CreateContext(path), CreateOverwriteSettings(), existingValue: "old", newValue: "new");

        byte[] expected = [.. encoding.GetPreamble(), .. encoding.GetBytes("InlineSnapshot.Validate(1, \"new\"); // caf\u00E9\r\n")];
        Assert.Equal(expected, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("Expected")]
    [InlineData("\"o\" + \"ld\"")]
    [InlineData("expected: Expected")]
    public void UpdateFile_SnapshotIsNotALiteral_ReportsTheExpression(string argument)
    {
        // The second call has the previous value, but it is not the one that failed
        using var directory = TemporaryDirectory.Create();
        var source = $"InlineSnapshot.Validate(1, {argument});\nInlineSnapshot.Validate(2, \"old\");\n";
        var path = directory.CreateTextFile("Sample.cs", source);

        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateContext(path), CreateOverwriteSettings(), existingValue: "old", newValue: "new"));

        Assert.Contains($"the snapshot is the expression '{argument.Replace("expected: ", "", StringComparison.Ordinal)}', and only a string literal or null can be updated", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Rebuild", exception.Message, StringComparison.Ordinal);
        Assert.Equal(source, File.ReadAllText(path));
    }

    [Fact]
    public void UpdateFile_ReceiverIsUnknown_DoesNotReportTheInputOfTheTest()
    {
        // The alias may be declared in another file, so the snapshot may be the first or the second argument
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "// Added after the build\nAlias.Check(subject, \"other\");\nAlias.Check(subject, \"old\");\n");

        FileEditor.UpdateFile(CreateExtensionMethodContext(path, "Check"), CreateOverwriteSettings(), existingValue: "old", newValue: "new");
        Assert.Equal("// Added after the build\nAlias.Check(subject, \"other\");\nAlias.Check(subject, \"new\");\n", File.ReadAllText(path));

        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateExtensionMethodContext(path, "Check"), CreateOverwriteSettings(), existingValue: "missing", newValue: "new2"));
        Assert.DoesNotContain("the snapshot is the expression", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FindAssemblyLocation_HelperInAnotherAssembly_ReturnsTheAssemblyCompiledWithTheFile()
    {
        // The frame of the test is lost when an async helper resumes, so only the assembly of the helper is known
        var filePath = GetFilePath();

        Assert.Equal(typeof(FileEditorTests).Assembly.Location, CallerContext.FindAssemblyLocation(typeof(InlineSnapshot).Assembly, filePath));
        Assert.Equal(typeof(InlineSnapshot).Assembly.Location, CallerContext.FindAssemblyLocation(typeof(InlineSnapshot).Assembly, "Unknown.cs"));

        static string GetFilePath([CallerFilePath] string filePath = "") => filePath;
    }

    [Fact]
    public void UpdateFile_IOException_IsReportedAsInlineSnapshotException()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.CreateTextFile("Sample.cs", "InlineSnapshot.Validate(1, \"old\");\n");

        foreach (var error in new Exception[] { new IOException("Disk full"), new UnauthorizedAccessException("Access denied") })
        {
            var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.UpdateFile(CreateContext(path), CreateSettings(new ThrowingStrategy(error)), existingValue: "old", newValue: "new"));

            Assert.Contains(error.Message, exception.Message, StringComparison.Ordinal);
            Assert.Contains($"{path}:line 1", exception.Message, StringComparison.Ordinal);
            Assert.Same(error, exception.InnerException);
        }
    }

    [Fact]
    public void EnsureTemporaryDirectory_IsOnlyAccessibleToTheCurrentUser()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "The permissions of Unix are not available on Windows");
        if (OperatingSystem.IsWindows())
            return;

        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("root");

        FileEditor.EnsureTemporaryDirectory(path);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(path));

        File.SetUnixFileMode(path, (UnixFileMode)0x1FF /* 777 */);
        FileEditor.EnsureTemporaryDirectory(path);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(path));

        // Another user could have created the link, to redirect the files
        var link = directory.GetFullPath("link");
        Directory.CreateSymbolicLink(link, path);
        var exception = Assert.Throws<InlineSnapshotException>(() => FileEditor.EnsureTemporaryDirectory(link));
        Assert.Contains($"Cannot use the temporary folder '{link}'", exception.Message, StringComparison.Ordinal);

        // The root folder belongs to root
        if (!string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
        {
            Assert.Throws<InlineSnapshotException>(() => FileEditor.EnsureTemporaryDirectory(FullPath.FromPath("/")));
        }
    }

    // Each history is the one of a process. They share the stream, like the processes share the lock file.
    [Theory]
    [InlineData("a\nb", "a")]
    [InlineData("a", "a\nb")]
    public void CreateEdit_FileUpdatedByAnotherProcess_UpdatesTheRightCall(string firstExpected, string firstActual)
    {
        var source = "V(1, " + ToRawString(firstExpected) + ");\nV(2, \"0\");\nV(3, \"x\");\nV(4, \"y\");\nV(5, \"z\");\nV(6, \"0\");\n";
        var lines = source.Split('\n').ToList();
        var firstLine = 1;
        var secondLine = lines.IndexOf("V(2, \"0\");") + 1;
        var lastLine = lines.LastIndexOf("V(6, \"0\");") + 1;
        using var file = new SharedFile(source);
        var process1 = file.CreateProcess();
        var process2 = file.CreateProcess();

        process1.Update(firstLine, firstExpected, firstActual);
        process1.Update(secondLine, "0", "1");
        process2.Update(firstLine, firstExpected, firstActual);
        process2.Update(secondLine, "0", "1");

        var expected = source.Replace(ToRawString(firstExpected), ToRawString(firstActual), StringComparison.Ordinal).Replace("V(2, \"0\")", "V(2, \"1\")", StringComparison.Ordinal);
        Assert.Equal(expected, file.Text);

        // The calls below are still found
        process2.Update(lastLine, "0", "2");
        process1.Update(lastLine, "0", "2");
        Assert.Equal(expected.Replace("V(6, \"0\")", "V(6, \"2\")", StringComparison.Ordinal), file.Text);

        static string ToRawString(string value) => value.Contains('\n', StringComparison.Ordinal) ? "\"\"\"\n    " + value.Replace("\n", "\n    ", StringComparison.Ordinal) + "\n    \"\"\"" : "\"" + value + "\"";
    }

    [Fact]
    public void CreateEdit_InterleavedProcesses_UpdateTheRightCalls()
    {
        using var file = new SharedFile("V(1);\nV(2);\nV(3);\n");
        var process1 = file.CreateProcess();
        var process2 = file.CreateProcess();

        process1.Update(1, null, "a\nb");
        process2.Update(3, null, "a\nb");
        process2.Update(1, null, "a\nb");
        process1.Update(2, null, "a\nb");
        process2.Update(2, null, "a\nb");
        process1.Update(3, null, "a\nb");

        Assert.Equal("V(1, \"\"\"\n    a\n    b\n    \"\"\");\nV(2, \"\"\"\n    a\n    b\n    \"\"\");\nV(3, \"\"\"\n    a\n    b\n    \"\"\");\n", file.Text);
    }

    [Fact]
    public void CreateEdit_AnotherProcessWroteADifferentValue_DoesNotUpdateAnotherCall()
    {
        // The target frameworks do not give the same value. The second call still has the previous value, but it is not the one that failed.
        using var file = new SharedFile("V(1, \"old\");\nV(2, \"old\");\n");
        file.CreateProcess().Update(1, "old", "net10");

        var exception = Assert.Throws<InlineSnapshotException>(() => file.CreateProcess().Update(1, "old", "net11"));

        Assert.Contains("already updated it with a different value", exception.Message, StringComparison.Ordinal);
        Assert.Equal("V(1, \"net10\");\nV(2, \"old\");\n", file.Text);
    }

    [Fact]
    public void CreateEdit_AnotherProcessWroteAnEquivalentValue_DoesNotUpdateTheFile()
    {
        // The raw string has the line endings of the file, and no whitespace on the empty line
        using var file = new SharedFile("V(1, \"\");\n");
        file.CreateProcess().Update(1, "", "a\r\n  \r\nb");
        var expected = "V(1, \"\"\"\n    a\n\n    b\n    \"\"\");\n";
        Assert.Equal(expected, file.Text);

        file.CreateProcess().Update(1, "", "a\r\n  \r\nb");
        Assert.Equal(expected, file.Text);
    }

    [Fact]
    public void CreateEdit_NextCallOnTheSameLineMoved_UpdatesTheRightCall()
    {
        // Both calls get the same value, and the first one splits the line
        using var file = new SharedFile("V(1, \"\"); V(2, \"\");\n");
        var process = file.CreateProcess();

        process.Update(1, "", "a\nb", column: 1);
        process.Update(1, "", "a\nb", column: 11);

        Assert.Equal("V(1, \"\"\"\n    a\n    b\n    \"\"\"); V(2, \"\"\"\n        a\n        b\n        \"\"\");\n", file.Text);
    }

    [Fact]
    public void CreateEdit_FileChangedInAnUnknownWay_DoesNotTrustTheLine()
    {
        // The line of the second call now holds the last call, which has the same snapshot
        using var file = new SharedFile("\n\nV(1, \"x\");\nV(2, \"0\");\nV(3, \"y\");\nV(4, \"0\");\n");
        var process = file.CreateProcess();
        file.Text = file.Text[2..];

        var exception = Assert.Throws<InlineSnapshotException>(() => process.Update(4, "0", "1"));
        Assert.Contains("the file changed since the project was built", exception.Message, StringComparison.Ordinal);

        // The other calls are still updated
        process.Update(5, "y", "z");
        Assert.Equal("V(1, \"x\");\nV(2, \"0\");\nV(3, \"z\");\nV(4, \"0\");\n", file.Text);
    }

    [Fact]
    public void CreateEdit_CallsReorderedSinceTheBuild_DoesNotUpdateAnotherCall()
    {
        using var file = new SharedFile("V(1, \"x\");\nV(2, \"old\");\nV(3, \"old\");\n");
        var process = file.CreateProcess();
        file.Text = "V(2, \"old\");\nV(1, \"x\");\nV(3, \"old\");\n";

        // Knowing where the first call is does not tell which of the two others is the second one
        process.Update(1, "x", "y");
        Assert.Throws<InlineSnapshotException>(() => process.Update(2, "old", "new"));

        Assert.Equal("V(2, \"old\");\nV(1, \"y\");\nV(3, \"old\");\n", file.Text);
    }

    [Fact]
    public void CreateEdit_FileChangedInAnUnknownWay_LocatedCallsDoNotExcludeTheOthers()
    {
        // The last call already holds its new value, like the second one
        const string Source = "\nV(1, \"old\");\nV(2, \"x\");\nV(3, \"old\");\nV(4, \"x\");\n";
        using var file = new SharedFile("V(1, \"old\");\nV(2, \"x\");\nV(3, \"old\");\nV(4, \"old4\");\n");
        var process = file.CreateProcess();
        file.Text = Source;

        process.Update(4, "old4", "x");
        Assert.Throws<InlineSnapshotException>(() => process.Update(3, "old", "new"));

        Assert.Equal(Source, file.Text);
    }

    [Theory]
    [InlineData("V(1, Expected);\nV(2, \"old\");\n// Edited\n")]
    [InlineData("// Edited\nV(1, Expected);\nV(2, \"old\");\n")]
    [InlineData("// Edited\nV(1, Expected);\nV(2, \"new\");\n")]
    public void CreateEdit_FileChangedInAnUnknownWay_SnapshotIsNotALiteral_DoesNotUpdateAnotherCall(string source)
    {
        using var file = new SharedFile("V(1, Expected);\nV(2, \"old\");\n");
        var process = file.CreateProcess();
        file.Text = source;

        Assert.Throws<InlineSnapshotException>(() => process.Update(1, "old", "new"));

        Assert.Equal(source, file.Text);
    }

    [Fact]
    public void CreateEdit_FileChangedInAnUnknownWay_ForceUpdateWithOtherLineEndings()
    {
        // The compiled raw string has the line endings of the file, unlike the value of the serializer
        using var file = new SharedFile("V(1, \"\"\"\r\n  a\r\n  b\r\n  \"\"\");\r\n");
        var process = file.CreateProcess();
        file.Text = "\r\n" + file.Text;

        process.Update(1, "a\r\nb", "a\nb");

        Assert.Equal("\r\nV(1, \"\"\"\r\n    a\r\n    b\r\n    \"\"\");\r\n", file.Text);
    }

    [Fact]
    public void CreateEdit_FileChangedInAnUnknownWay_SeveralCallsAlreadyHoldTheNewValue()
    {
        using var file = new SharedFile("V(1, \"\");\nV(2, \"\");\n");
        var process = file.CreateProcess();
        file.Text = "\nV(1, \"1\");\nV(2, \"1\");\n";

        process.Update(1, "", "1");

        Assert.Equal("\nV(1, \"1\");\nV(2, \"1\");\n", file.Text);
    }

    [Fact]
    public void CreateEdit_UserDiscardedTheChanges_FindsTheCalls()
    {
        const string Source = "V(1, \"\");\nV(2, \"\");\nV(3, \"\");\n";
        using var file = new SharedFile(Source);
        var process = file.CreateProcess();
        process.Update(1, "", "a\nb");
        file.Text = Source;

        process.Update(2, "", "1");

        Assert.Equal("V(1, \"\");\nV(2, \"1\");\nV(3, \"\");\n", file.Text);
    }

    [Fact]
    public void SourceFileHistory_InvalidContent_IsIgnored()
    {
        var edit = new SourceFileEdit(new(1, 2), new(1, 3), new(4, 5));
        using var stream = new MemoryStream();
        var history = new SourceFileHistory();
        history.Load(stream, DateTime.UtcNow);
        history.Add(stream, "A", "B", edit);

        // A process was killed while it was writing
        stream.Write("B C 1"u8);
        var otherHistory = new SourceFileHistory();
        otherHistory.Load(stream, DateTime.UtcNow);
        otherHistory.Add(stream, "B", "D", edit);
        history.Load(stream, DateTime.UtcNow);

        Assert.Equal([edit, edit], history.GetLineMap("A", "D").Edits);
        Assert.Equal(SourceFileLineMapAccuracy.Exact, history.GetLineMap("A", "D").Accuracy);
        Assert.Equal(SourceFileLineMapAccuracy.Unknown, history.GetLineMap("A", "C").Accuracy);
    }

    [Fact]
    public void SourceFileHistory_OldContent_IsDiscarded()
    {
        var edit = new SourceFileEdit(new(1, 2), new(1, 3), new(4, 5));
        using var stream = new MemoryStream();
        var history = new SourceFileHistory();
        history.Load(stream, DateTime.UtcNow);
        history.Add(stream, "A", "B", edit);

        var newHistory = new SourceFileHistory();
        newHistory.Load(stream, DateTime.UtcNow.AddDays(-2));
        newHistory.Add(stream, "B", "C", edit);
        Assert.Equal(SourceFileLineMapAccuracy.Unknown, newHistory.GetLineMap("A", "B").Accuracy);

        // The other process keeps the edits it knows, and reads the new ones
        history.Load(stream, DateTime.UtcNow);
        Assert.Equal([edit, edit], history.GetLineMap("A", "C").Edits);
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
        AssemblyLocation: null,
        CompiledFilePath: null);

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

    private static InlineSnapshotSettings CreateOverwriteSettings() => new()
    {
        SnapshotUpdateStrategy = SnapshotUpdateStrategy.OverwriteWithoutFailure,
    };

    /// <summary>A source file that several processes compiled from the same version, and edit.</summary>
    private sealed class SharedFile(string text) : IDisposable
    {
        private readonly string _compiledHash = ComputeHash(text);
        private readonly MemoryStream _stream = new();

        public string Text { get; set; } = text;

        public Process CreateProcess() => new(this);

        public void Dispose() => _stream.Dispose();

        private static string ComputeHash(string text) => SourceFileContent.ComputeHash(Encoding.UTF8.GetBytes(text));

        public sealed class Process(SharedFile file)
        {
            private readonly SourceFileHistory _history = new();

            public void Update(int line, string? existingValue, string? newValue, int column = 0)
            {
                var path = FullPath.FromPath("Sample.cs");
                var context = CreateContext(path) with { LineNumber = line, MethodName = "V", SequencePointLineNumber = column > 0 ? line : 0, SequencePointColumnNumber = column };
                _history.Load(file._stream, DateTime.UtcNow);

                var content = SourceFileContent.Create(path, Encoding.UTF8.GetBytes(file.Text), fileEncoding: null);
                var lineMap = _history.GetLineMap(file._compiledHash, content.Hash);
                if (FileEditor.CreateEdit(context, CreateSettings(SnapshotUpdateStrategy.Overwrite) with { AllowedStringFormats = CSharpStringFormats.Default }, content, lineMap, existingValue, newValue) is not { } edit)
                    return;

                var newText = content.Text.WithChanges(edit);
                file.Text = newText.ToString();
                _history.Add(file._stream, content.Hash, ComputeHash(file.Text), SourceFileEdit.Create(content.Text, newText, edit.Span, edit.NewText ?? ""));
            }
        }
    }

    private sealed class ThrowingStrategy(Exception exception) : SnapshotUpdateStrategy
    {
        public override bool ReuseTemporaryFile => false;

        public override bool CanUpdateSnapshot(InlineSnapshotSettings settings, string path, string? expectedSnapshot, string? actualSnapshot) => true;

        public override bool MustReportError(InlineSnapshotSettings settings, string path) => true;

        public override void UpdateFile(InlineSnapshotSettings settings, string targetFile, string tempFile) => throw exception;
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

    private sealed class RecordingStrategy : SnapshotUpdateStrategy
    {
        public int UpdateCount { get; private set; }

        public string? Content { get; private set; }

        public override bool ReuseTemporaryFile => false;

        public override bool CanUpdateSnapshot(InlineSnapshotSettings settings, string path, string? expectedSnapshot, string? actualSnapshot) => true;

        public override bool MustReportError(InlineSnapshotSettings settings, string path) => true;

        public override void UpdateFile(InlineSnapshotSettings settings, string targetFile, string tempFile)
        {
            UpdateCount++;
            Content = File.ReadAllText(tempFile);
        }
    }
}
