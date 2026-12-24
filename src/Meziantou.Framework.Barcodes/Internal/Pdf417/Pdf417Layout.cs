using System.Runtime.InteropServices;

namespace Meziantou.Framework.Barcodes.Internal.Pdf417;

/// <summary>The size of a PDF417 symbol, its error correction level, and the height of its rows in modules.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct Pdf417Layout(int Rows, int Columns, int Level, int RowHeight);
