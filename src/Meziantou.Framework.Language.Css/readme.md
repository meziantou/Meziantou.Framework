# Meziantou.Framework.Language.Css

An immutable CSS syntax tree that keeps every character of the text it was parsed from, comments and whitespace
included, and lets you edit it without reformatting anything you did not touch.

It is modelled on Roslyn. If you have used `Microsoft.CodeAnalysis`, everything here will look familiar: a
`SyntaxTree` over a `SourceText`, nodes and tokens with spans, trivia, `SyntaxKind`, visitors, rewriters, and
annotations.

It reads CSS as browsers read it today:

- Nesting: declarations and nested rules side by side, `&`, and relative selectors such as `> img`.
- Selectors Level 4, including `:is()`, `:where()`, `:has()`, `:not()`, `:nth-child(An+B of S)`, `:host()`, `::part()`, `::slotted()`, `::highlight()`, and `::view-transition-group()`.
- Media Queries 4 and 5, with range syntax such as `(400px <= width < 800px)`.
- `@supports`, with `selector()`, `font-tech()`, `font-format()`, and `at-rule()`.
- Container queries: size, `style()`, with ranges such as `style(--gap > 10px)`, and `scroll-state()`.
- Cascade layers and `@scope`.
- Every other at-rule: `@starting-style`, `@property`, `@position-try`, `@view-transition`, `@font-feature-values`, `@font-palette-values`, `@page` with its margin rules, `@counter-style`, `@keyframes` with timeline ranges, `@custom-media`, `@custom-selector`, `@color-profile`, and `@function`.

Parsing never throws and never gives up. Whatever the text says, the tree reproduces it exactly, and anything wrong
with it is reported through `GetDiagnostics()`.

The types are in the `Meziantou.Framework.Language.Css` namespace, and the shared ones (`SyntaxNode`, …) in `Meziantou.Framework.Language`.

<!-- ref:../../tests/Meziantou.Framework.Language.Css.Tests/CssSyntaxTreeTests.cs;region=CssSyntaxTree_Overview;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = CssSyntaxTree.ParseText("""
    .card {
      color: red; /* the brand color */
      &:hover { color: blue; }
      @media (width >= 600px) { padding: 2rem; }
    }
    """);

Assert.Empty(tree.GetDiagnostics());
Assert.Equal(tree.GetText().Text, tree.GetRoot().ToFullString());
```
<!-- endref -->

## The shape of a tree

```
CssStyleSheetSyntax
├── Statements
│   └── CssQualifiedRuleSyntax (StyleRule)
│       ├── Prelude : CssSelectorListSyntax       .card
│       └── Block : CssBlockSyntax
│           ├── OpenBraceToken
│           ├── Statements
│           │   ├── CssDeclarationSyntax            color: red;
│           │   ├── CssQualifiedRuleSyntax          &:hover { ... }
│           │   └── CssAtRuleSyntax (MediaRule)     @media (width >= 600px) { ... }
│           └── CloseBraceToken
└── EndOfFileToken
```

The structure follows CSS Syntax Level 3 as revised for nesting. A block holds declarations and rules side by side.
Something that starts with a name and a colon is a declaration, unless it holds a `{}` block next to other values, as
`a:hover { }` does, in which case it is a nested rule. A custom property is always a declaration.

| Node | Example | Holds |
| --- | --- | --- |
| `CssQualifiedRuleSyntax` | `a { color: red }` | `Prelude`, `Block`. Its kind is `StyleRule`, `KeyframeRule`, or `QualifiedRule` |
| `CssAtRuleSyntax` | `@media print { }`, `@import "a.css";` | `AtKeywordToken`, `Prelude`, then `Block` or `SemicolonToken` |
| `CssDeclarationSyntax` | `color: red !important;` | `NameToken`, `ColonToken`, `Values`, `Important`, `SemicolonToken` |
| `CssBadDeclarationSyntax` | `foo bar;` in a block | what a browser drops, as component values |
| `CssIgnoredTokenSyntax` | a stray `;`, or `<!--` at the top level | a token CSS ignores |

Each at-rule has a kind of its own, such as `MediaRule`, `LayerRule`, or `PageMarginRule`. `@top-left` is a
`PageMarginRule` only inside `@page`, and `@swash` a `FontFeatureValueBlockRule` only inside `@font-feature-values`;
elsewhere they are an `UnknownAtRule`, as for a browser.

A declaration's value is a list of component values: `CssTokenValueSyntax` for a single token, `CssFunctionSyntax`
for `rgb(...)`, and `CssSimpleBlockSyntax` for `(...)`, `[...]`, and `{...}`. There is no grammar for the value of
each property: `Values` is what the declaration says, and `!important` is not part of it.

## Preludes

A rule whose prelude has a grammar is parsed with it:

| Rule | Prelude |
| --- | --- |
| Style rule | `CssSelectorListSyntax`, relative in a nested rule |
| `@media` | `CssMediaQueryListSyntax` |
| `@supports` | `CssConditionPreludeSyntax` |
| `@container` | `CssContainerPreludeSyntax` |
| `@layer` | `CssLayerPreludeSyntax`, with each name a `CssLayerNameSyntax` |
| `@scope` | `CssScopePreludeSyntax` |
| `@import` | `CssImportPreludeSyntax`: the URL, `layer()`, `supports()`, and the media queries |
| `@namespace` | `CssNamespacePreludeSyntax` |
| `@keyframes`, `@property`, `@counter-style`, `@font-palette-values`, `@position-try`, `@color-profile`, `@charset` | `CssNamePreludeSyntax` |
| `@page` | `CssPageSelectorListSyntax` |
| `@font-feature-values` | `CssNameListSyntax` |
| `@custom-media` | `CssCustomMediaPreludeSyntax` |
| Keyframe rule | `CssKeyframeSelectorListSyntax` |

A prelude that does not match its grammar is kept as a `CssGenericPreludeSyntax` of component values, with a
diagnostic that says why, and `ContainsSkippedText` set, since a browser drops the whole rule. The prelude of an
unknown at-rule, of `@function`, or of `@custom-selector`, is a `CssGenericPreludeSyntax` too, without a diagnostic.

Two lists are forgiving: a selector of `:is()` or `:where()` that does not parse is a `CssInvalidSelectorSyntax`, and
a media query that does not parse is a `CssInvalidMediaQuerySyntax`. Each matches nothing, and leaves the rest of its
list and its rule alone.

## Selectors

<!-- ref:../../tests/Meziantou.Framework.Language.Css.Tests/CssSyntaxTreeTests.cs;region=CssSyntaxTree_Selectors;format=md-fenced-code-block;dedent=true -->
```csharp
var rule = (CssQualifiedRuleSyntax)CssSyntaxTree.ParseText("nav > a.active:hover, [href^='https' i] {}").GetRoot().Statements[0];

var parts = new List<string>();
foreach (var selector in rule.Selectors!.Selectors.OfType<CssComplexSelectorSyntax>())
{
    foreach (var part in selector.Parts)
    {
        parts.Add($"{part.CombinatorKind}: {part.Compound}");
    }
}

Assert.Equal(["None: nav", "Child: a.active:hover", "None: [href^='https' i]"], parts);
```
<!-- endref -->

Whitespace is trivia, so the descendant combinator has no node of its own: a part with no `Combinator` after the first
is a descendant of the part before it, and `CombinatorKind` says so. A comment is not whitespace: `a/**/.b` is one
compound selector, as it is for a browser. So when you build a selector, put whitespace between two compound
selectors that are meant to be descendants.

`CssFunctionalPseudoSelectorSyntax.Argument` depends on the pseudo-class: a selector list for `:is()`, `:where()`,
`:not()`, and `:has()`, a `CssNthArgumentSyntax` for `:nth-child()` and the like, whose `CssAnPlusBSyntax` computes
`A` and `B`, a compound selector for `:host()` and `::slotted()`, and a `CssNameListSyntax` for the ones that take
names. An unknown pseudo-class or pseudo-element is parsed and reported as a warning, since it may only be newer than
this parser. One with a vendor prefix is not reported, nor is a pseudo-class whose name starts with `--`, which
`@custom-selector` defines. The parser does not check which pseudo-classes can follow a pseudo-element.

## Editing without reformatting

Nodes are immutable: every change returns a new node, and everything you did not change keeps its text.

<!-- ref:../../tests/Meziantou.Framework.Language.Css.Tests/CssSyntaxTreeTests.cs;region=CssSyntaxTree_Editing;format=md-fenced-code-block;dedent=true -->
```csharp
var root = CssSyntaxTree.ParseText("a { color: red; /* keep */ }").GetRoot();
var value = (CssTokenValueSyntax)root.DescendantNodes().OfType<CssDeclarationSyntax>().Single().Values[0];

var updated = root.ReplaceNode(value, value.WithToken(SyntaxFactory.Identifier("blue").WithTriviaFrom(value.Token)));
Assert.Equal("a { color: blue; /* keep */ }", updated.ToFullString());
```
<!-- endref -->

An edited node has the kind its tokens say: replacing the `>` of a combinator with `+` makes it a
`NextSiblingCombinator`, and replacing `@media` with `@supports` makes the rule a `SupportsRule`. The rest of the node is
kept as it is. A node does not know the block it will go in, so `@top-left` in place of the name of another rule makes an
`UnknownAtRule`: use `SyntaxFactory.CssAtRule` to choose the kind.

`SyntaxFactory` builds tokens and nodes. `Identifier`, `StringToken`, `Hash`, `AtKeyword`, and `FunctionToken` escape
what has to be, `Url` writes a `url()` function with a quoted string, `Whitespace`, `EndOfLine`, and `Comment` throw on a
text that would not be read back as trivia, `Number`, `Percentage`, and `Dimension` write numbers that read back as themselves, and `Declaration`
builds a whole declaration. A tree made from an edited root, with `WithRoot` or `CssSyntaxTree.Create`, reports the
diagnostics of its text, which it parses again: an edit that builds nodes that do not read back as themselves is
reported then.

For text-based edits, use `WithChanges`. It gives the tree a parse of the whole new text gives, but only parses the
statements at the top level of the style sheet that the change reaches, and shares the other ones with the old tree. A
change inside a large `@media` or `@layer` block parses the whole block again, and a declaration list is parsed again as
a whole. The rest of the style sheet is parsed again when the change affects how it reads: an opening `/*`, or a
`@namespace` prefix that is renamed.

## Diagnostics

<!-- ref:../../tests/Meziantou.Framework.Language.Css.Tests/CssSyntaxTreeTests.cs;region=CssSyntaxTree_Diagnostics;format=md-fenced-code-block;dedent=true -->
```csharp
var messages = new List<string>();
foreach (var diagnostic in CssSyntaxTree.ParseText("a { color: }").GetDiagnostics())
{
    var line = diagnostic.Location.GetLineSpan().Start;
    messages.Add($"{diagnostic.Id} ({line.Line},{line.Character}): {diagnostic.Message}");
}

Assert.Equal(["CSS0011 (0,4): The declaration 'color' has no value."], messages);
```
<!-- endref -->

An error is something a browser drops: the declaration, the rule, or the construct it is in. A warning is something a
browser accepts, or that may only be newer than this parser.

| Id | Reported for |
| --- | --- |
| `CSS0001` | An unterminated comment |
| `CSS0002` | An unterminated string, or a line break in a string |
| `CSS0003` | An unquoted URL with a character it cannot hold, or with no closing parenthesis |
| `CSS0004` | A backslash followed by a line break outside a string |
| `CSS0005` | An identifier with a character that the specification does not allow in it, such as a no-break space or a dash pasted from a document. Browsers and this parser still read it as part of the identifier (warning) |
| `CSS0010` | A missing token, such as a closing brace |
| `CSS0011` | Text in a block that is neither a declaration nor a rule, a rule that looks like a custom property, or a declaration with no value |
| `CSS0012` | An unexpected token, such as a closing brace or parenthesis that closes nothing |
| `CSS0013` | A declaration where only rules may be |
| `CSS0014` | A rule or an at-rule where it may not be, such as `@font-face` in a style rule |
| `CSS0015` | An at-rule that requires a block and has none, or the reverse |
| `CSS0016` | Blocks, functions, selectors, and conditions nested deeper than `CssParseOptions.MaxDepth` (128 by default) |
| `CSS0017` | A misplaced `@import` or `@namespace`, which a browser ignores (warning). An `@import` comes before every valid rule but `@charset` and the `@layer` statements before the first `@import`; an `@namespace` can also come after the `@import` rules |
| `CSS0018` | A `!` that is not followed by `important`, or not at the end of the value, in a custom property too |
| `CSS0019` | An unknown at-rule (warning) |
| `CSS0020` - `CSS0029` | Invalid selectors: a missing selector, an unexpected token, whitespace where it is not allowed, simple selectors in the wrong order, an invalid attribute selector, An+B, or ID, a leading combinator outside a nested rule, an invalid pseudo-class or pseudo-element argument; and an unknown pseudo-class or pseudo-element (warning) |
| `CSS0030` | A selector of a forgiving list that does not parse (warning) |
| `CSS0031` | A pseudo-element or a `:has()` where the selector cannot hold it, such as `:not(::before)`, `::before b`, or `:has(:has(a))` |
| `CSS0040` | An at-rule prelude that does not match its grammar |
| `CSS0041` | A media query that does not parse |
| `CSS0042` | `and` and `or` mixed without parentheses |
| `CSS0043` | An invalid range |
| `CSS0044` | An invalid condition |
| `CSS0045` | A condition that is not understood, so is always false (warning) |
| `CSS0046` | An invalid layer name |
| `CSS0047` | An invalid keyframe selector |
| `CSS0048` | An invalid page selector |
| `CSS0050` | An invalid name, such as `@keyframes none` or `@property color` |
| `CSS0051` | `@charset` not written exactly as the first thing in the file (warning) |
| `CSS0052` | A namespace prefix in a selector that no `@namespace` rule declares |

## Options

`CssParseOptions.SourceKind` set to `DeclarationList` parses the content of a block, such as the `style` attribute of
an HTML element, instead of a style sheet. `MaxDepth` limits how deeply things may nest before the rest is kept as
skipped text; nesting that would not fit on the stack of the thread doing the parsing is reported as well, whatever
the limit says.

## Walking a tree

`CssSyntaxWalker` visits every node, and its token and trivia methods when constructed with a deeper
`SyntaxWalkerDepth`. `CssSyntaxRewriter` returns a new tree from the nodes it rewrites, and the nodes it does not
change are kept as they are.

<!-- ref:../../tests/Meziantou.Framework.Language.Css.Tests/CssSyntaxTreeTests.cs;region=CssSyntaxRewriter_RenameClass;format=md-fenced-code-block;dedent=true -->
```csharp
private sealed class RenameClass : CssSyntaxRewriter
{
    public override SyntaxNode? VisitClassSelector(CssClassSelectorSyntax node)
        => node.Name == "old" ? node.WithNameToken(SyntaxFactory.Identifier("new").WithTriviaFrom(node.NameToken)) : base.VisitClassSelector(node);
}
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.Language.Css.Tests/CssSyntaxTreeTests.cs;region=CssSyntaxTree_RewriterUsage;format=md-fenced-code-block;dedent=true -->
```csharp
var root = CssSyntaxTree.ParseText(".old, .other .old { color: red; }").GetRoot();

var updated = new RenameClass().Visit(root);
Assert.Equal(".new, .other .new { color: red; }", updated?.ToFullString());
```
<!-- endref -->

## Not covered

There is no grammar for the value of each property, no cascade, and no SCSS or Less: their syntax is reported as
errors, but kept, like any other text.
