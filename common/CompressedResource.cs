using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;

namespace Meziantou.Framework;

/// <summary>
/// Reads the embedded resources the build compresses, the <c>EmbeddedResource</c> items with <c>Compression="Deflate"</c>
/// (see <c>eng/CompressedEmbeddedResources.targets</c>): a zip archive whose only entry is the content compressed with
/// Deflate, which every runtime decompresses, WebAssembly included.
/// </summary>
/// <remarks>
/// The archive is not opened with <see cref="ZipArchive"/>: the first archive of a process loads and compiles the whole
/// zip stack, which costs about 15 ms. The archives the build writes give the sizes of the entry in its local header, so
/// the header is read and the entry is inflated straight from the resource stream.
/// </remarks>
internal static class CompressedResource
{
    private const uint LocalFileHeaderSignature = 0x04034b50;
    private const int LocalFileHeaderLength = 30;
    private const ushort EncryptedFlag = 0x0001;
    private const ushort DataDescriptorFlag = 0x0008;
    private const ushort StoredMethod = 0;
    private const ushort DeflateMethod = 8;
    private const uint MaxDeflateRatio = 1032;

    /// <summary>Opens the content of a compressed resource, or returns <see langword="null"/> when the assembly has no such resource.</summary>
    /// <exception cref="InvalidDataException">The resource is not a compressed resource.</exception>
    public static Stream? TryOpen(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name);
        if (stream is null)
            return null;

        return new MemoryStream(ReadContent(stream, name), writable: false);
    }

    /// <summary>Opens the content of a compressed resource.</summary>
    /// <exception cref="InvalidOperationException">The assembly has no such resource.</exception>
    /// <exception cref="InvalidDataException">The resource is not a compressed resource.</exception>
    public static Stream Open(Assembly assembly, string name) => TryOpen(assembly, name) ?? throw new InvalidOperationException($"The resource '{name}' is missing.");

    /// <summary>Reads the content of a compressed resource from the start of its stream, which must be seekable, as resource streams are.</summary>
    /// <exception cref="InvalidDataException">The stream is not a compressed resource: a zip archive whose first entry gives its sizes in its local header, is stored or compressed with Deflate, and is the only entry.</exception>
    internal static byte[] ReadContent(Stream stream, string name)
    {
        try
        {
            Span<byte> header = stackalloc byte[LocalFileHeaderLength];
            stream.ReadExactly(header);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalFileHeaderSignature)
                throw CreateInvalidDataException(name, "it does not start with a zip local file header");

            var flags = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
            var method = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
            var compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(header[18..]);
            var uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(header[22..]);
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]);
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);

            if ((flags & EncryptedFlag) != 0)
                throw CreateInvalidDataException(name, "its entry is encrypted");

            if ((flags & DataDescriptorFlag) != 0)
                throw CreateInvalidDataException(name, "the sizes of its entry are in a data descriptor, not in the local file header");

            if (compressedSize == uint.MaxValue || uncompressedSize == uint.MaxValue)
                throw CreateInvalidDataException(name, "its entry uses Zip64");

            if (uncompressedSize > (uint)Array.MaxLength)
                throw CreateInvalidDataException(name, "its entry is too large");

            if (method is not (StoredMethod or DeflateMethod))
                throw CreateInvalidDataException(name, $"its entry uses the compression method {method}: only Deflate (8) and Stored (0) are supported");

            if (method is StoredMethod && compressedSize != uncompressedSize)
                throw CreateInvalidDataException(name, "the compressed and uncompressed sizes of its stored entry differ");

            Skip(stream, nameLength + extraLength);
            if (stream.Length - stream.Position < compressedSize)
                throw new EndOfStreamException();

            // Deflate expands a byte to at most 1032 bytes (a match of 258 bytes takes at least 2 bits): check it before allocating the content
            if (method is DeflateMethod && uncompressedSize > (ulong)compressedSize * MaxDeflateRatio)
                throw CreateInvalidDataException(name, "the uncompressed size of its entry is larger than Deflate can expand its compressed size to");

            var content = new byte[uncompressedSize];
            using var data = new BoundedReadStream(stream, compressedSize);
            if (method is StoredMethod)
            {
                data.ReadExactly(content);
            }
            else
            {
                Span<byte> extra = stackalloc byte[1];
                bool isLarger;
                try
                {
                    using var deflateStream = new DeflateStream(data, CompressionMode.Decompress, leaveOpen: true);
                    deflateStream.ReadExactly(content);
                    isLarger = deflateStream.Read(extra) != 0;
                }
                catch (InvalidDataException ex)
                {
                    throw new InvalidDataException($"The resource '{name}' is not a compressed resource: the Deflate data of its entry is invalid.", ex);
                }

                if (isLarger)
                    throw CreateInvalidDataException(name, "its entry is larger than the uncompressed size in its local file header");
            }

            // The build writes a single entry: the central directory follows its data
            data.SkipToEnd();
            Span<byte> nextSignature = stackalloc byte[4];
            if (stream.ReadAtLeast(nextSignature, nextSignature.Length, throwOnEndOfStream: false) == nextSignature.Length && BinaryPrimitives.ReadUInt32LittleEndian(nextSignature) == LocalFileHeaderSignature)
                throw CreateInvalidDataException(name, "the archive has more than one entry");

            return content;
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException($"The resource '{name}' is not a compressed resource: it is truncated.", ex);
        }
    }

    private static InvalidDataException CreateInvalidDataException(string name, string reason) => new($"The resource '{name}' is not a compressed resource: {reason}.");

    private static void Skip(Stream stream, long count)
    {
        if (count is 0)
            return;

        if (stream.Length - stream.Position < count)
            throw new EndOfStreamException();

        stream.Seek(count, SeekOrigin.Current);
    }

    /// <summary>Reads at most a given number of bytes from a stream, so that the inflater does not read past the data of the entry.</summary>
    private sealed class BoundedReadStream(Stream stream, long length) : Stream
    {
        private long _remaining = length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_remaining is 0 || buffer.IsEmpty)
                return 0;

            if (buffer.Length > _remaining)
            {
                buffer = buffer[..(int)_remaining];
            }

            var read = stream.Read(buffer);
            _remaining -= read;
            return read;
        }

        public void SkipToEnd()
        {
            Skip(stream, _remaining);
            _remaining = 0;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
