namespace Meziantou.Framework.Pdf;

/// <summary>The kinds of values <see cref="PdfNormalizer"/> removes or replaces.</summary>
public enum PdfNormalizationChangeKind
{
    /// <summary>The identifier of the file (<c>/ID</c> of the trailer, ISO 32000-2, 14.4): it is removed, and a full save computes a new one from the content.</summary>
    FileIdentifier,

    /// <summary>A date: it is removed from the document information and from the XMP metadata, and replaced with 1970-01-01 in the other objects, where it can be required.</summary>
    Date,

    /// <summary>The name and the version of the library that wrote the file (<c>/Producer</c>, <c>pdf:Producer</c>) or its XMP metadata (<c>x:xmptk</c>): it is removed.</summary>
    Producer,

    /// <summary>An identifier of the document or of the file in the XMP metadata, such as <c>xmpMM:InstanceID</c>: it is removed.</summary>
    XmpIdentifier,

    /// <summary>The XMP metadata has nothing to remove, but was written another way (indentation, padding, compression): it is written again.</summary>
    XmpSerialization,

    /// <summary>The tag of the name of a font subset (9.9.2), such as <c>IIJUVL</c> in <c>IIJUVL+OpenSans</c>: it is replaced with <c>AAAAAA</c> for the first tag, <c>AAAAAB</c> for the second one, and so on.</summary>
    FontSubsetTag,
}
