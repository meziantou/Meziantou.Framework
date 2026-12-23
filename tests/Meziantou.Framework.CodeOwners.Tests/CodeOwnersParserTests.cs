namespace Meziantou.Framework.CodeOwners.Tests;

public sealed class CodeOwnersParserTests
{
    private static CodeOwner User(string name) => CodeOwner.Username(name);

    private static CodeOwner Email(string address) => CodeOwner.EmailAddress(address);

    private static CodeOwner Role(string name) => CodeOwner.Role(name);

    private static CodeOwnersEntry Entry(string pattern, params CodeOwner[] owners) => new(pattern, pattern, owners, section: null, CodeOwnersDialect.GitLab);

    private static CodeOwnersEntry Entry(string pattern, CodeOwnersSection section, params CodeOwner[] owners) => new(pattern, pattern, owners, section, CodeOwnersDialect.GitLab);

    private static CodeOwnersEntry Entry(CodeOwnersDialect dialect, string pattern, string escapedPattern, params CodeOwner[] owners) => new(pattern, escapedPattern, owners, section: null, dialect);

    private static void AssertNotEqual(CodeOwnersEntry left, CodeOwnersEntry right)
    {
        Assert.NotEqual(left, right);
        Assert.NotEqual(right, left);
        Assert.False(left.Equals((object)right));
        Assert.False(left == right);
        Assert.True(left != right);
        Assert.NotEqual(left.GetHashCode(), right.GetHashCode());
    }

    [Fact]
    public void ReadmeExample_Parse()
    {
        #region CodeOwners_Parse
        CodeOwnersFile file = CodeOwnersFile.Parse("* @user1 docs@example.com", CodeOwnersDialect.GitHub);
        Assert.Equal("*", file.Entries[0].Pattern);
        Assert.Equal(CodeOwnerType.Username, file.Entries[0].Owners[0].Type);
        Assert.Equal("user1", file.Entries[0].Owners[0].Name);
        Assert.Equal(CodeOwnerType.EmailAddress, file.Entries[0].Owners[1].Type);
        Assert.Equal("docs@example.com", file.Entries[0].Owners[1].Name);
        #endregion
    }

    [Fact]
    public void ReadmeExample_LastMatchWins()
    {
        #region CodeOwners_LastMatchWins
        var file = CodeOwnersFile.Parse("""
            * @user1
            *.md @docs-team
            CHANGELOG.md
            """, CodeOwnersDialect.GitHub);

        Assert.Equal("user1", Assert.Single(file.GetOwners("src/Program.cs")).Name);
        Assert.Equal("docs-team", Assert.Single(file.GetOwners("docs/README.md")).Name);

        // The last matching entry wins: CHANGELOG.md matches the 3 patterns, and the last one has no owners
        CodeOwnersEntry entry = Assert.Single(file.FindEntries("CHANGELOG.md"));
        Assert.Equal("CHANGELOG.md", entry.Pattern);
        Assert.Empty(file.GetOwners("CHANGELOG.md"));
        #endregion
    }

    [Fact]
    public void ReadmeExample_ParseException()
    {
        #region CodeOwners_ParseException
        var ex = Assert.Throws<CodeOwnersParseException>(() => CodeOwnersFile.Parse("[Section\n* @user1", CodeOwnersDialect.GitLab));
        Assert.Equal(CodeOwnersParseErrorKind.UnterminatedSectionHeader, ex.Error.Kind);
        Assert.Equal(1, ex.Error.LineNumber);
        Assert.Equal(1, ex.Error.LinePosition);
        Assert.Equal("The CODEOWNERS file is invalid at line 1, position 1: the section header is not terminated by ']'", ex.Message);
        #endregion
    }

    [Fact]
    public void ReadmeExample_TryParse()
    {
        #region CodeOwners_TryParse
        var content = "[Section\n* @user1";
        if (CodeOwnersFile.TryParse(content, CodeOwnersDialect.GitLab, out CodeOwnersFile? file, out CodeOwnersParseError error))
        {
            Assert.Fail("The content is not a valid GitLab CODEOWNERS file");
        }
        else
        {
            Assert.Null(file);
            Assert.Equal("line 1, position 1: the section header is not terminated by ']'", error.ToString());
        }
        #endregion
    }

    [Fact]
    public void ReadmeExample_ParseSpan()
    {
        #region CodeOwners_ParseSpan
        var buffer = new char[4096];
        using var reader = new StringReader("*.md @docs-team"); // For instance, File.OpenText("CODEOWNERS")
        var length = reader.ReadBlock(buffer);

        CodeOwnersFile file = CodeOwnersFile.Parse(buffer.AsSpan(0, length), CodeOwnersDialect.GitHub);
        Assert.Equal("*.md", file.Entries[0].Pattern);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Role()
    {
        #region CodeOwners_Role
        CodeOwnersFile file = CodeOwnersFile.Parse("*.md @@maintainers", CodeOwnersDialect.GitLab);
        Assert.Equal(CodeOwnerType.Role, file.Entries[0].Owners[0].Type);
        Assert.Equal("maintainers", file.Entries[0].Owners[0].Name);
        #endregion
    }

    [Fact]
    public void DocumentationExample_ReadFile()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var filePath = Path.Combine(directory.FullName, "CODEOWNERS");
            File.WriteAllText(filePath, """
                # Default owners of the repository
                * @org/maintainers

                # The documentation team owns the docs folder
                /docs/ @org/docs-team docs@example.com
                """);

            #region CodeOwners_ReadFile
            string content = File.ReadAllText(filePath); // For instance, .github/CODEOWNERS
            CodeOwnersFile file = CodeOwnersFile.Parse(content, CodeOwnersDialect.GitHub);

            // Comments and blank lines are not entries
            Assert.HasCount(2, file.Entries);

            CodeOwnersEntry docs = file.Entries[1];
            Assert.Equal("/docs/", docs.Pattern);
            Assert.Equal(["org/docs-team", "docs@example.com"], docs.Owners.Select(owner => owner.Name));
            #endregion
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void DocumentationExample_UnownedPattern()
    {
        #region CodeOwners_UnownedPattern
        var file = CodeOwnersFile.Parse("""
            * @org/maintainers
            /generated/ # Nobody owns the generated files
            """, CodeOwnersDialect.GitHub);

        CodeOwnersEntry generated = file.Entries[1];
        Assert.Equal("/generated/", generated.Pattern);
        Assert.Empty(generated.Owners);
        #endregion
    }

    [Fact]
    public void DocumentationExample_EscapedPattern()
    {
        #region CodeOwners_EscapedPattern
        var file = CodeOwnersFile.Parse("""
            /docs/User\ Guide.md @docs-team
            \#notes.txt @user1
            """, CodeOwnersDialect.GitLab);

        // The backslashes are removed from the pattern
        Assert.Equal("/docs/User Guide.md", file.Entries[0].Pattern);
        Assert.Equal("#notes.txt", file.Entries[1].Pattern);
        #endregion
    }

    [Fact]
    public void DocumentationExample_ToString()
    {
        #region CodeOwners_ToString
        var file = CodeOwnersFile.Parse("""
            [Docs][2] @docs-team
            /docs/User\ Guide.md @writer docs@example.com
            """, CodeOwnersDialect.GitLab);

        CodeOwnersEntry entry = file.Entries[0];
        Assert.Equal("/docs/User Guide.md", entry.Pattern);

        // ToString writes the values back in the CODEOWNERS syntax, escaping the pattern again
        Assert.Equal("""/docs/User\ Guide.md @writer docs@example.com""", entry.ToString());
        Assert.Equal("@writer", entry.Owners[0].ToString());
        Assert.Equal("[Docs][2] @docs-team", entry.Section?.ToString());
        #endregion
    }

    [Fact]
    public void DocumentationExample_Dialects()
    {
        #region CodeOwners_Dialects
        const string Content = """
            [Docs]
            *.md @docs-team
            """;

        // GitHub reads "[Docs]" as a pattern, with no owners
        var github = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitHub);
        Assert.Equal(["[Docs]", "*.md"], github.Entries.Select(entry => entry.Pattern));

        // GitLab reads it as the header of a section
        var gitlab = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab);
        CodeOwnersEntry entry = Assert.Single(gitlab.Entries);
        Assert.Equal("*.md", entry.Pattern);
        Assert.Equal("Docs", entry.Section?.Name);
        #endregion
    }

    [Fact]
    public void DocumentationExample_SectionDefaultOwners()
    {
        #region CodeOwners_SectionDefaultOwners
        var file = CodeOwnersFile.Parse("""
            [Backend][2] @backend-team
            *.cs
            /src/Api/ @api-team

            ^[Docs] @@maintainers
            *.md
            """, CodeOwnersDialect.GitLab);

        // A pattern without owners gets the default owners of its section
        Assert.Equal("backend-team", file.Entries[0].Owners[0].Name);
        Assert.Equal("api-team", file.Entries[1].Owners[0].Name);

        CodeOwnersSection backend = file.Entries[0].Section!;
        Assert.Equal("Backend", backend.Name);
        Assert.Equal(2, backend.RequiredReviewerCount);
        Assert.True(backend.IsMandatory);

        // "^" makes the section optional
        CodeOwnersEntry markdown = file.Entries[2];
        Assert.True(markdown.IsOptional);
        Assert.Equal(CodeOwnerType.Role, markdown.Owners[0].Type);
        #endregion
    }

    [Fact]
    public void DocumentationExample_ErrorKinds()
    {
        #region CodeOwners_InvalidOwner
        var isValid = CodeOwnersFile.TryParse("*.md @docs-team docs-team", CodeOwnersDialect.GitHub, out _, out CodeOwnersParseError error);

        // An owner must start with '@' or be an email address
        Assert.False(isValid);
        Assert.Equal(CodeOwnersParseErrorKind.InvalidOwner, error.Kind);
        Assert.Equal(1, error.LineNumber);
        Assert.Equal(17, error.LinePosition);
        #endregion
    }

    [Fact]
    public void ParseEmptyCodeOwners()
    {
        var actual = CodeOwnersFile.Parse("", CodeOwnersDialect.GitLab).Entries;
        Assert.Empty(actual);
    }

    [Fact]
    public void ParseSingleLineCodeOwners()
    {
        var actual = CodeOwnersFile.Parse("* @user1 @user2", CodeOwnersDialect.GitLab).Entries;

        var expected = new[] { Entry("*", User("user1"), User("user2")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CodeOwnersFileExample()
    {
        #region CodeOwnersFile_Parse
        var file = CodeOwnersFile.Parse("* @user1\n*.js @js-owner", CodeOwnersDialect.GitHub);

        Assert.Equal("*", file.Entries[0].Pattern);
        Assert.Equal("@user1", file.Entries[0].Owners[0].ToString());

        Assert.Equal("*.js", file.Entries[1].Pattern);
        Assert.Equal("@js-owner", file.Entries[1].Owners[0].ToString());
        #endregion
    }

    [Fact]
    public void CodeOwnersEntryExample()
    {
        #region CodeOwnersEntry_Example
        // Parse a CODEOWNERS file
        var file = CodeOwnersFile.Parse("*.js @user1 @user2", CodeOwnersDialect.GitLab);
        var entry = file.Entries[0];
        Assert.Equal("*.js", entry.Pattern);
        Assert.Equal(["@user1", "@user2"], entry.Owners.Select(owner => owner.ToString()));
        #endregion
    }

    [Fact]
    public void CodeOwnerExample()
    {
        #region CodeOwner_Example
        var file = CodeOwnersFile.Parse("*.js @user1 docs@example.com", CodeOwnersDialect.GitLab);
        var owners = file.Entries[0].Owners;

        Assert.Equal(CodeOwnerType.Username, owners[0].Type);
        Assert.Equal("user1", owners[0].Name);

        Assert.Equal(CodeOwnerType.EmailAddress, owners[1].Type);
        Assert.Equal("docs@example.com", owners[1].Name);
        #endregion
    }

    [Fact]
    public void ParseSingleLineCodeOwnersWithEscapedPatternCharacters()
    {
        var actual = CodeOwnersFile.Parse("foo\\ bar\\@baz @user1", CodeOwnersDialect.GitLab).Entries;

        var expected = new[] { Entry(CodeOwnersDialect.GitLab, "foo bar@baz", "foo\\ bar\\@baz", User("user1")) };
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("docs\\\n*.js @user1", CodeOwnersDialect.GitHub)]
    [InlineData("docs\\\r\n*.js @user1", CodeOwnersDialect.GitHub)]
    [InlineData("docs\\\r*.js @user1", CodeOwnersDialect.GitHub)]
    public void ParseBackslashAtTheEndOfALineDoesNotEscapeTheLineBreak(string content, CodeOwnersDialect dialect)
    {
        var actual = CodeOwnersFile.Parse(content, dialect).Entries;

        var expected = new[] { Entry(dialect, "docs", "docs"), Entry(dialect, "*.js", "*.js", User("user1")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void GitLabIgnoresTheBackslashAtTheEndOfAPattern()
    {
        var file = CodeOwnersFile.Parse("[Docs] @docs\ndocs\\\na\\ \n\\\n", CodeOwnersDialect.GitLab);

        Assert.Equal(["docs", "a", ""], file.Entries.Select(entry => entry.Pattern));
        Assert.Equal(["docs\\", "a\\", "\\"], file.Entries.Select(entry => entry.ToString()));
        Assert.Equal([User("docs")], file.GetOwners("docs"));
        Assert.Equal([User("docs")], file.GetOwners("a"));
        Assert.Empty(file.GetOwners("docs\\"));
        Assert.Empty(file.GetOwners("\\"));
        Assert.All(file.Entries, entry => Assert.Equal([entry], CodeOwnersFile.Parse(entry.Section + "\n" + entry, CodeOwnersDialect.GitLab).Entries));
    }

    [Fact]
    public void ParseSingleLineCodeOwnersWithSection()
    {
        var actual = CodeOwnersFile.Parse("[Test]\n* @user1 @user2", CodeOwnersDialect.GitLab).Entries;

        var expected = new[] { Entry("*", new CodeOwnersSection("Test"), User("user1"), User("user2")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ParseCodeOwners()
    {
        const string Content = "\n" +
                               "# This is a comment.\n" +
                               "# Each line is a file pattern followed by one or more owners.\n" +
                               "\n" +
                               "# These owners will be the default owners for everything in\n" +
                               "# the repo. Unless a later match takes precedence,\n" +
                               "# @global-owner1 and @global-owner2 will be requested for\n" +
                               "# review when someone opens a pull request.\n" +
                               "*       @global-owner1 @global-owner2\n" +
                               "\n" +
                               "# Order is important; the last matching pattern takes the most\n" +
                               "# precedence. When someone opens a pull request that only\n" +
                               "# modifies JS files, only @js-owner and not the global\n" +
                               "# owner(s) will be requested for a review.\n" +
                               "*.js    @js-owner #This is an inline comment.\n" +
                               "\n" +
                               "# You can also use email addresses if you prefer. They'll be\n" +
                               "# used to look up users just like we do for commit author\n" +
                               "# emails.\n" +
                               "*.go docs@example.com\n" +
                               "\n" +
                               "# In this example, @doctocat owns any files in the build/logs\n" +
                               "# directory at the root of the repository and any of its\n" +
                               "# subdirectories.\n" +
                               "/build/logs/ @doctocat\n" +
                               "\n" +
                               "# The `docs/*` pattern will match files like\n" +
                               "# `docs/getting-started.md` but not further nested files like\n" +
                               "# `docs/build-app/troubleshooting.md`.\n" +
                               "docs/*  docs@example.com\n" +
                               "\n" +
                               "# In this example, @octocat owns any file in an apps directory\n" +
                               "# anywhere in your repository.\n" +
                               "apps/ @octocat\n" +
                               "\n" +
                               "# In this example, @doctocat owns any file in the `/docs`\n" +
                               "# directory in the root of your repository.\n" +
                               "/docs/ @doctocat\n" +
                               "\n" +
                               "# In this example, @octocat owns any file in the `/apps`\n" +
                               "# directory in the root of your repository except for the `/apps/github`\n" +
                               "# subdirectory, as its owners are left empty.\n" +
                               "/apps/ @octocat\n" +
                               "/apps/github";

        var actual = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;

        var expected = new[]
        {
            Entry("*", User("global-owner1"), User("global-owner2")),
            Entry("*.js", User("js-owner")),
            Entry("*.go", Email("docs@example.com")),
            Entry("/build/logs/", User("doctocat")),
            Entry("docs/*", Email("docs@example.com")),
            Entry("apps/", User("octocat")),
            Entry("/docs/", User("doctocat")),
            Entry("/apps/", User("octocat")),
            Entry("/apps/github"),
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ParseLineEndingWithSpaces()
    {
        var actual = CodeOwnersFile.Parse("* @user1 @user2  ", CodeOwnersDialect.GitLab).Entries;

        var expected = new[] { Entry("*", User("user1"), User("user2")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ParseTwice()
    {
        const string Content = "* @user1 @user2  ";
        var parse1 = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;
        var parse2 = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;
        Assert.Equal(parse2, parse1);
    }

    [Fact]
    public void ParseCodeOwnersWithSections()
    {
        const string Content = "\n" +
                               "doc/ @user4 \n" +
                               "[Section]\n" +
                               "* @user1 @user2\n" +
                               "\n" +
                               "^[Optional Section]\n" +
                               "*.js @user2 @user3\n";

        var actual = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;

        var expected = new[]
        {
            Entry("doc/", User("user4")),
            Entry("*", new CodeOwnersSection("Section"), User("user1"), User("user2")),
            Entry("*.js", new CodeOwnersSection("Optional Section", isOptional: true), User("user2"), User("user3")),
        };
        Assert.Equal(expected, actual);
        Assert.True(actual[2].IsOptional);
    }

    [Fact]
    public void CodeOwnersSectionExample()
    {
        #region CodeOwnersSection_Example
        var content = """
            [Backend][2] @backend-team
            *.cs @csharp-owner

            ^[Optional]
            docs/* @docs-owner
            """;
        var file = CodeOwnersFile.Parse(content, CodeOwnersDialect.GitLab);

        var backend = file.Entries[0].Section!;
        Assert.Equal("Backend", backend.Name);
        Assert.Equal(2, backend.RequiredReviewerCount);

        var optional = file.Entries[1].Section!;
        Assert.Equal("Optional", optional.Name);
        Assert.True(optional.IsOptional);
        #endregion
    }

    [Fact]
    public void ParseCodeOwnersWithPatternsWithoutOwners()
    {
        const string Content = "* @user1\n" +
                               "*.txt \n" +
                               "*.js\n" +
                               "doc/ @user2\n" +
                               "*.md #Inline comment\n" +
                               "app/\n" +
                               " ";

        var actual = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;

        var expected = new[]
        {
            Entry("*", User("user1")),
            Entry("*.txt"),
            Entry("*.js"),
            Entry("doc/", User("user2")),
            Entry("*.md"),
            Entry("app/"),
        };
        Assert.Equal(expected, actual);
        Assert.Empty(actual[1].Owners);
    }

    [Fact]
    public void ParseCodeOwnersWithRequiredReviewerCount()
    {
        var actual = CodeOwnersFile.Parse("[Test][2]\n* @user1 @user2", CodeOwnersDialect.GitLab).Entries;

        var expected = new[] { Entry("*", new CodeOwnersSection("Test", requiredReviewerCount: 2), User("user1"), User("user2")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ParseCodeOwnersWithDefaultOwners()
    {
        var actual = CodeOwnersFile.Parse("[Test] @defaultOwner default.owner@example.com\n*", CodeOwnersDialect.GitLab).Entries;

        var section = new CodeOwnersSection("Test", requiredReviewerCount: 1, defaultOwners: [User("defaultOwner"), Email("default.owner@example.com")]);
        var expected = new[] { Entry("*", section, User("defaultOwner"), Email("default.owner@example.com")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ParseCodeOwnersWithDefaultOwnersOverriden()
    {
        var actual = CodeOwnersFile.Parse("[Test] @defaultOwner default.owner@example.com\n* @user1 @user2", CodeOwnersDialect.GitLab).Entries;

        var section = new CodeOwnersSection("Test", requiredReviewerCount: 1, defaultOwners: [User("defaultOwner"), Email("default.owner@example.com")]);
        var expected = new[] { Entry("*", section, User("user1"), User("user2")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ParseCodeOwnersWithRequiredReviewerCountAndDefaultOwners()
    {
        var actual = CodeOwnersFile.Parse("[Test][2] @defaultOwner default.owner@example.com\n*", CodeOwnersDialect.GitLab).Entries;

        var section = new CodeOwnersSection("Test", requiredReviewerCount: 2, defaultOwners: [User("defaultOwner"), Email("default.owner@example.com")]);
        var expected = new[] { Entry("*", section, User("defaultOwner"), Email("default.owner@example.com")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void OptionalSectionKeepsItsRequiredReviewerCount()
    {
        var actual = CodeOwnersFile.Parse("^[Test][2]\n* @user", CodeOwnersDialect.GitLab).Entries;

        var expected = new[] { Entry("*", new CodeOwnersSection("Test", isOptional: true, requiredReviewerCount: 2), User("user")) };
        Assert.Equal(expected, actual);

        var section = actual[0].Section!;
        Assert.True(section.IsOptional);
        Assert.False(section.IsMandatory);
        Assert.Equal(2, section.RequiredReviewerCount);
        Assert.True(actual[0].IsOptional);
        Assert.Equal("^[Test][2]", section.ToString());
    }

    [Fact]
    public void OptionalAndMandatorySectionsWithTheSameCountAreNotEqual()
    {
        var optional = CodeOwnersFile.Parse("^[Test][2]\n*", CodeOwnersDialect.GitLab).Entries[0].Section;
        var mandatory = CodeOwnersFile.Parse("[Test][2]\n*", CodeOwnersDialect.GitLab).Entries[0].Section;

        Assert.NotEqual(optional, mandatory);
    }

    [Fact]
    public void DefaultParseErrorReportsNoError()
    {
        Assert.Equal(CodeOwnersParseErrorKind.None, default(CodeOwnersParseError).Kind);
        Assert.Equal("no error", default(CodeOwnersParseError).ToString());

        Assert.True(CodeOwnersFile.TryParse("* @user1", CodeOwnersDialect.GitLab, out _, out var error));
        Assert.Equal(CodeOwnersParseErrorKind.None, error.Kind);
        Assert.Equal(default, error);
    }

    [Fact]
    public void SectionHeadingEdgeCase_ExtraSpaceBeforeRequiredReviewerCountShouldDiscardRestOfLine()
    {
        const string Content = "[Test1] [2]\n" +
                               "* @user\n" +
                               "\n" +
                               "[Test2] [2] @defaultOwner1\n" +
                               "*\n" +
                               "[Test3] @defaultOwner2 [2] @defaultOwner3\n" +
                               "*\n";

        var actual = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;

        var expected = new[]
        {
            Entry("*", new CodeOwnersSection("Test1", requiredReviewerCount: 1), User("user")),
            Entry("*", new CodeOwnersSection("Test2", requiredReviewerCount: 1)),
            Entry("*", new CodeOwnersSection("Test3", requiredReviewerCount: 1, defaultOwners: [User("defaultOwner2")]), User("defaultOwner2")),
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SectionHeadingEdgeCase_HashTagBeforeRequiredRewiewerCountShouldDiscardRestOfLine()
    {
        const string Content = "[Test1]#[2]\n" +
                               "* @user1\n" +
                               "[Test2] # [2]\n" +
                               "* @user2\n" +
                               "[Test3]#[2] @defaultOwner1\n" +
                               "*\n" +
                               "[Test4] # [2] @defaultOwner2\n" +
                               "*\n";

        var actual = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;

        var expected = new[]
        {
            Entry("*", new CodeOwnersSection("Test1", requiredReviewerCount: 1), User("user1")),
            Entry("*", new CodeOwnersSection("Test2", requiredReviewerCount: 1), User("user2")),
            Entry("*", new CodeOwnersSection("Test3", requiredReviewerCount: 1)),
            Entry("*", new CodeOwnersSection("Test4", requiredReviewerCount: 1)),
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SectionHeadingEdgeCase_DefaultOwnersDoNotNeedALeadingSpace()
    {
        const string Content = "[Test1]@defaultOwner1\n" +
                               "*\n" +
                               "[Test2][2]@defaultOwner2 docs@example.com\n" +
                               "*\n";

        var actual = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;

        var expected = new[]
        {
            Entry("*", new CodeOwnersSection("Test1", requiredReviewerCount: 1, defaultOwners: [User("defaultOwner1")]), User("defaultOwner1")),
            Entry("*", new CodeOwnersSection("Test2", requiredReviewerCount: 2, defaultOwners: [User("defaultOwner2"), Email("docs@example.com")]), User("defaultOwner2"), Email("docs@example.com")),
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SectionHeadingEdgeCase_IgnoreExtraSpacesBetweenDefaultOwners()
    {
        const string Content = "[Test1]  @defaultOwner1    @defaultOwner2\n" +
                               "*\n" +
                               "[Test2][2]  @defaultOwner3    @defaultOwner4\n" +
                               "*\n" +
                               "[Test3] \t @defaultOwner5  \t\t  @defaultOwner6\n" +
                               "*\n" +
                               "[Test4][2] \t @defaultOwner7  \t\t  @defaultOwner8\n" +
                               "*\n";

        var actual = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;

        var expected = new[]
        {
            Entry("*", new CodeOwnersSection("Test1", requiredReviewerCount: 1, defaultOwners: [User("defaultOwner1"), User("defaultOwner2")]), User("defaultOwner1"), User("defaultOwner2")),
            Entry("*", new CodeOwnersSection("Test2", requiredReviewerCount: 2, defaultOwners: [User("defaultOwner3"), User("defaultOwner4")]), User("defaultOwner3"), User("defaultOwner4")),
            Entry("*", new CodeOwnersSection("Test3", requiredReviewerCount: 1, defaultOwners: [User("defaultOwner5"), User("defaultOwner6")]), User("defaultOwner5"), User("defaultOwner6")),
            Entry("*", new CodeOwnersSection("Test4", requiredReviewerCount: 2, defaultOwners: [User("defaultOwner7"), User("defaultOwner8")]), User("defaultOwner7"), User("defaultOwner8")),
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ParseSectionWithCRLFLineEndings()
    {
        const string Content = "\r\n" +
                               "[Test1]\r\n" +
                               "* @user1\r\n" +
                               "\r\n" +
                               "[Test2][2]\r\n" +
                               "* @user2\r\n" +
                               "\r\n" +
                               "[Test3] @defaultOwner\r\n" +
                               "* @user3\r\n" +
                               " ";

        var actual = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;

        var expected = new[]
        {
            Entry("*", new CodeOwnersSection("Test1"), User("user1")),
            Entry("*", new CodeOwnersSection("Test2", requiredReviewerCount: 2), User("user2")),
            Entry("*", new CodeOwnersSection("Test3", requiredReviewerCount: 1, defaultOwners: [User("defaultOwner")]), User("user3")),
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void TryParseValidFile()
    {
        Assert.True(CodeOwnersFile.TryParse("[Test][2] @defaultOwner\n* @user1 docs@example.com\n", CodeOwnersDialect.GitLab, out var file, out var error));
        Assert.HasCount(1, file.Entries);
        Assert.HasCount(2, file.Entries[0].Owners);
        Assert.Equal(default, error);
    }

    [Fact]
    public void ParseSpan()
    {
        // The span is a slice of a larger buffer, so the parser cannot rely on it starting at index 0
        var buffer = "<<[Test][2] @defaultOwner\n* @user1 docs@example.com\n>>".ToCharArray();
        var actual = CodeOwnersFile.Parse(buffer.AsSpan(2, buffer.Length - 4), CodeOwnersDialect.GitLab).Entries;

        var expected = new[] { Entry("*", new CodeOwnersSection("Test", requiredReviewerCount: 2, defaultOwners: [User("defaultOwner")]), User("user1"), Email("docs@example.com")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void TryParseSpanValidFile()
    {
        var expected = new[] { Entry("*", User("user1")) };

        Assert.True(CodeOwnersFile.TryParse("* @user1".AsSpan(), CodeOwnersDialect.GitLab, out var file, out var error));
        Assert.Equal(expected, file.Entries);
        Assert.Equal(default, error);

        Assert.True(CodeOwnersFile.TryParse("* @user1".AsSpan(), CodeOwnersDialect.GitLab, out file));
        Assert.Equal(expected, file.Entries);
    }

    [Fact]
    public void ParseSpanInvalidFileReportsThePositionRelativeToTheSpan()
    {
        var buffer = "<<* @user1\n[Test][x]\n>>".ToCharArray();
        var expected = new CodeOwnersParseError(CodeOwnersParseErrorKind.InvalidRequiredReviewerCount, 2, 7);

        var exception = Assert.Throws<CodeOwnersParseException>(() => CodeOwnersFile.Parse(buffer.AsSpan(2, buffer.Length - 4), CodeOwnersDialect.GitLab));
        Assert.Equal(expected, exception.Error);

        Assert.False(CodeOwnersFile.TryParse(buffer.AsSpan(2, buffer.Length - 4), CodeOwnersDialect.GitLab, out var file, out var error));
        Assert.Null(file);
        Assert.Equal(expected, error);

        Assert.False(CodeOwnersFile.TryParse(buffer.AsSpan(2, buffer.Length - 4), CodeOwnersDialect.GitLab, out file));
        Assert.Null(file);
    }

    [Fact]
    public void ParseEmptySpan()
    {
        Assert.Empty(CodeOwnersFile.Parse([], CodeOwnersDialect.GitLab).Entries);
        Assert.Empty(CodeOwnersFile.Parse(ReadOnlySpan<char>.Empty, CodeOwnersDialect.GitLab).Entries);
    }

    [Fact]
    public void ErrorAndExceptionMessageDescribeTheProblem()
    {
        Assert.False(CodeOwnersFile.TryParse("* @user1\n[Test][x]\n", CodeOwnersDialect.GitLab, out _, out var error));
        Assert.Equal("line 2, position 7: the required reviewer count is not a positive integer", error.ToString());

        var exception = Assert.Throws<CodeOwnersParseException>(() => CodeOwnersFile.Parse("* @user1\n[Test][x]\n", CodeOwnersDialect.GitLab));
        Assert.Equal("The CODEOWNERS file is invalid at line 2, position 7: the required reviewer count is not a positive integer", exception.Message);
    }

    [Fact]
    public void CodeOwnersParseErrorExample()
    {
        #region CodeOwnersParseError_Example
        var isValid = CodeOwnersFile.TryParse("[Section\n* @user1", CodeOwnersDialect.GitLab, out var file, out var error);

        Assert.False(isValid);
        Assert.Null(file);
        Assert.Equal(CodeOwnersParseErrorKind.UnterminatedSectionHeader, error.Kind);
        Assert.Equal(1, error.LineNumber);
        Assert.Equal(1, error.LinePosition);
        #endregion
    }

    [Theory]
    [InlineData("[Backend\n*.cs @user1", CodeOwnersParseErrorKind.UnterminatedSectionHeader, 1, 1)]
    [InlineData("* @user1\n[Backend", CodeOwnersParseErrorKind.UnterminatedSectionHeader, 2, 1)]
    [InlineData("[Test][]\n* @user1", CodeOwnersParseErrorKind.InvalidRequiredReviewerCount, 1, 7)]
    [InlineData("[Test][1 2]\n* @user1", CodeOwnersParseErrorKind.InvalidRequiredReviewerCount, 1, 7)]
    [InlineData("[Test][+3]\n* @user1", CodeOwnersParseErrorKind.InvalidRequiredReviewerCount, 1, 7)]
    [InlineData("[Test][-3]\n* @user1", CodeOwnersParseErrorKind.InvalidRequiredReviewerCount, 1, 7)]
    [InlineData("[Test][abc]\n* @user1", CodeOwnersParseErrorKind.InvalidRequiredReviewerCount, 1, 7)]
    [InlineData("[Test][2\n* @user1", CodeOwnersParseErrorKind.UnterminatedRequiredReviewerCount, 1, 7)]
    [InlineData("* @ @user1", CodeOwnersParseErrorKind.EmptyOwner, 1, 3)]
    [InlineData("* @", CodeOwnersParseErrorKind.EmptyOwner, 1, 3)]
    [InlineData("[Test] @\n*", CodeOwnersParseErrorKind.EmptyOwner, 1, 8)]
    [InlineData("* justsometext", CodeOwnersParseErrorKind.InvalidOwner, 1, 3)]
    [InlineData("* missing.local.part@", CodeOwnersParseErrorKind.InvalidOwner, 1, 3)]
    [InlineData("[Test] justsometext\n*", CodeOwnersParseErrorKind.InvalidOwner, 1, 8)]
    [InlineData("[Test]justsometext\n*", CodeOwnersParseErrorKind.InvalidOwner, 1, 7)]
    [InlineData("[Test]@\n*", CodeOwnersParseErrorKind.EmptyOwner, 1, 7)]
    [InlineData("[Test][2]@a,\n*", CodeOwnersParseErrorKind.InvalidOwner, 1, 10)]
    [InlineData("* justsometext # @user1", CodeOwnersParseErrorKind.InvalidOwner, 1, 3)]
    // GitLab reads no owner in these words
    [InlineData("* @.", CodeOwnersParseErrorKind.InvalidOwner, 1, 3)]
    [InlineData("* @-a", CodeOwnersParseErrorKind.InvalidOwner, 1, 3)]
    [InlineData("* a@@b", CodeOwnersParseErrorKind.InvalidOwner, 1, 3)]
    [InlineData("* @@owner,", CodeOwnersParseErrorKind.InvalidOwner, 1, 3)]
    [InlineData("a\\\\ @user1 b", CodeOwnersParseErrorKind.InvalidOwner, 1, 12)]
    // Only a '\n' ends a line
    [InlineData("* @user1\r*.js @\r", CodeOwnersParseErrorKind.InvalidOwner, 1, 10)]
    [InlineData("* user@...", CodeOwnersParseErrorKind.InvalidOwner, 1, 3)]
    // The default owners of a section cannot have these characters
    [InlineData("[Test] first+last@example.com\n*", CodeOwnersParseErrorKind.InvalidOwner, 1, 8)]
    [InlineData("[Test] user@example.com, @a\n*", CodeOwnersParseErrorKind.InvalidOwner, 1, 8)]
    public void ParseInvalidFileThrows(string content, CodeOwnersParseErrorKind kind, int lineNumber, int linePosition)
    {
        var expected = new CodeOwnersParseError(kind, lineNumber, linePosition);

        var exception = Assert.Throws<CodeOwnersParseException>(() => CodeOwnersFile.Parse(content, CodeOwnersDialect.GitLab));
        Assert.Equal(expected, exception.Error);

        Assert.False(CodeOwnersFile.TryParse(content, CodeOwnersDialect.GitLab, out var file, out var error));
        Assert.Null(file);
        Assert.Equal(expected, error);

        Assert.False(CodeOwnersFile.TryParse(content, CodeOwnersDialect.GitLab, out file));
        Assert.Null(file);
    }

    [Fact]
    public void ParseThrowsOnTheFirstError()
    {
        const string Content = "* @user1\n" +
                               "[Test][x]\n" +
                               "*.js @\n" +
                               "\n" +
                               "*.go justsometext";

        var exception = Assert.Throws<CodeOwnersParseException>(() => CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab));

        Assert.Equal(new CodeOwnersParseError(CodeOwnersParseErrorKind.InvalidRequiredReviewerCount, 2, 7), exception.Error);
    }

    [Fact]
    public void ParseReportsTheLineNumberWithCarriageReturnLineEndings()
    {
        var exception = Assert.Throws<CodeOwnersParseException>(() => CodeOwnersFile.Parse("* @user1\r*.js @\r", CodeOwnersDialect.GitHub));

        Assert.Equal(new CodeOwnersParseError(CodeOwnersParseErrorKind.EmptyOwner, 2, 6), exception.Error);
    }

    [Fact]
    public void ParseCaretNotFollowedBySectionIsAPattern()
    {
        var actual = CodeOwnersFile.Parse("^file.txt @user1", CodeOwnersDialect.GitLab).Entries;

        var expected = new[] { Entry("^file.txt", User("user1")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ParseCaretFollowedBySpaceIsAPattern()
    {
        var actual = CodeOwnersFile.Parse("^ @user1", CodeOwnersDialect.GitLab).Entries;

        var expected = new[] { Entry("^", User("user1")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ParseDefaultOwnersSeparatedFromSectionNameByATab()
    {
        var actual = CodeOwnersFile.Parse("[Test]\t@defaultOwner\n*", CodeOwnersDialect.GitLab).Entries;

        var expected = new[] { Entry("*", new CodeOwnersSection("Test", requiredReviewerCount: 1, defaultOwners: [User("defaultOwner")]), User("defaultOwner")) };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ParseCommentAndPatternsWithCarriageReturnLineEndings()
    {
        const string Content = "# This is a comment.\r" +
                               "*.js @user1\r" +
                               "*.go @user2";

        var actual = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitHub).Entries;

        var expected = new[]
        {
            Entry(CodeOwnersDialect.GitHub, "*.js", "*.js", User("user1")),
            Entry(CodeOwnersDialect.GitHub, "*.go", "*.go", User("user2")),
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void GitLabReadsACarriageReturnAsAWhitespace()
    {
        Assert.Empty(CodeOwnersFile.Parse("# comment\r* @user1", CodeOwnersDialect.GitLab).Entries);

        var entry = Assert.Single(CodeOwnersFile.Parse("\v[Test]\r@a\f@b\r\n\f*.js\v\r\n", CodeOwnersDialect.GitLab).Entries);
        Assert.Equal("*.js @a @b", entry.ToString());
    }

    [Fact]
    public void GitLabSkipsTheLinesMadeOfUnicodeWhitespace()
    {
        var file = CodeOwnersFile.Parse("\u00A0\n \u0085\u3000 \n\u00A0 #\n", CodeOwnersDialect.GitLab);

        var entry = Assert.Single(file.Entries);
        Assert.Equal("\u00A0 #", entry.ToString());
        Assert.Equal([entry], CodeOwnersFile.Parse(entry.ToString(), CodeOwnersDialect.GitLab).Entries);
    }

    [Theory]
    [InlineData("[Test][0]", 1, "[Test]")]
    [InlineData("[Test][1]", 1, "[Test]")]
    [InlineData("[Test][ 02\t]", 2, "[Test][2]")]
    [InlineData("[Test][99999999999]", int.MaxValue, "[Test][2147483647]")]
    public void GitLabRequiresAtLeastOneApproval(string header, int expectedCount, string expectedHeader)
    {
        var section = Assert.Single(CodeOwnersFile.Parse(header + "\n*", CodeOwnersDialect.GitLab).Entries).Section!;

        Assert.Equal(expectedCount, section.RequiredReviewerCount);
        Assert.Equal(expectedHeader, section.ToString());
    }

    [Fact]
    public void EntriesFromDifferentLinesAreNotEqual()
    {
        var actual = CodeOwnersFile.Parse("* @user1\n*.js @user1", CodeOwnersDialect.GitLab).Entries;

        Assert.HasCount(2, actual);
        Assert.NotEqual(actual[0], actual[1]);
    }

    [Fact]
    public void IdenticalLinesProduceEqualEntries()
    {
        var actual = CodeOwnersFile.Parse("* @user1\n* @user1", CodeOwnersDialect.GitLab).Entries;

        Assert.HasCount(2, actual);
        Assert.Equal(actual[0], actual[1]);
    }

    [Fact]
    public void DocumentationExample_CompareEntries()
    {
        #region CodeOwners_CompareEntries
        var file = CodeOwnersFile.Parse("""
            foo*bar @team
            foo\*bar @team
            foo*bar @team # comment
            """, CodeOwnersDialect.GitHub);

        // The patterns only differ by a backslash, but they do not match the same paths
        Assert.Equal(file.Entries[0].Pattern, file.Entries[1].Pattern);
        Assert.NotEqual(file.Entries[0], file.Entries[1]);

        Assert.Equal(file.Entries[0], file.Entries[2]);
        #endregion
    }

    [Theory]
    [InlineData(CodeOwnersDialect.GitHub, "foo\\*bar", "foo*bar", "fooXbar")]
    [InlineData(CodeOwnersDialect.GitHub, "foo\\?bar", "foo?bar", "fooXbar")]
    [InlineData(CodeOwnersDialect.GitHub, "docs/\\*.md", "docs/*.md", "docs/README.md")]
    [InlineData(CodeOwnersDialect.GitLab, "foo\\*bar", "foo*bar", "fooXbar")]
    [InlineData(CodeOwnersDialect.GitLab, "foo\\?bar", "foo?bar", "fooXbar")]
    [InlineData(CodeOwnersDialect.GitLab, "docs/\\*.md", "docs/*.md", "docs/README.md")]
    public void EntriesThatDifferByTheirEscapesAreNotEqual(CodeOwnersDialect dialect, string escapedPattern, string pattern, string path)
    {
        var escaped = Assert.Single(CodeOwnersFile.Parse(escapedPattern + " @team", dialect).Entries);
        var unescaped = Assert.Single(CodeOwnersFile.Parse(pattern + " @team", dialect).Entries);

        // The patterns only differ by their backslashes, but they do not match the same paths
        Assert.Equal(escaped.Pattern, unescaped.Pattern);
        Assert.False(escaped.IsMatch(path));
        Assert.True(unescaped.IsMatch(path));

        AssertNotEqual(escaped, unescaped);
    }

    [Fact]
    public void GitLabEscapedExclamationMarkIsNotEqualToAnExclusion()
    {
        var exclusion = Assert.Single(CodeOwnersFile.Parse("!docs.md @team", CodeOwnersDialect.GitLab).Entries);
        var escaped = Assert.Single(CodeOwnersFile.Parse("\\!docs.md @team", CodeOwnersDialect.GitLab).Entries);

        Assert.Equal(exclusion.Pattern, escaped.Pattern);
        Assert.True(exclusion.IsExclusion);
        Assert.False(escaped.IsExclusion);

        AssertNotEqual(exclusion, escaped);
    }

    [Theory]
    [InlineData("/docs", "docs/guide.md")]
    [InlineData("!docs.md", "!docs.md")]
    public void EntriesOfDifferentDialectsAreNotEqual(string pattern, string path)
    {
        var github = Assert.Single(CodeOwnersFile.Parse(pattern, CodeOwnersDialect.GitHub).Entries);
        var gitlab = Assert.Single(CodeOwnersFile.Parse(pattern, CodeOwnersDialect.GitLab).Entries);

        // The entries are written the same way, but they do not match the same paths
        Assert.Equal(github.ToString(), gitlab.ToString());
        Assert.True(github.IsMatch(path));
        Assert.False(gitlab.IsMatch(path));

        AssertNotEqual(github, gitlab);
    }

    [Theory]
    [InlineData(CodeOwnersDialect.GitHub)]
    [InlineData(CodeOwnersDialect.GitLab)]
    public void EntriesWithTheSameEscapesAreEqual(CodeOwnersDialect dialect)
    {
        var first = Assert.Single(CodeOwnersFile.Parse("foo\\*bar @team", dialect).Entries);
        var second = Assert.Single(CodeOwnersFile.Parse("foo\\*bar\t@team # comment\n", dialect).Entries);

        // Matching caches the parsed pattern, which is not part of the value of the entry
        Assert.True(first.IsMatch("foo*bar"));

        Assert.Equal(first, second);
        Assert.True(first == second);
        Assert.False(first != second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void LastMatchingEntryOwnsThePath()
    {
        var actual = CodeOwnersFile.Parse("* @global1 @global2\n*.js @js-owner1 @js-owner2", CodeOwnersDialect.GitLab).Entries;

        var winner = actual.Last(entry => entry.Pattern is "*.js");
        Assert.Equal([User("js-owner1"), User("js-owner2")], winner.Owners);
    }

    [Fact]
    public void OwnerToStringRoundTrips()
    {
        var actual = CodeOwnersFile.Parse("[Test][2] @defaultOwner\n*.js @user1 docs@example.com", CodeOwnersDialect.GitLab).Entries;

        Assert.Equal("@user1", actual[0].Owners[0].ToString());
        Assert.Equal("docs@example.com", actual[0].Owners[1].ToString());
        Assert.Equal("*.js @user1 docs@example.com", actual[0].ToString());
        Assert.Equal("[Test][2] @defaultOwner", actual[0].Section?.ToString());
    }

    [Theory]
    [InlineData(CodeOwnersDialect.GitHub, "/src/My\\ Project/ @user1", "/src/My\\ Project/ @user1")]
    [InlineData(CodeOwnersDialect.GitHub, "\\#file.js @user1", "\\#file.js @user1")]
    [InlineData(CodeOwnersDialect.GitHub, "foo\\\\bar\\\tbaz", "foo\\\\bar\\\tbaz")]
    [InlineData(CodeOwnersDialect.GitHub, "a\\#b\\[c @user1", "a\\#b\\[c @user1")]
    [InlineData(CodeOwnersDialect.GitHub, "\\*.md @user1", "\\*.md @user1")]
    [InlineData(CodeOwnersDialect.GitHub, "docs\\\n", "docs")]
    [InlineData(CodeOwnersDialect.GitLab, "docs/\\[a\\].md @user1", "docs/\\[a\\].md @user1")]
    [InlineData(CodeOwnersDialect.GitHub, "[abc].txt @user1", "[abc].txt @user1")]
    [InlineData(CodeOwnersDialect.GitHub, "^[abc].txt @user1", "^[abc].txt @user1")]
    [InlineData(CodeOwnersDialect.GitLab, "\\[abc].txt @user1", "\\[abc].txt @user1")]
    [InlineData(CodeOwnersDialect.GitLab, "\\^[abc].txt @user1", "\\^[abc].txt @user1")]
    [InlineData(CodeOwnersDialect.GitLab, "^abc @user1", "^abc @user1")]
    public void EntryToStringEscapesThePattern(CodeOwnersDialect dialect, string content, string expected)
    {
        var entry = Assert.Single(CodeOwnersFile.Parse(content, dialect).Entries);

        Assert.Equal(expected, entry.ToString());
        Assert.Equal([entry], CodeOwnersFile.Parse(entry.ToString(), dialect).Entries);
    }

    [Fact]
    public void EntryToStringOfAnOptionalSectionIsAnEntry()
    {
        var entry = Assert.Single(CodeOwnersFile.Parse("^[Docs] @docs-team\ndocs/", CodeOwnersDialect.GitLab).Entries);

        Assert.True(entry.IsOptional);
        Assert.Equal("docs/ @docs-team", entry.ToString());
        Assert.Equal([entry], CodeOwnersFile.Parse(entry.Section + "\n" + entry, CodeOwnersDialect.GitLab).Entries);
    }

    [Fact]
    public void GitHubDialectParsesACharacterClassAsAPattern()
    {
        // '[abc].txt' is a valid gitignore-style pattern. GitLab reads the same line as a section header.
        var github = CodeOwnersFile.Parse("[abc].txt @user1", CodeOwnersDialect.GitHub).Entries;
        Assert.Equal([Entry(CodeOwnersDialect.GitHub, "[abc].txt", "[abc].txt", User("user1"))], github);

        // The text that follows the header is not an owner.
        Assert.False(CodeOwnersFile.TryParse("[abc].txt @user1", CodeOwnersDialect.GitLab, out _, out var error));
        Assert.Equal(new CodeOwnersParseError(CodeOwnersParseErrorKind.InvalidOwner, 1, 6), error);
    }

    [Fact]
    public void GitHubDialectHasNoSections()
    {
        const string Content = "[Backend]\n" +
                               "* @user1\n";

        var github = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitHub).Entries;
        Assert.Equal([Entry(CodeOwnersDialect.GitHub, "[Backend]", "[Backend]"), Entry(CodeOwnersDialect.GitHub, "*", "*", User("user1"))], github);
        Assert.All(github, entry => Assert.Null(entry.Section));

        var gitlab = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;
        Assert.Equal([Entry("*", new CodeOwnersSection("Backend"), User("user1"))], gitlab);
    }

    [Fact]
    public void GitHubDialectTreatsTheOptionalSectionMarkerAsAPatternCharacter()
    {
        const string Content = "^[Test][2]\n" +
                               "* @user1\n";

        var github = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitHub).Entries;
        Assert.Equal([Entry(CodeOwnersDialect.GitHub, "^[Test][2]", "^[Test][2]"), Entry(CodeOwnersDialect.GitHub, "*", "*", User("user1"))], github);

        var gitlab = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;
        Assert.True(gitlab[0].IsOptional);
    }

    [Theory]
    [InlineData("[Backend\n*.cs @user1")]
    [InlineData("[Test][x]\n* @user1")]
    [InlineData("[Test][2\n* @user1")]
    public void GitHubDialectDoesNotReportSectionErrors(string content)
    {
        // These are only errors because GitLab reads the line as a section header.
        Assert.True(CodeOwnersFile.TryParse(content, CodeOwnersDialect.GitHub, out var github));
        Assert.HasCount(2, github.Entries);

        Assert.False(CodeOwnersFile.TryParse(content, CodeOwnersDialect.GitLab, out _));
    }

    [Fact]
    public void BothDialectsAgreeOnAFileWithoutSections()
    {
        const string Content = "* @user1 @user2\n" +
                               "*.js @js-owner #comment\n" +
                               "docs/* docs@example.com\n" +
                               "/apps/github\n";

        var github = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitHub).Entries;
        var gitlab = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab).Entries;

        Assert.Equal(github.Select(entry => entry.ToString()), gitlab.Select(entry => entry.ToString()));
        Assert.Equal(github.Select(entry => entry.Pattern), gitlab.Select(entry => entry.Pattern));
        Assert.Equal(github.SelectMany(entry => entry.Owners), gitlab.SelectMany(entry => entry.Owners));
        Assert.All(github.Concat(gitlab), entry => Assert.Null(entry.Section));
    }

    [Theory]
    [InlineData("developer")]
    [InlineData("developers")]
    [InlineData("maintainer")]
    [InlineData("maintainers")]
    [InlineData("owner")]
    [InlineData("owners")]
    [InlineData("Maintainer")]
    public void GitLabDialectParsesRoles(string role)
    {
        var actual = CodeOwnersFile.Parse($"*.md @@{role}", CodeOwnersDialect.GitLab).Entries;

        Assert.Equal([Entry("*.md", Role(role))], actual);
        Assert.Equal(CodeOwnerType.Role, actual[0].Owners[0].Type);
        Assert.Equal($"@@{role}", actual[0].Owners[0].ToString());
    }

    [Fact]
    public void GitLabDialectParsesRolesAmongOtherOwners()
    {
        var actual = CodeOwnersFile.Parse("[Test] @@maintainer\n*.md @user1 @@developer docs@example.com", CodeOwnersDialect.GitLab).Entries;

        var section = new CodeOwnersSection("Test", defaultOwners: [Role("maintainer")]);
        Assert.Equal([Entry("*.md", section, User("user1"), Role("developer"), Email("docs@example.com"))], actual);
    }

    [Fact]
    public void GitLabDialectUsesRolesAsSectionDefaultOwners()
    {
        var actual = CodeOwnersFile.Parse("[Test] @@owners\n*.md", CodeOwnersDialect.GitLab).Entries;

        var section = new CodeOwnersSection("Test", defaultOwners: [Role("owners")]);
        Assert.Equal([Entry("*.md", section, Role("owners"))], actual);
        Assert.Equal("[Test] @@owners", section.ToString());
    }

    [Theory]
    // Only Developer, Maintainer and Owner are roles: everything else after '@@' identifies nobody.
    [InlineData("* @@user", CodeOwnersDialect.GitLab)]
    [InlineData("* @@guest", CodeOwnersDialect.GitLab)]
    [InlineData("* @@reporter", CodeOwnersDialect.GitLab)]
    [InlineData("[Test] @@user\n*", CodeOwnersDialect.GitLab)]
    // GitHub has no roles at all
    [InlineData("* @@maintainer", CodeOwnersDialect.GitHub)]
    [InlineData("* @@user", CodeOwnersDialect.GitHub)]
    public void UnknownRolesAreInvalidOwners(string content, CodeOwnersDialect dialect)
    {
        Assert.False(CodeOwnersFile.TryParse(content, dialect, out _, out var error));
        Assert.Equal(CodeOwnersParseErrorKind.InvalidOwner, error.Kind);
    }

    [Theory]
    [InlineData("* @us@er")]
    [InlineData("* @user@example.com")]
    public void AUsernameCannotContainAnAtSign(string content)
    {
        Assert.False(CodeOwnersFile.TryParse(content, CodeOwnersDialect.GitHub, out _, out var error));
        Assert.Equal(CodeOwnersParseErrorKind.InvalidOwner, error.Kind);
    }

    [Theory]
    [InlineData("* @a,")]
    [InlineData("* @a, @b")]
    [InlineData("* @a;")]
    [InlineData("* @b#c")]
    [InlineData("* @(user)")]
    [InlineData("* @us\\er")]
    [InlineData("* @us\u00E9r")]
    [InlineData("* @/team")]
    [InlineData("* @org/")]
    [InlineData("* @org//team")]
    [InlineData("* @-a")]
    [InlineData("* @org/-team")]
    [InlineData("* a@@")]
    [InlineData("* a@@b")]
    [InlineData("* a@")]
    public void GitHubNameThatNoUserHasIsAnInvalidOwner(string content)
    {
        Assert.False(CodeOwnersFile.TryParse(content, CodeOwnersDialect.GitHub, out _, out var error));
        Assert.Equal(new CodeOwnersParseError(CodeOwnersParseErrorKind.InvalidOwner, 1, 3), error);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("User-1")]
    [InlineData("user_company")]
    [InlineData("user-")]
    [InlineData("first.last")]
    [InlineData("org/team-name")]
    [InlineData("group/sub.group/sub_group")]
    public void ANameWithTheCharactersOfTheHostsIsAUsername(string name)
    {
        foreach (var dialect in Enum.GetValues<CodeOwnersDialect>())
        {
            Assert.Equal([User(name)], Assert.Single(CodeOwnersFile.Parse("* @" + name, dialect).Entries).Owners);
        }
    }

    [Theory]
    [InlineData("@user,", "@user")]
    [InlineData("@user;", "@user")]
    [InlineData("@org/", "@org")]
    [InlineData("@org//team", "@org")]
    [InlineData("@org/-team", "@org")]
    [InlineData("@org./team", "@org")]
    [InlineData("@us@er", "@us us@er")]
    [InlineData("@us\\er", "@us")]
    [InlineData("@us\u00E9r", "@us")]
    [InlineData("@b#c", "@b")]
    [InlineData("@user1,@user2", "@user1 user1,@user2 @user2")]
    [InlineData("(@user)", "(@user @user")]
    [InlineData("(@user-", "(@user @user-")]
    [InlineData("@user @user", "@user")]
    [InlineData("@User @user", "@User @user")]
    // GitLab does not allow the names that end with '.git' or '.atom'
    [InlineData("@user.git", "@user.gi")]
    [InlineData("@user.atom", "@user.ato")]
    [InlineData("@user.git/team", "@user.gi")]
    [InlineData("@a/b/c/d/e/f/g/h/i/j/k/l/m/n/o/p/q/r/s/t/u/v", "@a/b/c/d/e/f/g/h/i/j/k/l/m/n/o/p/q/r/s/t/u")]
    [InlineData("user@example.com,", "user@example.com")]
    [InlineData("user@example.com.", "user@example.com")]
    [InlineData("user@example.com;)", "user@example.com")]
    [InlineData("first+last@example.com", "first+last@example.com")]
    [InlineData("a@b@c", "a@b")]
    [InlineData("@user.", "@user")]
    [InlineData("@user...", "@user")]
    [InlineData("@org/team.", "@org/team")]
    [InlineData("@first.last", "@first.last")]
    public void GitLabFindsTheOwnersInAWord(string owner, string expectedOwner)
    {
        var entry = Assert.Single(CodeOwnersFile.Parse($"* {owner} @next", CodeOwnersDialect.GitLab).Entries);

        Assert.Equal(expectedOwner + " @next", string.Join(' ', entry.Owners));
        Assert.Equal([entry], CodeOwnersFile.Parse(entry.ToString(), CodeOwnersDialect.GitLab).Entries);
    }

    [Theory]
    [InlineData("user@example.com,")]
    [InlineData("a@b@c")]
    [InlineData("@user.")]
    [InlineData("@user.git")]
    [InlineData("@user @user")]
    public void GitHubOwnersAreReadAsWritten(string owner)
    {
        var entry = Assert.Single(CodeOwnersFile.Parse($"* {owner} @next", CodeOwnersDialect.GitHub).Entries);
        Assert.Equal($"* {owner} @next", entry.ToString());
    }

    [Fact]
    public void GitLabLimitsTheLengthOfTheOwners()
    {
        var name = new string('a', 256);
        var localPart = new string('b', 100);
        var domain = new string('c', 255);
        var entry = Assert.Single(CodeOwnersFile.Parse($"* @{name}aa b{localPart}@{domain}cc", CodeOwnersDialect.GitLab).Entries);

        Assert.Equal([User(name), Email(localPart + "@" + domain)], entry.Owners);
    }

    [Fact]
    public void GitLabReadsAnEmailAddressAndAUserInAWordWithPunctuation()
    {
        var entry = Assert.Single(CodeOwnersFile.Parse("* (@user-", CodeOwnersDialect.GitLab).Entries);

        Assert.Equal([Email("(@user"), User("user-")], entry.Owners);
    }

    [Fact]
    public void GitLabIgnoresTheTextAfterAnExclusion()
    {
        var file = CodeOwnersFile.Parse("[Docs] @docs\n!*.md not an owner\n!a\\  b\n*", CodeOwnersDialect.GitLab);

        Assert.Empty(file.Entries[0].Owners);
        Assert.Equal(["!*.md", "!a\\  #", "* @docs"], file.Entries.Select(entry => entry.ToString()));
        Assert.All(file.Entries, entry => Assert.Equal([entry], CodeOwnersFile.Parse(entry.Section + "\n" + entry, CodeOwnersDialect.GitLab).Entries));
        Assert.Empty(file.GetOwners("a.md"));
        Assert.Empty(file.GetOwners("a "));
        Assert.Equal([User("docs")], file.GetOwners("a"));
    }

    [Fact]
    public void GitLabReadsAWhitespaceAfterAnEscapedBackslashAsAPartOfThePattern()
    {
        var entry = Assert.Single(CodeOwnersFile.Parse("a\\\\ b @user1", CodeOwnersDialect.GitLab).Entries);

        Assert.Equal([User("user1")], entry.Owners);
        Assert.Equal("a b", entry.Pattern);
        Assert.Equal("a\\\\ b @user1", entry.ToString());
        Assert.True(entry.IsMatch("a b"));
        Assert.False(entry.IsMatch("a\\ b"));
    }

    [Theory]
    [InlineData("a\\\tb", "a b", true)]
    [InlineData("a\\\rb", "a b", true)]
    [InlineData("a\\\tb", "a\tb", false)]
    [InlineData("**\\/a", "b/a", true)]
    [InlineData("**\\/a", "a", false)]
    [InlineData("/**\\/a", "a", false)]
    [InlineData("/**\\/a", "b/a", true)]
    [InlineData("/**\\/a", "b/c/a", false)]
    [InlineData("/**\\/**\\/a", "b/c/a", true)]
    [InlineData("/\\", "a", false)]
    [InlineData("a/\\", "a/b", false)]
    public void GitLabEscapesOfFnmatch(string pattern, string path, bool expected)
    {
        Assert.Equal(expected, Assert.Single(CodeOwnersFile.Parse(pattern, CodeOwnersDialect.GitLab).Entries).IsMatch(path));
    }

    [Theory]
    [InlineData("stra\u00DFe", "STRASSE")]
    [InlineData("\uFB01le", "File")]
    [InlineData("\u212A", "k")]
    [InlineData("\u00C9quipe", "\u00E9quipe")]
    public void GitLabMergesTheSectionsWithTheUnicodeCaseFolding(string first, string second)
    {
        var file = CodeOwnersFile.Parse($"[{first}]\n* @a\n[{second}]\n* @b", CodeOwnersDialect.GitLab);

        Assert.Equal([User("b")], file.GetOwners("file"));
    }

    [Fact]
    public void GetOwnersReturnsARoleOnce()
    {
        var file = CodeOwnersFile.Parse("* @@owner\n[Docs]\n* @@Owners @@maintainer", CodeOwnersDialect.GitLab);

        Assert.Equal([Role("owner"), Role("maintainer")], file.GetOwners("a"));
    }

    [Fact]
    public void GitLabIgnoresTheDotAfterADefaultOwner()
    {
        var file = CodeOwnersFile.Parse("[Docs] @docs. docs@example.com.\n*", CodeOwnersDialect.GitLab);

        Assert.Equal([User("docs"), Email("docs@example.com")], Assert.Single(file.Entries).Owners);
    }

    [Fact]
    public void DocumentationExample_InlineComments()
    {
        #region CodeOwners_InlineComments
        const string Content = """
            *.rb @ruby-team # approved by @alice
            """;

        // GitHub ignores the comment
        var github = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitHub);
        Assert.Equal(["ruby-team"], github.GetOwners("app.rb").Select(owner => owner.Name));

        // GitLab has no inline comments: it reads the owners after the '#'
        var gitlab = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab);
        Assert.Equal(["ruby-team", "alice"], gitlab.GetOwners("app.rb").Select(owner => owner.Name));
        #endregion
    }

    [Fact]
    public void GitLabInlineCommentPreventsTheDefaultOwners()
    {
        var file = CodeOwnersFile.Parse("""
            *.rb @a # approved by @b

            [Docs] @docs
            *.md # nobody
            *.txt # ask @bob
            *.cs
            """, CodeOwnersDialect.GitLab);

        Assert.Equal([User("a"), User("b")], file.GetOwners("a.rb"));
        Assert.Empty(file.GetOwners("a.md"));
        Assert.Equal([User("bob")], file.GetOwners("a.txt"));
        Assert.Equal([User("docs")], file.GetOwners("a.cs"));

        // Without the '#', the entry would get the default owners when it is read back
        Assert.Equal("*.md #", file.Entries[1].ToString());
        Assert.Equal([file.Entries[1]], CodeOwnersFile.Parse(file.Entries[1].Section + "\n" + file.Entries[1], CodeOwnersDialect.GitLab).Entries);
    }

    [Theory]
    [InlineData("# nobody, really: a/b [x] ^ !", "")]
    [InlineData("#", "")]
    [InlineData("# @bob", "@bob")]
    [InlineData("#@bob", "#@bob @bob")]
    [InlineData("# (@bob), @alice. @org/team/", "(@bob @bob @alice @org/team")]
    [InlineData("# @a,@b", "@a a,@b @b")]
    [InlineData("# @ @. @-a @@ @@@owner @@guest", "")]
    [InlineData("# @@owner @@Developers x@@owner @@owner,", "@@owner @@Developers")]
    [InlineData("# docs@example.com, a@b@c @", "docs@example.com a@b")]
    [InlineData("# docs@... @bob,x@y", "@bob bob,x@y")]
    [InlineData("#\t@a\t@a", "@a")]
    public void GitLabReadsTheOwnersOfAnInlineComment(string comment, string expectedOwners)
    {
        var file = CodeOwnersFile.Parse("[Docs] @docs\n*.md @first " + comment + "\n*.txt " + comment + "\n", CodeOwnersDialect.GitLab);

        Assert.Equal(("@first " + expectedOwners).TrimEnd(), string.Join(' ', file.Entries[0].Owners));
        Assert.Equal(expectedOwners, string.Join(' ', file.Entries[1].Owners));
        Assert.All(file.Entries, entry => Assert.Equal([entry], CodeOwnersFile.Parse(entry.Section + "\n" + entry, CodeOwnersDialect.GitLab).Entries));
    }

    [Fact]
    public void GitHubIgnoresInlineComments()
    {
        var file = CodeOwnersFile.Parse("*.rb @a # approved by @b\n*.md # ask @bob", CodeOwnersDialect.GitHub);

        Assert.Equal([User("a")], file.GetOwners("a.rb"));
        Assert.Empty(file.GetOwners("a.md"));
    }

    [Fact]
    public void ParsedCollectionsCannotBeMutatedByCallers()
    {
        var file = CodeOwnersFile.Parse("[Test] @owner1\n* @user1\n*.js\n", CodeOwnersDialect.GitLab);

        Assert.IsNotType<List<CodeOwnersEntry>>(file.Entries);
        Assert.IsNotType<List<CodeOwner>>(file.Entries[0].Owners);
        Assert.IsNotType<List<CodeOwner>>(file.Entries[0].Section!.DefaultOwners);

        Assert.Throws<NotSupportedException>(() => ((IList<CodeOwnersEntry>)file.Entries).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<CodeOwner>)file.Entries[0].Owners).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<CodeOwner>)file.Entries[0].Section!.DefaultOwners).Clear());
    }

    [Fact]
    public void CodeOwnersFileFindEntriesExample()
    {
        #region CodeOwnersFile_FindEntries
        var file = CodeOwnersFile.Parse("""
            * @maintainers

            [Backend]
            *.cs @backend-team

            [Docs]
            *.md @docs-team
            /src/ @writers
            """, CodeOwnersDialect.GitLab);

        // GitLab applies the last matching entry of each section
        IReadOnlyList<CodeOwnersEntry> entries = file.FindEntries("src/Program.cs");
        Assert.Equal(["*", "*.cs", "/src/"], entries.Select(entry => entry.Pattern));
        Assert.Equal([null, "Backend", "Docs"], entries.Select(entry => entry.Section?.Name));
        #endregion
    }

    [Fact]
    public void CodeOwnersFileGetOwnersExample()
    {
        #region CodeOwnersFile_GetOwners
        var file = CodeOwnersFile.Parse("""
            * @maintainers
            *.md @docs-team
            /docs/internal/
            """, CodeOwnersDialect.GitHub);

        Assert.Equal(["maintainers"], file.GetOwners("src/Program.cs").Select(owner => owner.Name));
        Assert.Equal(["docs-team"], file.GetOwners("docs/README.md").Select(owner => owner.Name));

        // The last matching entry has no owners: the path is unowned
        Assert.Empty(file.GetOwners("docs/internal/notes.md"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_GitHubMatching()
    {
        #region CodeOwners_GitHubMatching
        var file = CodeOwnersFile.Parse("""
            /build/logs/ @doctocat
            docs/* docs@example.com
            **/logs @octocat
            /apps/github @github-team
            """, CodeOwnersDialect.GitHub);

        // A pattern that matches a directory owns everything below it
        Assert.Equal("/apps/github", Assert.Single(file.FindEntries("apps/github/src/main.js")).Pattern);
        Assert.Equal("**/logs", Assert.Single(file.FindEntries("deeply/nested/logs/app.log")).Pattern);

        // Except a pattern that ends with '/*': it only matches the files of the directory
        Assert.Equal("docs/*", Assert.Single(file.FindEntries("docs/getting-started.md")).Pattern);
        Assert.Empty(file.FindEntries("docs/build-app/troubleshooting.md"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_GitLabMatching()
    {
        #region CodeOwners_GitLabMatching
        var file = CodeOwnersFile.Parse("""
            /docs @docs-file-owner
            /docs/ @docs-team
            /src/** @src-team
            """, CodeOwnersDialect.GitLab);

        // Without a trailing '/', the pattern only matches a file
        Assert.Equal(["docs-file-owner"], file.GetOwners("docs").Select(owner => owner.Name));
        Assert.Equal(["docs-team"], file.GetOwners("docs/guide/index.md").Select(owner => owner.Name));

        // '/**' at the end only matches the names directly in the directory
        Assert.Equal(["src-team"], file.GetOwners("src/Program.cs").Select(owner => owner.Name));
        Assert.Empty(file.GetOwners("src/Api/Controller.cs"));
        #endregion
    }

    [Fact]
    public void DocumentationExample_GitLabExclusion()
    {
        #region CodeOwners_GitLabExclusion
        var file = CodeOwnersFile.Parse("""
            [Ruby]
            !/vendor/
            *.rb @ruby-team

            [Vendor]
            /vendor/ @vendor-team
            """, CodeOwnersDialect.GitLab);

        // An exclusion removes its section, whatever the order of the entries
        Assert.True(file.Entries[0].IsExclusion);
        Assert.Equal(["ruby-team"], file.GetOwners("app/models/user.rb").Select(owner => owner.Name));
        Assert.Equal(["vendor-team"], file.GetOwners("vendor/gems/gem.rb").Select(owner => owner.Name));
        #endregion
    }

    [Theory]
    [InlineData("*", "README.md", true)]
    [InlineData("*", "src/a/b.cs", true)]
    [InlineData("*", ".github/workflows/ci.yml", true)]
    [InlineData("*.js", "src/app.js", true)]
    [InlineData("*.js", "app.jsx", false)]
    [InlineData("*.js", "lib.js/index.ts", true)]
    [InlineData("*.MD", "README.md", false)]
    [InlineData("/build/logs/", "build/logs/a.log", true)]
    [InlineData("/build/logs/", "build/logs/2024/a.log", true)]
    [InlineData("/build/logs/", "src/build/logs/a.log", false)]
    [InlineData("/build/logs/", "build/logs", false)]
    [InlineData("docs/*", "docs/getting-started.md", true)]
    [InlineData("docs/*", "docs/build-app/troubleshooting.md", false)]
    [InlineData("docs/*", "src/docs/a.md", false)]
    [InlineData("/*", "README.md", true)]
    [InlineData("/*", "src/README.md", false)]
    [InlineData("apps/", "apps/a.js", true)]
    [InlineData("apps/", "src/apps/a/b.js", true)]
    [InlineData("apps/", "apps", false)]
    [InlineData("docs", "docs", true)]
    [InlineData("docs", "src/docs/a.md", true)]
    [InlineData("docs", "docs2/a.md", false)]
    [InlineData("**/logs", "logs/a.log", true)]
    [InlineData("**/logs", "deeply/nested/logs/a.log", true)]
    [InlineData("/apps/github", "apps/github", true)]
    [InlineData("/apps/github", "apps/github/a/b.js", true)]
    [InlineData("/apps/github", "apps/github2/a.js", false)]
    [InlineData("/apps/github", "src/apps/github/a.js", false)]
    [InlineData("/docs/**", "docs/a/b.md", true)]
    [InlineData("src/**/test", "src/test/a.cs", true)]
    [InlineData("src/**/test", "src/a/b/test/c.cs", true)]
    [InlineData("src/**/test", "lib/src/test/c.cs", false)]
    [InlineData("a?c", "abc", true)]
    [InlineData("a?c", "a/c", false)]
    [InlineData("[abc].txt", "[abc].txt", true)]
    [InlineData("[abc].txt", "a.txt", false)]
    [InlineData("!a.txt", "!a.txt", true)]
    [InlineData("!a.txt", "a.txt", false)]
    [InlineData("\\*.md", "*.md", true)]
    [InlineData("\\*.md", "README.md", false)]
    [InlineData("My\\ Project/", "My Project/a.cs", true)]
    [InlineData("\\#notes.txt", "#notes.txt", true)]
    [InlineData("*.js", "/src/app.js", true)]
    [InlineData("*", "", false)]
    [InlineData("/docs", "docs/index.md", true)]
    [InlineData("docs/*.md", "src/docs/index.md", false)]
    [InlineData("/src/**", "src/Api/Program.cs", true)]
    [InlineData("/[ab].txt", "a.txt", false)]
    [InlineData("src\\\\a.cs", "src/a.cs", false)]
    public void GitHubPatternMatching(string pattern, string path, bool expected)
    {
        var entry = Assert.Single(CodeOwnersFile.Parse(pattern + " @owner", CodeOwnersDialect.GitHub).Entries);
        Assert.Equal(expected, entry.IsMatch(path));
        Assert.False(entry.IsExclusion);
    }

    [Theory]
    [InlineData("*", "README.md", true)]
    [InlineData("*", "src/a/b.cs", true)]
    [InlineData("*", ".gitlab/ci.yml", true)]
    [InlineData("*.md", "docs/README.md", true)]
    [InlineData("*.md", ".github/a.md", true)]
    [InlineData("*.md", "a.md/b.txt", false)]
    [InlineData("docs", "docs", true)]
    [InlineData("docs", "src/docs", true)]
    [InlineData("docs", "docs/a.md", false)]
    [InlineData("/docs", "docs", true)]
    [InlineData("/docs", "docs/a.md", false)]
    [InlineData("/docs", "src/docs", false)]
    [InlineData("docs/", "docs/a/b.md", true)]
    [InlineData("docs/", "src/docs/a.md", true)]
    [InlineData("/docs/", "docs/a/b.md", true)]
    [InlineData("/docs/", "src/docs/a.md", false)]
    [InlineData("/docs/*", "docs/a.md", true)]
    [InlineData("/docs/*", "docs/a/b.md", false)]
    [InlineData("/docs/**", "docs/a.md", true)]
    [InlineData("/docs/**", "docs/a/b.md", false)]
    [InlineData("/docs/**/*.md", "docs/a.md", true)]
    [InlineData("/docs/**/*.md", "docs/a/b/c.md", true)]
    [InlineData("docs/*.md", "docs/a.md", true)]
    [InlineData("docs/*.md", "src/docs/a.md", true)]
    [InlineData("/[ab].txt", "a.txt", true)]
    [InlineData("/[ab].txt", "c.txt", false)]
    [InlineData("/[!ab].txt", "c.txt", true)]
    [InlineData("*.RB", "a.rb", false)]
    [InlineData("\\*.md", "*.md", true)]
    [InlineData("\\*.md", "README.md", false)]
    [InlineData("\\!a.txt", "!a.txt", true)]
    [InlineData("/", "a/b.txt", true)]
    [InlineData("*.md", "/docs/a.md", true)]
    [InlineData("/docs", "docs/index.md", false)]
    [InlineData("docs/*.md", "src/docs/index.md", true)]
    [InlineData("/src/**", "src/Api/Program.cs", false)]
    public void GitLabPatternMatching(string pattern, string path, bool expected)
    {
        var entry = Assert.Single(CodeOwnersFile.Parse(pattern + " @owner", CodeOwnersDialect.GitLab).Entries);
        Assert.Equal(expected, entry.IsMatch(path));
        Assert.False(entry.IsExclusion);
    }

    [Theory]
    [InlineData("!*.md", "a.md", true)]
    [InlineData("!/vendor/", "vendor/a.rb", true)]
    [InlineData("!/vendor/", "app/a.rb", false)]
    [InlineData("!", "README.md", true)]
    [InlineData("!", "docs/a/b.md", true)]
    [InlineData("!", ".gitlab/ci.yml", true)]
    public void GitLabExclusionPatternMatching(string pattern, string path, bool expected)
    {
        var entry = Assert.Single(CodeOwnersFile.Parse(pattern, CodeOwnersDialect.GitLab).Entries);
        Assert.True(entry.IsExclusion);
        Assert.Equal(pattern, entry.Pattern);
        Assert.Equal(expected, entry.IsMatch(path));
    }

    [Theory]
    [InlineData(CodeOwnersDialect.GitHub, "*", "docs/a\\b.md", true)]
    [InlineData(CodeOwnersDialect.GitHub, "*.md", "docs/a\\b.md", true)]
    [InlineData(CodeOwnersDialect.GitHub, "/docs/", "docs/a\\b.md", true)]
    [InlineData(CodeOwnersDialect.GitHub, "*.js", "docs/a\\b.md", false)]
    [InlineData(CodeOwnersDialect.GitHub, "/docs/a/", "docs/a\\b.md", false)]
    [InlineData(CodeOwnersDialect.GitHub, "/a/", "a\\b.md", false)]
    [InlineData(CodeOwnersDialect.GitHub, "b.md", "a\\b.md", false)]
    [InlineData(CodeOwnersDialect.GitHub, "/*", "a\\b.md", true)]
    [InlineData(CodeOwnersDialect.GitHub, "a\\\\b.md", "a\\b.md", true)]
    [InlineData(CodeOwnersDialect.GitLab, "*", "docs/a\\b.md", true)]
    [InlineData(CodeOwnersDialect.GitLab, "*.md", "docs/a\\b.md", true)]
    [InlineData(CodeOwnersDialect.GitLab, "/docs/", "docs/a\\b.md", true)]
    [InlineData(CodeOwnersDialect.GitLab, "*.js", "docs/a\\b.md", false)]
    [InlineData(CodeOwnersDialect.GitLab, "/docs/a/", "docs/a\\b.md", false)]
    [InlineData(CodeOwnersDialect.GitLab, "/a/", "a\\b.md", false)]
    [InlineData(CodeOwnersDialect.GitLab, "b.md", "a\\b.md", false)]
    [InlineData(CodeOwnersDialect.GitLab, "/*", "a\\b.md", true)]
    [InlineData(CodeOwnersDialect.GitLab, "a\\\\b.md", "a\\b.md", true)]
    public void PatternMatchingPathWithBackslashInFileName(CodeOwnersDialect dialect, string pattern, string path, bool expected)
    {
        var file = CodeOwnersFile.Parse(pattern + " @team", dialect);
        var entry = Assert.Single(file.Entries);
        Assert.Equal(expected, entry.IsMatch(path));
        Assert.Equal(expected, file.GetOwners(path).Count is 1);
    }

    [Fact]
    public void GitHubFindEntriesReturnsTheLastMatchingEntry()
    {
        var file = CodeOwnersFile.Parse("""
            * @global
            *.js @js-owner
            /apps/ @octocat
            /apps/github
            """, CodeOwnersDialect.GitHub);

        Assert.Same(file.Entries[0], Assert.Single(file.FindEntries("README.md")));
        Assert.Same(file.Entries[1], Assert.Single(file.FindEntries("src/app.js")));
        Assert.Same(file.Entries[2], Assert.Single(file.FindEntries("apps/app.js")));
        Assert.Same(file.Entries[3], Assert.Single(file.FindEntries("apps/github/app.js")));
        Assert.Empty(file.GetOwners("apps/github/app.js"));
    }

    [Fact]
    public void GitHubFindEntriesReturnsNothingWhenNoEntryMatches()
    {
        var file = CodeOwnersFile.Parse("*.js @js-owner", CodeOwnersDialect.GitHub);

        Assert.Empty(file.FindEntries("README.md"));
        Assert.Empty(file.GetOwners("README.md"));
    }

    [Fact]
    public void GitHubHasNoSections()
    {
        var file = CodeOwnersFile.Parse("""
            * @global
            [Docs]
            *.md @docs
            """, CodeOwnersDialect.GitHub);

        Assert.Equal(["docs"], file.GetOwners("README.md").Select(owner => owner.Name));
    }

    [Fact]
    public void GitLabMergesTheSectionsWithTheSameName()
    {
        var file = CodeOwnersFile.Parse("""
            [Docs]
            *.md @first
            [Backend]
            *.cs @backend
            [docs]
            /docs/ @second
            """, CodeOwnersDialect.GitLab);

        Assert.Equal(["second"], file.GetOwners("docs/README.md").Select(owner => owner.Name));
        Assert.Equal(["first"], file.GetOwners("README.md").Select(owner => owner.Name));
    }

    [Fact]
    public void GitLabOrdersTheEntriesByTheFirstHeaderOfTheirSection()
    {
        var file = CodeOwnersFile.Parse("""
            [Docs]
            /src/README.md @first
            [Backend]
            /src/ @backend
            [docs]
            *.md @second
            """, CodeOwnersDialect.GitLab);

        Assert.Equal(["second", "backend"], file.GetOwners("src/README.md").Select(owner => owner.Name));
    }

    [Fact]
    public void GitLabKeepsTheDefaultSectionApart()
    {
        var file = CodeOwnersFile.Parse("""
            *.md @default
            [Docs]
            *.md @docs
            """, CodeOwnersDialect.GitLab);

        Assert.Equal(["default", "docs"], file.GetOwners("README.md").Select(owner => owner.Name));
    }

    [Fact]
    public void GitLabMergesEverySectionWithTheSameNameIgnoringCase()
    {
        var file = CodeOwnersFile.Parse("""
            *.md @default
            [Docs]
            *.md @first
            [Backend]
            *.cs @backend
            [DOCS]
            /src/ @second
            [docs]
            /src/legacy/ @third
            [BACKEND]
            /src/legacy/ @legacy-backend
            """, CodeOwnersDialect.GitLab);

        Assert.Equal(["*.md", "*.md"], file.FindEntries("README.md").Select(entry => entry.Pattern));
        Assert.Equal(["*.md", "/src/"], file.FindEntries("src/README.md").Select(entry => entry.Pattern));
        Assert.Equal(["*.md", "/src/legacy/", "/src/legacy/"], file.FindEntries("src/legacy/README.md").Select(entry => entry.Pattern));
        Assert.Equal(["third", "legacy-backend"], file.GetOwners("src/legacy/Program.cs").Select(owner => owner.Name));
        Assert.Equal(["second", "backend"], file.GetOwners("src/Program.cs").Select(owner => owner.Name));
    }

    [Fact]
    public void GitLabExclusionInAMergedSectionRemovesTheMatchOfAnEarlierHeader()
    {
        var file = CodeOwnersFile.Parse("""
            * @default
            [Docs]
            *.md @docs
            [Other]
            *.md @other
            [docs]
            !/CHANGELOG.md
            /guide/ @guide
            """, CodeOwnersDialect.GitLab);

        Assert.Equal(["default", "other"], file.GetOwners("CHANGELOG.md").Select(owner => owner.Name));
        Assert.Equal(["default", "docs", "other"], file.GetOwners("README.md").Select(owner => owner.Name));
        Assert.Equal(["default", "guide", "other"], file.GetOwners("guide/README.md").Select(owner => owner.Name));
    }

    [Fact]
    public void GitLabFindEntriesFromSeveralThreads()
    {
        var file = CodeOwnersFile.Parse("""
            * @default
            [Docs]
            *.md @docs
            [Backend]
            *.cs @backend
            [docs]
            /src/ @src-docs
            """, CodeOwnersDialect.GitLab);

        Parallel.For(0, 64, _ =>
        {
            Assert.Equal(["*", "*.md"], file.FindEntries("README.md").Select(entry => entry.Pattern));
            Assert.Equal(["*", "/src/", "*.cs"], file.FindEntries("src/Program.cs").Select(entry => entry.Pattern));
        });
    }

    [Fact]
    public void GitLabExclusionOnlyRemovesItsSection()
    {
        var file = CodeOwnersFile.Parse("""
            * @default
            [Docs]
            *.md @docs
            !/CHANGELOG.md
            [Other]
            *.md @other
            """, CodeOwnersDialect.GitLab);

        Assert.Equal(["default", "other"], file.GetOwners("CHANGELOG.md").Select(owner => owner.Name));
        Assert.Equal(["default", "docs", "other"], file.GetOwners("README.md").Select(owner => owner.Name));
    }

    [Fact]
    public void GitLabExclusionWithoutPatternRemovesItsSectionForEveryPath()
    {
        // GitLab normalizes the empty pattern left by a lone '!' to "/**/**/*", which matches every path
        var file = CodeOwnersFile.Parse("""
            * @default
            [Docs]
            *.md @docs-team
            !
            """, CodeOwnersDialect.GitLab);

        Assert.True(file.Entries[^1].IsExclusion);
        Assert.Equal(["default"], file.GetOwners("README.md").Select(owner => owner.Name));
        Assert.Equal(["default"], file.GetOwners("docs/guide/index.md").Select(owner => owner.Name));
    }

    [Fact]
    public void GitLabEscapedExclamationMarkIsNotAnExclusion()
    {
        var file = CodeOwnersFile.Parse("\\!important.txt @owner", CodeOwnersDialect.GitLab);

        Assert.False(file.Entries[0].IsExclusion);
        Assert.Equal("!important.txt", file.Entries[0].Pattern);
        Assert.Equal(["owner"], file.GetOwners("!important.txt").Select(owner => owner.Name));
    }

    [Fact]
    public void GetOwnersRemovesDuplicates()
    {
        var file = CodeOwnersFile.Parse("""
            * @maintainers
            [Docs]
            *.md @maintainers @docs
            """, CodeOwnersDialect.GitLab);

        Assert.Equal(["maintainers", "docs"], file.GetOwners("README.md").Select(owner => owner.Name));
    }

    [Fact]
    public void GetOwnersRemovesTheDuplicatesOfOneEntry()
    {
        var file = CodeOwnersFile.Parse("* @owner @owner", CodeOwnersDialect.GitHub);

        Assert.Equal(["owner"], file.GetOwners("README.md").Select(owner => owner.Name));
        Assert.Equal(2, file.Entries[0].Owners.Count);
    }

    [Fact]
    public void GetOwnersRemovesTheDuplicatesThatDifferByCase()
    {
        foreach (var dialect in Enum.GetValues<CodeOwnersDialect>())
        {
            var file = CodeOwnersFile.Parse("* @User @user docs@example.com Docs@Example.com @USER", dialect);

            Assert.Equal([User("User"), Email("docs@example.com")], file.GetOwners("README.md"));
            Assert.HasCount(5, file.Entries[0].Owners);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(100_000)]
    public void GetOwnersKeepsTheOrderOfManyOwners(int count)
    {
        // With a quadratic search, 100,000 owners take several seconds
        var names = Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"u{i}")).ToArray();
        var file = CodeOwnersFile.Parse("* @" + string.Join(" @", names) + " @" + string.Join(" @", names.Reverse()).ToUpperInvariant(), CodeOwnersDialect.GitHub);

        Assert.Equal(names, file.GetOwners("README.md").Select(owner => owner.Name));
    }

    [Fact]
    public void DocumentationExample_MergedOptionalSection()
    {
        #region CodeOwners_MergedOptionalSection
        var file = CodeOwnersFile.Parse("""
            [Docs]
            *.md @docs-team

            ^[Docs]
            /guides/ @writers
            """, CodeOwnersDialect.GitLab);

        // The header of the entry is optional, but the merged section is required
        CodeOwnersEntry entry = Assert.Single(file.FindEntries("guides/index.md"));
        Assert.True(entry.Section!.IsOptional);
        Assert.False(entry.IsOptional);
        #endregion
    }

    [Theory]
    [InlineData("^[Docs]\n*.md @a", true)]
    [InlineData("^[Docs]\n*.txt @b\n^[docs]\n*.md @a", true)]
    [InlineData("[Docs]\n*.txt @b\n^[docs]\n*.md @a", false)]
    [InlineData("^[Docs]\n*.md @a\n[DOCS]\n*.txt @b", false)]
    [InlineData("^[Docs]\n*.md @a\n[Docs]\n!*.txt", false)]
    [InlineData("[Other]\n*.txt @b\n^[Docs]\n*.md @a", true)]
    // A header without entries does not count
    [InlineData("[Docs]\n^[Docs]\n*.md @a", true)]
    // The required entry is replaced
    [InlineData("[Docs]\n*.md @b\n^[Docs]\n*.md @a", true)]
    [InlineData("*.txt @b\n^[codeowners]\n*.md @a", false)]
    public void GitLabMergedSectionIsOptionalWhenAllItsEntriesAre(string content, bool expected)
    {
        var file = CodeOwnersFile.Parse(content, CodeOwnersDialect.GitLab);

        var entry = file.FindEntries("a.md")[^1];
        Assert.Equal([User("a")], entry.Owners);
        Assert.Equal(expected, entry.IsOptional);
        Assert.True(entry.Section!.IsOptional);
    }

    [Theory]
    [InlineData("!*.rb\n*.rb @ruby", "a.rb", "ruby")]
    [InlineData("*.rb @ruby\n!*.rb", "a.rb", "")]
    [InlineData("!*.rb\n*.rb @ruby\n!*.rb", "a.rb", "")]
    [InlineData("!*.rb\n/**/*.rb @ruby", "a.rb", "ruby")]
    [InlineData("!*\n/ @ruby", "a.rb", "ruby")]
    [InlineData("!/docs/\n/docs/**/* @docs", "docs/a.md", "docs")]
    [InlineData("!\\#a\n/**/#a @a", "#a", "a")]
    [InlineData("!a\\\tb\na\\ b @a", "a b", "a")]
    // The patterns match the same path, but they are not the same pattern
    [InlineData("!*.rb\na.rb @ruby", "a.rb", "")]
    // An entry only replaces the entries of its section
    [InlineData("!*.rb\n[Ruby]\n*.rb @ruby", "a.rb", "ruby")]
    [InlineData("[Ruby]\n!*.rb\n[Other]\n*.rb @other\n[ruby]\n*.rb @ruby", "a.rb", "ruby other")]
    public void GitLabEntryReplacesTheEntriesWithTheSamePattern(string content, string path, string expectedOwners)
    {
        var file = CodeOwnersFile.Parse(content, CodeOwnersDialect.GitLab);

        Assert.Equal(expectedOwners, string.Join(' ', file.GetOwners(path).Select(owner => owner.Name)));
    }

    [Theory]
    [InlineData("*.md @default\n[codeowners]\n!*.md", "")]
    [InlineData("*.md @default\n[codeowners]\n*.md @other", "other")]
    [InlineData("*.md @default\n[Docs]\n*.md @docs\n[CodeOwners]\n*.md @other", "other docs")]
    [InlineData("[Docs]\n*.md @docs\n[codeowners]\n*.md @other", "other docs")]
    // GitLab compares the first header with case
    [InlineData("*.md @default\n[CodeOwners]\n*.md @other", "default other")]
    [InlineData("*.md @default\n[CodeOwners]\n*.md @other\n[CodeOwners]\n*.md @third", "third other")]
    public void GitLabSectionNamedCodeOwnersIsTheDefaultSection(string content, string expectedOwners)
    {
        var file = CodeOwnersFile.Parse(content, CodeOwnersDialect.GitLab);

        Assert.Equal(expectedOwners, string.Join(' ', file.GetOwners("a.md").Select(owner => owner.Name)));
    }

    [Fact]
    public void GitLabOrdersTheSectionsByTheirFirstHeaderEvenWithoutEntries()
    {
        var file = CodeOwnersFile.Parse("[A]\n[B]\n* @b\n[A]\n* @a", CodeOwnersDialect.GitLab);

        Assert.Equal(["a", "b"], file.GetOwners("README.md").Select(owner => owner.Name));
    }

    [Fact]
    public void FindEntriesAndIsMatchRejectNull()
    {
        var file = CodeOwnersFile.Parse("* @owner", CodeOwnersDialect.GitHub);

        Assert.Throws<ArgumentNullException>("path", () => file.FindEntries(null!));
        Assert.Throws<ArgumentNullException>("path", () => file.GetOwners(null!));
        Assert.Throws<ArgumentNullException>("path", () => file.Entries[0].IsMatch(null!));
    }
}
