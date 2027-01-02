using System.Diagnostics;
using System.IO.Enumeration;

namespace Meziantou.Framework.Globbing.Tests;

public class GlobTests
{
    [Fact]
    public void ReadmeExample_IsMatch()
    {
        #region Glob_IsMatchIgnoreCase
        Glob glob = Glob.Parse("src/**/*.txt", GlobDialect.Standard, GlobOptions.IgnoreCase);
        Assert.True(glob.IsMatch("src/abc.txt"));
        Assert.True(glob.IsMatch("SRC/a/b/abc.TXT"));
        Assert.False(glob.IsMatch("src/abc.png"));
        #endregion
    }

    [Fact]
    public void ReadmeExample_EnumerateFiles()
    {
        #region Glob_EnumerateFiles
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateEmptyFile("src/a/abc.txt");
        rootDirectory.CreateEmptyFile("src/a/abc.png");
        rootDirectory.CreateEmptyFile("docs/readme.txt");

        // Enumerate files that match the glob in the folder rootDirectory
        Glob glob = Glob.Parse("src/**/*.txt", GlobDialect.Standard);
        var files = new List<string>();
        foreach (var file in glob.EnumerateFiles(rootDirectory.FullPath))
        {
            files.Add(file);
        }

        Assert.Equal([Path.Combine(rootDirectory.FullPath, "src", "a", "abc.txt")], files);
        #endregion
    }

    [Theory]
    [InlineData("")] // Empty is not valid
    [InlineData("../*.txt")] // Cannot start with '..'
    [InlineData("**/../test")] // Cannot have '..' after a starting '**'
    [InlineData("a\\")] // Cannot ends with the escape character '\'
    [InlineData("{a")] // Missing '}'
    [InlineData("[a")] // Missing ']'
    [InlineData("a[/]b")]  // literal contains '/'
    [InlineData("a[a/]b")]  // literal contains '/'
    [InlineData("a[.-0]b")] // literal contains '/'
    [InlineData("{a,[/]}")] // literal contains '/'
    [InlineData("{a,{b}")] // Missing '}'
    [InlineData("{a,\\")] // Cannot ends with the escape character '\'
    [InlineData("{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}{a/,b}")] // expands into 2048 patterns
    [InlineData("[z-a]")] // reversed range
    public void ParseInvalid(string pattern)
    {
        Assert.False(Glob.TryParse(pattern, GlobDialect.Standard, GlobOptions.None, out var result));
        Assert.Null(result);

        Assert.Throws<ArgumentException>(() => Glob.Parse(pattern, GlobDialect.Standard));
    }

    [Theory]
    [InlineData("**/*", "test")]
    [InlineData("test/*.txt", "test")]
    [InlineData("**/a.txt", "test/a")]
    [InlineData("**/*", "test/a")]
    [InlineData("**/*.txt", "test/a")]
    [InlineData("test/**/a*.txt", "test/a")]
    [InlineData("test/**/a*.txt", "test/a/b/c/d")]
    [InlineData("!test/**/a*.txt", "test/a/b/c/d")]
    [InlineData("{.github,docs}/*.yml", ".github")]
    public void ShouldRecurse(string pattern, string folderPath)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        var globi = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase);
        Assert.True(glob.IsPartialMatch(folderPath));
        Assert.True(globi.IsPartialMatch(folderPath));
    }

    [Theory]
    [InlineData("test/*.txt", "titi")]
    [InlineData("test/**/a*.txt", "titi/a")]
    [InlineData("test/**/a*.txt", "titi/b/c/d")]
    public void ShouldNotRecurse(string pattern, string folderPath)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        var globi = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase);
        Assert.False(glob.IsPartialMatch(folderPath));
        Assert.False(globi.IsPartialMatch(folderPath));
    }

    [Theory]
    [InlineData("a/b", "a/b")]
    [InlineData("a?c", "abc")]
    [InlineData("a?c", "adc")]
    [InlineData("*.txt", "test.txt")]
    [InlineData(".*", ".gitignore")]
    [InlineData("*.*", "a.txt")]
    [InlineData("!*.txt", "a.txt")]
    [InlineData("*/test.txt", "a/test.txt")]
    [InlineData("a/*.txt", "a/test.txt")]
    [InlineData("**/test.txt", "test.txt")]
    [InlineData("**/test.txt", "a/test.txt")]
    [InlineData("**/test.txt", "a/b/test.txt")]
    [InlineData("src/**/test.txt", "src/a/b/test.txt")]
    [InlineData("test/**/*", "test/a.txt")]
    [InlineData("test/**/*", "test/a/b/c.txt")]
    [InlineData("a/**/test.txt", "a/test.txt")]
    [InlineData("a/**/test.txt", "a/b/test.txt")]
    [InlineData("a/./b", "a/b")]
    [InlineData("a/../b", "b")]
    [InlineData("{a,b}", "a")]
    [InlineData("{a,b}", "b")]
    [InlineData("{a,b}.txt", "b.txt")]
    [InlineData("{ab,cd,edg,h,s}.txt", "cd.txt")]
    [InlineData("*{ab,cd,edg,h,s}.txt", "abcd.txt")]
    [InlineData("[ab]", "a")]
    [InlineData("[ab]", "b")]
    [InlineData("[abcd]", "c")]
    [InlineData("[!ab]", "c")]
    [InlineData("[!abcd]", "z")]
    [InlineData("[a-a]", "a")]
    [InlineData("[a-d]", "a")]
    [InlineData("[a-d]", "b")]
    [InlineData("[a-d]", "c")]
    [InlineData("[a-d]", "d")]
    [InlineData("[-]", "-")]
    [InlineData("[a-]", "a")]
    [InlineData("[a-]", "-")]
    [InlineData("[,--]", "-")]
    [InlineData("[--.]", "-")]
    [InlineData("[!a-d]", "e")]
    [InlineData("[!a-df-g][!z]", "eb")]
    [InlineData("[!a-df-g][!z]", "ee")]
    [InlineData("[a-df-i]", "d")]
    [InlineData("[a-df-i]", "g")]
    [InlineData("[a-df-ik]", "i")]
    [InlineData("[a-df-ik]", "k")]
    [InlineData("\\a", "a")]
    [InlineData("\\[ab\\]", "[ab]")]
    [InlineData("{a\\,,b}", "a,")]
    [InlineData("{a\\,,b}", "b")]
    [InlineData("\\*", "*")]
    [InlineData("fol[d]e[r][0-1]a", "folder0a")]
    [InlineData("fol[d]e[r][0-1]*", "folder0ab")]
    [InlineData("folder[0-1]/**/f{ab,il}[aei]*.{txt,png,ico}", "folder0/folder1/file001.txt")]
    [InlineData("*[abc].{txt,png,ico}", "file001a.txt")]
    [InlineData("*[a-c].{txt,ico}", "file001a.ico")]
    [InlineData("literal", "literal")]
    [InlineData("a/literal", "a/literal")]
    [InlineData("path/*atstand", "path/fooatstand")]
    [InlineData("path/hats*nd", "path/hatsforstand")]
    [InlineData("path/?atstand", "path/hatstand")]
    [InlineData("path/?atstand?", "path/hatstands")]
    [InlineData("p?th/*a[bcd]", "pAth/fooooac")]
    [InlineData("p?th/*a[bcd]b[e-g]a[1-4]", "pAth/fooooacbfa2")]
    [InlineData("p?th/*a[bcd]b[e-g]a[1-4][!wxyz]", "pAth/fooooacbfa2v")]
    [InlineData("p?th/*a[bcd]b[e-g]a[1-4][!wxyz][!a-c][!1-3].*", "pAth/fooooacbfa2vd4.txt")]
    [InlineData("path/**/somefile.txt", "path/foo/bar/baz/somefile.txt")]
    [InlineData("p?th/*a[bcd]b[e-g]a[1-4][!wxyz][!a-c][!1-3].*", "pGth/yGKNY6acbea3rm8.")]
    [InlineData("**/file.*", "folder/file.csv")]
    [InlineData("**/file.*", "file.txt")]
    [InlineData("*file.txt", "file.txt")]
    [InlineData("THIS_IS_A_DIR/*", "THIS_IS_A_DIR/somefile")]
    [InlineData("DIR1/*/*", "DIR1/DIR2/file.txt")]
    [InlineData("~/*~3", "~/abc123~3")]
    [InlineData("**/Shock* 12", "HKEY_LOCAL_MACHINE/SOFTWARE/Adobe/Shockwave 12")]
    [InlineData("**/*ave*2", "HKEY_LOCAL_MACHINE/SOFTWARE/Adobe/Shockwave 12")]
    [InlineData("Stuff, *", "Stuff, x")]
    [InlineData("path/**/somefile.txt", "path//somefile.txt")]
    [InlineData("**/app*.js", "dist/app.js")]
    [InlineData("**/app*.js", "dist/app.a72ka8234.js")]
    [InlineData("**/y", "y")]
    [InlineData("**/gfx/*.gfx", "HKEY_LOCAL_MACHINE/gfx/foo.gfx")]
    [InlineData("**/gfx/**/*.gfx", "a_b/gfx/bar/foo.gfx")]
    [InlineData("foo/bar!.baz", "foo/bar!.baz")]
    [InlineData("foo/bar[!!].baz", "foo/bar7.baz")]
    [InlineData("foo/bar[!]].baz", "foo/bar9.baz")]
    [InlineData("foo/bar[!?].baz", "foo/bar7.baz")]
    [InlineData("foo/bar[![].baz", "foo/bar7.baz")]
    [InlineData("myergen/[[]a]tor", "myergen/[a]tor")]
    [InlineData("myergen/[[]ator", "myergen/[ator")]
    [InlineData("myergen/[[][]]ator", "myergen/[]ator")]
    [InlineData("myergen[*]ator", "myergen*ator")]
    [InlineData("myergen[*][]]ator", "myergen*]ator")]
    [InlineData("myergen[*]]ator", "myergen*]ator")]
    [InlineData("myergen[?]ator", "myergen?ator")]
    [InlineData("**/[#!]*", "#test3")]
    [InlineData("**/[#!]*", "#this is a comment")]
    [InlineData("[#!]*", @"#test3")]
    [InlineData("[#!]*", "#this is a comment")]
    [InlineData("a/**/b", "a/b")]
    [InlineData("a/**/b/c", "a/b/c")]
    [InlineData("a/**/b/c", "a/x/y/b/c")]
    [InlineData("**/*", "a")]
    [InlineData("**/*", "a/b")]
    [InlineData("**/*/", "a/b/")]
    [InlineData("**/test/", "test/")]
    [InlineData("**/test/", "a/test/")]
    [InlineData(@"a\/b", "a/b")] // an escaped separator is still a separator
    [InlineData(@"**\/b", "a/b")]
    public void Match(string pattern, string path)
    {
        var isDirectory = path.EndsWith('/', StringComparison.Ordinal);
        var pathWithoutEndingSlash = isDirectory ? path.TrimEnd('/') : path;
        var directoryName = Path.GetDirectoryName(pathWithoutEndingSlash);
        var fileName = Path.GetFileName(pathWithoutEndingSlash);
        var itemType = isDirectory ? PathItemType.Directory : PathItemType.File;

        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        var globi = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(directoryName, fileName, itemType));
        Assert.True(globi.IsMatch(path));
        Assert.True(globi.IsMatch(directoryName, fileName, itemType));
        Assert.True(glob.IsPartialMatch(directoryName!));
        Assert.True(globi.IsPartialMatch(directoryName!));

        if (OperatingSystem.IsWindows())
        {
            Assert.True(glob.IsMatch(path.Replace('/', '\\')));
            Assert.True(glob.IsMatch(directoryName!.Replace('/', '\\'), fileName, itemType));
        }
    }

    [Fact]
    public void GlobExample()
    {
        #region Glob_IsMatch
        var glob = Glob.Parse("src/**/*.txt", GlobDialect.Standard);
        Assert.True(glob.IsMatch("src/folder/file.txt"));
        Assert.False(glob.IsMatch("docs/file.txt"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_Wildcards()
    {
        #region Glob_Wildcards
        // '*' matches any characters in one path segment, but not a '/'
        Assert.True(Glob.Parse("*.txt", GlobDialect.Standard).IsMatch("readme.txt"));
        Assert.False(Glob.Parse("*.txt", GlobDialect.Standard).IsMatch("docs/readme.txt"));

        // '?' matches one character, and brackets one character of a set or a range
        Assert.True(Glob.Parse("file?.txt", GlobDialect.Standard).IsMatch("file1.txt"));
        Assert.True(Glob.Parse("file[0-9].txt", GlobDialect.Standard).IsMatch("file7.txt"));
        Assert.False(Glob.Parse("file[!0-9].txt", GlobDialect.Standard).IsMatch("file7.txt"));

        // Braces match one of the alternatives
        Assert.True(Glob.Parse("*.{png,jpg}", GlobDialect.Standard).IsMatch("photo.jpg"));

        // '**' matches zero or more directories
        Assert.True(Glob.Parse("**/*.txt", GlobDialect.Standard).IsMatch("readme.txt"));
        Assert.True(Glob.Parse("**/*.txt", GlobDialect.Standard).IsMatch("docs/guides/readme.txt"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_Braces()
    {
        #region Glob_Braces
        // An alternative can hold wildcards and other braces
        var projects = Glob.Parse("*.{cs,*proj,{props,targets}}", GlobDialect.Standard);
        Assert.True(projects.IsMatch("App.csproj"));
        Assert.True(projects.IsMatch("Directory.Build.props"));
        Assert.False(projects.IsMatch("readme.md"));

        // An alternative can hold a '/' or a '**'
        var sources = Glob.Parse("{src/**,tests}/*.cs", GlobDialect.Standard);
        Assert.True(sources.IsMatch("src/App/Program.cs"));
        Assert.True(sources.IsMatch("tests/AppTests.cs"));
        Assert.False(sources.IsMatch("tests/unit/AppTests.cs"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_FilesAndDirectories()
    {
        #region Glob_FilesAndDirectories
        // A pattern matches files only
        var files = Glob.Parse("src/*", GlobDialect.Standard);
        Assert.True(files.IsMatch("src", "Program.cs", PathItemType.File));
        Assert.False(files.IsMatch("src", "App", PathItemType.Directory));

        // A pattern that ends with a '/' matches directories only
        var directories = Glob.Parse("src/*/", GlobDialect.Standard);
        Assert.True(directories.IsMatch("src", "App", PathItemType.Directory));
        Assert.False(directories.IsMatch("src", "Program.cs", PathItemType.File));

        // A path that ends with a separator is a directory
        Assert.True(directories.IsMatch("src/App/"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_AbsolutePath()
    {
        #region Glob_AbsolutePath
        var glob = Glob.Parse("/home/*.txt", GlobDialect.Standard);
        Assert.True(glob.IsMatch("/home/notes.txt"));
        Assert.False(glob.IsMatch("home/notes.txt"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_LeadingDot()
    {
        #region Glob_LeadingDot
        // Wildcards do not match a name that starts with a dot
        Assert.False(Glob.Parse("**/*.json", GlobDialect.Standard).IsMatch(".vscode/settings.json"));

        // Unless you write the dot in the pattern...
        Assert.True(Glob.Parse(".vscode/*.json", GlobDialect.Standard).IsMatch(".vscode/settings.json"));

        // ...or set the MatchLeadingDot option
        Assert.True(Glob.Parse("**/*.json", GlobDialect.Standard, GlobOptions.MatchLeadingDot).IsMatch(".vscode/settings.json"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_Escape()
    {
        #region Glob_Escape
        // '\' makes the next character an ordinary character
        var glob = Glob.Parse(@"report\*.txt", GlobDialect.Standard);
        Assert.True(glob.IsMatch("report*.txt"));
        Assert.False(glob.IsMatch("report2024.txt"));

        // A leading '!' negates the pattern; escape it to match a name that starts with '!'
        Assert.Equal(GlobMode.Exclude, Glob.Parse("!*.log", GlobDialect.Standard).Mode);
        Assert.True(Glob.Parse(@"\!readme.txt", GlobDialect.Standard).IsMatch("!readme.txt"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_TryParse()
    {
        #region Glob_TryParse
        // The bracket expression is not closed
        Assert.False(Glob.TryParse("src/[abc", GlobDialect.Standard, GlobOptions.None, out var glob));
        Assert.Null(glob);

        // Parse throws instead
        Assert.Throws<ArgumentException>("pattern", () => Glob.Parse("src/[abc", GlobDialect.Standard));
        #endregion
    }

    [Fact]
    public void DocumentationExample_GitDialect()
    {
        #region Glob_GitDialect
        // A pattern without a '/' matches a name at any depth
        Assert.True(Glob.Parse("*.log", GlobDialect.Git).IsMatch("logs/trace.log"));

        // A pattern with a '/' is relative to the root
        Assert.True(Glob.Parse("/build", GlobDialect.Git).IsMatch("build"));
        Assert.False(Glob.Parse("/build", GlobDialect.Git).IsMatch("src/build"));

        // A pattern that ends with a '/' matches the directory and everything below it
        Assert.True(Glob.Parse("bin/", GlobDialect.Git).IsMatch("src/App/bin/Debug/App.dll"));

        // Character classes, and braces are ordinary characters
        Assert.True(Glob.Parse("[[:digit:]]*.md", GlobDialect.Git).IsMatch("1-intro.md"));
        Assert.True(Glob.Parse("{a,b}.txt", GlobDialect.Git).IsMatch("{a,b}.txt"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_GitHubCodeOwnersDialect()
    {
        #region Glob_GitHubCodeOwnersDialect
        // A pattern that matches a directory also matches every path below it
        Assert.True(Glob.Parse("/apps/github", GlobDialect.GitHubCodeOwners).IsMatch("apps/github/src/main.js"));
        Assert.True(Glob.Parse("**/logs", GlobDialect.GitHubCodeOwners).IsMatch("deeply/nested/logs/app.log"));

        // Except a pattern whose last segment is '*': it only matches the names directly in the directory
        Assert.True(Glob.Parse("docs/*", GlobDialect.GitHubCodeOwners).IsMatch("docs/getting-started.md"));
        Assert.False(Glob.Parse("docs/*", GlobDialect.GitHubCodeOwners).IsMatch("docs/build-app/troubleshooting.md"));

        // Brackets and a leading '!' are ordinary characters
        Assert.True(Glob.Parse("[ab].txt", GlobDialect.GitHubCodeOwners).IsMatch("[ab].txt"));
        Assert.False(Glob.Parse("[ab].txt", GlobDialect.GitHubCodeOwners).IsMatch("a.txt"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_GitLabCodeOwnersDialect()
    {
        #region Glob_GitLabCodeOwnersDialect
        // A pattern without a leading '/' matches at any depth, even when it holds a '/'
        Assert.True(Glob.Parse("docs/*.md", GlobDialect.GitLabCodeOwners).IsMatch("src/docs/index.md"));

        // Without a trailing '/', a pattern only matches that path, not the paths below it
        Assert.True(Glob.Parse("/docs", GlobDialect.GitLabCodeOwners).IsMatch("docs"));
        Assert.False(Glob.Parse("/docs", GlobDialect.GitLabCodeOwners).IsMatch("docs/index.md"));
        Assert.True(Glob.Parse("/docs/", GlobDialect.GitLabCodeOwners).IsMatch("docs/guide/index.md"));

        // '**' only matches several directories when a '/' follows it
        Assert.True(Glob.Parse("/src/**/*.cs", GlobDialect.GitLabCodeOwners).IsMatch("src/Api/Program.cs"));
        Assert.False(Glob.Parse("/src/**", GlobDialect.GitLabCodeOwners).IsMatch("src/Api/Program.cs"));
        #endregion
    }

    [Theory]
    [InlineData("*", "a/b/c.txt", true)]
    [InlineData("*", ".github/a.yml", true)]
    [InlineData("**", "a/b", true)]
    [InlineData("*.js", "lib.js/index.ts", true)]
    [InlineData("*.MD", "README.md", false)]
    [InlineData("/build/logs/", "build/logs/a/b.log", true)]
    [InlineData("/build/logs/", "build/logs", false)]
    [InlineData("apps/", "src/apps/a.js", true)]
    [InlineData("/*", "README.md", true)]
    [InlineData("/*", "src/README.md", false)]
    [InlineData("docs/*", "src/docs/a.md", false)]
    [InlineData("docs/**", "docs/a/b.md", true)]
    [InlineData("src/**/test", "src/a/b/test/c.cs", true)]
    [InlineData("a?c", "a/c", false)]
    [InlineData("!a.txt", "!a.txt", true)]
    [InlineData(@"\*.md", "*.md", true)]
    [InlineData(@"\*.md", "a.md", false)]
    [InlineData("***", "a/b", true)]
    public void GitHubCodeOwnersDialect(string pattern, string path, bool expected)
    {
        var glob = Glob.Parse(pattern, GlobDialect.GitHubCodeOwners);
        Assert.Equal(expected, glob.IsMatch(path.AsSpan(), [], PathItemType.File));
    }

    // The paths of a git repository are only separated by a '/': a '\' is an ordinary character, on Windows too
    [Theory]
    [InlineData(GlobDialect.GitHubCodeOwners, "docs/*", @"docs/a\b.md", true)]
    [InlineData(GlobDialect.GitHubCodeOwners, "docs/a/*", @"docs/a\b.md", false)]
    [InlineData(GlobDialect.GitHubCodeOwners, "/a", @"a\b.md", false)]
    [InlineData(GlobDialect.GitHubCodeOwners, "/a/", @"a\b.md", false)]
    [InlineData(GlobDialect.GitHubCodeOwners, "b.md", @"a\b.md", false)]
    [InlineData(GlobDialect.GitHubCodeOwners, "**/b.md", @"a\b.md", false)]
    [InlineData(GlobDialect.GitHubCodeOwners, "/*", @"a\b.md", true)]
    [InlineData(GlobDialect.GitHubCodeOwners, "*.md", @"a\b.md", true)]
    [InlineData(GlobDialect.GitHubCodeOwners, "a?b.md", @"a\b.md", true)]
    [InlineData(GlobDialect.GitHubCodeOwners, "*x.md", @"a\bx.md", true)]
    [InlineData(GlobDialect.GitHubCodeOwners, @"a\\b.md", @"a\b.md", true)]
    [InlineData(GlobDialect.GitHubCodeOwners, @"/a\\b/", @"a\b/c.md", true)]
    [InlineData(GlobDialect.GitLabCodeOwners, "/docs/*", @"docs/a\b.md", true)]
    [InlineData(GlobDialect.GitLabCodeOwners, "/docs/a/", @"docs/a\b.md", false)]
    [InlineData(GlobDialect.GitLabCodeOwners, "/a/", @"a\b.md", false)]
    [InlineData(GlobDialect.GitLabCodeOwners, "b.md", @"a\b.md", false)]
    [InlineData(GlobDialect.GitLabCodeOwners, "docs/*.md", @"src\docs/a.md", false)]
    [InlineData(GlobDialect.GitLabCodeOwners, "/*", @"a\b.md", true)]
    [InlineData(GlobDialect.GitLabCodeOwners, "a?b.md", @"a\b.md", true)]
    [InlineData(GlobDialect.GitLabCodeOwners, "*x.md", @"a\bx.md", true)]
    [InlineData(GlobDialect.GitLabCodeOwners, @"a[\\]b.md", @"a\b.md", true)]
    [InlineData(GlobDialect.GitLabCodeOwners, @"a\\b.md", @"a\b.md", true)]
    public void CodeOwnersDialectsReadBackslashAsAnOrdinaryCharacter(GlobDialect dialect, string pattern, string path, bool expected)
    {
        var glob = Glob.Parse(pattern, dialect);
        Assert.Equal(expected, glob.IsMatch(path.AsSpan(), [], PathItemType.File));

        var separatorIndex = path.LastIndexOf('/', StringComparison.Ordinal);
        if (separatorIndex >= 0)
        {
            Assert.Equal(expected, glob.IsMatch(path.AsSpan(0, separatorIndex), path.AsSpan(separatorIndex + 1), PathItemType.File));
        }
        else
        {
            Assert.Equal(expected, glob.IsMatch([], path.AsSpan(), PathItemType.File));
        }

        // The written pattern matches the same paths
        Assert.Equal(expected, Glob.Parse(glob.ToString(), dialect).IsMatch(path.AsSpan(), [], PathItemType.File));
    }

    [Theory]
    [InlineData(GlobDialect.GitHubCodeOwners)]
    [InlineData(GlobDialect.GitLabCodeOwners)]
    public void CodeOwnersDialectsEscapeBackslashAsAnOrdinaryCharacter(GlobDialect dialect)
    {
        var pattern = Glob.Escape(@"docs/a\b*.md", dialect);
        Assert.Equal(@"docs/a\\b\*.md", pattern);

        var glob = Glob.Parse("/" + pattern, dialect);
        Assert.True(glob.IsMatch(@"docs/a\b*.md"));
        Assert.False(glob.IsMatch(@"docs/a/b*.md"));
    }

    [Theory]
    [InlineData(GlobDialect.GitHubCodeOwners, "/a/b/*", @"a\b", false)]
    [InlineData(GlobDialect.GitHubCodeOwners, "/a/b/*", "a/b", true)]
    [InlineData(GlobDialect.GitLabCodeOwners, "/a/b/*", @"a\b", false)]
    [InlineData(GlobDialect.GitLabCodeOwners, "/a/b/*", "a/b", true)]
    public void CodeOwnersDialectsPartialMatchReadsBackslashAsAnOrdinaryCharacter(GlobDialect dialect, string pattern, string directory, bool expected)
    {
        var glob = Glob.Parse(pattern, dialect);
        Assert.Equal(expected, glob.IsPartialMatch(directory.AsSpan(), []));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("a//b")]
    public void GitHubCodeOwnersDialectRejectsPatternsWithoutAName(string pattern)
    {
        Assert.False(Glob.TryParse(pattern, GlobDialect.GitHubCodeOwners, GlobOptions.None, out _));
    }

    [Theory]
    [InlineData("/", "a/b.txt", true)]
    [InlineData("*", ".gitlab/ci.yml", true)]
    [InlineData("**", "a/b", true)]
    [InlineData("docs", "src/docs", true)]
    [InlineData("docs", "docs/a.md", false)]
    [InlineData("docs/", "src/docs/a/b.md", true)]
    [InlineData("/docs/**/*.md", "docs/a.md", true)]
    [InlineData("/docs/**/", "docs/a/b.md", true)]
    [InlineData("/[ab].txt", "a.txt", true)]
    [InlineData("/[!ab].txt", "c.txt", true)]
    [InlineData("/[^ab].txt", "a.txt", false)]
    [InlineData("/[z-a]", "z", true)]
    [InlineData("/[z-a]", "a", true)]
    [InlineData("/[z-a]", "m", false)]
    [InlineData("/[[:digit:]]", "1", false)]
    [InlineData("/[[:digit:]]", ":]", true)]
    [InlineData("/a/***/b", "a/x/b", true)]
    [InlineData("/a/***/b", "a/x/y/b", false)]
    [InlineData("!a", "!a", true)]
    [InlineData("a//", "a/b", false)]
    public void GitLabCodeOwnersDialect(string pattern, string path, bool expected)
    {
        var glob = Glob.Parse(pattern, GlobDialect.GitLabCodeOwners);
        Assert.Equal(expected, glob.IsMatch(path));
    }

    [Theory]
    [InlineData(GlobDialect.GitHubCodeOwners, "docs/", "src/docs/a.md")]
    [InlineData(GlobDialect.GitHubCodeOwners, "/docs", "docs/a/b.md")]
    [InlineData(GlobDialect.GitLabCodeOwners, "docs/", "src/docs/a.md")]
    [InlineData(GlobDialect.GitLabCodeOwners, "/docs/", "docs/a/b.md")]
    public void CodeOwnersDialectsEnumerateTheContentOfADirectory(GlobDialect dialect, string pattern, string path)
    {
        var glob = Glob.Parse(pattern, dialect);

        Assert.True(glob.IsMatch(path));
        for (var index = path.IndexOf('/', StringComparison.Ordinal); index > 0; index = path.IndexOf('/', index + 1, StringComparison.Ordinal))
        {
            Assert.True(glob.IsPartialMatch(path[..index]));
        }
    }

    [Fact]
    public void DocumentationExample_MSBuildDialect()
    {
        #region Glob_MSBuildDialect
        // '/' and '\' are both path separators
        Assert.True(Glob.Parse(@"src\**\*.cs", GlobDialect.MSBuild).IsMatch("src/Generated/Program.cs"));

        // A file name made of '*.*' matches every file, even without an extension
        Assert.True(Glob.Parse("**/*.*", GlobDialect.MSBuild).IsMatch("LICENSE"));

        // Wildcards match names that start with a dot
        Assert.True(Glob.Parse("*", GlobDialect.MSBuild).IsMatch(".editorconfig"));

        // '%XX' escapes a character, and a leading '..' is kept
        Assert.True(Glob.Parse("%2A.cs", GlobDialect.MSBuild).IsMatch("*.cs"));
        Assert.True(Glob.Parse("../shared/*.cs", GlobDialect.MSBuild).IsMatch("../shared/Helpers.cs"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_PosixDialects()
    {
        #region Glob_PosixDialects
        // Posix matches a plain string: '*' also matches a '/'
        Assert.True(Glob.Parse("*.cs", GlobDialect.Posix).IsMatch("src/Program.cs"));

        // PosixPath only matches a '/' with a '/' of the pattern
        Assert.False(Glob.Parse("*.cs", GlobDialect.PosixPath).IsMatch("src/Program.cs"));
        Assert.True(Glob.Parse("src/*.cs", GlobDialect.PosixPath).IsMatch("src/Program.cs"));

        // Both support character classes and '^' as a negation
        Assert.True(Glob.Parse("[[:upper:]]*", GlobDialect.Posix).IsMatch("Readme"));
        Assert.True(Glob.Parse("[^a]*", GlobDialect.Posix).IsMatch("Readme"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_IsMatchDirectoryAndFileName()
    {
        #region Glob_IsMatchDirectoryAndFileName
        var glob = Glob.Parse("src/**/*.cs", GlobDialect.Standard);

        // The whole relative path
        Assert.True(glob.IsMatch("src/App/Program.cs"));

        // The directory and the file name, without concatenating them
        Assert.True(glob.IsMatch("src/App", "Program.cs"));

        // The kind of item, when the path alone does not say it
        Assert.False(glob.IsMatch("src/App", "Folder.cs", PathItemType.Directory));
        #endregion
    }

    [Fact]
    public void DocumentationExample_IsPartialMatch()
    {
        #region Glob_IsPartialMatch
        var glob = Glob.Parse("src/**/*.cs", GlobDialect.Standard);

        // A file below 'src/App' can match the pattern
        Assert.True(glob.IsPartialMatch("src/App"));

        // No file below 'docs' can match it
        Assert.False(glob.IsPartialMatch("docs"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_EnumerateFileSystemEntries()
    {
        #region Glob_EnumerateFileSystemEntries
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateEmptyFile("src/App/bin/App.dll");
        rootDirectory.CreateEmptyFile("src/Lib/bin/Lib.dll");

        // The pattern ends with a '/': it matches directories only
        var glob = Glob.Parse("**/bin/", GlobDialect.Standard);
        var directories = glob.EnumerateFileSystemEntries(rootDirectory.FullPath).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(
            [
                Path.Combine(rootDirectory.FullPath, "src", "App", "bin"),
                Path.Combine(rootDirectory.FullPath, "src", "Lib", "bin"),
            ],
            directories);
        #endregion
    }

    [Fact]
    public void DocumentationExample_EnumerateFilesWithOptions()
    {
        #region Glob_EnumerateFilesWithOptions
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateEmptyFile("logs/app.log");
        rootDirectory.CreateEmptyFile("logs/2024/app.log");

        // The options replace the default ones: set RecurseSubdirectories to visit subdirectories
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 1,
        };

        var glob = Glob.Parse("**/*.log", GlobDialect.Standard);
        var files = glob.EnumerateFiles(rootDirectory.FullPath, options).ToList();

        Assert.Equal([Path.Combine(rootDirectory.FullPath, "logs", "app.log")], files);
        #endregion
    }

    [Fact]
    public void DocumentationExample_FileSystemEnumerable()
    {
        #region Glob_FileSystemEnumerable
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateEmptyFile("docs/readme.txt");
        rootDirectory.CreateEmptyFile("src/Program.cs");

        var glob = Glob.Parse("docs/**/*.txt", GlobDialect.Standard);

        // Return the name and the length of each file, and only visit the directories that can hold a match
        var enumerable = new FileSystemEnumerable<(string Name, long Length)>(
            rootDirectory.FullPath,
            (ref FileSystemEntry entry) => (entry.FileName.ToString(), entry.Length),
            new EnumerationOptions { RecurseSubdirectories = true })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && glob.IsMatch(ref entry),
            ShouldRecursePredicate = (ref FileSystemEntry entry) => glob.IsPartialMatch(ref entry),
        };

        Assert.Equal([("readme.txt", 0L)], enumerable.ToList());
        #endregion
    }

    [Theory]
    [InlineData("a?c", "a?C")]
    [InlineData("a?c", "adC")]
    [InlineData("*.txt", "test.Txt")]
    [InlineData(".*", ".GitIgnore")]
    [InlineData("!*.txt", "A.TXT")]
    [InlineData("*/test.txt", "A/tEst.txt")]
    [InlineData("a/*.txt", "a/test.txT")]
    [InlineData("**/test.txt", "tesT.txt")]
    [InlineData("**/test.txt", "a/tEst.txt")]
    [InlineData("**/test.txt", "a/B/tesT.txt")]
    [InlineData("test/**/*", "test/a.tXt")]
    [InlineData("test/**/*", "test/a/B/c.txt")]
    [InlineData("a/**/test.txt", "A/tEst.txt")]
    [InlineData("a/**/test.txt", "A/b/tEst.txt")]
    [InlineData("a/./b", "a/B")]
    [InlineData("a/../b", "B")]
    [InlineData("{a,b}", "A")]
    [InlineData("{a,b}", "B")]
    [InlineData("{a,b}.txt", "B.txt")]
    [InlineData("{ab,cd,edg,h,s}.txt", "cD.txt")]
    [InlineData("*{ab,cd,edg,h,s}.txt", "aBcd.txt")]
    [InlineData("[ab]", "A")]
    [InlineData("[ab]", "B")]
    [InlineData("[abcd]", "C")]
    [InlineData("[!ab]", "C")]
    [InlineData("[!abcd]", "Z")]
    [InlineData("[a-a]", "A")]
    [InlineData("[a-d]", "A")]
    [InlineData("[a-d]", "B")]
    [InlineData("[a-d]", "C")]
    [InlineData("[a-d]", "D")]
    [InlineData("[A-D]", "d")]
    [InlineData("[a-]", "A")]
    [InlineData("[!a-d]", "E")]
    [InlineData("[a-df-i]", "D")]
    [InlineData("[a-df-i]", "G")]
    [InlineData("[a-df-ik]", "I")]
    [InlineData("[a-df-ik]", "K")]
    [InlineData("[0-9]", "0")]
    [InlineData("[0-9]", "9")]
    [InlineData("[0-9]", "5")]
    [InlineData("[é]", "É")]
    [InlineData("\\a", "A")]
    [InlineData("\\[ab\\]", "[Ab]")]
    [InlineData("{a\\,,b}", "A,")]
    [InlineData("{a\\,,b}", "B")]
    [InlineData("*abc", "ZABC")]
    public void MatchIgnoreCase(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    [Theory]
    [InlineData("*", ".hidden")]
    [InlineData("?", ".")]
    [InlineData("[.]", ".")]
    [InlineData("**/*.txt", ".hidden/test.txt")]
    [InlineData("**/*.txt", "src/.hidden/test.txt")]
    [InlineData("{,a}*", ".hidden")]
    [InlineData("{.a,}*", ".hidden")]
    [InlineData("{a,b}?", ".a")]
    [InlineData("{,a}[.]x", ".x")]
    [InlineData("{,.a}[.]a", ".a")]
    public void DoesNotMatchLeadingDotByDefault(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        Assert.False(glob.IsMatch(path));
        Assert.False(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    [Theory]
    [InlineData("*", ".hidden")]
    [InlineData("?", ".")]
    [InlineData("[.]", ".")]
    [InlineData("**/*.txt", ".hidden/test.txt")]
    [InlineData("**/*.txt", "src/.hidden/test.txt")]
    public void MatchLeadingDotOption(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    [Theory]
    [InlineData(".*", ".hidden")]
    [InlineData("**/.hidden/*.txt", ".hidden/test.txt")]
    [InlineData("**/.hidden/*.txt", "src/.hidden/test.txt")]
    [InlineData("{.a,b}", ".a")]
    [InlineData("{.a,b}*", ".ab")]
    [InlineData("**/{.editorconfig,.gitignore}", "src/.gitignore")]
    [InlineData("{.github,docs}/*.yml", ".github/ci.yml")]
    [InlineData("{,a}.x", ".x")]
    [InlineData("{}{,a}{.x,y}", ".x")]
    public void MatchExplicitLeadingDot(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    [Theory]
    [InlineData(GlobDialect.Standard, @"a\\b")]
    [InlineData(GlobDialect.Standard, @"a\\*")]
    [InlineData(GlobDialect.Standard, @"*\\b")]
    [InlineData(GlobDialect.Git, @"a\\*")]
    [InlineData(GlobDialect.PosixPath, @"a\\b")]
    public void EscapedBackslashIsAnOrdinaryCharacter(GlobDialect dialect, string pattern)
    {
        // '\' is a path separator on Windows, so no path segment can hold one there
        Assert.Equal(!OperatingSystem.IsWindows(), Glob.Parse(pattern, dialect).IsMatch(@"a\b"));
    }

    [Theory]
    [InlineData("a.txt", "a")]
    [InlineData("a.txt", "test.png")]
    [InlineData("a.txt", "test/a.txt")]
    [InlineData("**/*.txt", "test.png")]
    [InlineData("**/*.txt", "a/test.png")]
    [InlineData("**/*.txt", "a/b/test.png")]
    [InlineData("src/**/test.txt", "src/a/b/test.png")]
    [InlineData("test/*.txt", "test/test.png")]
    [InlineData("test/*.txt", "foo/bar.txt")]
    [InlineData("test/[ab].txt", "test/c.txt")]
    [InlineData("[abcd]", "e")]
    [InlineData("[!a-d]", "a")]
    [InlineData("[!abcd]", "d")]
    [InlineData("[!a-d]", "d")]
    [InlineData("[!a-df-g][!z]", "az")]
    [InlineData("[!a-df-g][!z]", "ez")]
    [InlineData("folder[0-1]/**/f{ab,il}[aei]*.{txt,png,ico}", "file001.txt")]
    [InlineData("a/b", "ab")]
    [InlineData("a/b", "acb")]
    [InlineData("file*test*", "test")]
    [InlineData("file*test*", "testa")]
    [InlineData("file*test*", "btesta")]
    [InlineData("file*test*", "fil_btesta")]
    [InlineData("literal", "literals/foo")]
    [InlineData("literal", "literals")]
    [InlineData("literal", "foo/literal")]
    [InlineData("literal", "fliteral")]
    [InlineData("path/hats*nd", "path/hatsblahn")]
    [InlineData("path/hats*nd", "path/hatsblahndt")]
    [InlineData("path/?atstand", "path/moatstand")]
    [InlineData("path/?atstand", "path/batstands")]
    [InlineData("**/file.csv", "file.txt")]
    [InlineData("*file.txt", "folder")]
    [InlineData("Shock* 12", "HKEY_LOCAL_MACHINE/SOFTWARE/Adobe/Shockwave 12")]
    [InlineData("*ave*2", "HKEY_LOCAL_MACHINE/SOFTWARE/Adobe/Shockwave 12")]
    [InlineData("*ave 12", "HKEY_LOCAL_MACHINE/SOFTWARE/Adobe/Shockwave 12")]
    [InlineData("Bumpy/**/AssemblyInfo.cs", "Bumpy.Test/Properties/AssemblyInfo.cs")]
    [InlineData("abc/**", "abcd")]
    [InlineData("**/segment1/**/segment2/**", "test/segment1/src/segment2")]
    [InlineData("**/.*", "foobar.")]
    [InlineData("**/*/", "a/b")]
    [InlineData("**/test/", "test")]
    [InlineData("**/test/", "a/test")]
    [InlineData("**/*", "a/b/")]
    [InlineData("**/test", "test/")]
    [InlineData("**/test", "a/test/")]
    [InlineData("a/**/b/c", "a/x/y/b/d")]
    public void DoesNotMatch(string pattern, string path)
    {
        var isDirectory = path.EndsWith('/', StringComparison.Ordinal);
        var pathWithoutEndingSlash = isDirectory ? path.TrimEnd('/') : path;
        var directoryName = Path.GetDirectoryName(pathWithoutEndingSlash);
        var fileName = Path.GetFileName(pathWithoutEndingSlash);
        var itemType = isDirectory ? PathItemType.Directory : PathItemType.File;

        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        var globi = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase);
        Assert.False(glob.IsMatch(path));
        Assert.False(glob.IsMatch(directoryName, fileName, itemType));
        Assert.False(globi.IsMatch(path));
        Assert.False(globi.IsMatch(directoryName, fileName, itemType));
    }

    // Corpus source: https://raw.githubusercontent.com/git/git/master/t/t3070-wildmatch.sh
    [Theory]
    [InlineData("*[al]?", "ball")]
    [InlineData("t[a-g]n", "ten")]
    [InlineData("a[]]b", "a]b")]
    [InlineData("a[]-]b", "a-b")]
    [InlineData("a[]-]b", "a]b")]
    [InlineData("foo/**/bar", "foo/baz/bar")]
    [InlineData("foo/**/**/bar", "foo/b/a/z/bar")]
    [InlineData("**/foo", "bar/baz/foo")]
    [InlineData("**/bar/*/*", "deep/foo/bar/baz/x")]
    [InlineData("*/*/*", "foo/bba/arr")]
    [InlineData("**/*X*/**/*i", "ab/cXd/efXg/hi")]
    public void Match_FromGitWildMatchCorpus(string pattern, string path)
    {
        var isDirectory = path.EndsWith('/', StringComparison.Ordinal);
        var pathWithoutEndingSlash = isDirectory ? path.TrimEnd('/') : path;
        var directoryName = Path.GetDirectoryName(pathWithoutEndingSlash);
        var fileName = Path.GetFileName(pathWithoutEndingSlash);
        var itemType = isDirectory ? PathItemType.Directory : PathItemType.File;

        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(directoryName, fileName, itemType));
    }

    // Corpus source: https://raw.githubusercontent.com/git/git/master/t/t3070-wildmatch.sh
    [Theory]
    [InlineData("*f", "foo")]
    [InlineData("[ten]", "ten")]
    [InlineData("t[!a-g]n", "ten")]
    [InlineData("a[]-]b", "aab")]
    [InlineData("foo*bar", "foo/baz/bar")]
    [InlineData("foo?bar", "foo/bar")]
    [InlineData("*/foo", "bar/baz/foo")]
    [InlineData("**/bar*", "foo/bar/baz")]
    [InlineData("**/bar/*", "deep/foo/bar")]
    [InlineData("**/bar/*", "deep/foo/bar/baz/")]
    [InlineData("**/bar**", "foo/bar/baz")]
    [InlineData("*/bar/**", "deep/foo/bar/baz/x")]
    [InlineData("*X*i", "ab/cXd/efXg/hi")]
    public void DoesNotMatch_FromGitWildMatchCorpus(string pattern, string path)
    {
        var isDirectory = path.EndsWith('/', StringComparison.Ordinal);
        var pathWithoutEndingSlash = isDirectory ? path.TrimEnd('/') : path;
        var directoryName = Path.GetDirectoryName(pathWithoutEndingSlash);
        var fileName = Path.GetFileName(pathWithoutEndingSlash);
        var itemType = isDirectory ? PathItemType.Directory : PathItemType.File;

        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        Assert.False(glob.IsMatch(path));
        Assert.False(glob.IsMatch(directoryName, fileName, itemType));
    }

    [Theory]
    [InlineData("literal1", "LITERAL1")]
    [InlineData("*ral*", "LITERAL1")]
    [InlineData("[list]s", "LS")]
    [InlineData("[list]s", "iS")]
    [InlineData("[list]s", "Is")]
    [InlineData("range/[a-b][C-D]", "range/ac")]
    [InlineData("range/[a-b][C-D]", "range/Ad")]
    [InlineData("range/[a-b][C-D]", "range/BD")]
    public void DoesNotMatch_CaseSensitive(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        Assert.False(glob.IsMatch(path));
        Assert.False(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    [Theory]
    [InlineData(GlobOptions.None)]
    [InlineData(GlobOptions.IgnoreCase)]
    public void EnumerateFiles1(GlobOptions options)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("d1/d2/f1.txt");
        directory.CreateEmptyFile("d1/d2/f2.txt");
        directory.CreateEmptyFile("d1/f3.txt");
        directory.CreateEmptyFile("d1/f3.png");

        var glob = Glob.Parse("**/*.txt", GlobDialect.Standard, options);

        AssertEnumerateFiles(directory, glob, ["d1/d2/f1.txt", "d1/d2/f2.txt", "d1/f3.txt"]);
    }

    [Theory]
    [InlineData(GlobOptions.None)]
    [InlineData(GlobOptions.IgnoreCase)]
    public void EnumerateFiles2(GlobOptions options)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("d1/d2/f1.txt");
        directory.CreateEmptyFile("d1/d2/f2.txt");
        directory.CreateEmptyFile("d1/f3.txt");

        var glob = Glob.Parse("d1/*.txt", GlobDialect.Standard, options);
        AssertEnumerateFiles(directory, glob, ["d1/f3.txt"]);
    }

    [Theory]
    [InlineData(GlobOptions.None)]
    [InlineData(GlobOptions.IgnoreCase)]
    public void EnumerateFileSystemEntries1(GlobOptions options)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("d1/d2/f1.txt");
        directory.CreateEmptyFile("d1/d2/f2.txt");
        directory.CreateEmptyFile("d1/f3.txt");

        var glob = Glob.Parse("d1/*.txt", GlobDialect.Standard, options);
        AssertEnumerateFileSystemEntries(directory, glob, ["d1/f3.txt"]);
    }

    [Theory]
    [InlineData(GlobOptions.None)]
    [InlineData(GlobOptions.IgnoreCase)]
    public void EnumerateFileSystemEntries2(GlobOptions options)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("d1/d2/f1.txt");
        directory.CreateEmptyFile("d1/d2/f2.txt");
        directory.CreateEmptyFile("d1/d3/f2.txt");
        directory.CreateEmptyFile("d1/f3.txt");

        var glob = Glob.Parse("d1/*/", GlobDialect.Standard, options);
        AssertEnumerateFileSystemEntries(directory, glob, ["d1/d2", "d1/d3"]);
    }

    [Theory]
    [InlineData(GlobOptions.None)]
    [InlineData(GlobOptions.IgnoreCase)]
    public void GlobCollection1(GlobOptions options)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("d1/d2/f1.txt");
        directory.CreateEmptyFile("d1/d2/f2.txt");
        directory.CreateEmptyFile("d1/f3.txt");
        directory.CreateEmptyFile("d3/f4.txt");

        var glob = new GlobCollection(
            Glob.Parse("**/*.txt", GlobDialect.Standard, options),
            Glob.Parse("!d1/*.txt", GlobDialect.Standard, options));

        AssertEnumerateFiles(directory, glob,
        [
            "d1/d2/f1.txt",
            "d1/d2/f2.txt",
            "d3/f4.txt",
        ]);
    }

    // Repro: https://github.com/meziantou/Meziantou.Framework/issues/923
    [Fact]
    public void GlobCollection2()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("f1.txt");
        directory.CreateEmptyFile("System Volume Information/f2.txt");

        var glob = new GlobCollection(
            Glob.Parse("**/*.txt", GlobDialect.Standard, GlobOptions.IgnoreCase),
            Glob.Parse("!*/System Volume Information/", GlobDialect.Standard, GlobOptions.IgnoreCase),
            Glob.Parse("!*/System Volume Information/**/*", GlobDialect.Standard, GlobOptions.IgnoreCase));

        Assert.True(glob.IsMatch("System Volume Information/f1.txt"));
        AssertEnumerateFiles(directory, glob,
        [
            "System Volume Information/f2.txt",
            "f1.txt",
        ]);
    }

    // Repro: https://github.com/meziantou/Meziantou.Framework/issues/923
    [Fact]
    public void GlobCollection3()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("f1.txt");
        directory.CreateEmptyFile("System Volume Information/f2.txt");

        var glob = new GlobCollection(
            Glob.Parse("**/*.txt", GlobDialect.Standard, GlobOptions.IgnoreCase),
            Glob.Parse("!System Volume Information/", GlobDialect.Standard, GlobOptions.IgnoreCase),
            Glob.Parse("!System Volume Information/**/*", GlobDialect.Standard, GlobOptions.IgnoreCase));

        Assert.False(glob.IsMatch("System Volume Information/f1.txt"));

        AssertEnumerateFiles(directory, glob,
        [
            "f1.txt",
        ]);
    }

    [Theory]
    [InlineData(GlobOptions.None)]
    [InlineData(GlobOptions.IgnoreCase)]
    public void GlobCollection4(GlobOptions options)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("d1/d1.1/f1.txt");
        directory.CreateEmptyFile("d1/d1.1/f2.txt");
        directory.CreateEmptyFile("d1/d1.2/f3.txt");
        directory.CreateEmptyFile("d1/f4.txt");
        directory.CreateEmptyFile("d3/f5.txt");

        var glob = new GlobCollection(
            Glob.Parse("**/*", GlobDialect.Standard, options),
            Glob.Parse("**/*/", GlobDialect.Standard, options),
            Glob.Parse("!d1/*.txt", GlobDialect.Standard, options),
            Glob.Parse("!d1/d1.2/", GlobDialect.Standard, options));

        AssertEnumerateFileSystemEntries(directory, glob,
        [
            "d1",
            "d1/d1.1",
            "d1/d1.1/f1.txt",
            "d1/d1.1/f2.txt",
            "d1/d1.2/f3.txt",
            "d3",
            "d3/f5.txt",
        ]);
    }

    [Fact]
    public void EnumerateFiles_LeadingDot()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile(".hidden/f1.txt");
        directory.CreateEmptyFile("visible/f2.txt");

        AssertEnumerateFiles(directory, Glob.Parse("**/*.txt", GlobDialect.Standard), ["visible/f2.txt"]);
        AssertEnumerateFiles(directory, Glob.Parse("**/*.txt", GlobDialect.Standard, GlobOptions.MatchLeadingDot), [".hidden/f1.txt", "visible/f2.txt"]);
        AssertEnumerateFiles(directory, Glob.Parse("{.hidden,visible}/*.txt", GlobDialect.Standard), [".hidden/f1.txt", "visible/f2.txt"]);
    }

    [Theory]
    [InlineData("readme.md", "readme.md")]
    [InlineData("readme.md", "a/readme.md")]
    [InlineData("readme.md", "a/b/readme.md")]
    [InlineData("a/", "a/b/readme.md")]
    [InlineData("a/", "b/a/a")]
    [InlineData("a/b.txt", "a/b.txt")]
    [InlineData("a/**/b.txt", "a/b.txt")]
    [InlineData("a/**/b.txt", "a/c/b.txt")]
    [InlineData("a/**/b.txt", "a/c/d/b.txt")]
    [InlineData("a/**/*.txt", "a/c/d/b.txt")]
    [InlineData("a/**/?.txt", "a/c/d/b.txt")]
    public void MatchGit(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Git);
        var globi = Glob.Parse(pattern, GlobDialect.Git, GlobOptions.IgnoreCase);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
        Assert.True(globi.IsMatch(path));
        Assert.True(globi.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
        Assert.True(glob.IsPartialMatch(Path.GetDirectoryName(path)!));
        Assert.True(globi.IsPartialMatch(Path.GetDirectoryName(path)!));

        if (OperatingSystem.IsWindows())
        {
            Assert.True(glob.IsMatch(path.Replace('/', '\\')));
            Assert.True(glob.IsMatch(Path.GetDirectoryName(path)!.Replace('/', '\\'), Path.GetFileName(path)));
        }
    }

    [Theory]
    [InlineData("*", ".hidden")]
    [InlineData("**/*.txt", ".hidden/test.txt")]
    [InlineData("**/*.txt", "src/.hidden/test.txt")]
    public void MatchGitLeadingDot(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Git);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    [Theory]
    [InlineData("**/.*", "foobar.")]
    [InlineData("a/", "sample")]
    [InlineData("a/", "b/a")]
    [InlineData("/a/", "b/a/a")]
    [InlineData("a.txt/", "a.txt")]
    [InlineData("a/b.txt", "c/a/b.txt")]
    [InlineData("a/*", "a/b/c.txt")]
    public void DoesNotMatchGit(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Git);
        var globi = Glob.Parse(pattern, GlobDialect.Git, GlobOptions.IgnoreCase);
        Assert.False(glob.IsMatch(path));
        Assert.False(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
        Assert.False(globi.IsMatch(path));
        Assert.False(globi.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    // Corpus source: https://raw.githubusercontent.com/git/git/master/Documentation/gitignore.adoc
    [Theory]
    [InlineData("hello.*", "hello.txt")]
    [InlineData("hello.*", "a/hello.java")]
    [InlineData("/hello.*", "hello.c")]
    [InlineData("foo/", "foo/bar.txt")]
    [InlineData("foo/*", "foo/test.json")]
    [InlineData("foo/*", "foo/bar")]
    [InlineData("doc/frotz", "doc/frotz")]
    [InlineData("/doc/frotz", "doc/frotz")]
    public void MatchGit_FromGitIgnoreDocumentationExamples(string pattern, string path)
    {
        var isDirectory = path.EndsWith('/', StringComparison.Ordinal);
        var pathWithoutEndingSlash = isDirectory ? path.TrimEnd('/') : path;
        var directoryName = Path.GetDirectoryName(pathWithoutEndingSlash);
        var fileName = Path.GetFileName(pathWithoutEndingSlash);
        var itemType = isDirectory ? PathItemType.Directory : PathItemType.File;

        var glob = Glob.Parse(pattern, GlobDialect.Git);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(directoryName, fileName, itemType));
    }

    // Corpus source: https://raw.githubusercontent.com/git/git/master/Documentation/gitignore.adoc
    [Theory]
    [InlineData("/hello.*", "a/hello.java")]
    [InlineData("foo/", "foo")]
    [InlineData("foo/*", "foo/bar/hello.c")]
    [InlineData("foo/*", "a/foo/bar")]
    [InlineData("doc/frotz", "a/doc/frotz")]
    [InlineData("/doc/frotz", "a/doc/frotz")]
    public void DoesNotMatchGit_FromGitIgnoreDocumentationExamples(string pattern, string path)
    {
        var isDirectory = path.EndsWith('/', StringComparison.Ordinal);
        var pathWithoutEndingSlash = isDirectory ? path.TrimEnd('/') : path;
        var directoryName = Path.GetDirectoryName(pathWithoutEndingSlash);
        var fileName = Path.GetFileName(pathWithoutEndingSlash);
        var itemType = isDirectory ? PathItemType.Directory : PathItemType.File;

        var glob = Glob.Parse(pattern, GlobDialect.Git);
        Assert.False(glob.IsMatch(path));
        Assert.False(glob.IsMatch(directoryName, fileName, itemType));
    }

    // The expected results were verified with 'git check-ignore', which evaluates an entry with wildmatch.
    [Theory]
    // Character classes
    [InlineData("[[:digit:]]", "5", true)]
    [InlineData("[[:digit:]]", "c", false)]
    [InlineData("[[:upper:]]", "B", true)]
    [InlineData("[[:upper:]]", "c", false)]
    [InlineData("x[[:alpha:][:digit:]]", "x5", true)]
    [InlineData("[![:digit:]]", "c", true)]
    // A "[:" whose next ']' does not follow a ':' is two ordinary characters
    [InlineData("[[:a][:digit:]]", "ad]", true)]
    [InlineData("[[:a][:digit:]]", "a5", false)]
    [InlineData("[[:[:a]", "a", true)]
    [InlineData("[[:digit:][:x]", "5", true)]
    [InlineData("[[:digit:][:x]", "x", true)]
    [InlineData("[[:digit:][:x]", "[", true)]
    [InlineData("[[:digit:][:alpha:][:x][:y]", "x:", true)]
    [InlineData("[[:digit:][:alpha:][:x][:y]", "5y", true)]
    [InlineData("[[:digit:][:alpha:][:x][:y]", "-y", false)]
    // '^' negates a bracket expression, like '!'
    [InlineData("[^a]", "c", true)]
    [InlineData("[^a]", "a", false)]
    // A backslash escapes a character in a bracket expression too
    [InlineData(@"[\]]", "]", true)]
    [InlineData(@"[a\-c]", "-", true)]
    [InlineData(@"[a\-c]", "b", false)]
    // wildmatch compares the start of a range before it reads the '-', so a reversed range still matches its start
    [InlineData("[c-a]", "c", true)]
    [InlineData("[c-a]", "a", false)]
    [InlineData("[c-a]", "b", false)]
    [InlineData("[b--0]", "0", true)]
    [InlineData("[b--0]", "-", false)]
    // A '/' in a bracket expression never matches, but it does not split the entry
    [InlineData("a[b/c]d", "abd", true)]
    [InlineData("a[b/c]d", "a/d", false)]
    [InlineData("[.-0]x", ".x", true)]
    [InlineData("[.-0]x", "0x", true)]
    // Any run of '*' that makes a whole path segment is a '**', and a run inside a segment is a '*'
    [InlineData("***/x", "a/b/x", true)]
    [InlineData("***/x", "x", true)]
    [InlineData("a/***", "a/b/c", true)]
    [InlineData("foo**/bar", "fooz/bar", true)]
    [InlineData("foo**/bar", "foo/x/bar", false)]
    [InlineData("a/**b", "a/b", true)]
    [InlineData("a/**b", "a/x/b", false)]
    // '.' and '..' are ordinary names, and git paths never contain them
    [InlineData("./a", "a", false)]
    [InlineData("a/./b", "a/b", false)]
    [InlineData("a/../b", "b", false)]
    [InlineData(".", "a", false)]
    // An escaped character is the character itself, '/' included
    [InlineData(@"a\/b", "a/b", true)]
    [InlineData(@"\[a]", "[a]", true)]
    public void GitMatchesLikeGitCheckIgnore(string pattern, string path, bool expected)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Git);
        Assert.Equal(expected, glob.IsMatch(path));

        var index = path.AsSpan().LastIndexOf('/');
        Assert.Equal(expected, glob.IsMatch(path.AsSpan(0, Math.Max(index, 0)), path.AsSpan(index + 1), PathItemType.File));
    }

    [Theory]
    // 'abc/**' matches everything inside 'abc' but not 'abc' itself, and the trailing '/' does not change it
    [InlineData("*/**/", "", "a", false)]
    [InlineData("*/**/", "a", "b", true)]
    [InlineData("a/**/", "", "a", false)]
    [InlineData("a/**/", "a", "b", true)]
    [InlineData("**/", "", "a", true)]
    [InlineData("**/", "a/b", "c", true)]
    public void GitDirectoryEntryEndingWithARecursiveWildcard(string pattern, string directory, string name, bool expected)
    {
        Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.Git).IsMatch(directory, name, PathItemType.Directory));
    }

    [Theory]
    [InlineData("[a")] // unterminated bracket expression
    [InlineData("a[b")]
    [InlineData(@"a\")] // escape character without a character to escape
    [InlineData(@"[\")]
    [InlineData("[[:foo:]]")] // unknown character class
    [InlineData("[[::]]")]
    [InlineData("//a")] // empty path segment
    [InlineData("a//b")]
    [InlineData("a//")]
    [InlineData("/")] // nothing is left once the '!' and the '/' are set aside
    [InlineData("//")]
    [InlineData("!")]
    [InlineData("!/")]
    public void GitRejectsEntriesThatNeverMatch(string pattern)
    {
        Assert.False(Glob.TryParse(pattern, GlobDialect.Git, GlobOptions.None, out var result));
        Assert.Null(result);
    }

    [Theory]
    [InlineData("[[:upper:]]", "c")]
    [InlineData("[[:lower:]]", "B")]
    public void GitIgnoreCaseAppliesToCharacterClasses(string pattern, string path)
    {
        // Verified with 'git check-ignore' and core.ignorecase=true
        Assert.True(Glob.Parse(pattern, GlobDialect.Git, GlobOptions.IgnoreCase).IsMatch(path));
        Assert.False(Glob.Parse(pattern, GlobDialect.Git).IsMatch(path));
    }

    [Fact]
    public void GitMatchesLeadingDotsWithoutTheOption()
    {
        Assert.True(Glob.Parse("*/*.txt", GlobDialect.Git).IsMatch(".a/.b.txt"));
    }

    [Theory]
    [InlineData("**/*.cs", "src/Program.cs")]
    [InlineData(@"src\**\*.cs", "src/Generated/Program.cs")]
    [InlineData(@"src\*.cs", "src/Program.cs")]
    [InlineData("%2A.cs", "*.cs")]
    [InlineData("%3F.cs", "?.cs")]
    [InlineData("[abc].cs", "[abc].cs")]
    [InlineData("{a,b}.cs", "{a,b}.cs")]
    [InlineData("!file.cs", "!file.cs")]
    public void MatchMSBuild(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.MSBuild);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    [Theory]
    [InlineData("a**")]
    [InlineData("**a")]
    [InlineData("a**b")]
    [InlineData("***")]
    [InlineData("***/a")]
    [InlineData("a/***")]
    public void MSBuildRecursiveWildcardMustBeAPathSegment(string pattern)
    {
        Assert.False(Glob.TryParse(pattern, GlobDialect.MSBuild, GlobOptions.None, out var result));
        Assert.Null(result);
    }

    [Theory]
    [InlineData("**/../a")]
    [InlineData("*/../a")]
    [InlineData("src/*/../a")]
    public void MSBuildRejectsAParentSegmentAfterAWildcard(string pattern)
    {
        // MSBuild does not expand such a file spec, it keeps it as a literal item
        Assert.False(Glob.TryParse(pattern, GlobDialect.MSBuild, GlobOptions.None, out var result));
        Assert.Null(result);
    }

    // The expected results were verified with a real MSBuild item evaluation ('dotnet msbuild -getItem').
    [Theory]
    // MSBuild matches the names that start with a dot
    [InlineData("*", ".editorconfig", true)]
    [InlineData(".*", ".editorconfig", true)]
    [InlineData("**/*.cs", ".git/x.cs", true)]
    [InlineData("**/.git/*", ".git/config", true)]
    [InlineData("src/**", "src/.hidden/a.cs", true)]
    // A file name made of '*.*' matches every file, including the ones without an extension
    [InlineData("*.*", "LICENSE", true)]
    [InlineData("*.*", "a.b", true)]
    [InlineData("wwwroot/**/*.*", "wwwroot/LICENSE", true)]
    [InlineData("wwwroot/**/*.*", "wwwroot/css/site.css", true)]
    [InlineData("a*.*", "abc", false)]
    [InlineData("a*.*", "ab.c", true)]
    [InlineData("*.*/f.cs", "dir1/f.cs", false)]
    [InlineData("*.*/f.cs", "dir.2/f.cs", true)]
    [InlineData("%2A.%2A", "abc", false)]
    [InlineData("%2A.%2A", "*.*", true)]
    // An escaped separator is still a separator
    [InlineData("a%2Fb%2Fc.cs", "a/b/c.cs", true)]
    [InlineData("a%5Cb%5Cc.cs", "a/b/c.cs", true)]
    [InlineData("**%2F*.cs", "a/b/c.cs", true)]
    // '.' and '..' are resolved, and a leading '..' goes above the project directory
    [InlineData("src/./x.cs", "src/x.cs", true)]
    [InlineData("src/../*.*", "LICENSE", true)]
    [InlineData("../shared/*.cs", "../shared/s.cs", true)]
    [InlineData("../shared/**/*.cs", "../shared/sub/t.cs", true)]
    [InlineData("../shared/*.cs", "shared/s.cs", false)]
    [InlineData("a/../../b/*.cs", "../b/c.cs", true)]
    [InlineData("a/../../b/*.cs", "b/c.cs", false)]
    // A leading separator makes the pattern absolute
    [InlineData("/usr/src/*.cs", "/usr/src/a.cs", true)]
    [InlineData("/usr/src/*.cs", "usr/src/a.cs", false)]
    [InlineData(@"\usr\src\*.cs", "/usr/src/a.cs", true)]
    [InlineData("/usr/**/*.cs", "/usr/src/a/b.cs", true)]
    // Separators that follow another one are collapsed
    [InlineData("src//*.cs", "src/a.cs", true)]
    public void MSBuildMatchesLikeMSBuildItemEvaluation(string pattern, string path, bool expected)
    {
        var glob = Glob.Parse(pattern, GlobDialect.MSBuild);
        Assert.Equal(expected, glob.IsMatch(path));

        // The root directory keeps its separator: "/a" is the file "a" in the directory "/"
        var index = path.AsSpan().LastIndexOf('/');
        Assert.Equal(expected, glob.IsMatch(path.AsSpan(0, index <= 0 ? index + 1 : index), path.AsSpan(index + 1), PathItemType.File));
    }

    [Theory]
    [InlineData("/home/*.txt", "/home/a.txt", true)]
    [InlineData("/home/*.txt", "home/a.txt", false)]
    [InlineData("/a/b", "/a/b", true)]
    [InlineData("/a/b", "a/b", false)]
    [InlineData("a/b", "/a/b", false)]
    [InlineData("/**/*.cs", "/usr/src/a.cs", true)]
    [InlineData("/**/*.cs", "usr/src/a.cs", false)]
    [InlineData("/*", "/a", true)]
    // Separators that follow another one are collapsed
    [InlineData("/home//*.txt", "/home/a.txt", true)]
    [InlineData("home//*.txt", "home/a.txt", true)]
    public void StandardLeadingSeparatorMakesThePatternAbsolute(string pattern, string path, bool expected)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        Assert.Equal(expected, glob.IsMatch(path));

        // The root directory keeps its separator: "/a" is the file "a" in the directory "/"
        var index = path.AsSpan().LastIndexOf('/');
        Assert.Equal(expected, glob.IsMatch(path.AsSpan(0, index <= 0 ? index + 1 : index), path.AsSpan(index + 1), PathItemType.File));

        var roundTrip = Glob.Parse(glob.ToString(), GlobDialect.Standard);
        Assert.Equal(expected, roundTrip.IsMatch(path));
    }

    [Fact]
    public void StandardAbsolutePatternKeepsItsLeadingSeparator()
    {
        var glob = Glob.Parse("/home/*.txt", GlobDialect.Standard);
        Assert.Equal("/home/*.txt", glob.ToString());
        Assert.True(glob.IsMatch("/home", "a.txt"));
        Assert.True(glob.IsMatch("/home/", "a.txt"));
    }

    [Fact]
    public void MSBuildMatchesLeadingDotsWithoutTheOption()
    {
        Assert.True(Glob.Parse("**/*", GlobDialect.MSBuild).IsMatch(".git/config"));
        Assert.True(((IGlobEvaluatable)Glob.Parse("**/*", GlobDialect.MSBuild)).TraverseDirectories);
    }

    [Fact]
    public void EnumerateFiles_MSBuildIncludesHiddenFilesAndFilesWithoutExtension()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("LICENSE");
        directory.CreateEmptyFile(".editorconfig");
        directory.CreateEmptyFile("wwwroot/.well-known/a.json");
        directory.CreateEmptyFile("wwwroot/css/site.css");

        AssertEnumerateFiles(directory, Glob.Parse("**/*.*", GlobDialect.MSBuild), [".editorconfig", "LICENSE", "wwwroot/.well-known/a.json", "wwwroot/css/site.css"]);
    }

    [Theory]
    [InlineData("*", "src/Program.cs")]
    [InlineData("a?b", "a/b")]
    [InlineData("a[/]b", "a/b")]
    [InlineData("**", "src/Program.cs")]
    [InlineData("*.cs", "src/Program.cs")]
    [InlineData("!file.cs", "!file.cs")]
    [InlineData("{a,b}.cs", "{a,b}.cs")]
    [InlineData("*", ".hidden")]
    public void MatchPosix(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Posix);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    [Theory]
    [InlineData("*", "src/Program.cs")]
    [InlineData("a?b", "a/b")]
    [InlineData("**", "src/Program.cs")]
    [InlineData("*.cs", "src/Program.cs")]
    public void DoesNotMatchPosixPathAcrossPathSeparators(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.PosixPath);
        Assert.False(glob.IsMatch(path));
        Assert.False(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    [Theory]
    [InlineData("src/*.cs", "src/Program.cs")]
    [InlineData("src/?/Program.cs", "src/a/Program.cs")]
    [InlineData("!file.cs", "!file.cs")]
    [InlineData("{a,b}.cs", "{a,b}.cs")]
    [InlineData("*", ".hidden")]
    public void MatchPosixPath(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.PosixPath);
        Assert.True(glob.IsMatch(path));
        Assert.True(glob.IsMatch(Path.GetDirectoryName(path)!, Path.GetFileName(path)));
    }

    [Fact]
    public void EnumerateFiles_PosixMatchesAcrossPathSeparators()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("Program.cs");
        directory.CreateEmptyFile("src/Program.cs");

        AssertEnumerateFiles(directory, Glob.Parse("*.cs", GlobDialect.Posix), ["Program.cs", "src/Program.cs"]);
    }

    // The expected results were verified with glibc's fnmatch(3), using the flags 0 for Posix and FNM_PATHNAME for
    // PosixPath. The BSD libc disagrees on the cases that POSIX leaves unspecified, and on an unterminated '[', which
    // POSIX reads as an ordinary character.
    [Theory]
    // '^' negates a bracket expression, like '!'
    [InlineData("[^a]", "b", true, true)]
    [InlineData("[^a]", "a", false, false)]
    [InlineData("[^]a]", "b", true, true)]
    [InlineData("[^]a]", "]", false, false)]
    // A backslash escapes a character in a bracket expression too
    [InlineData(@"[\]]", "]", true, true)]
    [InlineData(@"[\]]", @"\]", false, false)]
    [InlineData(@"[!\]]", "a", true, true)]
    [InlineData(@"[!\]]", "]", false, false)]
    [InlineData(@"[a\-c]", "-", true, true)]
    [InlineData(@"[a\-c]", "b", false, false)]
    [InlineData(@"[\\]", @"\", true, true)]
    [InlineData(@"[a-\c]", "b", true, true)]
    // A range whose start comes after its end contains no character
    [InlineData("[z-a]", "z", false, false)]
    [InlineData("[z-a]", "a", false, false)]
    [InlineData("[z-ab]", "b", true, true)]
    [InlineData("[!z-a]", "z", true, true)]
    // A '[' that does not open a complete bracket expression is an ordinary character
    [InlineData("[", "[", true, true)]
    [InlineData("[a", "[a", true, true)]
    [InlineData("a[", "a[", true, true)]
    [InlineData("[!", "[!", true, true)]
    [InlineData("[]", "[]", true, true)]
    [InlineData("[!]", "[!]", true, true)]
    [InlineData("[a-z", "[a-z", true, true)]
    [InlineData("[*", "[abc", true, true)]
    [InlineData("[?", "[a", true, true)]
    [InlineData("[[:alpha:]", "[a", true, true)]
    [InlineData(@"[a\]", "[a]", true, true)]
    // Character classes
    [InlineData("[[:alpha:][:digit:]]", "5", true, true)]
    [InlineData("[^[:alpha:]]", "5", true, true)]
    [InlineData("[^[:alpha:]]", "a", false, false)]
    [InlineData("[[:alpha:]-]", "-", true, true)]
    [InlineData("[[:alpha:]-z]", "-", true, true)] // a class cannot start a range
    [InlineData("[[:alpha:]-z]", "z", true, true)]
    [InlineData("[[:DIGIT:]]", "D]", true, true)] // only lowercase letters make a class name
    [InlineData("[[:a]", "a", true, true)]
    [InlineData("[[:]", ":", true, true)]
    // Equivalence classes hold a single character in the POSIX locale
    [InlineData("[[=a=]]", "a", true, true)]
    [InlineData("[[=a=]b]", "b", true, true)]
    [InlineData("[[===]]", "=", true, true)]
    [InlineData("[[==]]", "=]", true, true)] // not an equivalence class
    [InlineData("[[=ab=]]", "a]", true, true)] // not an equivalence class
    [InlineData("[[=a=]-z]", "-", true, true)] // an equivalence class cannot start a range
    [InlineData("[[=a=]-z]", "z", true, true)]
    [InlineData("[[=a=]-z]", "b", false, false)]
    // Collating symbols can be a range bound
    [InlineData("[[.-.]]", "-", true, true)]
    [InlineData("[[...]]", ".", true, true)]
    [InlineData("[[.].]]", "]", true, true)]
    [InlineData("[[.[.]]", "[", true, true)]
    [InlineData("[[.a.]-c]", "b", true, true)]
    [InlineData("[a-[.c.]]", "b", true, true)]
    // A '-' that comes first or last is an ordinary character
    [InlineData("[-a]", "-", true, true)]
    [InlineData("[a-]", "-", true, true)]
    [InlineData("[!-a]", "-", false, false)]
    [InlineData("[a-b-c]", "-", true, true)]
    [InlineData("[a-b-c]", "c", true, true)]
    [InlineData("[]-a]", "]", true, true)]
    [InlineData("[]-a]", "^", true, true)]
    [InlineData("[--/]", ".", true, true)]
    // With FNM_PATHNAME, a '/' is only matched by a '/' of the pattern
    [InlineData("a/b", "a/b", true, true)]
    [InlineData("a?b", "a/b", true, false)]
    [InlineData("a*b", "a/b", true, false)]
    [InlineData("a[/]b", "a/b", true, false)]
    [InlineData("a[!x]b", "a/b", true, false)]
    [InlineData("a[b/c]d", "abd", true, true)]
    [InlineData("a[b/c]d", "a/d", true, false)]
    [InlineData("[.-0]", ".", true, true)]
    [InlineData("[.-0]", "/", true, false)]
    [InlineData(@"a\/b", "a/b", true, true)]
    [InlineData("**", "a/b", true, false)]
    [InlineData("**/b", "a/b", true, true)]
    [InlineData("a/**/b", "a/b", false, false)]
    [InlineData("a/**/b", "a/x/b", true, true)]
    [InlineData("*/", "a/", true, true)]
    // Every '/' is significant
    [InlineData("/a", "/a", true, true)]
    [InlineData("/a", "a", false, false)]
    [InlineData("/*", "/a", true, true)]
    [InlineData("/*/b", "/x/b", true, true)]
    [InlineData("a//b", "a//b", true, true)]
    [InlineData("a//b", "a/b", false, false)]
    [InlineData("a/b", "a//b", false, false)]
    // '.' and '..' are ordinary names
    [InlineData("a/./b", "a/b", false, false)]
    [InlineData("a/./b", "a/./b", true, true)]
    [InlineData("a/../b", "b", false, false)]
    [InlineData("./a", "./a", true, true)]
    [InlineData(".", ".", true, true)]
    [InlineData("..", "..", true, true)]
    // Without FNM_PERIOD, a wildcard matches a leading dot
    [InlineData("*", ".a", true, true)]
    [InlineData("?a", ".a", true, true)]
    [InlineData("a/*", "a/.b", true, true)]
    public void PosixMatchesLikeFnmatch(string pattern, string text, bool expectedPosix, bool expectedPosixPath)
    {
        Assert.Equal(expectedPosix, Glob.Parse(pattern, GlobDialect.Posix).IsMatch(text));

        // PosixPath splits the path on the separators of the platform, and '\' is one on Windows
        if (OperatingSystem.IsWindows() && text.Contains('\\', StringComparison.Ordinal))
            return;

        Assert.Equal(expectedPosixPath, Glob.Parse(pattern, GlobDialect.PosixPath).IsMatch(text));
    }

    [Theory]
    [InlineData("[[:foo:]]")] // unknown character class
    [InlineData("[a[:foo:]]")]
    [InlineData("[[::]]")]
    [InlineData("[[.a]")] // unterminated collating symbol
    [InlineData("[[..]]")] // empty collating symbol
    [InlineData("[[.ab.]]")] // multi-character collating element
    [InlineData(@"[\")] // escape character without a character to escape
    [InlineData(@"[a-\")]
    [InlineData(@"a\")]
    public void PosixRejectsPatternsThatFnmatchNeverMatches(string pattern)
    {
        Assert.False(Glob.TryParse(pattern, GlobDialect.Posix, GlobOptions.None, out _));
        Assert.False(Glob.TryParse(pattern, GlobDialect.PosixPath, GlobOptions.None, out _));
    }

    [Fact]
    public void PosixPathReadsATrailingSeparatorAsADirectory()
    {
        // fnmatch compares strings, so FNM_PATHNAME lets 'a/*' match "a/" with an empty '*'. Here a path that ends
        // with a separator is a directory, and a pattern that does not end with one only matches files.
        Assert.False(Glob.Parse("a/*", GlobDialect.PosixPath).IsMatch("a/"));
        Assert.True(Glob.Parse("a/*", GlobDialect.PosixPath).IsMatch("a/b"));
        Assert.True(Glob.Parse("a/*/", GlobDialect.PosixPath).IsMatch("a/b/"));
    }

    [Fact]
    public void PosixMatchesAnyKindOfItem()
    {
        // fnmatch compares strings: a directory name is matched like a file name
        var glob = Glob.Parse("*.d", GlobDialect.Posix);
        Assert.True(glob.IsMatch("src", "x.d", PathItemType.Directory));
        Assert.True(glob.IsMatch("src", "x.d", PathItemType.File));
        Assert.False(glob.IsMatch("src", "x.e", PathItemType.Directory));
    }

    [Fact]
    public void EnumerateFileSystemEntries_PosixMatchesDirectories()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("a.d");
        directory.CreateEmptyFile("src/x.d/f.txt");

        AssertEnumerateFileSystemEntries(directory, Glob.Parse("*.d", GlobDialect.Posix), ["a.d", "src/x.d"]);
    }

    [Theory]
    [InlineData(GlobDialect.Standard, "src/*.txt", "src/", "a.txt")]
    [InlineData(GlobDialect.Standard, "**/a.txt", "src/", "a.txt")]
    [InlineData(GlobDialect.Standard, "**/src/a.txt", "src/", "a.txt")]
    [InlineData(GlobDialect.Git, "src/a.txt", "src/", "a.txt")]
    [InlineData(GlobDialect.MSBuild, "src/*.txt", "src/", "a.txt")]
    [InlineData(GlobDialect.Posix, "src/*.txt", "src/", "a.txt")]
    [InlineData(GlobDialect.PosixPath, "src/*.txt", "src/", "a.txt")]
    [InlineData(GlobDialect.PosixPath, "/*", "/", "a")]
    [InlineData(GlobDialect.MSBuild, "/*", "/", "a")]
    [InlineData(GlobDialect.MSBuild, "/usr/*", "/usr/", "a")]
    public void DirectoryWithATrailingSeparator(GlobDialect dialect, string pattern, string directory, string filename)
    {
        // The trailing separator only separates the directory from the file name
        var glob = Glob.Parse(pattern, dialect, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(directory, filename));
        Assert.True(glob.IsMatch(directory, filename, PathItemType.File));
    }

    [Theory]
    [InlineData("*?a", "ab")]
    [InlineData("*.md?", "readme.md")]
    [InlineData("v*.?", "v1.")]
    [InlineData("***[ab]", "aaac")]
    [InlineData("*[!a]b", "ab")]
    [InlineData("*[a-c]d", "abe")]
    [InlineData("*?a*?b", "ab")]
    public void SingleCharacterSubSegmentDoesNotReadPastTheEndOfTheSegment(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.False(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("*?a", "aba")]
    [InlineData("*.md?", "readme.mdx")]
    [InlineData("v*.?", "v1.2")]
    [InlineData("***[ab]", "aaab")]
    [InlineData("*[!a]b", "acb")]
    [InlineData("*[a-c]d", "abd")]
    [InlineData("*[ab]c", "ac")]
    public void SingleCharacterSubSegmentStillMatchesWhenTheSegmentIsLongEnough(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("*[!a]a", "aa/a")]
    [InlineData("*[!a]*a", "aa/a")]
    [InlineData("*[!a-c]a", "aa/a")]
    [InlineData("*?a", "aa/a")]
    public void SingleCharacterSubSegmentDoesNotMatchAPathSeparator(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.False(glob.IsMatch(path));
    }

    [Fact]
    public void EnumerateFiles_TrailingAnyCharacterAfterWildcard()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("readme.md");
        directory.CreateEmptyFile("readme.mdx");

        AssertEnumerateFiles(directory, Glob.Parse("*.md?", GlobDialect.Standard), ["readme.mdx"]);
    }

    [Theory]
    [InlineData("*a*?b", "abbcb")]
    [InlineData("*b*a?", "baaaa")]
    [InlineData("*a*[a-c]", "abba")]
    [InlineData("*a*b*c", "axxbxxc")]
    [InlineData("*[ab]*?", "acca")]
    public void SegmentWithSeveralWildcardsTriesEverySplitPoint(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("*a*b*c", "axxbxxd")]
    [InlineData("*a*b*c", "axxcxxb")]
    public void SegmentWithSeveralWildcardsStillRejectsNonMatchingPaths(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.False(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("**/b.txt", "b.txt")]
    [InlineData("**/b.txt", "a/b.txt")]
    [InlineData("**/b.txt", "a/nested/b.txt")]
    [InlineData("a/**/b.txt", "a/b.txt")]
    [InlineData("a/**/b.txt", "a/nested/b.txt")]
    public void RecursiveWildcardFollowedByASingleSegmentMatchesAtEveryDepth(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("**/b.txt", "c.txt")]
    [InlineData("**/b.txt", "a/c.txt")]
    [InlineData("a/**/b.txt", "c/b.txt")]
    public void RecursiveWildcardFollowedByASingleSegmentStillRejectsOtherPaths(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.False(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("**", "a.txt")]
    [InlineData("**", "src/a.txt")]
    [InlineData("src/**", "src/a.txt")]
    [InlineData("src/**", "src/nested/a.txt")]
    [InlineData("src/**/**", "src/nested/a.txt")]
    public void TrailingRecursiveWildcardMatchesTheRestOfThePath(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("src/**", "src")]
    [InlineData("src/**", "other/a.txt")]
    [InlineData("src/**", "srcx/a.txt")]
    public void TrailingRecursiveWildcardRequiresAtLeastOneSegment(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.False(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("src/**", "src/.hidden")]
    [InlineData("src/**", "src/.hidden/a.txt")]
    [InlineData("**", ".hidden")]
    public void TrailingRecursiveWildcardHonorsLeadingDot(string pattern, string path)
    {
        Assert.False(Glob.Parse(pattern, GlobDialect.Standard).IsMatch(path));
        Assert.True(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot).IsMatch(path));
    }

    [Theory]
    // The path reader trims one trailing '/' of a directory, and the matcher reads a second one as the end of the last
    // segment. With MatchLeadingDot, '**' and the segments that follow it are rewritten into a single segment that
    // must read the path the same way.
    [InlineData("**/ba//", "x/ba//", true)]
    [InlineData("**/ba//", "ba//", true)]
    [InlineData("**/b?a//", "x/bxa//", true)]
    [InlineData("**/a/ba//", "x/a/ba//", true)]
    [InlineData("**/*.txt//", "x/a.txt//", true)]
    [InlineData("**/bin/", "x/bin//", true)]
    [InlineData("!**/bin/", "\0..x/bin//", true)]
    [InlineData("**/ba//", "x/ba///", false)]
    [InlineData("**/a/ba//", "x/a/ba///", false)]
    [InlineData("**/*.txt//", "x/a.txt///", false)]
    public void MatchLeadingDotDoesNotChangeTheMatchOfAPathWithoutDot(string pattern, string path, bool expected)
    {
        Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.Standard).IsMatch(path));
        Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot).IsMatch(path));
    }

    [Theory]
    [InlineData(GlobDialect.Git)]
    [InlineData(GlobDialect.MSBuild)]
    public void TrailingRecursiveWildcardMatchesTheRestOfThePathInEveryDialect(GlobDialect dialect)
    {
        var glob = Glob.Parse("src/**", dialect, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch("src/a.txt"));
        Assert.True(glob.IsMatch("src/nested/a.txt"));
    }

    [Fact]
    public void EnumerateFiles_TrailingRecursiveWildcard()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("src/a.txt");
        directory.CreateEmptyFile("src/nested/b.txt");
        directory.CreateEmptyFile("other/c.txt");

        AssertEnumerateFiles(directory, Glob.Parse("src/**", GlobDialect.Standard), ["src/a.txt", "src/nested/b.txt"]);
    }

    [Theory]
    // A negated bracket expression consumes exactly one character, whichever of its parts rejects the character.
    [InlineData("[!a-cx]", "z")]
    [InlineData("[!a-cx]z", "zz")]
    [InlineData("[!a-cx]*", "zy")]
    [InlineData("[!a-cx][!a-cx]", "yz")]
    [InlineData("a[!b-cx]c", "azc")]
    public void NegatedBracketExpressionWithBothARangeAndACharacterMatchesOneCharacter(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("[!a-cx]", "a")] // in the range
    [InlineData("[!a-cx]", "x")] // in the character set
    [InlineData("[!a-cx]", "")] // there is no character to consume
    [InlineData("[!a-cx]", "yz")] // it consumes a single character
    [InlineData("[!a-cx]z*", "zy")]
    [InlineData("a[!x-zq]b", "a/b")] // it does not consume a path separator
    public void NegatedBracketExpressionWithBothARangeAndACharacterRejectsOtherPaths(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.False(glob.IsMatch(path));
    }

    [Theory]
    // The first alternative that matches is not necessarily the one that lets the rest of the pattern match.
    [InlineData("{a,ab}", "ab")]
    [InlineData("{ab,a}", "ab")]
    [InlineData("{ab,a}b", "ab")]
    [InlineData("{a,ab}b", "ab")]
    [InlineData("{a,ab}c", "abc")]
    [InlineData("*{a,ab}c", "xabc")]
    [InlineData("{a,ab}*c", "abxc")]
    public void LiteralSetTriesEveryAlternativeAgainstTheRestOfThePattern(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("*.{cs,*proj}", "a.csproj")]
    [InlineData("*.{cs,*proj}", "a.cs")]
    [InlineData("{a,[bc]}", "b")]
    [InlineData("{a,?}", "z")]
    [InlineData("{a,{b,c}}", "c")]
    [InlineData("{a,x{b,c{d,e}}}f", "xcef")]
    [InlineData("{a,ab}{b,bc}c", "abcc")]
    [InlineData("{*a,b*}{c,*d}", "xadd")]
    [InlineData(@"{\*,a}", "*")]
    [InlineData(@"{\,,a}", ",")]
    [InlineData(@"{\},a}", "}")]
    [InlineData("{[,}],a}", ",")]
    [InlineData("{[,}],a}", "}")]
    [InlineData("a{}b", "ab")]
    [InlineData("{src/a,test}", "src/a")]
    [InlineData("{src/a,test}", "test")]
    [InlineData("a{a,/}b", "aab")]
    [InlineData("a{a,/}b", "a/b")]
    [InlineData(@"a{a,\/}b", "a/b")]
    [InlineData("{src/**,tests}/*.cs", "src/a.cs")]
    [InlineData("{src/**,tests}/*.cs", "src/a/b/c.cs")]
    [InlineData("{src/**,tests}/*.cs", "tests/a.cs")]
    [InlineData("x{a,b/{c,d/e}}y", "xb/d/ey")]
    [InlineData("x{a,**}y", "xzy")]
    [InlineData("x/{a,**}/y", "x/z/w/y")]
    [InlineData("{!a/b,c}", "!a/b")]
    [InlineData("!{!a,b}", "!a")]
    [InlineData(@"{a\,b,c}", "a,b")]
    [InlineData("{**/bin,obj}", "x/y/bin")]
    [InlineData("src{,/a}", "src")]
    [InlineData("src{,/a}", "src/a")]
    public void BraceExpressionMatchesOneOfItsAlternatives(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(path));

        var roundTripped = Glob.Parse(glob.ToString(), GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(roundTripped.IsMatch(path));
    }

    [Theory]
    [InlineData("*.{cs,*proj}", "a.txt")]
    [InlineData("*.{cs,*proj}", "a.csproja")]
    [InlineData("{a,[bc]}", "d")]
    [InlineData("{a,[bc]}", "[bc]")]
    [InlineData("{a,{b,c}}", "{b,c}")]
    [InlineData("{a,x{b,c{d,e}}}f", "xcf")]
    [InlineData(@"{\*,a}", "b")]
    [InlineData("{src/a,test}", "src")]
    [InlineData("{src/a,test}", "src/a/b")]
    [InlineData("{src/**,tests}/*.cs", "docs/a.cs")]
    [InlineData("{src/**,tests}/*.cs", "tests/a/b.cs")]
    [InlineData("x{a,**}y", "xz/wy")]
    [InlineData("{!a/b,c}", "a/b")]
    [InlineData("src/{,a}", "src")]
    [InlineData("src/{,a}", "src/b")]
    public void BraceExpressionRejectsPathsNoAlternativeMatches(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.False(glob.IsMatch(path));

        var roundTripped = Glob.Parse(glob.ToString(), GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.False(roundTripped.IsMatch(path));
    }

    [Theory]
    [InlineData("{.*,x}", ".a", true)]
    [InlineData("{*,x}", ".a", false)]
    [InlineData("{?a,x}", ".a", false)]
    [InlineData("{?a,.a}", ".a", true)]
    [InlineData("{{,.}a,x}", ".a", true)]
    [InlineData("{{,*}a,x}", ".a", false)]
    [InlineData("{.github/*,docs}/*.yml", ".github/workflows/ci.yml", true)]
    [InlineData("{src/**,docs}/*.yml", "src/.github/ci.yml", false)]
    public void BraceExpressionOnlyMatchesALeadingDotWrittenInThePattern(string pattern, string path, bool expected)
    {
        Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.Standard).IsMatch(path));
        Assert.True(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot).IsMatch(path));
    }

    [Fact]
    public void BraceExpressionWithASeparatorKeepsTheKindOfEachAlternative()
    {
        // The trailing '/' of an alternative only restricts that alternative to directories
        var glob = Glob.Parse("{a/,b}", GlobDialect.Standard);
        Assert.True(glob.IsMatch("", "a", PathItemType.Directory));
        Assert.False(glob.IsMatch("", "a", PathItemType.File));
        Assert.True(glob.IsMatch("", "b", PathItemType.File));
        Assert.False(glob.IsMatch("", "b", PathItemType.Directory));
        Assert.Equal("{a/,b}", glob.ToString());
    }

    [Fact]
    public void BraceExpressionWithASeparatorKeepsTheModeOfThePattern()
    {
        var glob = Glob.Parse("!{src/a,b}", GlobDialect.Standard);
        Assert.Equal(GlobMode.Exclude, glob.Mode);
        Assert.True(glob.IsMatch("src/a"));
        Assert.Equal("!{src/a,b}", glob.ToString());
    }

    [Theory]
    [InlineData("{src,tests/unit}/*.cs", "tests", true)]
    [InlineData("{src,tests/unit}/*.cs", "src", true)]
    [InlineData("{src,tests/unit}/*.cs", "docs", false)]
    [InlineData("{src,tests/unit}/*.cs", "tests/integration", false)]
    public void BraceExpressionWithASeparatorRecursesIntoTheDirectoriesOfEveryAlternative(string pattern, string folderPath, bool expected)
    {
        Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.Standard).IsPartialMatch(folderPath));
    }

    [Fact]
    public void BraceExpressionWithASeparatorEnumeratesTheFilesOfEveryAlternative()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateEmptyFile("src/a/a.cs");
        rootDirectory.CreateEmptyFile("tests/b.cs");
        rootDirectory.CreateEmptyFile("tests/c/c.cs");
        rootDirectory.CreateEmptyFile("docs/d.cs");

        var glob = Glob.Parse("{src/**,tests}/*.cs", GlobDialect.Standard);
        var files = glob.EnumerateFiles(rootDirectory.FullPath).Select(path => Path.GetRelativePath(rootDirectory.FullPath, path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(["src/a/a.cs", "tests/b.cs"], files);
    }

    [Theory]
    [InlineData("*a*a*a*a*a*a*a*a*a*a*b", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("*a*a*a*a*a*a*a*a*a*a*b*", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("*?*?*?*?*?*?*?*?*?*?*b", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("**/a/**/a/**/a/**/a/**/a/**/a/**/a/b", "a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/c")]
    [InlineData("**/*a/**/*a/**/*a/**/*a/**/*a/**/*a/**/*a/b", "a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/c")]
    // The path is not rejected by its last characters
    [InlineData("*a*a*a*a*a*a*a*a*a*a*a[bd]", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("**/a/**/a/**/a/**/a/**/a/**/a/**/a/[bd]", "a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/c")]
    [InlineData("**/*a/**/*a/**/*a/**/*a/**/*a/**/*a/**/*a/[bd]", "a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/a/c")]
    [InlineData("*{a,*a}*{a,*a}*{a,*a}*{a,*a}*{a,*a}*{a,*a}*{a,*a}*{a,*a}[bd]", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}{a,aa}b", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("*{a,*a}*{a,*a}*{a,*a}*{a,*a}*{a,*a}*{a,*a}*{a,*a}*{a,*a}b", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void MatchingTimeIsPolynomialInTheNumberOfWildcards(string pattern, string path)
    {
        // Each of these used to take from seconds to hours, as the matcher backtracked over every way the wildcards
        // could split the path.
        var stopwatch = Stopwatch.StartNew();
        foreach (var options in new[] { GlobOptions.None, GlobOptions.MatchLeadingDot, GlobOptions.IgnoreCase })
        {
            Assert.False(Glob.Parse(pattern, GlobDialect.Standard, options).IsMatch(path));
            Assert.True(Glob.Parse(pattern, GlobDialect.Standard, options).IsMatch(path[..^1] + "b"));
        }

        if (!pattern.Contains('{', StringComparison.Ordinal))
        {
            foreach (var dialect in new[] { GlobDialect.Git, GlobDialect.Posix, GlobDialect.PosixPath })
            {
                Assert.False(Glob.Parse(pattern, dialect).IsMatch(path));
            }
        }

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Matching took {stopwatch.Elapsed}");
    }

    [Theory]
    [InlineData(GlobDialect.GitHubCodeOwners, "**/a/**/b", "/a", "/x", 300_000)]
    [InlineData(GlobDialect.GitHubCodeOwners, "**/a/**/b/**/c", "/a", "/x", 300_000)]
    [InlineData(GlobDialect.Git, "**/a/**/b/", "/a", "/x", 300_000)]
    [InlineData(GlobDialect.GitLabCodeOwners, "a/**/b/", "/a", "/x", 300_000)]
    [InlineData(GlobDialect.GitLabCodeOwners, "a/**/b/**/", "/a/", "/x", 300_000)]
    // The path ends with the last segment of the pattern
    [InlineData(GlobDialect.Standard, "**/a/**/c/b", "/a", "/b", 300_000)]
    // The last '**' is stopped by a name that starts with a dot
    [InlineData(GlobDialect.Standard, "**/a/**", "/a", "/.x/b", 300_000)]
    [InlineData(GlobDialect.Standard, "**/a/**/b", "/a", "/.x/b", 1_000_000)]
    [InlineData(GlobDialect.Standard, "**/a/**/*.cs", "/a", "/.x/b.cs", 1_000_000)]
    // The pattern is a single segment for this dialect
    [InlineData(GlobDialect.Posix, "*/a/*.b/*", "/a", "/x", 1_000_000)]
    [InlineData(GlobDialect.Posix, "*/a/*/b/*", "/a", "/x", 1_000_000)]
    public void MatchingTimeIsProportionalToTheLengthOfThePath(GlobDialect dialect, string pattern, string unit, string end, int length)
    {
        // Each of these used to take more than 15 seconds, as the matcher read the rest of the path from each 'a'
        var glob = Glob.Parse(pattern, dialect);
        var path = "src" + string.Concat(Enumerable.Repeat(unit, length / unit.Length)) + end;
        var stopwatch = Stopwatch.StartNew();
        Assert.False(glob.IsMatch(path));
        _ = glob.IsPartialMatch(path);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Matching took {stopwatch.Elapsed}");
    }

    [Theory]
    // A '**' cannot consume a name that starts with a dot, so a later '**' does not make the earlier ones useless:
    // the earlier '**' must consume 'x' for '{.b,x}' to consume '.b'.
    [InlineData("**/x/{.b,x}/**/c", "x/x/.b/c")]
    [InlineData("**/x/{.b,x}/**/c/**/d", "x/x/.b/c/d")]
    [InlineData("**/x/{.b,x}/**", "x/x/.b/c")]
    [InlineData("**/x/{.b,x}/**/c*", "x/x/.b/c")]
    [InlineData("**/x/{.b,x}/**/*.c", "x/x/.b/d.c")]
    public void RecursiveWildcardsRetryTheEarlierOnesWhenALaterOneIsBlockedByALeadingDot(string pattern, string path)
    {
        Assert.True(Glob.Parse(pattern, GlobDialect.Standard).IsMatch(path));
    }

    [Theory]
    [InlineData("{a,ab}", "b")]
    [InlineData("{a,ab}", "abc")]
    [InlineData("{a,ab}c", "abbc")]
    [InlineData("*{a,ab}c", "xabd")]
    public void LiteralSetStillRejectsNonMatchingPaths(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.False(glob.IsMatch(path));
    }

    [Theory]
    // An empty alternative consumes nothing, so the segment requires no particular first character.
    [InlineData("{,a}b", "b")]
    [InlineData("{,a}b", "ab")]
    [InlineData("{a,}b", "b")]
    [InlineData("*{,a}b", "xb")]
    [InlineData("*{,a}b", "xab")]
    [InlineData("x{,a}", "x")]
    [InlineData("x{,a}", "xa")]
    public void LiteralSetWithAnEmptyAlternativeConsumesNothing(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(path));
    }

    [Theory]
    [InlineData("{,a}b", "cb")]
    [InlineData("{,a}b", "aab")]
    [InlineData("x{,a}", "xb")]
    public void LiteralSetWithAnEmptyAlternativeStillRejectsNonMatchingPaths(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.False(glob.IsMatch(path));
    }

    [Theory]
    // Ordinal case-insensitive comparison relates more than two characters to each other: it treats the greek
    // capital sigma, the small sigma and the final small sigma as equal.
    [InlineData("Σ?", "ςx")]
    [InlineData("*Σ?", "aςx")]
    [InlineData("σ", "ς")]
    [InlineData("**/Σ", "a/ς")]
    [InlineData("**/*Σ", "a/bς")]
    [InlineData("a/Σ*", "a/ςb")]
    public void IgnoreCaseMatchesEveryOrdinalCaseInsensitiveEquivalent(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase | GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(path));
    }

    [Theory]
    // The candidate must be tested against the range as written: lowering the bounds of '[@-B]' would drop both
    // '@' and 'A', which the range does contain. '[@-B]' with 'a' covers a range that is not entirely uppercase
    // matching through the uppercase form of the candidate. A range that runs from an uppercase letter to a
    // lowercase one cannot be used here: it spans U+005C, which is a path separator on Windows, and the parser
    // rejects such a range.
    [InlineData("[@-B]", "A")]
    [InlineData("[@-B]", "a")]
    [InlineData("[@-B]", "@")]
    [InlineData("[@-B]", "B")]
    [InlineData("[A-Z]", "a")]
    [InlineData("[a-z]", "A")]
    public void IgnoreCaseRangeKeepsTheCharactersOfTheOriginalRange(string pattern, string path)
    {
        Assert.True(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase | GlobOptions.MatchLeadingDot).IsMatch(path));
        Assert.False(Glob.Parse("[!" + pattern[1..], GlobDialect.Standard, GlobOptions.IgnoreCase | GlobOptions.MatchLeadingDot).IsMatch(path));
    }

    [Theory]
    [InlineData("[@-B]", "C")]
    [InlineData("[@-B]", "c")]
    [InlineData("[@-B]", "?")]
    [InlineData("[A-Z]", "0")]
    public void IgnoreCaseRangeRejectsCharactersOutsideOfTheRange(string pattern, string path)
    {
        Assert.False(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase | GlobOptions.MatchLeadingDot).IsMatch(path));
        Assert.True(Glob.Parse("[!" + pattern[1..], GlobDialect.Standard, GlobOptions.IgnoreCase | GlobOptions.MatchLeadingDot).IsMatch(path));
    }

    [Theory]
    // Ordinal case-insensitive comparison does not fold a non-ASCII character to an ASCII one: the long s (U+017F),
    // the dotless i (U+0131) and the Kelvin sign (U+212A) are not 's', 'i' and 'k'. Ranges must agree with literals
    // and sets.
    [InlineData("S", "\u017F")]
    [InlineData("s", "\u017F")]
    [InlineData("[S]", "\u017F")]
    [InlineData("[rs]", "\u017F")]
    [InlineData("[r-s]", "\u017F")]
    [InlineData("[R-S]", "\u017F")]
    [InlineData("I", "\u0131")]
    [InlineData("[I]", "\u0131")]
    [InlineData("[H-I]", "\u0131")]
    [InlineData("[h-i]", "\u0131")]
    [InlineData("k", "\u212A")]
    [InlineData("[k]", "\u212A")]
    [InlineData("[J-K]", "\u212A")]
    [InlineData("[j-k]", "\u212A")]
    public void IgnoreCaseDoesNotFoldNonAsciiCharactersToAscii(string pattern, string path)
    {
        Assert.False(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase).IsMatch(path));
        if (pattern[0] is '[')
        {
            Assert.True(Glob.Parse("[!" + pattern[1..], GlobDialect.Standard, GlobOptions.IgnoreCase).IsMatch(path));
        }
    }

    [Theory]
    // The final sigma (U+03C2) is equal to both the capital and the small sigma, although neither of them is a case
    // variant of the final sigma. A range of a single character is a set, so the ranges hold two characters.
    [InlineData("[\u03C1-\u03C2]", "\u03C3")]
    [InlineData("[\u03C1-\u03C2]", "\u03A3")]
    [InlineData("[\u03C3-\u03C4]", "\u03C2")]
    [InlineData("[\u03A3-\u03A4]", "\u03C2")]
    // The theta symbol (U+03D1) is equal to the capital theta (U+0398), and so to the small one (U+03B8)
    [InlineData("[\u03D1-\u03D2]", "\u03B8")]
    [InlineData("[\u03B8-\u03B9]", "\u03D1")]
    public void IgnoreCaseRangeMatchesEveryOrdinalCaseInsensitiveEquivalent(string pattern, string path)
    {
        Assert.True(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase).IsMatch(path));
        Assert.False(Glob.Parse("[!" + pattern[1..], GlobDialect.Standard, GlobOptions.IgnoreCase).IsMatch(path));
    }

    [Theory]
    [InlineData("[a-�]", "A", true)]
    [InlineData("[a-�]", "@", false)]
    [InlineData("[b-�]", "A", false)]
    [InlineData("[b-�]", "B", true)]
    [InlineData("[à-�]", "À", true)]
    [InlineData("[á-�]", "À", false)]
    [InlineData("[ς-�]", "Σ", true)]
    [InlineData("[Ā-�]", "ÿ", true)]
    [InlineData("[Ā-�]", "S", false)]
    public void IgnoreCaseWideRangeMatchesTheCaseVariantsOfItsCharacters(string pattern, string path, bool expected)
    {
        Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase).IsMatch(path));
        Assert.Equal(!expected, Glob.Parse("[!" + pattern[1..], GlobDialect.Standard, GlobOptions.IgnoreCase).IsMatch(path));
    }

    [Fact]
    public void IgnoreCaseWideRangesInExpandedBracesAreParsedQuickly()
    {
        // The braces expand into 512 patterns, and the parser used to walk every character of each range of each of
        // them, which took several seconds
        var pattern = string.Concat(Enumerable.Repeat("{a/,b}", 9)) + string.Concat(Enumerable.Repeat("[a-�]", 8));
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase);

        Assert.True(glob.IsMatch("bbbbbbbbbAAAAAAAA"));
        Assert.True(glob.IsMatch("a/a/a/a/a/a/a/a/a/ÉéAaZzΣς"));
        Assert.False(glob.IsMatch("bbbbbbbbbAAAAAAA@"));
    }

    [Theory]
    [InlineData('a', 'z')]
    [InlineData('A', 'Z')]
    [InlineData('R', 'S')]
    [InlineData('j', 'k')]
    [InlineData('\u00C0', '\u00FF')]
    [InlineData('\u0100', '\u017F')]
    [InlineData('\u0391', '\u03A9')]
    [InlineData('\u03B1', '\u03C9')]
    [InlineData('\u03C2', '\u03D1')]
    [InlineData('\u0400', '\u042F')]
    [InlineData('\u2120', '\u2130')]
    public void IgnoreCaseRangeMatchesLikeTheSetOfItsCharacters(char min, char max)
    {
        // A set compares the characters with StringComparison.OrdinalIgnoreCase
        var characters = new string([.. Enumerable.Range(min, max - min + 1).Select(c => (char)c)]);
        var range = Glob.Parse($"[{min}-{max}]", GlobDialect.Standard, GlobOptions.IgnoreCase | GlobOptions.MatchLeadingDot);
        var inverseRange = Glob.Parse($"[!{min}-{max}]", GlobDialect.Standard, GlobOptions.IgnoreCase | GlobOptions.MatchLeadingDot);
        var mismatches = new List<string>();
        for (var c = 0; c <= char.MaxValue; c++)
        {
            var path = ((char)c).ToString();
            if (path is "/" or "\\" || char.IsSurrogate((char)c))
                continue;

            var expected = characters.Contains(path, StringComparison.OrdinalIgnoreCase);
            if (range.IsMatch(path) != expected || inverseRange.IsMatch(path) == expected)
            {
                mismatches.Add($"U+{c:X4}");
            }
        }

        Assert.Empty(mismatches);
    }

    [Theory]
    // A 'char' counter wraps around when a range ends at char.MaxValue, which used to make the parser allocate
    // until it ran out of memory, or read past the end of the array it was filling.
    [InlineData("[￾-￿]", "￿")]
    [InlineData("[￾-￿]x", "￾x")]
    [InlineData("*[￾-￿]", "a￿")]
    [InlineData("**/[￾-￿]/x", "a/￿/x")]
    [InlineData("[￿-￿]", "￿")]
    [InlineData("[￸-￿]", "\uFFFB")]
    public void RangeEndingAtTheLastCharacterIsParsedAndMatched(string pattern, string path)
    {
        Assert.True(Glob.TryParse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot, out var glob));
        Assert.True(glob.IsMatch(path));
    }

    [Theory]
    // git reads '{' and '}' as ordinary characters.
    [InlineData("{a,b}", "{a,b}")]
    [InlineData("{a,b}.cs", "{a,b}.cs")]
    [InlineData("a{b}c", "a{b}c")]
    public void GitDoesNotSupportLiteralSets(string pattern, string path)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Git);
        Assert.True(glob.IsMatch(path));
        Assert.False(glob.IsMatch("a"));
        Assert.False(glob.IsMatch("b"));
    }

    [Theory]
    [InlineData(GlobDialect.Posix)]
    [InlineData(GlobDialect.PosixPath)]
    [InlineData(GlobDialect.Git)]
    public void NamedCharacterClasses(GlobDialect dialect)
    {
        AssertMatch("[[:digit:]]", "5");
        AssertNoMatch("[[:digit:]]", "a");
        AssertMatch("[[:alpha:]]", "a");
        AssertNoMatch("[[:alpha:]]", "5");
        AssertMatch("[[:alnum:]]", "1");
        AssertNoMatch("[[:alnum:]]", "-");
        AssertMatch("[[:space:]]", " ");
        AssertNoMatch("[[:space:]]", "a");
        AssertMatch("[[:blank:]]", "\t");
        AssertNoMatch("[[:blank:]]", "a");
        AssertMatch("[[:cntrl:]]", "\u0001");
        AssertNoMatch("[[:cntrl:]]", "a");
        AssertMatch("[[:upper:]]", "A");
        AssertNoMatch("[[:upper:]]", "a");
        AssertMatch("[[:lower:]]", "a");
        AssertNoMatch("[[:lower:]]", "A");
        AssertMatch("[[:xdigit:]]", "F");
        AssertNoMatch("[[:xdigit:]]", "g");
        AssertMatch("[[:punct:]]", ".");
        AssertNoMatch("[[:punct:]]", "a");
        AssertMatch("[[:graph:]]", "a");
        AssertNoMatch("[[:graph:]]", " ");
        AssertMatch("[[:print:]]", " ");
        AssertNoMatch("[[:print:]]", "\u0001");

        // A negated class, and a class combined with ordinary characters, another class or a wildcard.
        AssertMatch("[![:digit:]]", "a");
        AssertNoMatch("[![:digit:]]", "5");
        AssertMatch("[[:digit:]abc]", "b");
        AssertMatch("[[:digit:]abc]", "5");
        AssertNoMatch("[[:digit:]abc]", "z");
        AssertMatch("[[:upper:][:digit:]]", "A");
        AssertMatch("[[:upper:][:digit:]]", "5");
        AssertNoMatch("[[:upper:][:digit:]]", "a");
        AssertMatch("x[[:digit:]]y", "x5y");
        AssertNoMatch("x[[:digit:]]y", "xay");
        AssertMatch("[[:alpha:]]*", "abc");

        void AssertMatch(string pattern, string path) => Assert.True(Glob.Parse(pattern, dialect).IsMatch(path));
        void AssertNoMatch(string pattern, string path) => Assert.False(Glob.Parse(pattern, dialect).IsMatch(path));
    }

    [Fact]
    public void NamedCharacterClassesAreNotSupportedByTheStandardDialect()
    {
        // The Standard dialect keeps reading '[[:digit:]' as an ordinary bracket expression holding the characters
        // '[', ':', 'd', 'i', 'g', 't' and ']', followed by a literal ']'.
        var glob = Glob.Parse("[[:digit:]]", GlobDialect.Standard);
        Assert.False(glob.IsMatch("5"));
        Assert.True(glob.IsMatch("g]"));
    }

    [Theory]
    // A Posix pattern matches a plain string: it can be empty, and a trailing '/' is part of it.
    [InlineData("*", "")]
    [InlineData("**", "")]
    [InlineData("*", "a")]
    [InlineData("foo/", "foo/")]
    [InlineData("*/", "foo/")]
    [InlineData("foo*", "foo/")]
    public void MatchPosixString(string pattern, string path)
    {
        Assert.True(Glob.Parse(pattern, GlobDialect.Posix).IsMatch(path));
    }

    [Theory]
    [InlineData("?", "")]
    [InlineData("a*", "")]
    [InlineData("*a", "")]
    [InlineData("foo/", "foo")]
    public void DoesNotMatchPosixString(string pattern, string path)
    {
        Assert.False(Glob.Parse(pattern, GlobDialect.Posix).IsMatch(path));
    }

    [Theory]
    [InlineData(GlobDialect.Standard)]
    [InlineData(GlobDialect.PosixPath)]
    public void AnEmptyPathIsNotMatchedByThePathSeparatorAwareDialects(GlobDialect dialect)
    {
        Assert.False(Glob.Parse("*", dialect, GlobOptions.MatchLeadingDot).IsMatch(""));
    }

    [Theory]
    // A gitignore entry ending with a '/' matches the directory itself, at any depth.
    [InlineData("bin/", "", "bin")]
    [InlineData("bin/", "src", "bin")]
    [InlineData("bin/", "src/a/b", "bin")]
    [InlineData("/bin/", "", "bin")]
    public void GitDirectoryPatternMatchesTheDirectoryItself(string pattern, string directory, string filename)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Git);
        Assert.True(glob.IsMatch(directory, filename, PathItemType.Directory));
        Assert.False(glob.IsMatch(directory, filename, PathItemType.File));
    }

    [Theory]
    // The wildcard has to consume the whole path before the trailing directory entry is given a chance to match
    // what is left, which is nothing.
    [InlineData("**/", "", "bin")]
    [InlineData("**/", "src/a", "bin")]
    [InlineData("*/", "", "bin")]
    [InlineData("**/b*/", "src", "bin")]
    public void GitDirectoryPatternWithAWildcardMatchesTheDirectoryItself(string pattern, string directory, string filename)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Git);
        Assert.True(glob.IsMatch(directory, filename, PathItemType.Directory));
    }

    [Theory]
    [InlineData("bin/", "bin", "a.txt")]
    [InlineData("bin/", "bin/nested", "a.txt")]
    [InlineData("bin/", "src/bin", "a.txt")]
    [InlineData("/bin/", "bin", "a.txt")]
    public void GitDirectoryPatternMatchesTheDirectoryContent(string pattern, string directory, string filename)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Git);
        Assert.True(glob.IsMatch(directory, filename, PathItemType.File));
        Assert.True(glob.IsMatch(directory, filename, PathItemType.Directory));
    }

    [Theory]
    [InlineData("bin/", "", "obj")]
    [InlineData("bin/", "", "binary")]
    [InlineData("bin/", "obj", "a.txt")]
    [InlineData("/bin/", "src", "bin")] // anchored to the root
    public void GitDirectoryPatternRejectsOtherPaths(string pattern, string directory, string filename)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Git);
        Assert.False(glob.IsMatch(directory, filename, PathItemType.Directory));
        Assert.False(glob.IsMatch(directory, filename, PathItemType.File));
    }

    [Fact]
    public void GitNegatedDirectoryPatternMatchesTheDirectoryOnly()
    {
        // Excluding a directory excludes its content, but re-including one does not re-include its content.
        var glob = Glob.Parse("!bin/", GlobDialect.Git);

        Assert.True(glob.IsMatch("", "bin", PathItemType.Directory));
        Assert.True(glob.IsMatch("src", "bin", PathItemType.Directory));
        Assert.False(glob.IsMatch("bin", "keep.txt", PathItemType.File));
        Assert.False(glob.IsMatch("bin", "nested", PathItemType.Directory));
    }

    [Fact]
    public void EnumerateFileSystemEntries_GitDirectoryPattern()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("bin/a.txt");
        directory.CreateEmptyFile("src/bin/b.txt");
        directory.CreateEmptyFile("src/c.txt");

        AssertEnumerateFileSystemEntries(directory, Glob.Parse("bin/", GlobDialect.Git), ["bin", "bin/a.txt", "src/bin", "src/bin/b.txt"]);
    }

    [Theory]
    // A folder is only worth visiting when a pattern segment is left to match the file name below it.
    [InlineData("src/*.txt", "src2")]
    [InlineData("src/*.txt", "srcx/a")]
    [InlineData("src/*.txt", "src/archive.txt")]
    [InlineData("src/*.txt", "src/archive.txt/nested")]
    [InlineData("src/a/*.txt", "src/ab")]
    [InlineData("?/a.txt", "ab")]
    public void ShouldNotRecurseIntoAFolderThatCannotContainAMatch(string pattern, string folderPath)
    {
        Assert.False(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot).IsPartialMatch(folderPath));
        Assert.False(Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot | GlobOptions.IgnoreCase).IsPartialMatch(folderPath));
    }

    [Fact]
    public void EnumerateFiles_DoesNotVisitFoldersThatCannotContainAMatch()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("src/a.txt");
        directory.CreateEmptyFile("src2/b.txt");
        directory.CreateEmptyFile("src/archive.txt/c.txt");

        using var enumerator = new RecordingGlobFileSystemEnumerator(Glob.Parse("src/*.txt", GlobDialect.Standard), directory.FullPath);

        var files = new List<string>();
        while (enumerator.MoveNext())
        {
            files.Add(MakeRelative(enumerator.Current, directory));
        }

        Assert.Equal(["src/a.txt"], files.Order(StringComparer.Ordinal).ToList());
        Assert.Equal(["src"], enumerator.RecursedDirectories.Select(path => MakeRelative(path, directory)).Order(StringComparer.Ordinal).ToList());
    }

    private static string MakeRelative(string path, TemporaryDirectory directory)
    {
        return FullPath.FromPath(path).MakePathRelativeTo(directory.FullPath).Replace('\\', '/');
    }

    private sealed class RecordingGlobFileSystemEnumerator : GlobFileSystemEnumerator<string>
    {
        public RecordingGlobFileSystemEnumerator(IGlobEvaluatable glob, string directory)
            : base(glob, directory, new EnumerationOptions { RecurseSubdirectories = true })
        {
        }

        public List<string> RecursedDirectories { get; } = [];

        protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry)
        {
            var result = base.ShouldRecurseIntoEntry(ref entry);
            if (result)
            {
                RecursedDirectories.Add(entry.ToFullPath());
            }

            return result;
        }

        protected override string TransformEntry(ref FileSystemEntry entry) => entry.ToFullPath();
    }

    [Fact]
    public void DocumentationExample_EscapeText()
    {
        #region Glob_EscapeText
        // Build a pattern from a folder name that holds special characters
        var pattern = Glob.Escape("Reports [2024]", GlobDialect.Standard) + "/**/*.pdf";
        Assert.Equal(@"Reports \[2024]/**/*.pdf", pattern);

        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        Assert.True(glob.IsMatch("Reports [2024]/Q1/summary.pdf"));
        Assert.False(glob.IsMatch("Reports 2/Q1/summary.pdf"));

        // Each dialect has its own escaping rules
        Assert.Equal("100%25 done.txt", Glob.Escape("100% done.txt", GlobDialect.MSBuild));
        Assert.Equal(@"\#notes.txt", Glob.Escape("#notes.txt", GlobDialect.Git));
        #endregion
    }

    public static TheoryData<string, GlobDialect> EscapeRoundTripData()
    {
        string[] texts =
        [
            "a",
            "a*b",
            "a?b",
            "a**b",
            "[abc]",
            "[!abc]",
            "a]b",
            "{a,b}",
            "a}b",
            "a,b",
            "!important",
            "a!b",
            "#comment",
            "a#b",
            " leading space",
            "trailing space ",
            "two trailing spaces  ",
            "100%",
            "100%25",
            "a;b$(c)@'d'",
            "a^b",
            "-",
            "é",
            "a\tb",
            "dir/file*.txt",
            "dir/[x]/f?.txt",
            "a/b/c",
            ".hidden",
            "dir/.hidden/file",
            "*.*",
            "**",
            "a/**/b",
        ];

        var data = new TheoryData<string, GlobDialect>();
        foreach (var text in texts)
        {
            foreach (var dialect in Enum.GetValues<GlobDialect>())
            {
                data.Add(text, dialect);
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            // '\' is an ordinary character of a file name outside Windows. MSBuild reads it as a separator, even escaped.
            foreach (var dialect in Enum.GetValues<GlobDialect>().Where(dialect => dialect is not GlobDialect.MSBuild))
            {
                data.Add(@"a\b", dialect);
                data.Add(@"dir/a\*b", dialect);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EscapeRoundTripData))]
    public void Escape_RoundTrip(string text, GlobDialect dialect)
    {
        var pattern = Glob.Escape(text, dialect);
        Assert.Equal(pattern, Glob.Escape(text.AsSpan(), dialect));

        var glob = Glob.Parse(pattern, dialect);
        Assert.Equal(GlobMode.Include, glob.Mode);
        Assert.True(glob.IsMatch(text), $"'{pattern}' does not match '{text}'");
        Assert.False(glob.IsMatch(text + "z"), $"'{pattern}' matches '{text}z'");
        Assert.False(glob.IsMatch("z" + text), $"'{pattern}' matches 'z{text}'");

        if (dialect is GlobDialect.Git)
        {
            // The pattern can be written in a .gitignore file, which drops trailing spaces and comments
            Assert.True(GlobCollection.ParseGitIgnore(pattern).IsMatch(text), $"The gitignore entry '{pattern}' does not match '{text}'");
        }
    }

    [Theory]
    [InlineData(".", GlobDialect.Standard, @"\.")]
    [InlineData("..", GlobDialect.Standard, @"\..")]
    [InlineData("a/../b", GlobDialect.Standard, @"a/\../b")]
    [InlineData("a/./b", GlobDialect.MSBuild, "a/%2E/b")]
    [InlineData("..", GlobDialect.Git, "..")]
    [InlineData("a/b", GlobDialect.Posix, "a/b")]
    [InlineData("a*/b", GlobDialect.PosixPath, @"a\*/b")]
    [InlineData("{a}", GlobDialect.Git, "{a}")]
    [InlineData("{a}", GlobDialect.Standard, @"\{a}")]
    [InlineData("a b ", GlobDialect.Git, @"a b\ ")]
    [InlineData("!a", GlobDialect.Posix, "!a")]
    [InlineData("", GlobDialect.Standard, "")]
    public void Escape(string text, GlobDialect dialect, string expected)
    {
        Assert.Equal(expected, Glob.Escape(text, dialect));
    }

    [Fact]
    public void Escape_KeepsPathSeparators()
    {
        Assert.Equal("a/b", Glob.Escape("a/b", GlobDialect.Standard));
        Assert.Equal("a/b", Glob.Escape("a/b", GlobDialect.Posix));

        // MSBuild reads both '/' and '\' as separators
        Assert.Equal(@"a/b\c", Glob.Escape(@"a/b\c", GlobDialect.MSBuild));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("a/b", Glob.Escape(@"a\b", GlobDialect.Standard));
        }
        else
        {
            Assert.Equal(@"a\\b", Glob.Escape(@"a\b", GlobDialect.Standard));
        }
    }

    [Fact]
    public void DocumentationExample_TrySplitBasePath()
    {
        #region Glob_TrySplitBasePath
        var glob = Glob.Parse("src/app/**/*.cs", GlobDialect.Standard);
        Assert.True(glob.TrySplitBasePath(out var basePath, out var relativeGlob));
        Assert.Equal("src/app", basePath);
        Assert.Equal("**/*.cs", relativeGlob.ToString());
        Assert.True(relativeGlob.IsMatch("Models/User.cs"));

        // MSBuild resolves a leading '..' against the directory
        Assert.True(Glob.Parse("../shared/*.cs", GlobDialect.MSBuild).TrySplitBasePath(out basePath, out _));
        Assert.Equal("../shared", basePath);

        // The pattern starts with a wildcard
        Assert.False(Glob.Parse("**/*.cs", GlobDialect.Standard).TrySplitBasePath(out _, out _));
        #endregion
    }

    [Theory]
    [InlineData("src/*.cs", GlobDialect.Standard, GlobOptions.None, "src", "*.cs")]
    [InlineData("src/app/**/*.cs", GlobDialect.Standard, GlobOptions.None, "src/app", "**/*.cs")]
    [InlineData("src/a*/b/*.cs", GlobDialect.Standard, GlobOptions.None, "src", "a*/b/*.cs")]
    [InlineData("src/file.cs", GlobDialect.Standard, GlobOptions.None, "src", "file.cs")]
    [InlineData("src/**", GlobDialect.Standard, GlobOptions.None, "src", "**")]
    [InlineData("src/bin/", GlobDialect.Standard, GlobOptions.None, "src", "bin/")]
    [InlineData("src/.vscode/*.json", GlobDialect.Standard, GlobOptions.None, "src/.vscode", "*.json")]
    [InlineData("2024/*.log", GlobDialect.Standard, GlobOptions.IgnoreCase, "2024", "*.log")]
    [InlineData("2024/logs/*.log", GlobDialect.Standard, GlobOptions.IgnoreCase, "2024", "logs/*.log")]
    [InlineData(@"a\*b/c/*.txt", GlobDialect.Standard, GlobOptions.None, "a*b/c", "*.txt")]
    [InlineData("/usr/src/*.cs", GlobDialect.Standard, GlobOptions.None, "/usr/src", "*.cs")]
    [InlineData("/*.cs", GlobDialect.Standard, GlobOptions.None, "/", "*.cs")]
    [InlineData("../shared/*.cs", GlobDialect.MSBuild, GlobOptions.None, "../shared", "*.cs")]
    [InlineData("../../shared/src/*.cs", GlobDialect.MSBuild, GlobOptions.None, "../../shared/src", "*.cs")]
    [InlineData(@"src\app\*.cs", GlobDialect.MSBuild, GlobOptions.None, "src/app", "*.cs")]
    [InlineData("/usr/src/*.cs", GlobDialect.MSBuild, GlobOptions.None, "/usr/src", "*.cs")]
    [InlineData("/*.cs", GlobDialect.MSBuild, GlobOptions.None, "/", "*.cs")]
    [InlineData("/usr/src/*.c", GlobDialect.PosixPath, GlobOptions.None, "/usr/src", "*.c")]
    [InlineData("a//b/*.c", GlobDialect.PosixPath, GlobOptions.None, "a", "/b/*.c")]
    [InlineData("//server/share/*.c", GlobDialect.PosixPath, GlobOptions.None, "//server/share", "*.c")]
    [InlineData("/src/*.cs", GlobDialect.Git, GlobOptions.None, "src", "/*.cs")]
    [InlineData("src/app/Program.cs", GlobDialect.Git, GlobOptions.None, "src/app", "/Program.cs")]
    [InlineData("/a/b/", GlobDialect.Git, GlobOptions.None, "a", "/b/")]
    public void TrySplitBasePath(string pattern, GlobDialect dialect, GlobOptions options, string expectedBasePath, string expectedRelativePattern)
    {
        var glob = Glob.Parse(pattern, dialect, options);
        Assert.True(glob.TrySplitBasePath(out var basePath, out var relativeGlob));
        Assert.Equal(expectedBasePath, basePath);
        Assert.Equal(expectedRelativePattern, relativeGlob.ToString());
        Assert.Equal(glob.Mode, relativeGlob.Mode);
    }

    [Theory]
    [InlineData("*.cs", GlobDialect.Standard, GlobOptions.None)]
    [InlineData("file.cs", GlobDialect.Standard, GlobOptions.None)]
    [InlineData("**/src/*.cs", GlobDialect.Standard, GlobOptions.None)]
    [InlineData("{a,b}/*.cs", GlobDialect.Standard, GlobOptions.None)]
    [InlineData("src/*.cs", GlobDialect.Standard, GlobOptions.IgnoreCase)]
    [InlineData(@"\../*.cs", GlobDialect.Standard, GlobOptions.None)]
    [InlineData("src/*", GlobDialect.Posix, GlobOptions.None)]
    [InlineData("src/", GlobDialect.Git, GlobOptions.None)]
    [InlineData("*.log", GlobDialect.Git, GlobOptions.None)]
    [InlineData("/src/", GlobDialect.Git, GlobOptions.None)]
    [InlineData("/../x", GlobDialect.Git, GlobOptions.None)]
    [InlineData("*.cs", GlobDialect.MSBuild, GlobOptions.None)]
    public void TrySplitBasePath_NoBasePath(string pattern, GlobDialect dialect, GlobOptions options)
    {
        var glob = Glob.Parse(pattern, dialect, options);
        Assert.False(glob.TrySplitBasePath(out var basePath, out var relativeGlob));
        Assert.Null(basePath);
        Assert.Null(relativeGlob);
    }

    [Theory]
    [InlineData("src/app/**/*.cs", GlobDialect.Standard, "src/app/Models/User.cs", true)]
    [InlineData("src/app/**/*.cs", GlobDialect.Standard, "src/app/Program.cs", true)]
    [InlineData("src/app/**/*.cs", GlobDialect.Standard, "src/Program.cs", false)]
    [InlineData("/a/b/", GlobDialect.Git, "a/b/", true)]
    [InlineData("/a/b/", GlobDialect.Git, "a/b/c.txt", true)]
    [InlineData("../shared/*.cs", GlobDialect.MSBuild, "../shared/a.cs", true)]
    public void TrySplitBasePath_RelativeGlobMatchesSamePaths(string pattern, GlobDialect dialect, string path, bool expected)
    {
        var glob = Glob.Parse(pattern, dialect);
        Assert.True(glob.TrySplitBasePath(out var basePath, out var relativeGlob));
        Assert.Equal(expected, glob.IsMatch(path));

        var prefix = basePath + "/";
        if (path.StartsWith(prefix, StringComparison.Ordinal))
        {
            Assert.Equal(expected, relativeGlob.IsMatch(path[prefix.Length..]));
        }
    }

    [Fact]
    public void EnumerateFiles_DoesNotReturnDirectories()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("a.log");
        directory.CreateDirectory("docs");
        directory.CreateEmptyFile("logs/a");
        directory.CreateEmptyFile("logs/important/b");

        AssertEnumerateFiles(directory, Glob.Parse("*", GlobDialect.Posix), ["a.log", "logs/a", "logs/important/b"]);
        AssertEnumerateFiles(directory, Glob.Parse("logs/", GlobDialect.Git), ["logs/a", "logs/important/b"]);
        AssertEnumerateFiles(directory, Glob.Parse("*", GlobDialect.Git), ["a.log", "logs/a", "logs/important/b"]);

        // The directories are still returned with the files by EnumerateFileSystemEntries
        AssertEnumerateFileSystemEntries(directory, Glob.Parse("logs/", GlobDialect.Git), ["logs", "logs/a", "logs/important", "logs/important/b"]);
    }

    [Fact]
    public void EnumerateFiles_GitIgnore_DoesNotReturnDirectories()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("build/out.dll");
        directory.CreateEmptyFile("src/build/obj.dll");
        directory.CreateEmptyFile("q/tmp/file.txt");
        directory.CreateEmptyFile("src/Program.cs");
        directory.CreateDirectory("empty/tmp");

        var gitIgnore = GlobCollection.ParseGitIgnore("build/\n**/tmp\n");
        AssertEnumerateFiles(directory, gitIgnore, ["build/out.dll", "q/tmp/file.txt", "src/build/obj.dll"]);
        AssertEnumerateFileSystemEntries(directory, gitIgnore, ["build", "build/out.dll", "empty/tmp", "q/tmp", "q/tmp/file.txt", "src/build", "src/build/obj.dll"]);
    }

    [Fact]
    public void DocumentationExample_EnumerateFilesRelativePaths()
    {
        #region Glob_EnumerateFilesRelativePaths
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateEmptyFile("src/App/Program.cs");
        rootDirectory.CreateEmptyFile("src/Lib/Helper.cs");

        // Return the paths relative to the enumerated directory, as the pattern matches them
        var glob = Glob.Parse("src/**/*.cs", GlobDialect.Standard);
        var files = glob.EnumerateFiles(rootDirectory.FullPath, GlobPathFormat.RelativePath).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(
            [
                Path.Combine("src", "App", "Program.cs"),
                Path.Combine("src", "Lib", "Helper.cs"),
            ],
            files);
        #endregion
    }

    [Fact]
    public void DocumentationExample_EnumerateFileInfos()
    {
        #region Glob_EnumerateFileInfos
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile("logs/app.log", "started");
        rootDirectory.CreateTextFile("logs/error.log", "");

        // The FileInfo objects are filled during the enumeration: reading Length does not access the disk again
        var glob = Glob.Parse("logs/*.log", GlobDialect.Standard);
        var nonEmptyFiles = glob.EnumerateFileInfos(rootDirectory.FullPath)
            .Where(file => file.Length > 0)
            .Select(file => file.Name)
            .ToList();

        Assert.Equal(["app.log"], nonEmptyFiles);
        #endregion
    }

    [Fact]
    public void DocumentationExample_EnumerateFilesParentDirectory()
    {
        #region Glob_EnumerateFilesParentDirectory
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateEmptyFile("shared/Helper.cs");
        rootDirectory.CreateEmptyFile("app/Program.cs");
        var projectDirectory = Path.Combine(rootDirectory.FullPath, "app");

        // The enumeration starts at the base path of the pattern, which can be outside the directory
        var glob = Glob.Parse("../shared/*.cs", GlobDialect.MSBuild);
        Assert.Equal([Path.Combine(rootDirectory.FullPath, "shared", "Helper.cs")], glob.EnumerateFiles(projectDirectory).ToList());
        Assert.Equal([Path.Combine("..", "shared", "Helper.cs")], glob.EnumerateFiles(projectDirectory, GlobPathFormat.RelativePath).ToList());
        #endregion
    }

    [Fact]
    public void EnumerateFileSystemInfos()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("src/a.txt", "abc");
        directory.CreateDirectory("src/sub");

        var glob = Glob.Parse("src/*", GlobDialect.Git);
        var items = glob.EnumerateFileSystemInfos(directory.FullPath).OrderBy(item => item.Name, StringComparer.Ordinal).ToList();
        Assert.Collection(items,
            item =>
            {
                var file = Assert.IsType<FileInfo>(item);
                Assert.Equal(Path.Combine(directory.FullPath, "src", "a.txt"), file.FullName);
                Assert.Equal(3, file.Length);
            },
            item => Assert.Equal(Path.Combine(directory.FullPath, "src", "sub"), Assert.IsType<DirectoryInfo>(item).FullName));

        Assert.Equal(["a.txt"], glob.EnumerateFileInfos(directory.FullPath).Select(file => file.Name).ToList());
    }

    [Fact]
    public void EnumerateFileSystemEntries_RelativePaths()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("a.txt");
        directory.CreateEmptyFile("src/b.txt");

        var glob = Glob.Parse("**/*", GlobDialect.Git);
        var items = glob.EnumerateFileSystemEntries(directory.FullPath, GlobPathFormat.RelativePath).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["a.txt", "src", Path.Combine("src", "b.txt")], items);
    }

    [Fact]
    public void EnumerateFiles_InvalidPathFormat()
    {
        var glob = Glob.Parse("*", GlobDialect.Standard);
        Assert.Throws<ArgumentOutOfRangeException>("pathFormat", () => glob.EnumerateFiles(".", (GlobPathFormat)42));
    }

    [Fact]
    public void EnumerateFiles_AbsolutePattern()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("shared/a.cs");
        directory.CreateEmptyFile("shared/sub/b.cs");
        directory.CreateDirectory("project");

        var sharedDirectory = Path.Combine(directory.FullPath, "shared").Replace('\\', '/');
        var glob = Glob.Parse(sharedDirectory + "/**/*.cs", GlobDialect.MSBuild);
        var files = glob.EnumerateFiles(Path.Combine(directory.FullPath, "project")).Order(StringComparer.Ordinal).ToList();
        Assert.Equal([Path.Combine(directory.FullPath, "shared", "a.cs"), Path.Combine(directory.FullPath, "shared", "sub", "b.cs")], files);
    }

    [Fact]
    public void EnumerateFiles_StandardAbsolutePattern()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("shared/a.cs");
        directory.CreateEmptyFile("shared/sub/b.cs");
        directory.CreateDirectory("project");

        // A Windows path such as "C:/" is not an absolute pattern: only a leading separator is
        var sharedDirectory = Path.Combine(directory.FullPath, "shared").Replace('\\', '/');
        global::Xunit.Assert.SkipUnless(sharedDirectory.StartsWith("/", StringComparison.Ordinal), "The temporary directory is not rooted at '/'");

        var glob = Glob.Parse(sharedDirectory + "/**/*.cs", GlobDialect.Standard);
        var files = glob.EnumerateFiles(Path.Combine(directory.FullPath, "project")).Order(StringComparer.Ordinal).ToList();
        Assert.Equal([Path.Combine(directory.FullPath, "shared", "a.cs"), Path.Combine(directory.FullPath, "shared", "sub", "b.cs")], files);
    }

    [Fact]
    public void EnumerateFiles_MissingBaseDirectory()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("file");

        Assert.Empty(Glob.Parse("missing/*.cs", GlobDialect.Standard).EnumerateFiles(directory.FullPath));
        Assert.Empty(Glob.Parse("file/*.cs", GlobDialect.Standard).EnumerateFiles(directory.FullPath));
        Assert.Empty(Glob.Parse("../missing/*.cs", GlobDialect.MSBuild).EnumerateFiles(directory.FullPath));

        // Enumerating a directory that does not exist throws, as it always did
        var missingDirectory = Path.Combine(directory.FullPath, "missing");
        Assert.Throws<DirectoryNotFoundException>(() => Glob.Parse("src/*.cs", GlobDialect.Standard).EnumerateFiles(missingDirectory).ToList());
        Assert.Throws<DirectoryNotFoundException>(() => Glob.Parse("*.cs", GlobDialect.Standard).EnumerateFiles(missingDirectory).ToList());
    }

    [Fact]
    public void EnumerateFiles_BaseDirectory_KeepsMaxRecursionDepth()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("logs/app.log");
        directory.CreateEmptyFile("logs/2024/app.log");
        directory.CreateEmptyFile("logs/2024/01/app.log");

        var glob = Glob.Parse("logs/**/*.log", GlobDialect.Standard);
        AssertEnumerateFiles(directory, glob, ["logs/2024/01/app.log", "logs/2024/app.log", "logs/app.log"]);
        AssertEnumerateFiles(directory, glob, ["logs/app.log"], new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1 });
        AssertEnumerateFiles(directory, glob, ["logs/2024/app.log", "logs/app.log"], new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 });
        AssertEnumerateFiles(directory, glob, [], new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 0 });
        AssertEnumerateFiles(directory, glob, [], new EnumerationOptions { RecurseSubdirectories = false });
    }

    public static TheoryData<string, GlobDialect, GlobOptions> EnumerationParityData()
    {
        return new TheoryData<string, GlobDialect, GlobOptions>
        {
            { "src/*.cs", GlobDialect.Standard, GlobOptions.None },
            { "src/**/*.cs", GlobDialect.Standard, GlobOptions.None },
            { "src/**", GlobDialect.Standard, GlobOptions.None },
            { "src/sub/", GlobDialect.Standard, GlobOptions.None },
            { "src/*/", GlobDialect.Standard, GlobOptions.None },
            { "src/sub/deep/*.cs", GlobDialect.Standard, GlobOptions.None },
            { "src/sub/deep/d.cs", GlobDialect.Standard, GlobOptions.None },
            { "src/.cfg/*.json", GlobDialect.Standard, GlobOptions.None },
            { ".cfg/*.json", GlobDialect.Standard, GlobOptions.None },
            { ".cfg/*.json", GlobDialect.Standard, GlobOptions.MatchLeadingDot },
            { "SRC/**/*.cs", GlobDialect.Standard, GlobOptions.IgnoreCase },
            { "docs/*.md", GlobDialect.Standard, GlobOptions.IgnoreCase },
            { "Docs/*.md", GlobDialect.Standard, GlobOptions.None },
            { "notadir/*", GlobDialect.Standard, GlobOptions.None },
            { "missing/*.cs", GlobDialect.Standard, GlobOptions.None },
            { "logs/2024/", GlobDialect.Standard, GlobOptions.None },
            { "logs/**/*.log", GlobDialect.Standard, GlobOptions.None },
            { "**/*.cs", GlobDialect.Standard, GlobOptions.None },
            { @"weird \[x]/*.txt", GlobDialect.Standard, GlobOptions.None },
            { "/src/sub/", GlobDialect.Git, GlobOptions.None },
            { "/src/sub", GlobDialect.Git, GlobOptions.None },
            { "logs/", GlobDialect.Git, GlobOptions.None },
            { "/logs/2024/*.log", GlobDialect.Git, GlobOptions.None },
            { "src/sub/deep/d.cs", GlobDialect.Git, GlobOptions.None },
            { "/src/*.cs", GlobDialect.Git, GlobOptions.None },
            { "/src/**", GlobDialect.Git, GlobOptions.None },
            { "src/**/*.cs", GlobDialect.MSBuild, GlobOptions.None },
            { @"src\sub\*.cs", GlobDialect.MSBuild, GlobOptions.None },
            { "100%25/*.txt", GlobDialect.MSBuild, GlobOptions.None },
            { "src/*.*", GlobDialect.MSBuild, GlobOptions.None },
            { "src/*.cs", GlobDialect.PosixPath, GlobOptions.None },
            { "src/sub/*", GlobDialect.PosixPath, GlobOptions.None },
            { "src/*", GlobDialect.Posix, GlobOptions.None },
        };
    }

    [Theory]
    [MemberData(nameof(EnumerationParityData))]
    public void Enumerate_ReturnsSameEntriesAsFullTraversal(string pattern, GlobDialect dialect, GlobOptions options)
    {
        using var directory = CreateEnumerationFixture();
        var glob = Glob.Parse(pattern, dialect, options);
        AssertSameEntriesAsFullTraversal(directory, glob);
    }

    [Fact]
    public void Enumerate_GlobCollection_ReturnsSameEntriesAsFullTraversal()
    {
        using var directory = CreateEnumerationFixture();
        AssertSameEntriesAsFullTraversal(directory, new GlobCollection(
            Glob.Parse("src/**/*.cs", GlobDialect.Standard),
            Glob.Parse("logs/*.log", GlobDialect.Standard),
            Glob.Parse("!src/sub/deep/**", GlobDialect.Standard)));

        AssertSameEntriesAsFullTraversal(directory, new GlobCollection(
            Glob.Parse("src/**/*.cs", GlobDialect.Standard),
            Glob.Parse("src/sub/*.cs", GlobDialect.Standard),
            Glob.Parse("missing/*.cs", GlobDialect.Standard)));

        AssertSameEntriesAsFullTraversal(directory, new GlobCollection(
            Glob.Parse("src/*.cs", GlobDialect.Standard),
            Glob.Parse("**/*.md", GlobDialect.Standard, GlobOptions.IgnoreCase)));

        AssertSameEntriesAsFullTraversal(directory, new GlobCollection(
            Glob.Parse("logs/**/*.log", GlobDialect.Standard),
            new GlobCollection(Glob.Parse("src/*.txt", GlobDialect.Standard))));

        AssertSameEntriesAsFullTraversal(directory, GlobCollection.ParseGitIgnore("/src/sub/\n/logs/2024/\n!/logs/2024/app.log\n/src/*.txt\n"));
    }

    [Fact]
    public void Enumerate_GlobCollection_ParentDirectory()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("shared/a.cs");
        directory.CreateEmptyFile("shared/b.txt");
        directory.CreateEmptyFile("app/Program.cs");
        directory.CreateEmptyFile("app/src/Helper.cs");
        var projectDirectory = Path.Combine(directory.FullPath, "app");

        var globs = new GlobCollection(
            Glob.Parse("**/*.cs", GlobDialect.MSBuild),
            Glob.Parse("../shared/*.cs", GlobDialect.MSBuild),
            Glob.Parse("!src/**", GlobDialect.Standard));

        Assert.Equal(
            [Path.Combine("..", "shared", "a.cs"), "Program.cs"],
            globs.EnumerateFiles(projectDirectory, GlobPathFormat.RelativePath).Order(StringComparer.Ordinal).ToList());
    }

    [Fact]
    public void Enumerate_GlobCollection_OverlappingBaseDirectories_ReturnsEachEntryOnce()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("app/src/a.cs");
        var projectDirectory = Path.Combine(directory.FullPath, "app");

        // Both patterns lead to the same directory
        var globs = new GlobCollection(
            Glob.Parse("src/*.cs", GlobDialect.MSBuild),
            Glob.Parse("../app/src/*.cs", GlobDialect.MSBuild));

        Assert.Equal([Path.Combine(directory.FullPath, "app", "src", "a.cs")], globs.EnumerateFiles(projectDirectory).ToList());
    }

    private static TemporaryDirectory CreateEnumerationFixture()
    {
        var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("a.txt");
        directory.CreateEmptyFile(".hidden.txt");
        directory.CreateEmptyFile("src/a.cs");
        directory.CreateEmptyFile("src/b.txt");
        directory.CreateEmptyFile("src/sub/c.cs");
        directory.CreateEmptyFile("src/sub/deep/d.cs");
        directory.CreateEmptyFile("src/.cfg/e.json");
        directory.CreateEmptyFile(".cfg/f.json");
        directory.CreateEmptyFile("Docs/readme.md");
        directory.CreateEmptyFile("logs/app.log");
        directory.CreateEmptyFile("logs/2024/app.log");
        directory.CreateEmptyFile("logs/2024/01/app.log");
        directory.CreateEmptyFile("notadir");
        directory.CreateEmptyFile("weird [x]/y.txt");
        directory.CreateEmptyFile("100%/z.txt");
        return directory;
    }

    private static void AssertSameEntriesAsFullTraversal(TemporaryDirectory directory, IGlobEvaluatable glob)
    {
        EnumerationOptions?[] optionsList =
        [
            null,
            new EnumerationOptions(),
            new EnumerationOptions { RecurseSubdirectories = true },
            new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1 },
            new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 },
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None },
            new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, AttributesToSkip = FileAttributes.None },
        ];

        foreach (var options in optionsList)
        {
            // The enumerator walks the whole tree from the directory, which is how EnumerateFiles used to work
            var referenceOptions = options ?? GetDefaultEnumerationOptions(glob);
            var expectedEntries = new List<string>();
            using (var enumerator = new GlobFileSystemEnumerator(glob, directory.FullPath, referenceOptions))
            {
                while (enumerator.MoveNext())
                {
                    expectedEntries.Add(enumerator.Current);
                }
            }

            expectedEntries.Sort(StringComparer.Ordinal);
            var expectedFiles = expectedEntries.Where(path => !Directory.Exists(path)).ToList();
            var expectedRelativeEntries = expectedEntries.Select(path => Path.GetRelativePath(directory.FullPath, path)).ToList();

            var message = $"Options: {(options is null ? "default" : $"Recurse={options.RecurseSubdirectories} Depth={options.MaxRecursionDepth} Skip={options.AttributesToSkip}")}";
            Assert.Equal(expectedEntries, glob.EnumerateFileSystemEntries(directory.FullPath, options).Order(StringComparer.Ordinal).ToList(), "EnumerateFileSystemEntries. " + message);
            Assert.Equal(expectedFiles, glob.EnumerateFiles(directory.FullPath, options).Order(StringComparer.Ordinal).ToList(), "EnumerateFiles. " + message);
            Assert.Equal(expectedRelativeEntries, glob.EnumerateFileSystemEntries(directory.FullPath, GlobPathFormat.RelativePath, options).Order(StringComparer.Ordinal).ToList(), "EnumerateFileSystemEntries(RelativePath). " + message);
            Assert.Equal(expectedFiles, glob.EnumerateFileInfos(directory.FullPath, options).Select(file => file.FullName).Order(StringComparer.Ordinal).ToList(), "EnumerateFileInfos. " + message);
            Assert.Equal(expectedEntries, glob.EnumerateFileSystemInfos(directory.FullPath, options).Select(file => file.FullName).Order(StringComparer.Ordinal).ToList(), "EnumerateFileSystemInfos. " + message);
        }

        static EnumerationOptions GetDefaultEnumerationOptions(IGlobEvaluatable glob)
        {
            var matchLeadingDot = glob is Glob { MatchLeadingDot: true } or GlobCollection { MatchLeadingDot: true };
            return new EnumerationOptions
            {
                RecurseSubdirectories = glob.TraverseDirectories,
                AttributesToSkip = matchLeadingDot ? FileAttributes.None : FileAttributes.Hidden | FileAttributes.System,
            };
        }
    }

    private static void AssertEnumerateFiles(TemporaryDirectory directory, IGlobEvaluatable glob, string[] expectedResult, EnumerationOptions? options = null)
    {
        var items = glob.EnumerateFiles(directory.FullPath, options)
            .AsEnumerable()
            .Select(path => FullPath.FromPath(path).MakePathRelativeTo(directory.FullPath).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expectedResult, items);
    }

    private static void AssertEnumerateFileSystemEntries(TemporaryDirectory directory, IGlobEvaluatable glob, string[] expectedResult)
    {
        var items = glob.EnumerateFileSystemEntries(directory.FullPath)
            .AsEnumerable()
            .Select(path => FullPath.FromPath(path).MakePathRelativeTo(directory.FullPath).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expectedResult, items);
    }

    [Theory]
    [InlineData(@"**/*\\a", GlobDialect.Standard)]
    [InlineData(@"**/*\\a", GlobDialect.Git)]
    [InlineData(@"*\\a", GlobDialect.Git)]
    [InlineData(@"**/*\\a*", GlobDialect.Standard)]
    [InlineData(@"*\\a/", GlobDialect.Git)]
    public void EscapedBackslash_DoesNotMatchASeparator(string pattern, GlobDialect dialect)
    {
        foreach (var options in (GlobOptions[])[GlobOptions.None, GlobOptions.MatchLeadingDot, GlobOptions.IgnoreCase])
        {
            // On Windows, the path has two segments. Elsewhere, it is a name that holds a '\'.
            var glob = Glob.Parse(pattern, dialect, options);
            var itemType = pattern[^1] is '/' ? PathItemType.Directory : PathItemType.File;
            Assert.Equal(!OperatingSystem.IsWindows(), glob.IsMatch(@"x\a", [], itemType));
            Assert.False(glob.IsMatch("x/a", [], itemType));
        }
    }

    [Fact]
    public void LongAlternations_DoNotOverflowTheStack()
    {
        const int Count = 20_000;
        var path = new string('a', Count);

        Assert.True(Glob.Parse(string.Concat(Enumerable.Repeat("{a,b}", Count)), GlobDialect.Standard).IsMatch(path));
        Assert.False(Glob.Parse(string.Concat(Enumerable.Repeat("{a,b}", Count)), GlobDialect.Standard).IsMatch(path + "a"));
        Assert.True(Glob.Parse("{x,a}" + string.Concat(Enumerable.Repeat("*a", 2_000)), GlobDialect.Standard).IsMatch(path));
    }

    [Fact]
    public void ManyAlternativesAndALongPath_DoNotThrow()
    {
        // The number of (instruction, position) pairs does not fit in an int
        var glob = Glob.Parse("*{" + string.Join(',', Enumerable.Range(0, 40_000).Select(i => "a" + i.ToString(CultureInfo.InvariantCulture))) + "}*c", GlobDialect.Standard);
        Assert.True(glob.IsMatch("a39999" + new string('b', 1_000) + "c"));
        Assert.False(glob.IsMatch(new string('b', 1_000) + "c"));
    }

    [Theory]
    [InlineData("**/*.cs", ".git", false)]
    [InlineData("**/*.cs", "a/.git", false)]
    [InlineData("**/*.cs", "a/b/.git/c", false)]
    [InlineData("**/*.cs", "a/b", true)]
    [InlineData("a/**/b/**/*.cs", "a/.git", false)]
    [InlineData("a/**/b/**/*.cs", "a/b/c/.git", false)]
    [InlineData("**/.git/config", "a/.git", true)]
    [InlineData("**/.git/config", "a/.git/b", false)]
    [InlineData("**/.git/**/config", "a/.git/b", true)]
    [InlineData("**/.git/**/config", "a/.git/.b", false)]
    [InlineData("**/.git/*/c", "a/.git/b", true)]
    [InlineData("**", "a/.git", false)]
    [InlineData("**/", "a/.git", false)]
    public void IsPartialMatch_RecursiveWildcardDoesNotCrossADotDirectory(string pattern, string directory, bool expected)
    {
        Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.Standard).IsPartialMatch(directory));

        var separator = directory.LastIndexOf('/', StringComparison.Ordinal);
        Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.Standard).IsPartialMatch(directory.AsSpan(0, Math.Max(0, separator)), directory.AsSpan(separator + 1)));
        Assert.True(Glob.Parse("**/*.cs", GlobDialect.Standard, GlobOptions.MatchLeadingDot).IsPartialMatch(directory));
    }

    [Fact]
    public void IgnoreCaseRange_MatchesAsOrdinalIgnoreCase()
    {
        (char Start, char End)[] ranges = [('a', 'z'), ('@', 'B'), ('0', '9'), ('"', '~'), ('X', 'b'), ('s', '\u017F'), ('\u00E0', '\u00FF'), ('\u0391', '\u03C9'), ('\u2100', '\u2130')];
        foreach (var (start, end) in ranges)
        {
            // The characters that are equal to one of the range
            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var c = start; c <= end; c++)
            {
                if (c is not '/')
                {
                    expected.Add(c.ToString());
                }
            }

            var glob = Glob.Parse($"[{start}-{end}]", GlobDialect.Git, GlobOptions.IgnoreCase);
            for (var c = '!'; c < '\u2200'; c++)
            {
                if (c is not ('/' or '\\'))
                {
                    Assert.Equal(expected.Contains(c.ToString()), glob.IsMatch(c.ToString()), $"[{start}-{end}] U+{(int)c:X4}");
                }
            }
        }
    }

    [Theory]
    [InlineData("/C:/Windows/*.ini", GlobDialect.Git)]
    [InlineData("/C:/Windows/*.ini", GlobDialect.GitHubCodeOwners)]
    [InlineData("/C:/Windows/*.ini", GlobDialect.GitLabCodeOwners)]
    [InlineData("//etc/hostn*", GlobDialect.GitLabCodeOwners)]
    public void EnumerateFiles_RepositoryPatternsStayInTheDirectory(string pattern, GlobDialect dialect)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("a.txt");

        AssertEnumerateFiles(directory, Glob.Parse(pattern, dialect), []);
        AssertEnumerateFiles(directory, new GlobCollection(Glob.Parse(pattern, dialect), Glob.Parse("/a.txt", dialect)), ["a.txt"]);
        if (dialect is GlobDialect.Git)
        {
            AssertEnumerateFiles(directory, GlobCollection.ParseGitIgnore(pattern), []);
        }
    }

    // On Windows, the directories of the entries are separated by a '\', which these dialects read as an ordinary character
    [Theory]
    [InlineData("/src/", GlobDialect.GitHubCodeOwners)]
    [InlineData("/src/**/*.cs", GlobDialect.GitHubCodeOwners)]
    [InlineData("b.cs", GlobDialect.GitHubCodeOwners)]
    [InlineData("/src/**/*.cs", GlobDialect.GitLabCodeOwners)]
    [InlineData("src/App/Models/*.cs", GlobDialect.PosixPath)]
    [InlineData("src/App/*.cs", GlobDialect.Posix)]
    public void EnumerateFiles_DialectsWithSlashSeparatorsOnly(string pattern, GlobDialect dialect)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("src/App/Models/b.cs");
        directory.CreateEmptyFile("docs/App/Models/a.md");

        var glob = Glob.Parse(pattern, dialect);
        Assert.True(glob.IsMatch("src/App/Models/b.cs"));
        AssertEnumerateFiles(directory, glob, ["src/App/Models/b.cs"]);
        AssertEnumerateFiles(directory, new GlobCollection(glob), ["src/App/Models/b.cs"]);
        AssertEnumerateFiles(directory, new GlobCollection(glob, Glob.Parse("docs/App/*/*.md", GlobDialect.Standard)), ["docs/App/Models/a.md", "src/App/Models/b.cs"]);

        using var enumerator = new GlobFileSystemEnumerator(glob, directory.FullPath, new EnumerationOptions { RecurseSubdirectories = true });
        var count = 0;
        while (enumerator.MoveNext())
        {
            count += File.Exists(enumerator.Current) ? 1 : 0;
        }

        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData("src\0/*", GlobDialect.Standard)]
    [InlineData("src/a\0/*", GlobDialect.Standard)]
    [InlineData("/src\0/*", GlobDialect.Standard)]
    [InlineData("../src\0/*", GlobDialect.MSBuild)]
    public void EnumerateFiles_BaseDirectoryWithNullCharacter(string pattern, GlobDialect dialect)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("src/a.txt");

        var glob = Glob.Parse(pattern, dialect);
        AssertEnumerateFiles(directory, glob, []);
        AssertEnumerateFiles(directory, new GlobCollection(glob, Glob.Parse("src/*", GlobDialect.Standard)), ["src/a.txt"]);
    }

    [Fact]
    public void EnumerateFiles_StayInDirectory()
    {
        #region GlobEnumerationOptions_StayInDirectory
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateEmptyFile("shared/secret.txt");
        rootDirectory.CreateEmptyFile("app/readme.txt");
        var directory = Path.Combine(rootDirectory.FullPath, "app");

        // The pattern goes up from the directory
        var glob = Glob.Parse("../shared/*.txt", GlobDialect.MSBuild);
        Assert.Equal([Path.Combine(rootDirectory.FullPath, "shared", "secret.txt")], glob.EnumerateFiles(directory).ToList());

        // Only return the files of the directory
        var options = new GlobEnumerationOptions { RecurseSubdirectories = true, StayInDirectory = true };
        Assert.Empty(glob.EnumerateFiles(directory, options));
        Assert.Equal([Path.Combine(directory, "readme.txt")], Glob.Parse("**/*.txt", GlobDialect.MSBuild).EnumerateFiles(directory, options).ToList());
        #endregion

        var absoluteGlob = Glob.Parse(Glob.Escape(rootDirectory.FullPath.Value.Replace('\\', '/'), GlobDialect.Standard) + "/shared/*.txt", GlobDialect.Standard);
        Assert.Single(absoluteGlob.EnumerateFiles(directory));
        Assert.Empty(absoluteGlob.EnumerateFiles(directory, options));
        Assert.Empty(new GlobCollection(absoluteGlob, glob).EnumerateFiles(directory, options));
    }

    [Fact]
    public void EnumerateFiles_FromTheRootOfAFileSystem()
    {
        // The directories of the temporary directory, from the root of its drive
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("a.txt");
        var root = Path.GetPathRoot(directory.FullPath)!;
        var relativePath = Path.GetRelativePath(root, Path.Combine(directory.FullPath, "a.txt")).Replace('\\', '/');

        // Replace the first letter, so the enumeration starts at the root
        var pattern = "?" + Glob.Escape(relativePath, GlobDialect.Standard).TrimStart('\\')[1..];
        var glob = Glob.Parse(pattern, GlobDialect.Standard, GlobOptions.MatchLeadingDot);
        Assert.True(glob.IsMatch(relativePath));

        // The path of the temporary directory can go through a link, such as /var on macOS
        var options = new GlobEnumerationOptions { RecurseSubdirectories = true, FollowDirectoryLinks = true, AttributesToSkip = default };
        Assert.Contains(Path.Combine(directory.FullPath, "a.txt"), glob.EnumerateFiles(root, options));
        Assert.Contains(relativePath, glob.EnumerateFiles(root, GlobPathFormat.RelativePath, options).Select(path => path.Replace('\\', '/')));
    }

    [Fact]
    public void DocumentationExample_FollowDirectoryLinks()
    {
        using (var directory = TemporaryDirectory.Create())
        {
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(directory.FullPath, "link"), directory.FullPath);
            }
            catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
            {
                global::Xunit.Assert.Skip("The symbolic links cannot be created");
            }
        }

        #region GlobEnumerationOptions_FollowDirectoryLinks
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateEmptyFile("shared/logo.svg");
        rootDirectory.CreateEmptyFile("app/index.html");
        var appDirectory = Path.Combine(rootDirectory.FullPath, "app");
        Directory.CreateSymbolicLink(Path.Combine(appDirectory, "assets"), Path.Combine(rootDirectory.FullPath, "shared"));

        // The enumeration does not go into the links
        var glob = Glob.Parse("**/*", GlobDialect.Standard);
        Assert.Equal(["index.html"], glob.EnumerateFiles(appDirectory, GlobPathFormat.RelativePath).ToList());

        // Unless you ask for it
        var options = new GlobEnumerationOptions { RecurseSubdirectories = true, FollowDirectoryLinks = true };
        var files = glob.EnumerateFiles(appDirectory, GlobPathFormat.RelativePath, options).Order(StringComparer.Ordinal).ToList();
        Assert.Equal([Path.Combine("assets", "logo.svg"), "index.html"], files);
        #endregion
    }

    [Fact]
    public void EnumerateFiles_DoesNotFollowDirectoryLinks()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateEmptyFile("shared/logo.svg");
        rootDirectory.CreateEmptyFile("app/index.html");
        var directory = Path.Combine(rootDirectory.FullPath, "app");
        CreateDirectoryLink(Path.Combine(directory, "assets"), Path.Combine(rootDirectory.FullPath, "shared"));

        // The enumeration does not go into the links
        var glob = Glob.Parse("**/*", GlobDialect.Standard);
        Assert.Equal(["index.html"], glob.EnumerateFiles(directory, GlobPathFormat.RelativePath).ToList());

        var options = new GlobEnumerationOptions { RecurseSubdirectories = true, FollowDirectoryLinks = true };
        Assert.Equal(
            [Path.Combine("assets", "logo.svg"), "index.html"],
            glob.EnumerateFiles(directory, GlobPathFormat.RelativePath, options).Order(StringComparer.Ordinal).ToList());

        // The base path of a pattern can be a link too
        foreach (var pattern in (string[])["assets/*", "assets/**/*.svg", "a*/*.svg"])
        {
            Assert.Empty(Glob.Parse(pattern, GlobDialect.Standard).EnumerateFiles(directory));
            Assert.Empty(new GlobCollection(Glob.Parse(pattern, GlobDialect.Standard), Glob.Parse("x/*", GlobDialect.Standard)).EnumerateFiles(directory));
            Assert.Single(Glob.Parse(pattern, GlobDialect.Standard).EnumerateFiles(directory, options));
        }

        Assert.Empty(Glob.Parse("../app/assets/*", GlobDialect.MSBuild).EnumerateFiles(directory));
        Assert.Single(Glob.Parse("../app/assets/*", GlobDialect.MSBuild).EnumerateFiles(directory, options));

        // The options that are created for a base path keep the value
        options.MaxRecursionDepth = 5;
        Assert.Single(Glob.Parse("assets/**/*", GlobDialect.Standard).EnumerateFiles(directory, options));

        // The link itself is an entry of the directory
        Assert.Equal([Path.Combine(directory, "assets")], Glob.Parse("*/", GlobDialect.Standard).EnumerateFileSystemEntries(directory).ToList());
    }

    [Fact]
    public void EnumerateFiles_LoopingDirectoryLink()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("tree/b.txt");
        CreateDirectoryLink(Path.Combine(directory.FullPath, "tree", "loop"), Path.Combine(directory.FullPath, "tree"));

        AssertEnumerateFiles(directory, Glob.Parse("**/*.txt", GlobDialect.Standard), ["tree/b.txt"]);
        AssertEnumerateFiles(directory, GlobCollection.ParseGitIgnore("*.txt"), ["tree/b.txt"]);

        var options = new GlobEnumerationOptions { RecurseSubdirectories = true, FollowDirectoryLinks = true, MaxRecursionDepth = 3 };
        AssertEnumerateFiles(directory, Glob.Parse("**/*.txt", GlobDialect.Standard), ["tree/b.txt", "tree/loop/b.txt", "tree/loop/loop/b.txt"], options);
    }

    [Theory]
    [InlineData("SRC/*.cs")]
    [InlineData("SRC/App/*.cs")]
    [InlineData("src/APP/*.cs")]
    [InlineData("src./*.cs")]
    [InlineData("src /*.cs")]
    [InlineData("SR?/*.cs")]
    [InlineData("src/app./**")]
    public void EnumerateFiles_ComparesTheRealNamesOfTheBasePath(string pattern)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("src/a.cs");
        directory.CreateEmptyFile("src/App/b.cs");

        var glob = Glob.Parse(pattern, GlobDialect.Standard);
        Assert.False(glob.IsMatch("src/a.cs"));
        Assert.False(glob.IsMatch("src/App/b.cs"));
        AssertEnumerateFiles(directory, glob, []);
        AssertEnumerateFiles(directory, new GlobCollection(glob, Glob.Parse("src/*.cs", GlobDialect.Standard)), ["src/a.cs"]);
    }

    [Fact]
    public void EnumerateFiles_ComparesTheRealNamesAfterParentDirectories()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("shared/a.cs");
        directory.CreateEmptyFile("app/b.cs");
        var appDirectory = Path.Combine(directory.FullPath, "app");

        Assert.Single(Glob.Parse("../shared/*.cs", GlobDialect.MSBuild).EnumerateFiles(appDirectory));
        Assert.Empty(Glob.Parse("../SHARED/*.cs", GlobDialect.MSBuild).EnumerateFiles(appDirectory));
        Assert.Single(Glob.Parse("../SHARED/*.cs", GlobDialect.MSBuild, GlobOptions.IgnoreCase).EnumerateFiles(appDirectory));
    }

    [Theory]
    // The first and the last characters of the path, and its length
    [InlineData("src/project?/file?.cs", GlobOptions.None, "src/project1/file2.cs", true)]
    [InlineData("src/project?/file?.cs", GlobOptions.None, "src/project1/file23.cs", false)]
    [InlineData("src/project?/file?.cs", GlobOptions.None, "srx/project1/file2.cs", false)]
    [InlineData("src/project?/file?.cs", GlobOptions.None, "src/project1/file2.cx", false)]
    [InlineData("src/project?/file?.cs", GlobOptions.None, "src/projecta1/file.cs", false)]
    [InlineData("?bcd*efg?", GlobOptions.None, "abcdefgh", true)]
    [InlineData("?bcd*efg?", GlobOptions.None, "abcdeefgh", true)]
    [InlineData("?bcd*efg?", GlobOptions.None, "abxdefgh", false)]
    [InlineData("?bcd*efg?", GlobOptions.None, "abcdexgh", false)]
    [InlineData("?bcd*efg?", GlobOptions.None, "abcefgh", false)]
    [InlineData("a[bc]d*[!x]yz", GlobOptions.None, "abdayz", true)]
    [InlineData("a[bc]d*[!x]yz", GlobOptions.None, "acdxyz", false)]
    [InlineData("**/*a[0-9].cs", GlobOptions.None, "x/ya1.cs", true)]
    [InlineData("**/*a[0-9].cs", GlobOptions.None, "x/yb1.cs", false)]
    // Shorter than the characters that are compared at once
    [InlineData("*", GlobOptions.None, "a", true)]
    [InlineData("a", GlobOptions.None, "a", true)]
    [InlineData("a", GlobOptions.None, "b", false)]
    [InlineData("a", GlobOptions.None, "abcd", false)]
    [InlineData("ab*", GlobOptions.None, "ab", true)]
    [InlineData("*.c", GlobOptions.None, "a.c", true)]
    [InlineData("*.c", GlobOptions.None, "a.d", false)]
    [InlineData("a/b", GlobOptions.None, "a/b", true)]
    [InlineData("a/b", GlobOptions.None, "a/c", false)]
    [InlineData("a/*/b", GlobOptions.None, "a/c/b", true)]
    [InlineData("a/**/b", GlobOptions.None, "a/b", true)]
    // The case
    [InlineData("SRC-1/**/*.Cs", GlobOptions.IgnoreCase, "src-1/a.CS", true)]
    [InlineData("SRC-1/**/*.Cs", GlobOptions.None, "src-1/a.CS", false)]
    [InlineData("a@bc", GlobOptions.IgnoreCase, "A`BC", false)]
    [InlineData("a[bc", GlobOptions.IgnoreCase, "a{bc", false)]
    [InlineData("été*ÉTÉ", GlobOptions.IgnoreCase, "ÉTÉ-été", true)]
    [InlineData("été*ÉTÉ", GlobOptions.None, "ÉTÉ-été", false)]
    [InlineData("kkkk", GlobOptions.IgnoreCase, "KKKK", true)]
    [InlineData("kkkk", GlobOptions.IgnoreCase, "\u212A\u212A\u212A\u212A", false)]
    [InlineData("\u03C3\u03C3\u03C3\u03C3", GlobOptions.IgnoreCase, "\u03A3\u03A3\u03A3\u03A3", true)]
    // The surrogate pairs
    [InlineData("\U0001F600*\U0001F601", GlobOptions.None, "\U0001F600\U0001F601", true)]
    [InlineData("\U0001F600*\U0001F601", GlobOptions.None, "\U0001F600\U0001F600", false)]
    [InlineData("??ab", GlobOptions.None, "\U0001F600ab", true)]
    [InlineData("?ab", GlobOptions.None, "\U0001F600ab", false)]
    public void IsMatch_StartAndEndOfThePath(string pattern, GlobOptions options, string path, bool expected)
    {
        if (pattern.Contains('[', StringComparison.Ordinal) && !pattern.Contains(']', StringComparison.Ordinal))
        {
            pattern = Glob.Escape(pattern, GlobDialect.Standard);
        }

        var glob = Glob.Parse(pattern, GlobDialect.Standard, options);
        Assert.Equal(expected, glob.IsMatch(path));
        Assert.Equal(expected, glob.IsMatch(path.AsSpan(), [], PathItemType.File));

        // The separator that ends the path of an item is not a part of its name
        Assert.Equal(expected, glob.IsMatch((path + "/").AsSpan(), [], PathItemType.File));
        Assert.Equal(expected, Glob.Parse(pattern + "/", GlobDialect.Standard, options).IsMatch(path + "/"));

        var separator = path.LastIndexOf('/', StringComparison.Ordinal);
        var directory = path.AsSpan(0, Math.Max(0, separator));
        var name = path.AsSpan(separator + 1);
        Assert.Equal(expected, glob.IsMatch(directory, name));
        if (separator > 0)
        {
            Assert.Equal(expected, glob.IsMatch(path.AsSpan(0, separator + 1), name));
        }

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(expected, glob.IsMatch(path.Replace('/', '\\')));
        }

        // The same pattern in the dialects that share this syntax
        if (!pattern.Contains('\\', StringComparison.Ordinal) && !pattern.Contains("**", StringComparison.Ordinal))
        {
            Assert.Equal(expected, Glob.Parse(pattern, GlobDialect.PosixPath, options).IsMatch(path));
            Assert.Equal(expected, Glob.Parse("/" + pattern, GlobDialect.Git, options).IsMatch(path));
            Assert.Equal(expected, Glob.Parse("/" + pattern, GlobDialect.GitLabCodeOwners, options).IsMatch(path));
        }
    }

    [Theory]
    [InlineData("abcd/", GlobDialect.Git, "abcd/efghij", true)]
    [InlineData("/abcd/", GlobDialect.Git, "abcd/efghij", true)]
    [InlineData("/abcd/", GlobDialect.Git, "abce/efghij", false)]
    [InlineData("/abcd", GlobDialect.GitHubCodeOwners, "abcd/efghij", true)]
    [InlineData("/abcd", GlobDialect.GitHubCodeOwners, "abce/efghij", false)]
    [InlineData("/abcd/", GlobDialect.GitLabCodeOwners, "abcd/efghij", true)]
    [InlineData("abcd/**", GlobDialect.Standard, "abcd/efghij", true)]
    [InlineData("**/abcd/**", GlobDialect.Standard, "efgh/abcd/efghij", true)]
    [InlineData("/abcd/efgh", GlobDialect.Standard, "/abcd/efgh", true)]
    [InlineData("/abcd/efgh", GlobDialect.Standard, "xabcd/efgh", false)]
    [InlineData("abcd\\*.txt", GlobDialect.MSBuild, "abcd/e.txt", true)]
    public void IsMatch_PathLongerThanTheRequiredCharacters(string pattern, GlobDialect dialect, string path, bool expected)
    {
        Assert.Equal(expected, Glob.Parse(pattern, dialect).IsMatch(path));
    }

    [Theory]
    // A pattern of a fixed length
    [InlineData("src/project7/file7.cs", GlobOptions.None, "src/project7/file7.cs", true)]
    [InlineData("src/project7/file7.cs", GlobOptions.None, "src/project8/file7.cs", false)]
    [InlineData("src/project7/file7.cs", GlobOptions.None, "src/project7-file7.cs", false)]
    [InlineData("src/project7/file7.cs", GlobOptions.None, "src/project7/file7.cs.cs", false)]
    [InlineData("src/project7/file7.cs", GlobOptions.None, "src/project7//file7.cs", false)]
    [InlineData("src/project7/file7.cs", GlobOptions.None, "./src/project7/file7.cs", false)]
    [InlineData("SRC/Project7", GlobOptions.IgnoreCase, "src/PROJECT7", true)]
    [InlineData("SRC/Project7", GlobOptions.IgnoreCase, "src/PROJECTW", false)]
    [InlineData("src@[k]ey", GlobOptions.IgnoreCase, "SRC@\u212AEY", false)]
    [InlineData("src/été", GlobOptions.IgnoreCase, "SRC/ÉTÉ", true)]
    [InlineData("src/a?b", GlobOptions.None, "src/a/b", false)]
    [InlineData("src/?bc", GlobOptions.None, "src/.bc", false)]
    [InlineData("src/?bc", GlobOptions.MatchLeadingDot, "src/.bc", true)]
    [InlineData("src/a?c", GlobOptions.None, "src/a.c", true)]
    [InlineData("src/.?c", GlobOptions.None, "src/..c", true)]
    [InlineData("src/[.x]bc", GlobOptions.None, "src/.bc", false)]
    [InlineData("src/[.x]bc", GlobOptions.None, "src/xbc", true)]
    [InlineData("src/[.x]bc", GlobOptions.MatchLeadingDot, "src/.bc", true)]
    [InlineData("src/[0-3][ab].cs", GlobOptions.None, "src/3b.cs", true)]
    [InlineData("src/[0-3][ab].cs", GlobOptions.None, "src/4b.cs", false)]
    [InlineData("src/[0-3][ab].cs", GlobOptions.None, "src/3c.cs", false)]
    [InlineData("src/[0-3][AB].cs", GlobOptions.IgnoreCase, "src/3b.cs", true)]
    [InlineData("??", GlobOptions.None, "abcd", false)]
    [InlineData("????", GlobOptions.None, "\U0001F600\U0001F600", true)]
    // A suffix in a single segment
    [InlineData("*.md", GlobOptions.None, "readme.md", true)]
    [InlineData("*.md", GlobOptions.None, "docs/readme.md", false)]
    [InlineData("*.md", GlobOptions.None, "/readme.md", false)]
    [InlineData("*.md", GlobOptions.None, "x.md", true)]
    [InlineData("*.txt", GlobOptions.None, ".txt", false)]
    [InlineData("*.txt", GlobOptions.MatchLeadingDot, ".txt", true)]
    [InlineData("*.text", GlobOptions.None, "a.text", true)]
    [InlineData("*.text", GlobOptions.None, "a-text", false)]
    [InlineData("*é.md", GlobOptions.IgnoreCase, "aÉ.MD", true)]
    [InlineData("*é.md", GlobOptions.IgnoreCase, "aè.MD", false)]
    [InlineData("docs/*.md", GlobOptions.None, "docs/a.md", true)]
    [InlineData("docs/*.md", GlobOptions.None, "docs/a/b.md", false)]
    [InlineData("docs/*.md", GlobOptions.None, "docs/.a.md", false)]
    [InlineData("docs/*.md", GlobOptions.None, "docs.md", false)]
    [InlineData("d?cs/*.md", GlobOptions.None, "docs/a.md", true)]
    [InlineData("ab/*\\\\x", GlobOptions.None, "ab\\x", false)]
    // A suffix at any depth
    [InlineData("a/**/*.md", GlobOptions.None, "a/b.md", true)]
    [InlineData("a/**/*.md", GlobOptions.None, "a/b/c.md", true)]
    [InlineData("a/**/*.md", GlobOptions.None, "a//b.md", true)]
    [InlineData("a/**/*.md", GlobOptions.None, "a/.b/c.md", false)]
    [InlineData("a/**/*.md", GlobOptions.None, "a/b/.md", false)]
    [InlineData("a/**/*.md", GlobOptions.MatchLeadingDot, "a/.b/.md", true)]
    [InlineData("a/**/*.md", GlobOptions.None, "ab/c.md", false)]
    [InlineData(".a/**/*.md", GlobOptions.None, ".a/b.md", true)]
    [InlineData("文档/**/*.text", GlobOptions.None, "文档/日本/日本.text", true)]
    [InlineData("文档/**/*.text", GlobOptions.None, "文档/日本/日本-text", false)]
    // A name of a fixed length at any depth
    [InlineData("**/file[0-3].cs", GlobOptions.None, "file3.cs", true)]
    [InlineData("**/file[0-3].cs", GlobOptions.None, "a/b/file3.cs", true)]
    [InlineData("**/file[0-3].cs", GlobOptions.None, "a/b/file4.cs", false)]
    [InlineData("**/file[0-3].cs", GlobOptions.None, "a/b/xfile3.cs", false)]
    [InlineData("**/file[0-3].cs", GlobOptions.None, "a/.b/file3.cs", false)]
    [InlineData("**/file[0-3].cs", GlobOptions.MatchLeadingDot, "a/.b/file3.cs", true)]
    [InlineData("**/?t?-?日本.txt", GlobOptions.None, "文档/été-1日本.txt", true)]
    [InlineData("**/?t?-?日本.txt", GlobOptions.None, "文档/été-10日本.txt", false)]
    [InlineData("**/?t?-?日本.txt", GlobOptions.None, "文档/.té-1日本.txt", false)]
    [InlineData("**/??", GlobOptions.None, "abc/de", true)]
    [InlineData("**/??", GlobOptions.None, "ab/cde", false)]
    [InlineData("abc/**/??", GlobOptions.None, "abc/de", true)]
    [InlineData("abc/**/??", GlobOptions.None, "abc/d", false)]
    [InlineData("abc/**/??", GlobOptions.None, "abc/def", false)]
    // Literals and '*'
    [InlineData("**/f*e1*.c*", GlobOptions.None, "a/file1.cs", true)]
    [InlineData("**/f*e1*.c*", GlobOptions.None, "a/file10.cs", true)]
    [InlineData("**/f*e1*.c*", GlobOptions.None, "a/file2.cs", false)]
    [InlineData("**/f*e1*.c*", GlobOptions.None, "file1.c/a", false)]
    [InlineData("**/f*e1*.c*", GlobOptions.None, ".a/file1.cs", false)]
    [InlineData("**/f*e1*.c*", GlobOptions.MatchLeadingDot, ".a/file1.cs", true)]
    [InlineData("**/F*E1*.C*", GlobOptions.IgnoreCase, "a/file1.cs", true)]
    [InlineData("**/a*b*ab", GlobOptions.None, "x/abab", true)]
    [InlineData("**/a*b*ab", GlobOptions.None, "x/aab", false)]
    [InlineData("**/ab*ba", GlobOptions.None, "xy/aba", false)]
    [InlineData("**/ab*ba", GlobOptions.None, "xy/abba", true)]
    [InlineData("**/*bc*", GlobOptions.None, "xy/abcd", true)]
    [InlineData("**/*bc*", GlobOptions.None, "xy/abd", false)]
    [InlineData("**/*bc*", GlobOptions.None, "xy/.bcd", false)]
    [InlineData("**/src*", GlobOptions.None, "xy/src", true)]
    [InlineData("**/src*", GlobOptions.None, "xy/sr", false)]
    [InlineData("src/a*b*c", GlobOptions.None, "src/aXbXc", true)]
    [InlineData("src/a*b*c", GlobOptions.None, "src/aXb/c", false)]
    [InlineData("src/*a*b", GlobOptions.None, "src/.ab", false)]
    [InlineData("src/a*[bc]*d", GlobOptions.None, "src/abd", true)]
    public void IsMatch_WholePath(string pattern, GlobOptions options, string path, bool expected)
    {
        var glob = Glob.Parse(pattern, GlobDialect.Standard, options);
        Assert.Equal(expected, glob.IsMatch(path));
        Assert.Equal(expected, glob.IsMatch(path.AsSpan()));

        // The overload that reads the segments of the path
        Assert.Equal(expected, glob.IsMatch(path, [], itemType: null));

        // The pattern keeps matching the same way after the first path
        Assert.Equal(expected, glob.IsMatch(path));

        // A trailing separator only tells that the path is a directory
        Assert.Equal(glob.IsMatch(path, [], PathItemType.Directory), glob.IsMatch(path + "/"));
        Assert.Equal(expected, Glob.Parse(pattern + "/", GlobDialect.Standard, options).IsMatch(path + "/"));

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(expected, glob.IsMatch(path.Replace('/', '\\')));
        }
    }

    [Theory]
    [InlineData("/src/a?c", GlobDialect.Git, "src/abc", true)]
    [InlineData("/src/a?c", GlobDialect.Git, "src/abc/", true)]
    [InlineData("/src/a?c", GlobDialect.Git, "src/.bc", false)]
    [InlineData("src/?bc", GlobDialect.PosixPath, "src/.bc", true)]
    [InlineData("!/src/a?c/", GlobDialect.Git, "src/abc", false)]
    [InlineData("!/src/a?c/", GlobDialect.Git, "src/abc/", true)]
    [InlineData("/src/[+-9]bc", GlobDialect.Git, "src//bc", false)]
    [InlineData("/src/[+-9]bc", GlobDialect.Git, "src/1bc", true)]
    [InlineData("src/a?c", GlobDialect.Posix, "src/a/c", true)]
    [InlineData("src/abcd", GlobDialect.GitHubCodeOwners, "src/abcd/ef", true)]
    [InlineData("src/abcd", GlobDialect.GitLabCodeOwners, "x/src/abcd", true)]
    [InlineData("{src/a?c,docs/*.md}", GlobDialect.Standard, "docs/a.md", true)]
    [InlineData("src/a{b,c}d", GlobDialect.Standard, "src/acd", true)]
    [InlineData("src\\a?c", GlobDialect.MSBuild, "src/abc", true)]
    [InlineData("/src/a?c", GlobDialect.Standard, "/src/abc", true)]
    [InlineData("/src/a?c", GlobDialect.Standard, "src/abc", false)]
    [InlineData("src/a", GlobDialect.Standard, "", false)]
    public void IsMatch_WholePath_Dialects(string pattern, GlobDialect dialect, string path, bool expected)
    {
        var glob = Glob.Parse(pattern, dialect);
        Assert.Equal(expected, glob.IsMatch(path));
        Assert.Equal(expected, glob.IsMatch(path, [], itemType: null));
    }

    [Fact]
    public void IsMatch_WholePath_BackslashIsNotASeparatorInARepository()
    {
        var glob = Glob.Parse("/src/a?c", GlobDialect.GitLabCodeOwners);
        Assert.True(glob.IsMatch("src/a\\c"));
        Assert.False(glob.IsMatch("src\\abc"));
    }

    [Fact]
    public void IsMatch_RejectedPathWithASeparatorInTheFileName()
    {
        // The arguments are validated, even when the start of the path is enough to reject it
        var glob = Glob.Parse("abcd/*.txt", GlobDialect.Standard);
        Assert.Throws<ArgumentException>(() => glob.IsMatch("efgh", "a/b.cs"));
    }

    private static void CreateDirectoryLink(string path, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(path, target);
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            // Without the privilege to create symbolic links, use a junction
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", path, target]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
    }
}
