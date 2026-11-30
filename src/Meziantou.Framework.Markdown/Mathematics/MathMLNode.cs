namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>An element of MathML, with either text or children.</summary>
internal sealed class MathMLNode(string name, MathAtomClass atomClass = MathAtomClass.Ordinary)
{
    public string Name { get; } = name;

    public MathAtomClass Class { get; set; } = atomClass;

    /// <summary>Gets the text of a token element, not escaped.</summary>
    public string? Text { get; init; }

    /// <summary>Gets or sets the attributes, written as they are: they are made of constants of the converter and of checked values only.</summary>
    public string Attributes { get; set; } = "";

    public List<MathMLNode> Children { get; init; } = [];

    /// <summary>Gets or sets whether the scripts are written under and over the base.</summary>
    public bool HasLimits { get; set; }

    /// <summary>Gets or sets whether the node is the name of a function, such as <c>sin</c>, with a thin space between it and its operand.</summary>
    public bool IsFunction { get; set; }

    public static MathMLNode Token(string name, string text, MathAtomClass atomClass = MathAtomClass.Ordinary, string attributes = "")
        => new(name, atomClass) { Text = text, Attributes = attributes };

    public static MathMLNode Element(string name, params ReadOnlySpan<MathMLNode> children)
        => new(name) { Children = [.. children] };

    /// <summary>Creates a single node from a list of nodes.</summary>
    public static MathMLNode Row(List<MathMLNode> nodes) => nodes is [var node] ? node : new MathMLNode("mrow") { Children = nodes };
}
