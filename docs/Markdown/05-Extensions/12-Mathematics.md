---
title: Mathematics
description: Write formulas in LaTeX between $ or $$, and render them for MathJax or KaTeX, or as MathML, which browsers draw without a script.
---

[Mathematics](cref:Meziantou.Framework.Markdown.MarkdownExtensions.Mathematics) lets technical and scientific documents contain formulas written in LaTeX: inline math between `$` or `$$`, and math blocks between `$$` lines. Markdown does not change the formulas: emphasis, escapes and HTML are not read in them.

<!-- ref:../../../tests/Meziantou.Framework.Markdown.Tests/MarkdownSyntaxTreeTests.cs;region=MarkdownSyntaxTree_Mathematics;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics };
var tree = MarkdownSyntaxTree.ParseText("The energy is $E = mc^2$.\n\n$$\n\\sum_{i=1}^n i\n$$\n", options);

Assert.Equal("E = mc^2", tree.GetRoot().DescendantNodes().OfType<MarkdownMathInlineSyntax>().Single().Math);
Assert.Equal("\\sum_{i=1}^n i\n", Assert.IsType<MarkdownMathBlockSyntax>(tree.GetRoot().Blocks[1]).Math);
Assert.Equal("<p>The energy is <span class=\"math\">\\(E = mc^2\\)</span>.</p>\n<div class=\"math\">\n\\[\n\\sum_{i=1}^n i\n\\]</div>\n", MarkdownHtmlRenderer.ToHtml(tree));
```
<!-- endref -->

By default, the renderer writes inline math as `<span class="math">\(...\)</span>` and blocks as `<div class="math">\[...\]</div>`, the delimiters that MathJax and KaTeX look for: add one of them to the page to draw the formulas.

Inline math is a [MarkdownMathInlineSyntax](cref:Meziantou.Framework.Markdown.MarkdownMathInlineSyntax) and a block a [MarkdownMathBlockSyntax](cref:Meziantou.Framework.Markdown.MarkdownMathBlockSyntax): their `Math` property gives the LaTeX.

## Render MathML

Browsers draw MathML without a script. Set [MathRendering](cref:Meziantou.Framework.Markdown.MarkdownHtmlRendererOptions.MathRendering) to write the formulas as MathML:

<!-- ref:../../../tests/Meziantou.Framework.Markdown.Tests/MarkdownSyntaxTreeTests.cs;region=MarkdownHtmlRenderer_MathML;format=md-fenced-code-block;dedent=true -->
```csharp
var parseOptions = new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics };
var options = new MarkdownHtmlRendererOptions { MathRendering = MarkdownMathRendering.MathML };

var html = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText("$\\frac{x^2}{3}$", parseOptions), options);
Assert.Equal("<p><math class=\"math\"><mfrac><msup><mi>x</mi><mn>2</mn></msup><mn>3</mn></mfrac></math></p>\n", html);

// A command that is not supported is an error in the formula
html = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText("$x + \\unknown$", parseOptions), options);
Assert.Equal("<p><math class=\"math\"><mi>x</mi><mo>+</mo><merror><mtext>\\unknown</mtext></merror></math></p>\n", html);
```
<!-- endref -->

The blocks have the attribute `display="block"`. Plain text and the descriptions of the images keep the LaTeX.

The size of the parentheses, the roots and the accents depends on the font: use one that has math tables, such as Latin Modern Math or STIX Two Math, with `math { font-family: "STIX Two Math", math; }`. Some fonts and browsers do not stretch the arrows of `\xrightarrow`.

The alignment of the columns, the rules of the tables, the boxes and the lines of `\cancel` are `style` attributes, as MathML Core has no attributes for them. A content security policy without `style-src 'unsafe-inline'` ignores them.

## Reject the LaTeX that is not supported

With [MathMLStrict](cref:Meziantou.Framework.Markdown.MarkdownMathRendering.MathMLStrict), a formula that would have an error throws a [MarkdownMathException](cref:Meziantou.Framework.Markdown.MarkdownMathException), for example to fail the build of a documentation site:

<!-- ref:../../../tests/Meziantou.Framework.Markdown.Tests/MarkdownSyntaxTreeTests.cs;region=MarkdownHtmlRenderer_MathMLStrict;format=md-fenced-code-block;dedent=true -->
```csharp
var text = "The sum is $x + \\unknown$.";
var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics });
var options = new MarkdownHtmlRendererOptions { MathRendering = MarkdownMathRendering.MathMLStrict };

var exception = Assert.Throws<MarkdownMathException>(() => MarkdownHtmlRenderer.ToHtml(tree, options));
Assert.Equal("x + \\unknown", exception.Math);
Assert.Equal(4, exception.MathPosition);
Assert.Equal("$x + \\unknown$", text.Substring(exception.FormulaSpan.Start, exception.FormulaSpan.Length));
```
<!-- endref -->

[MathPosition](cref:Meziantou.Framework.Markdown.MarkdownMathException.MathPosition) is in the LaTeX of the formula, and [FormulaSpan](cref:Meziantou.Framework.Markdown.MarkdownMathException.FormulaSpan) is in the document. The formulas that a [node renderer](../04-Rendering.md#write-some-nodes-yourself) writes are not converted.

## Supported LaTeX

The converter supports the commands of KaTeX and most of the ones that MathJax loads by default:

| Area | Examples |
| --- | --- |
| Scripts | `x^2`, `x_i`, `f'`, `\limits`, `\overset`, `\underset`, `\stackrel`, `\substack`, `\sideset`, `\prescript` |
| Fractions and roots | `\frac`, `\dfrac`, `\cfrac`, `\binom`, `\genfrac`, `\over`, `\choose`, `\sqrt[3]{x}` |
| Symbols and functions | Greek letters, operators, relations, arrows, `\sum`, `\int`, `\lim`, `\sin`, `\operatorname`, `\not` |
| Delimiters | `\left`, `\middle`, `\right`, `\big`, `\langle`, `\lfloor`, `\bra`, `\ket`, `\set` |
| Accents and arrows | `\hat`, `\vec`, `\overline`, `\underbrace`, `\xrightarrow[under]{over}` |
| Alphabets and text | `\mathbb`, `\mathcal`, `\mathfrak`, `\mathbf`, `\boldsymbol`, `\text{if $x$}`, `\textbf`, `\verb` |
| Environments | `matrix`, `pmatrix`, `array`, `cases`, `align`, `aligned`, `gather`, `split`, `multline`, `CD` |
| Layout | `\quad`, `\hspace`, `\phantom`, `\smash`, `\mathllap`, `\rule`, `\boxed`, `\cancel`, `\displaystyle`, `\large` |
| Colors | `\color`, `\textcolor`, `\colorbox`, `\fcolorbox`, with a CSS name, `#RGB` or `#RRGGBB` |
| Tags | `\tag`, written after the formula |
| Macros | `\newcommand`, `\renewcommand`, `\providecommand`, `\def`, `\let`, `\DeclareMathOperator`, in a formula |

These are errors:

- `\href`, `\url`, `\includegraphics`, `\class`, `\style` and the other commands that write HTML.
- `\label`, `\ref` and `\eqref`: the equations are not numbered.
- `\gdef`, `\global`, `\edef` and the conditions of TeX: a formula does not change the next ones.
- `\ce` and `\pu` of mhchem, `prooftree`, `\multicolumn`, `\cline`, `\reflectbox` and `\rotatebox`.

A formula has at most 64 nested constructs, or fewer when the thread has little stack left: a deeper one is an error. The columns of an `array` are at most 1,000, with their repetitions, such as `*{3}{c}`. A document has at most 1,000 macro expansions and 65,536 characters of expanded macros, shared by all its formulas: the output of the macros does not grow with the number of formulas. Past them, the rest of the formula is an error, and so is each next formula from its first macro. A length is at most 100 em.
