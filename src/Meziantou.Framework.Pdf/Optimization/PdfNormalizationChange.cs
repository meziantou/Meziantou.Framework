namespace Meziantou.Framework.Pdf;

/// <summary>A value that <see cref="PdfNormalizer"/> removed or replaced.</summary>
public sealed class PdfNormalizationChange
{
    internal PdfNormalizationChange(PdfNormalizationChangeKind kind, string name, string description)
    {
        Kind = kind;
        Name = name;
        Description = description;
    }

    /// <summary>Gets the kind of value.</summary>
    public PdfNormalizationChangeKind Kind { get; }

    /// <summary>Gets the name of the value: a key such as <c>/CreationDate</c>, an XMP property such as <c>xmp:CreateDate</c>, or the tag of a font subset.</summary>
    public string Name { get; }

    /// <summary>Gets a description of the change.</summary>
    public string Description { get; }

    /// <inheritdoc/>
    public override string ToString() => Description;
}
