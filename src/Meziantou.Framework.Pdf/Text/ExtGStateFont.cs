using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>The font that a graphics state parameter dictionary selects, as the operator <c>Tf</c> does (ISO 32000-2, 8.4.5, the entry <c>/Font</c>).</summary>
internal static class ExtGStateFont
{
    /// <summary>Reads the font and its size. An entry that is damaged (not an array of a font and a number) selects nothing.</summary>
    /// <remarks>
    /// The readers of a content must agree on the font of a text: a text shown with one font and extracted with another one
    /// is not found by the search, and the redaction leaves it in the page.
    /// </remarks>
    public static bool TryGet(PdfDictionary state, [NotNullWhen(true)] out PdfDictionary? font, out double size)
    {
        if (state.GetResolved(PdfNames.Font) is PdfArray { Count: >= 2 } entry && entry.GetResolved(0) is PdfDictionary dictionary && entry.GetResolved(1) is PdfNumber number)
        {
            font = dictionary;
            size = number.DoubleValue;
            return true;
        }

        font = null;
        size = 0;
        return false;
    }
}
