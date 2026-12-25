namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>The coders that encode one folder.</summary>
internal interface ISevenZipFolderEncoder
{
    /// <summary>Gets the stream to write the unpacked data to.</summary>
    Stream Input { get; }

    /// <summary>Gets the number of bytes written to <see cref="Input"/>.</summary>
    long UnpackedLength { get; }

    /// <summary>Releases the encoders, whose output rejects the writes.</summary>
    void Abandon();

    /// <summary>Flushes the encoders and returns the folder they wrote.</summary>
    SevenZipFolder Complete();
}
