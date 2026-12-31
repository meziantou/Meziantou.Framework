namespace Meziantou.Framework.Compression;

/// <summary>The compression method of the content of a new 7z archive.</summary>
public enum SevenZipCompressionMethod
{
    /// <summary>LZMA2, the default method of 7-Zip.</summary>
    Lzma2,

    /// <summary>LZMA.</summary>
    Lzma,

    /// <summary>BZip2.</summary>
    BZip2,

    /// <summary>Deflate.</summary>
    Deflate,

    /// <summary>PPMd (variant H), efficient on text.</summary>
    Ppmd,

    /// <summary>No compression.</summary>
    Copy,

    /// <summary>Deflate64: Deflate with a window of 64 KiB, instead of 32 KiB. Fewer programs can read it.</summary>
    Deflate64,

    /// <summary>
    /// Zstandard: fast to compress, and very fast to extract. Writing it needs .NET 11 or later, and it is not supported on the
    /// browser. The official 7-Zip cannot extract it: use it only when the archive is read by a program that supports it, such as
    /// this library, 7-Zip ZS or NanaZip.
    /// </summary>
    Zstandard,
}
