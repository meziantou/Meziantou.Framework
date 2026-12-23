namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>Represents the size of the text of a block.</summary>
public sealed class AdfFontSizeMark : AdfMark
{
    /// <inheritdoc />
    public override AdfMarkKind Kind => AdfMarkKind.FontSize;

    /// <summary>Gets the size of the text, such as <c>small</c>.</summary>
    public required string FontSize { get; init; }
}
