namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>What a locator found in the binary images searched so far.</summary>
internal enum LocateOutcome
{
    /// <summary>No symbol was read.</summary>
    None,

    /// <summary>Some symbols were read, and the last image has patterns of a symbol that was not: another image may give it.</summary>
    Partial,

    /// <summary>Some symbols were read, and nothing shows that others were not.</summary>
    Complete,
}
