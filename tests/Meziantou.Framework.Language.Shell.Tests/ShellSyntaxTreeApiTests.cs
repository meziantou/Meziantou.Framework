namespace Meziantou.Framework.Language.Shell.Tests;

/// <summary>Behaviour of the tree-level APIs: expression parsing, diffing, and structural comparison.</summary>
public sealed class ShellSyntaxTreeApiTests
{
    [Fact]
    public void GetChanges_ReportsOnlyTheTextThatDiffers()
    {
        var original = ShellSyntaxTree.ParseText("echo one\necho two\necho three\n", ShellDialect.Bash);
        var updated = original.WithChanges(new TextChange(new TextSpan(14, 3), "TWO"));

        var change = Assert.Single(updated.GetChanges(original));

        Assert.Equal(new TextSpan(14, 3), change.Span);
        Assert.Equal("TWO", change.NewText);
    }

    [Theory]
    [InlineData("echo a", "echo b", "b")]
    [InlineData("abc", "axc", "x")]
    [InlineData("same", "same tail", " tail")]
    [InlineData("head same", "same", "")]
    public void GetChanges_TrimsTheCommonPrefixAndSuffix(string oldText, string newText, string expectedInsert)
    {
        var oldTree = ShellSyntaxTree.ParseText(oldText, ShellDialect.Bash);
        var newTree = ShellSyntaxTree.ParseText(newText, ShellDialect.Bash);

        var change = Assert.Single(newTree.GetChanges(oldTree));

        Assert.Equal(expectedInsert, change.NewText);

        // Applying the change to the old text must reproduce the new text exactly.
        Assert.Equal(newText, SourceText.From(oldText).WithChanges([change]).Text);
    }

    [Fact]
    public void GetChanges_ReturnsNothingForIdenticalText()
    {
        var tree = ShellSyntaxTree.ParseText("echo a", ShellDialect.Bash);

        Assert.Empty(tree.GetChanges(ShellSyntaxTree.ParseText("echo a", ShellDialect.Bash)));
    }

    [Fact]
    public void GetChanges_DoesNotSplitASurrogatePair()
    {
        var oldTree = ShellSyntaxTree.ParseText("echo \U0001F600", ShellDialect.Bash);
        var newTree = ShellSyntaxTree.ParseText("echo \U0001F601", ShellDialect.Bash);

        var change = Assert.Single(newTree.GetChanges(oldTree));

        Assert.Equal("echo \U0001F601", SourceText.From("echo \U0001F600").WithChanges([change]).Text);
    }

    [Theory]
    [InlineData("echo   a", "echo a")]
    [InlineData("echo a # comment", "echo a")]
    [InlineData("if true; then x; fi", "if true;then x;fi")]
    [InlineData("echo a\n\n\n", "echo a\n")]
    [InlineData("# leading\necho a", "echo a")]
    public void IsEquivalentTo_IgnoresFormatting(string left, string right)
    {
        var a = ShellSyntaxTree.ParseText(left, ShellDialect.Bash);
        var b = ShellSyntaxTree.ParseText(right, ShellDialect.Bash);

        Assert.True(AreEquivalent(a, b));
        Assert.True(AreEquivalent(b, a));
    }

    [Theory]
    [InlineData("echo a", "echo b")]
    [InlineData("echo a", "echo a b")]
    [InlineData("echo a", "printf a")]
    [InlineData("echo 'a'", "echo a")]
    [InlineData("if x; then y; fi", "if x; then z; fi")]
    public void IsEquivalentTo_SeesRealDifferences(string left, string right)
    {
        var a = ShellSyntaxTree.ParseText(left, ShellDialect.Bash);
        var b = ShellSyntaxTree.ParseText(right, ShellDialect.Bash);

        Assert.False(AreEquivalent(a, b));
    }

    [Fact]
    public void IsEquivalentTo_NeverMatchesAcrossDialects()
    {
        var bash = ShellSyntaxTree.ParseText("echo a", ShellDialect.Bash);
        var zsh = ShellSyntaxTree.ParseText("echo a", ShellDialect.Zsh);

        Assert.False(AreEquivalent(bash, zsh));
        Assert.False(AreEquivalent(bash, null));
    }

    [Fact]
    public void WithRoot_RefusesARootThatIsNotAScript()
    {
        SyntaxTree tree = ShellSyntaxTree.ParseText("echo a", ShellDialect.Bash);
        var other = ShellSyntaxTree.ParseText("echo b", ShellDialect.Bash).GetRoot();

        Assert.Throws<ArgumentException>("root", () => tree.WithRoot(other.Statements.Statements[0]));
        Assert.Equal("echo b", tree.WithRoot(other).GetText().Text);
    }

    [Fact]
    public void IsEquivalentTo_NeverMatchesAnotherLanguage()
    {
        var tree = ShellSyntaxTree.ParseText("echo a", ShellDialect.Bash);

        Assert.False(tree.IsEquivalentTo(new OtherLanguageTree(tree)));
    }

    [Fact]
    public void IsEquivalentTo_ComparesTheTreesOfDifferentNestingLimits()
    {
        var shallow = new ShellParseOptions(ShellDialect.Bash) { MaxRecursionDepth = 1 };

        Assert.False(AreEquivalent(ShellSyntaxTree.ParseText("echo $(echo $(echo a))", shallow), ShellSyntaxTree.ParseText("echo $(echo $(echo a))", ShellDialect.Bash)));
        Assert.True(AreEquivalent(ShellSyntaxTree.ParseText("echo a", shallow), ShellSyntaxTree.ParseText("echo a", ShellDialect.Bash)));
    }

    [Fact]
    public void NodesCanBeComparedStructurallyToo()
    {
        var a = ShellSyntaxTree.ParseText("echo   a", ShellDialect.Bash).GetRoot().Statements.Statements[0];
        var b = ShellSyntaxTree.ParseText("echo a", ShellDialect.Bash).GetRoot().Statements.Statements[0];

        Assert.True(a.IsEquivalentTo(b));
        Assert.True(a.IsEquivalentTo(a));
        Assert.False(a.IsEquivalentTo(null));
    }

    /// <summary>Compares the trees through both overloads, which must agree.</summary>
    private static bool AreEquivalent(ShellSyntaxTree tree, ShellSyntaxTree? other)
    {
        var result = tree.IsEquivalentTo(other);
        Assert.Equal(result, ((SyntaxTree)tree).IsEquivalentTo(other));

        return result;
    }

    /// <summary>A tree of another language, with the root of an existing tree.</summary>
    private sealed class OtherLanguageTree(ShellSyntaxTree tree) : SyntaxTree
    {
        public override string? FilePath => null;

        public override SourceText GetText() => tree.GetText();

        protected override SyntaxNode GetRootCore() => tree.GetRoot();

        protected override SyntaxTree WithChangedTextCore(SourceText newText) => throw new NotSupportedException();

        protected override SyntaxTree WithRootCore(SyntaxNode root) => throw new NotSupportedException();
    }
}
