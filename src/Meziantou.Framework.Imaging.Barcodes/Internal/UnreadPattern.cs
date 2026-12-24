using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>The finder pattern of a symbol that a locator could not read.</summary>
/// <param name="Point">A point of the symbol.</param>
/// <param name="ModuleSize">The size of its modules, in pixels.</param>
/// <param name="IsWhole">Whether the pattern is whole: another threshold may give the data of the symbol.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct UnreadPattern(PointD Point, double ModuleSize, bool IsWhole)
{
    // The size is measured on blurred or badly separated modules: the modules of 2 pixels or less can look a bit larger
    private const double MaximumSmallModuleSize = 3.5;

    public static bool IsSmall(double moduleSize) => moduleSize <= MaximumSmallModuleSize;

    public UnreadSymbols Symbols => (IsWhole ? UnreadSymbols.WithPatterns : UnreadSymbols.None) | (IsSmall(ModuleSize) ? UnreadSymbols.WithSmallModules : UnreadSymbols.None);
}
