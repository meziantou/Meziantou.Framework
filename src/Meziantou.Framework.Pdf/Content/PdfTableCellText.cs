namespace Meziantou.Framework.Pdf;

/// <summary>
/// The text left in a cell of a table split between two rectangles: the text of the cell, without a copy, from a position.
/// </summary>
/// <param name="Text">The text of the cell.</param>
/// <param name="Start">The position of the first character that is not drawn yet.</param>
/// <param name="CheckedFont">A font known to have the characters of the rest of the text, so that they are read once, or <see langword="null"/>.</param>
internal readonly record struct PdfTableCellText(string Text, int Start, PdfFont? CheckedFont)
{
    /// <summary>Gets the number of characters that are not drawn yet.</summary>
    public int Length => Text.Length - Start;
}
