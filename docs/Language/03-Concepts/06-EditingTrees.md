---
title: Editing trees
description: Replace, insert and remove nodes without reformatting the rest of the text, build new nodes, edit by text, and get the text changes.
---

Trees are immutable: an edit returns a new root and leaves the old one as it was. The new root shares every node the edit did not touch with the old one, so the rest of the text, its layout and its comments are kept exactly.

## Replace a node

[ReplaceNode](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.ReplaceNode) is an extension method on any node. Call it on the root, with a node of that root and its replacement. It returns the same type as the root, so editing a document gives back a document:

<!-- ref:../../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs;region=XmlSyntaxTree_Editing;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = XmlSyntaxTree.ParseText("<root><a>1</a><b>2</b></root>");
var root = (XmlElementSyntax)tree.GetRoot().Nodes[0];
var b = root.Content.OfType<XmlElementSyntax>().Single(element => element.Name == "b");

XmlDocumentSyntax updated = tree.GetRoot().ReplaceNode(b, b.WithInnerText("two"));

Assert.Equal("<root><a>1</a><b>two</b></root>", updated.ToFullString());

// <a> was not touched, so it is the very same node.
Assert.True(root.Content[0].IsIncrementallyIdenticalTo(((XmlElementSyntax)updated.Nodes[0]).Content[0]));
```
<!-- endref -->

[IsIncrementallyIdenticalTo](cref:Meziantou.Framework.Language.SyntaxNode.IsIncrementallyIdenticalTo) says whether two nodes are the very same node, which is the case for every part of the old tree that the edit did not touch.

Every node has a `With…` method for each of its parts, such as `WithName`, `WithValue` or `WithInnerText`, which returns a copy of the node with that part changed. Use them to build the replacement from the node you replace.

[ReplaceNode](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.ReplaceNode) throws an `ArgumentException` when the node is not part of the root: after an edit, look for the nodes in the new root, not in the old one. It also throws when the replacement cannot be there, such as a number in place of a member of a JSON object.

[ReplaceNodes](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.ReplaceNodes) replaces several nodes in one edit. It calls your function with each node and with the same node after the replacements inside it: build the replacement from the second one to keep them. [ReplaceToken](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.ReplaceToken) and [ReplaceTrivia](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.ReplaceTrivia) replace a token or a trivia.

## Keep the comments

A replacement keeps nothing of the node it replaces, not even the trivia in front of it, because the replacement may want its own. `node.WithTriviaFrom(oldNode)` surrounds a node with the trivia that surrounds another one. Here, in a regular expression in extended mode, the spaces in front of `b` are its trivia:

<!-- ref:../../../tests/Meziantou.Framework.Language.Regex.Tests/RegexSyntaxTreeTests.cs;region=RegexSyntaxTree_ReplaceNode;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new RegexParseOptions(RegexDialect.Net) { PatternOptions = RegexPatternOptions.IgnorePatternWhitespace };
var tree = RegexSyntaxTree.ParseText("a   b # keep this\n", options);
var second = tree.GetRoot().DescendantNodes().OfType<RegexLiteralSyntax>().Last();
var replacement = SyntaxFactory.Literal('z', RegexDialect.Net);

Assert.Equal("az # keep this\n", tree.GetRoot().ReplaceNode(second, replacement).ToFullString());

Assert.Equal("a   z # keep this\n", tree.GetRoot().ReplaceNode(second, replacement.WithTriviaFrom(second)).ToFullString());
```
<!-- endref -->

[WithLeadingTrivia](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.WithLeadingTrivia) and [WithTrailingTrivia](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.WithTrailingTrivia) set the trivia of a node or a token.

## Insert nodes

[InsertNodesBefore](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.InsertNodesBefore) and [InsertNodesAfter](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.InsertNodesAfter) add nodes to the list that contains another node, and [ReplaceNode](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.ReplaceNode) with a list of nodes replaces one node by several. The nodes of most languages also have `Add…` methods, such as [AddMembers](cref:Meziantou.Framework.Language.Json.JsonObjectSyntax.AddMembers) on a JSON object.

Some languages lay out what you insert for you: INI and TOML start each new entry on a line of its own, and their documents have methods that set a value the way the surrounding entries are written. See [INI](../06-Ini.md#edit-values) and [TOML](../07-Toml.md#edit-values).

An element added to a separated list gets a separator. It is written like the ones the list has, with their spaces and line breaks but without their comments, or like the language writes it when the list has none. In a shell script it only separates the statements: `;` or a line break, or `&` for `cmd`. After a `cmd` statement that would take the `&` as a part of itself, such as `a | rem comment`, `if exist x (a)`, or `echo "a` whose quote is not closed, it is a line break. A command added after `a & b` does not make `b` run in the background.

## Remove a node

[RemoveNode](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.RemoveNode) takes a [SyntaxRemoveOptions](cref:Meziantou.Framework.Language.SyntaxRemoveOptions) that says what to do with the trivia around the node. The trivia you keep moves to what now stands where the node was. Removing an element of a separated list removes its separator too:

<!-- ref:../../../tests/Meziantou.Framework.Language.Json.Tests/JsonSyntaxTreeTests.cs;region=JsonSyntaxTree_RemoveNode;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = JsonSyntaxTree.ParseText("""
{
  // the one that matters
  "a": 1,
  "b": 2
}
""");
var members = ((JsonObjectSyntax)tree.GetRoot().Value!).Members;

var withoutTrivia = tree.GetRoot().RemoveNode(members[0], SyntaxRemoveOptions.KeepNoTrivia);
Assert.Equal("""
{
  "b": 2
}
""", withoutTrivia!.ToFullString());

var withLeadingTrivia = tree.GetRoot().RemoveNode(members[0], SyntaxRemoveOptions.KeepLeadingTrivia);
Assert.Equal("""
{
  // the one that matters
    "b": 2
}
""", withLeadingTrivia!.ToFullString());
```
<!-- endref -->

| Option | Keeps |
| --- | --- |
| [KeepNoTrivia](cref:Meziantou.Framework.Language.SyntaxRemoveOptions.KeepNoTrivia) | Nothing: the comment in front of the node goes with it |
| [KeepLeadingTrivia](cref:Meziantou.Framework.Language.SyntaxRemoveOptions.KeepLeadingTrivia) | The trivia in front of the node |
| [KeepTrailingTrivia](cref:Meziantou.Framework.Language.SyntaxRemoveOptions.KeepTrailingTrivia) | The trivia after the node |
| [KeepExteriorTrivia](cref:Meziantou.Framework.Language.SyntaxRemoveOptions.KeepExteriorTrivia) | Both |
| [KeepEndOfLine](cref:Meziantou.Framework.Language.SyntaxRemoveOptions.KeepEndOfLine) | One line break of what was removed, so the lines on either side do not run together. Combine it with the others. |

Nothing is reformatted: what you keep is kept as it is. [RemoveNodes](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.RemoveNodes) removes several nodes at once; when you name a node and something inside it, the node is removed once.

## Build nodes

Each language has a `SyntaxFactory` class that builds nodes and tokens. Its methods that take .NET values write the text the language needs, quoting and escaping as required, so the node reads back as the value you gave, except the few documented as taking markup, such as [SyntaxFactory.XmlText](cref:Meziantou.Framework.Language.Xml.SyntaxFactory.XmlText):

<!-- ref:../../../tests/Meziantou.Framework.Language.Json.Tests/JsonSyntaxTreeTests.cs;region=JsonSyntaxTree_SyntaxFactory;format=md-fenced-code-block;dedent=true -->
```csharp
var document = SyntaxFactory.JsonDocument(
    SyntaxFactory.JsonObject(
        SyntaxFactory.JsonMember("name", SyntaxFactory.JsonString("app")),
        SyntaxFactory.JsonMember("ports", SyntaxFactory.JsonArray(SyntaxFactory.JsonNumber("80"), SyntaxFactory.JsonNumber("443")))));

Assert.Equal("""{"name":"app","ports":[80,443]}""", document.ToFullString());
```
<!-- endref -->

A node built by code has the whitespace its factory writes, which may be none, as above: give it trivia with [WithTriviaFrom](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.WithTriviaFrom), [WithLeadingTrivia](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.WithLeadingTrivia) and [WithTrailingTrivia](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.WithTrailingTrivia), or format an XML document with the XML formatter. Several factories also have `Parse…` methods, such as `ParseValue`, which read a fragment exactly as you write it.

## Edit by text

When you have a text change rather than a node, such as the edit an editor sends, [WithChanges](cref:Meziantou.Framework.Language.SourceText.WithChanges) applies it to the text of the tree and parses the result:

<!-- ref:../../../tests/Meziantou.Framework.Language.Json.Tests/JsonSyntaxTreeTests.cs;region=JsonSyntaxTree_EditingByText;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = JsonSyntaxTree.ParseText("""{"a":1}""");
var updated = tree.WithChanges(new TextChange(new TextSpan(5, 1), "2"));

Assert.Equal("""{"a":2}""", updated.GetRoot().ToFullString());
```
<!-- endref -->

Unlike the node edits, [WithChanges](cref:Meziantou.Framework.Language.SourceText.WithChanges) parses again: a change of a few characters can change how the rest of the text reads, as an opening quote does. The result is always the one a parse of the whole new text gives.

JSON and CSS only parse the part of the text the change reaches, and share the other nodes with the old tree, so they can follow each key typed in an editor, even in a large document:

- **JSON** shares every value and every member that the change does not touch and that has no diagnostic.
- **CSS** shares the statements at the top level of the style sheet. A change inside a large `@media` or `@layer` block parses the whole block again, and a declaration list is always parsed again as a whole. So is the rest of the style sheet when the change adds, removes or renames a namespace prefix, or changes where `@import` may be.

The other languages parse the whole text again. So do JSON and CSS for the first change to a tree [made from a root](#make-a-tree-from-a-root).

## Make a tree from a root

The edit methods return a node. To get a tree, with its text and diagnostics, call `tree.WithRoot(root)`, which keeps the path of the tree, or the `Create` method of the tree class of your language. `WithRoot` throws an `ArgumentException` for a node that is not a root of the same language; a Markdown tree takes any Markdown node, such as a paragraph. See [Diagnostics after an edit](05-Diagnostics.md#diagnostics-after-an-edit).

## Get the text changes

`GetChanges(oldTree)` returns the [TextChange](cref:Meziantou.Framework.Language.TextChange)s that turn the text of an old tree into the text of a new one, for an editor or a tool that applies edits rather than replacing the whole file. `GetChangedSpans(oldTree)` returns the spans of the new tree that differ:

<!-- ref:../../../tests/Meziantou.Framework.Language.Json.Tests/JsonSyntaxTreeTests.cs;region=JsonSyntaxTree_GetChanges;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = JsonSyntaxTree.ParseText("""{ "version": "1.0.0", "name": "app" }""");
var version = ((JsonObjectSyntax)tree.GetRoot().Value!).GetMember("version")!;

var updatedRoot = tree.GetRoot().ReplaceNode(version.Value, SyntaxFactory.JsonString("2.0.0"));
var updatedTree = tree.WithRoot(updatedRoot);

// The text changes from the old tree to the new one, for an editor that applies edits
var change = Assert.Single(updatedTree.GetChanges(tree));
Assert.Equal(new TextSpan(13, 7), change.Span); // "1.0.0", quotes included
Assert.Equal("\"2.0.0\"", change.NewText);
```
<!-- endref -->

The changes of a JSON tree cover the tokens that differ. Regular expressions and shell scripts trim the text the two versions have in common at the start and the end of a change.

## Compare trees

[IsEquivalentTo](cref:Meziantou.Framework.Language.SyntaxNode.IsEquivalentTo) compares two nodes or two trees by their structure and text, whatever their positions. Regular expressions and shell scripts ignore the trivia when they compare, so two scripts that differ only by their whitespace or comments are equivalent. Two XML trees ignore how the documents are laid out. Comparing two trees gives the same result whether their variables have the type of the language or [SyntaxTree](cref:Meziantou.Framework.Language.SyntaxTree):

<!-- ref:../../../tests/Meziantou.Framework.Language.Shell.Tests/ShellSyntaxTreeTests.cs;region=ShellSyntaxTree_IsEquivalentTo;format=md-fenced-code-block;dedent=true -->
```csharp
var a = ShellSyntaxTree.ParseText("echo   a  # note", ShellDialect.Bash);
var b = ShellSyntaxTree.ParseText("echo a", ShellDialect.Bash);

Assert.True(a.IsEquivalentTo(b));
```
<!-- endref -->

## Find a node again

After an edit, the nodes you hold belong to the old tree. To find one of them in the new tree, mark it with an annotation before the edit: see [Annotations](07-Annotations.md).
