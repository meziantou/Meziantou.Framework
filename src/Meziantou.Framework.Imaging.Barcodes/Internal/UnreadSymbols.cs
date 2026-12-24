namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>What an image shows of the symbols that a locator found but could not read.</summary>
[Flags]
internal enum UnreadSymbols
{
    None = 0,

    /// <summary>The patterns of a symbol are whole: another threshold may give its data.</summary>
    WithPatterns = 1,

    /// <summary>The modules of a symbol are a few pixels wide: the enlarged image may give its data.</summary>
    WithSmallModules = 2,
}
