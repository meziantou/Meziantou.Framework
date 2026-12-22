using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework;
using Meziantou.Framework.InlineSnapshotTesting;

namespace Meziantou.FileReferencer.Tests;

public class ReferenceUpdateTests
{
    [Theory]
    [InlineData("a.cs", "// reference:ref1.txt", "// endreference")]
    [InlineData("a.cs", "// reference:ref1.txt", "// endref")]
    [InlineData("a.cs", "// ref:ref1.txt", "// endreference")]
    [InlineData("a.cs", "// ref:ref1.txt", "// endref")]
    [InlineData("a.js", "// ref:ref1.txt", "// endref")]
    [InlineData("a.js", "// ref:ref1.txt", "/* endref */")]
    [InlineData("a.js", "/* ref:ref1.txt */", "/* endref */")]
    [InlineData("a.ts", "/* ref:ref1.txt */", "/* endref */")]
    [InlineData("a.css", "/* ref:ref1.txt */", "/* endref */")]
    [InlineData("a.xml", "<!-- ref:ref1.txt -->", "<!-- endref -->")]
    [InlineData("a.htm", "<!-- ref:ref1.txt -->", "<!-- endref -->")]
    [InlineData("a.html", "<!-- ref:ref1.txt -->", "<!-- endref -->")]
    [InlineData("a.yml", "# ref:ref1.txt", "# endref")]
    [InlineData("a.yaml", "# ref:ref1.txt", "# endref")]
    [InlineData("dockerfile", "# ref:ref1.txt", "# endref")]
    [InlineData("a.txt", "/* ref:ref1.txt */", "/* endref */")]
    [InlineData("a.sql", "-- ref:ref1.txt", "-- endref")]
    public async Task Update(string fileName, string start, string end)
    {
        await Test.SnapshotFile(fileName, $"""
            {start}
            {end}
            """, $"""
            {start}
            ref1
            {end}
            """);
    }

    [Fact]
    public async Task DoesNotUpdateRefOnMultipleLines()
    {
        await Test.DoesNotUpdate("test.cs", """
            // ref:
            ref1.txt
            // endref
            """);
    }

    [Fact]
    public async Task CSharpNestedRegions()
    {
        await Test.SnapshotFile("test.cs", """
            #region ref:ref1.txt
            line1
            #region
            line2
            #endregion
            line3
            #endregion

            // endref
            """, """
            #region ref:ref1.txt
            ref1
            #endregion

            // endref
            """);
    }

    [Fact]
    public async Task CSharpNestedRegions_Indented()
    {
        await Test.SnapshotFile("test.cs", """
            class Sample
            {
                #region ref:ref1.txt
                line1
                    #region Nested
                    line2
                    #endregion
                line3
                #endregion
            }
            """, """
            class Sample
            {
                #region ref:ref1.txt
                ref1
                #endregion
            }
            """);
    }

    [Theory]
    [InlineData("// ref:x.txt\n// endref\n")]
    [InlineData("/* ref:x.txt */\n/* endref */\n")]
    [InlineData("#region ref:x.txt\n#endregion\n")]
    public async Task CSharpNestedRegions_AfterAnotherReference_IsIdempotent(string firstReference)
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("x.txt", "x");
        directory.CreateTextFile("src.txt", "#region inner\nint a;\n#endregion\nint b;\n");
        var path = directory.CreateTextFile("test.cs", firstReference + "#region ref:src.txt\n#endregion\nclass End;\n");

        Test.Run(path);
        var content = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.EndsWith("#region ref:src.txt\n#region inner\nint a;\n#endregion\nint b;\n#endregion\nclass End;\n", content, StringComparison.Ordinal);

        for (var i = 0; i < 2; i++)
        {
            Test.Run(path);
            Assert.Equal(content, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData("main.yml", "# ref:shared.txt\nold\n# endref\nmine: 1\n", "a\n# ref:inner.txt\ninner\n# endref\nb\n")]
    [InlineData("main.yml", "# ref:shared.txt\nold\n# endref\nmine: 1\n", "a\n# endref\n")]
    [InlineData("main.yml", "# ref:shared.txt\nold\n# endref\nmine: 1\n", "# ref: https://example.com\n")]
    [InlineData("main.js", "// ref:shared.txt\nold\n// endref\n", "/* endref */\n")]
    [InlineData("main.txt", "// ref:shared.txt\nold\n// endref\n", "# ref:inner.txt\n")]
    [InlineData("main.cs", "#region ref:shared.txt\nold\n#endregion\n", "#endregion\n")]
    [InlineData("main.cs", "#region ref:shared.txt\nold\n#endregion\n", "#region A\n")]
    [InlineData("main.cs", "#region ref:shared.txt\nold\n#endregion\n", "// ref:inner.txt\n// endref\n")]
    public async Task ContentWithMarkers_ReportsErrorAndDoesNotUpdate(string fileName, string content, string sharedContent)
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("shared.txt", sharedContent);
        var path = directory.CreateTextFile(fileName, content);

        Assert.Equal(1, Test.GetExitCode(path));
        Assert.Equal(content, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("main.md", "<!-- ref:shared.txt -->", "<!-- endref -->", "# ref:inner.txt\n# endref\n")]
    [InlineData("main.cs", "// ref:shared.txt", "// endref", "#region A\n#endregion\n#region B\n")]
    [InlineData("main.txt", "// ref:shared.txt", "// endref", "# endref\n")]
    public async Task ContentWithMarkersOfAnotherFormat_IsIdempotent(string fileName, string start, string end, string sharedContent)
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("shared.txt", sharedContent);
        var path = directory.CreateTextFile(fileName, $"{start}\n{end}\n");

        Test.Run(path);
        Assert.Equal($"{start}\n{sharedContent}{end}\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Test.Run(path, "--check");
    }

    [Theory]
    [InlineData("# ref: http://localhost:1/docs\nname: ci\njobs:\n  build: important\n", "ci.yml", "# ref:x.txt", "# endref")]
    [InlineData("// reference: the documentation\nclass A;\n", "ci.cs", "// ref:x.txt", "// endref")]
    [InlineData("// reference: the documentation\nclass A;\n", "ci.cs", "#region ref:x.txt", "#endregion")]
    [InlineData("#region ref:x.txt\nclass A;\n", "ci.cs", "// ref:x.txt", "// endref")]
    [InlineData("#region ref:x.txt\nclass A;\n", "ci.cs", "#region ref:x.txt", "#endregion")]
    [InlineData("# ref: the documentation\nimportant\n", "ci.txt", "<!-- ref:x.txt -->", "<!-- endref -->")]
    public async Task StartMarkerWithoutEndMarker_KeepsContentAndUpdatesNextReference(string unclosedReference, string fileName, string start, string end)
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("x.txt", "x");
        var path = directory.CreateTextFile(fileName, $"{unclosedReference}{start}\n{end}\nend: 1\n");

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(1, Test.GetExitCode(path));
            Assert.Equal($"{unclosedReference}{start}\nx\n{end}\nend: 1\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData("regoin=A")]
    [InlineData("Region=A")]
    [InlineData("eol=unix")]
    [InlineData("eol=1")]
    [InlineData("indent=no")]
    [InlineData("trim-final-lines=no")]
    public async Task InvalidOption_ReportsErrorAndDoesNotUpdate(string option)
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("x.txt", "x");
        var content = $"# ref:x.txt;{option}\nold\n# endref\n";
        var path = directory.CreateTextFile("test.yml", content);

        Assert.Equal(1, Test.GetExitCode(path));
        Assert.Equal(content, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("as-is", "a\r\nb\n")]
    [InlineData("AsIs", "a\r\nb\n")]
    [InlineData("auto", "a\nb\n")]
    [InlineData("crlf", "a\r\nb\r\n")]
    [InlineData("CR", "a\rb\r")]
    public async Task EndOfLineOption_CommandLineAndMarker(string value, string expected)
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("x.txt", "a\r\nb\n");
        var path = directory.CreateTextFile("a.yml", "# ref:x.txt\n# endref\n");
        var pathWithOption = directory.CreateTextFile("b.yml", $"# ref:x.txt;eol={value}\n# endref\n");

        Test.Run(path, "--end-of-line", value);
        Test.Run(pathWithOption);

        Assert.Equal($"# ref:x.txt\n{expected}# endref\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal($"# ref:x.txt;eol={value}\n{expected}# endref\n", await File.ReadAllTextAsync(pathWithOption, TestContext.Current.CancellationToken));
        Assert.Equal(1, Test.GetExitCode(path, "--end-of-line", "unknown"));
    }

    [Fact]
    public async Task EndOfLineAsIs_EmptyLineAfterCarriageReturn_IsIdempotent()
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("x.txt", "\na\n");
        var path = directory.CreateTextFile("test.yml", "# ref:x.txt;eol=as-is\r# endref\r");

        Test.Run(path);
        Assert.Equal("# ref:x.txt;eol=as-is\r\r\na\n# endref\r", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Test.Run(path, "--check");
    }

    [Fact]
    public async Task InvalidEncoding_ReportsErrorAndDoesNotUpdate()
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("x.txt", "x");
        var path = directory.GetFullPath("test.yml");

        // "é" in Windows-1252
        byte[] content = [.. "# caf"u8, 0xE9, .. "\n# ref:x.txt\n# endref\n"u8];
        await File.WriteAllBytesAsync(path, content, TestContext.Current.CancellationToken);

        Assert.Equal(1, Test.GetExitCode(path));
        Assert.Equal(1, Test.GetExitCode(path, "--check"));
        Assert.Equal(content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));

        // There is nothing to write
        byte[] updatedContent = [.. "# caf"u8, 0xE9, .. "\n# ref:x.txt\nx\n# endref\n"u8];
        await File.WriteAllBytesAsync(path, updatedContent, TestContext.Current.CancellationToken);
        Test.Run(path);
    }

    [Fact]
    public async Task FileThatStartsWithTheUtf7ByteOrderMark_IsUtf8()
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("x.txt", "x");
        var path = directory.CreateTextFile("test.yml", "+/v8 é\n# ref:x.txt\n# endref\n");

        Test.Run(path);
        Assert.Equal("+/v8 é\n# ref:x.txt\nx\n# endref\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    [InlineData("utf-32BE")]
    public async Task PreserveEncoding(string encodingName)
    {
        var encoding = Encoding.GetEncoding(encodingName);
        await using var temporaryDirectory = TemporaryDirectory.Create();
        temporaryDirectory.CreateTextFile("ref1.txt", "é");
        var path = temporaryDirectory.GetFullPath("test.cs");
        await File.WriteAllTextAsync(path, "// ref:ref1.txt\n// endref\n", encoding, TestContext.Current.CancellationToken);

        Test.Run(path);

        byte[] expected = [.. encoding.GetPreamble(), .. encoding.GetBytes("// ref:ref1.txt\né\n// endref\n")];
        Assert.Equal(expected, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReferencesThatDifferByCase()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        temporaryDirectory.CreateTextFile("case.txt", "lower");
        global::Xunit.Assert.SkipWhen(File.Exists(temporaryDirectory.GetFullPath("CASE.txt")), "The file system is case-insensitive");

        temporaryDirectory.CreateTextFile("CASE.txt", "upper");
        var path = temporaryDirectory.CreateTextFile("test.txt", "// ref:case.txt\n// endref\n// ref:CASE.txt\n// endref\n");

        Test.Run(path);

        Assert.Equal("// ref:case.txt\nlower\n// endref\n// ref:CASE.txt\nupper\n// endref\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("https://github.com/owner/repo/raw/main/a.txt", true)]
    [InlineData("https://raw.githubusercontent.com/owner/repo/main/a.txt", true)]
    [InlineData("http://github.com/owner/repo/raw/main/a.txt", false)]
    [InlineData("http://raw.githubusercontent.com/owner/repo/main/a.txt", false)]
    [InlineData("https://example.com/a.txt", false)]
    [InlineData("https://github.com.example.com/a.txt", false)]
    public void GitHubTokenIsOnlySentToGitHubOverHttps(string url, bool expected)
    {
        Assert.Equal(expected, FileDownloader.CanSendGitHubToken(new Uri(url)));
    }

    [Fact]
    public async Task JsonPreserveIndentation()
    {
        await Test.SnapshotFile("test.json", """
            {
              // ref:ref1.json
              // endref
            }
            """, """
            {
              // ref:ref1.json
              {
                "key": "value"
              }
              // endref
            }
            """);
    }

    [Fact]
    public async Task ParseOptions()
    {
        await Test.SnapshotFile("test.cs", """
                // ref:ref1.txt;indent=false;eol=lf
                // endref
            """, """
                // ref:ref1.txt;indent=false;eol=lf
            ref1
                // endref
            """);
    }

    [Fact]
    public async Task FileReferences_LocalFile()
    {
        await using TemporaryDirectory temporaryDirectory = TemporaryDirectory.Create();
        temporaryDirectory.CreateTextFile("refs/LICENSE.txt", "dummy");
        temporaryDirectory.CreateTextFile("FileReferences.json", """
            {
                "references": {
                    "LICENSE.txt": {
                        "ref": "./refs/LICENSE.txt"
                    }
                }
            }
            """);

        Test.Run(temporaryDirectory.FullPath);
        var actualContent = File.ReadAllText(temporaryDirectory.GetFullPath("LICENSE.txt"));
        Assert.Equal("dummy", actualContent);
    }

    [Fact]
    public async Task FileReferences_Remote()
    {
        await using TemporaryDirectory temporaryDirectory = TemporaryDirectory.Create();
        temporaryDirectory.CreateTextFile("FileReferences.json", """
            {
                "references": {
                    "LICENSE.txt": {
                        "ref": "https://raw.githubusercontent.com/meziantou/Meziantou.Framework/a0669411207ee172a609950a356cc1508e662e0e/LICENSE.txt"
                    }
                }
            }
            """);

        Test.Run(temporaryDirectory.FullPath);
        var actualContent = File.ReadAllText(temporaryDirectory.GetFullPath("LICENSE.txt"));
        Assert.Equal("""
            MIT License

            Copyright (c) Gérald Barré

            Permission is hereby granted, free of charge, to any person obtaining a copy
            of this software and associated documentation files (the "Software"), to deal
            in the Software without restriction, including without limitation the rights
            to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
            copies of the Software, and to permit persons to whom the Software is
            furnished to do so, subject to the following conditions:

            The above copyright notice and this permission notice shall be included in all
            copies or substantial portions of the Software.

            THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
            IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
            FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
            AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
            LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
            OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
            SOFTWARE.

            """, actualContent, ignoreLineEndingDifferences: true);
    }

    private sealed class Test
    {
        public static void Run(params string[] arguments)
        {
            Assert.Equal(0, GetExitCode(arguments));
        }

        public static int GetExitCode(params string[] arguments) => (int)typeof(Program).Assembly.EntryPoint!.Invoke(null, [arguments])!;

        public static async Task<string> UpdateFile(string fileName, string content)
        {
            await using TemporaryDirectory temporaryDirectory = TemporaryDirectory.Create();
            temporaryDirectory.CreateTextFile("ref1.txt", "ref1");
            temporaryDirectory.CreateTextFile("ref1.json", """
                {
                  "key": "value"
                }
                """);
            var path = temporaryDirectory.CreateTextFile(fileName, content);
            Run(path);
            return await File.ReadAllTextAsync(path);
        }

        public static async Task DoesNotUpdate(string fileName, string content)
        {
            var newContent = await UpdateFile(fileName, content);
            Assert.Equal(content, newContent);
        }

        [InlineSnapshotAssertion(nameof(expected))]
        public static async Task SnapshotFile(string fileName, string content, string? expected = null, [CallerFilePath] string? filePath = null, [CallerLineNumber] int lineNumber = -1)
        {
            var newContent = await UpdateFile(fileName, content);
            InlineSnapshot.Validate(newContent, expected, filePath, lineNumber);
        }
    }
}
