using System.Runtime.InteropServices;

namespace Meziantou.Framework.Barcodes.Internal.Linear;

internal static class BarcodeEncoderHelper
{
    public static Barcode CreateBarcode(BarcodeType type, List<bool> modules, string text, EanUpcLayout? eanUpcLayout = null)
    {
        var matrix = new bool[1, modules.Count];
        if (modules.Count > 0)
        {
            CollectionsMarshal.AsSpan(modules).CopyTo(unsafe(MemoryMarshal.CreateSpan(ref matrix[0, 0], modules.Count)));
        }

        return new Barcode(matrix, type, text, eanUpcLayout: eanUpcLayout);
    }

    public static void AppendModules(List<bool> modules, bool isDark, int width)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);

        var count = modules.Count;
        CollectionsMarshal.SetCount(modules, count + width);
        CollectionsMarshal.AsSpan(modules).Slice(count, width).Fill(isDark);
    }
}
