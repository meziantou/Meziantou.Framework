namespace Meziantou.Framework.Csv.Internals;

/// <summary>The size of the buffers of the <see cref="StreamReader"/> and the <see cref="StreamWriter"/> between the readers and the writers of UTF-16 text and a stream.</summary>
/// <remarks>
/// Their default buffer is about 1 KB: reading or writing a file is then a system call for each kilobyte. They allocate their buffers, unlike the readers
/// and the writers, which rent them: the size is limited by what the stream has to read.
/// </remarks>
internal static class CsvStreamBuffers
{
    private const int MinimumReaderBufferSize = 4 * 1024;
    private const int MaximumReaderBufferSize = 64 * 1024;

    // The arrays are not on the large object heap: a stream that cannot seek, such as a network stream, returns less data for each read
    private const int UnknownLengthReaderBufferSize = 32 * 1024;
    private const int WriterBufferSize = 16 * 1024;
    private const int FileWriterBufferSize = 64 * 1024;

    /// <summary>Gets the size, in bytes, of the buffer of a <see cref="StreamReader"/>.</summary>
    public static int GetReaderBufferSize(Stream stream)
    {
        if (!stream.CanSeek)
            return UnknownLengthReaderBufferSize;

        // One more byte, so that a stream shorter than the buffer is read at once
        return (int)Math.Clamp(stream.Length - stream.Position + 1, MinimumReaderBufferSize, MaximumReaderBufferSize);
    }

    /// <summary>Gets the size, in characters, of the buffer of a <see cref="StreamWriter"/>.</summary>
    public static int GetWriterBufferSize(Stream stream) => stream is FileStream ? FileWriterBufferSize : WriterBufferSize;
}
