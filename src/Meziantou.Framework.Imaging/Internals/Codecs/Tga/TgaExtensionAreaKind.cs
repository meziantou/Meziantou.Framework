namespace Meziantou.Framework.Imaging.Internals;

/// <summary>What the reader needs to know of a TGA 2.0 extension area.</summary>
internal enum TgaExtensionAreaKind : byte
{
    /// <summary>The area changes nothing.</summary>
    Valid,

    /// <summary>The area declares fewer bytes than an extension area has.</summary>
    TooShort,

    /// <summary>The area declares premultiplied alpha.</summary>
    PremultipliedAlpha,
}
