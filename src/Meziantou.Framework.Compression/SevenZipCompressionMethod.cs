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
}
