namespace Meziantou.Framework.Markdown;

/// <summary>How <see cref="MarkdownHtmlRenderer"/> writes the formulas of <see cref="MarkdownExtensions.Mathematics"/>.</summary>
public enum MarkdownMathRendering
{
    /// <summary>The LaTeX of the formula, between the delimiters that MathJax and KaTeX look for.</summary>
    Latex,

    /// <summary>MathML, which browsers draw without a script. The LaTeX that is not supported is written in an <c>&lt;merror&gt;</c> element.</summary>
    MathML,

    /// <summary>MathML, as <see cref="MathML"/>. The LaTeX that is not supported throws a <see cref="MarkdownMathException"/>.</summary>
    MathMLStrict,
}
