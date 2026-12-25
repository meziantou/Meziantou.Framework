using System.Runtime.InteropServices;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Parsing;

/// <summary>An object of an object stream that was parsed.</summary>
/// <param name="Value">The object, or <see langword="null"/> when it is not valid.</param>
/// <param name="Notes">The repairs the parser made.</param>
/// <param name="Error">The limit the object exceeds, which is reported when the object is loaded.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ParsedObject(PdfObject? Value, List<ParserNote> Notes, PdfResourceLimitException? Error = null);
