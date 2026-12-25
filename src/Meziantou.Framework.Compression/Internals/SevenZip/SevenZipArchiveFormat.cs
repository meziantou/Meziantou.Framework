using System.Buffers.Binary;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>Reads the database of a 7z archive (the signature header and the headers), and writes the headers of a new one.</summary>
internal static class SevenZipArchiveFormat
{
    private const long MaxFileTime = 2650467743999999999; // DateTime.MaxValue

    public static bool IsSignature(ReadOnlySpan<byte> data) => data.StartsWith(SevenZipConstants.Signature);

    /// <summary>Reads the headers of an archive.</summary>
    /// <param name="stream">The archive.</param>
    /// <param name="context">The password and the limits.</param>
    /// <param name="allowStub">Whether the archive can be after an executable stub (a self-extracting archive): an update does not support it.</param>
    /// <param name="async">Whether to read the stream asynchronously. Otherwise, the task is completed.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public static async ValueTask<SevenZipDatabase> ReadDatabaseAsync(Stream stream, SevenZipDecoderContext context, bool allowStub, bool async, CancellationToken cancellationToken)
    {
        var streamLength = stream.Length;
        long start = 0;
        var signatureHeader = new byte[SevenZipConstants.SignatureHeaderSize];
        stream.Position = 0;
        if (await stream.ReadUpToAsync(signatureHeader, signatureHeader.Length, async, cancellationToken).ConfigureAwait(false) != signatureHeader.Length)
            throw new InvalidDataException("The data are not a 7z archive: they are too short.");

        if (!IsSignature(signatureHeader))
        {
            start = await SevenZipSignatureScanner.FindAsync(stream, start: 0, async, cancellationToken).ConfigureAwait(false);
            if (start < 0)
                throw new InvalidDataException("The data are not a 7z archive: the signature does not match.");

            if (!allowStub)
                throw new NotSupportedException("A self-extracting 7z archive cannot be updated.");

            stream.Position = start;
            await stream.ReadExactlyOrThrowAsync(signatureHeader, async, cancellationToken).ConfigureAwait(false);
        }

        if (signatureHeader[6] is not 0)
            throw new NotSupportedException($"The version {signatureHeader[6]}.{signatureHeader[7]} of the 7z format is not supported.");

        var startHeaderCrc = BinaryPrimitives.ReadUInt32LittleEndian(signatureHeader.AsSpan(8));
        if (System.IO.Hashing.Crc32.HashToUInt32(signatureHeader.AsSpan(12, 20)) != startHeaderCrc)
            throw new InvalidDataException("The CRC-32 of the start header of the 7z archive does not match.");

        var nextHeaderOffset = BinaryPrimitives.ReadUInt64LittleEndian(signatureHeader.AsSpan(12));
        var nextHeaderSize = BinaryPrimitives.ReadUInt64LittleEndian(signatureHeader.AsSpan(20));
        var nextHeaderCrc = BinaryPrimitives.ReadUInt32LittleEndian(signatureHeader.AsSpan(28));
        if (nextHeaderSize is 0)
            return new SevenZipDatabase();

        var dataOffset = start + SevenZipConstants.SignatureHeaderSize;
        var available = (ulong)(streamLength - dataOffset);
        if (nextHeaderOffset > available || nextHeaderSize > available - nextHeaderOffset)
            throw new InvalidDataException("The 7z archive is truncated: its headers end after its end.");

        if (nextHeaderSize > (ulong)Array.MaxLength)
            throw new InvalidDataException("The headers of the 7z archive are too large.");

        var header = new byte[(int)nextHeaderSize];
        stream.Position = dataOffset + (long)nextHeaderOffset;
        await stream.ReadExactlyOrThrowAsync(header, async, cancellationToken).ConfigureAwait(false);
        if (System.IO.Hashing.Crc32.HashToUInt32(header) != nextHeaderCrc)
            throw new InvalidDataException("The CRC-32 of the headers of the 7z archive does not match.");

        // Whether the headers are decrypted with a password that no CRC has verified
        var unverified = false;
        var encrypted = false;
        for (var depth = 0; ; depth++)
        {
            SevenZipFolder folder;
            try
            {
                var reader = new SevenZipHeaderReader(header, context.MaxMemoryUsage, context.MaxEntryCount);
                var kind = reader.ReadHeaderKind();
                if (kind == SevenZipPropertyId.Header)
                {
                    var database = reader.ReadHeader(dataOffset, streamLength);
                    database.Header = header;
                    database.HasEncryptedHeaders = encrypted;
                    return database;
                }

                if (kind != SevenZipPropertyId.EncodedHeader)
                    throw new InvalidDataException($"The headers of the 7z archive start with an unknown property, 0x{kind:X2}.");

                if (depth >= SevenZipConstants.MaxEncodedHeaderDepth)
                    throw new InvalidDataException("The headers of the 7z archive are encoded too many times.");

                var streams = reader.ReadEncodedHeader();
                SevenZipHeaderReader.Locate(streams, dataOffset, streamLength);
                if (streams.Folders.Count is 0)
                    throw new InvalidDataException("The encoded headers of the 7z archive have no folder.");

                folder = streams.Folders[0];
            }
            catch (InvalidDataException ex) when (unverified)
            {
                throw CreateInvalidHeadersException(ex);
            }

            header = await DecodeHeaderAsync(stream, folder, context, async, cancellationToken).ConfigureAwait(false);
            encrypted |= folder.IsEncrypted;
            unverified = folder.UnpackCrc is null && (unverified || folder.IsEncrypted);
        }
    }

    private static async ValueTask<byte[]> DecodeHeaderAsync(Stream stream, SevenZipFolder folder, SevenZipDecoderContext context, bool async, CancellationToken cancellationToken)
    {
        var size = folder.UnpackSize;
        if (size > Array.MaxLength || size > context.MaxMemoryUsage)
            throw new InvalidDataException("The headers of the 7z archive are too large.");

        // The decoders do nothing asynchronous when they are disposed
        using var decoder = SevenZipFolderDecoder.Open(stream, folder, context);
        try
        {
            // The size is not trusted for the allocation: the buffer grows with the decoded data
            var header = new byte[(int)Math.Min(size, 1024 * 1024)];
            var length = 0;
            while (true)
            {
                length += await decoder.ReadUpToAsync(header.AsMemory(length), header.Length - length, async, cancellationToken).ConfigureAwait(false);
                if (length != header.Length)
                    throw new InvalidDataException("The encoded headers of the 7z archive are truncated.");

                if (length == size)
                    break;

                Array.Resize(ref header, (int)Math.Min(size, 2L * length));
            }

            if (folder.UnpackCrc is { } crc && System.IO.Hashing.Crc32.HashToUInt32(header) != crc)
                throw new InvalidDataException("The CRC-32 of the encoded headers of the 7z archive does not match.");

            return header;
        }
        catch (InvalidDataException ex) when (folder.IsEncrypted)
        {
            throw CreateInvalidHeadersException(ex);
        }
    }

    private static ArchivePasswordException CreateInvalidHeadersException(InvalidDataException innerException)
        => new("The encrypted headers of the 7z archive are invalid. The password may be wrong.", innerException);

    /// <summary>
    /// Writes the zeros of the signature header, which the archive overwrites once the rest is written. They are kept in memory
    /// until the next write.
    /// </summary>
    public static void WriteSignaturePlaceholder(SevenZipOutputStream output)
    {
        output.IsDeferred = true;
        output.Write(new byte[SevenZipConstants.SignatureHeaderSize]);
        output.IsDeferred = false;
    }

    /// <summary>Creates the header of an archive that starts at <paramref name="baseOffset"/>, or an empty array when it has no files.</summary>
    public static byte[] CreateHeader(long baseOffset, IReadOnlyList<SevenZipFolder> folders, IReadOnlyList<SevenZipFileItem> files, byte[] archiveProperties)
    {
        if (files.Count is 0 && archiveProperties.Length is 0)
            return [];

        var packPosition = folders.Count > 0 ? folders[0].PackOffsets[0] - baseOffset - SevenZipConstants.SignatureHeaderSize : 0;
        return SevenZipHeaderWriter.WriteHeader(packPosition, folders, files, archiveProperties);
    }

    /// <summary>Writes a header at the current position, encoded as the settings require, and returns the signature header of the archive, which starts at <paramref name="baseOffset"/>.</summary>
    public static byte[] WriteHeader(SevenZipOutputStream output, long baseOffset, SevenZipWriterSettings settings, byte[] header)
    {
        var dataOffset = baseOffset + SevenZipConstants.SignatureHeaderSize;
        ulong nextHeaderOffset = 0;
        ulong nextHeaderSize = 0;
        uint nextHeaderCrc = 0;
        if (header.Length > 0)
        {
            var options = settings.Options;
            if (options.CompressHeaders || options.EncryptHeaders)
            {
                var chain = new SevenZipEncoderChain(output, settings.GetHeaderSpecs(header.Length));
                try
                {
                    chain.Input.Write(header);
                }
                catch
                {
                    chain.Abandon();
                    throw;
                }

                var folder = chain.Complete();
                folder.UnpackCrc = System.IO.Hashing.Crc32.HashToUInt32(header);
                header = SevenZipHeaderWriter.WriteEncodedHeader(folder.PackOffsets[0] - dataOffset, folder);
            }

            nextHeaderOffset = (ulong)(output.Position - dataOffset);
            nextHeaderSize = (ulong)header.Length;
            nextHeaderCrc = System.IO.Hashing.Crc32.HashToUInt32(header);
            output.Write(header);
        }

        var signatureHeader = new byte[SevenZipConstants.SignatureHeaderSize];
        SevenZipConstants.Signature.CopyTo(signatureHeader);
        signatureHeader[6] = 0;
        signatureHeader[7] = 4;
        BinaryPrimitives.WriteUInt64LittleEndian(signatureHeader.AsSpan(12), nextHeaderOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(signatureHeader.AsSpan(20), nextHeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(signatureHeader.AsSpan(28), nextHeaderCrc);
        BinaryPrimitives.WriteUInt32LittleEndian(signatureHeader.AsSpan(8), System.IO.Hashing.Crc32.HashToUInt32(signatureHeader.AsSpan(12, 20)));
        return signatureHeader;
    }

    /// <summary>
    /// Orders the files of a new archive: the files without content keep their place, and the files with content take the
    /// places of the files with content in the order of the folders.
    /// </summary>
    public static List<SevenZipFileItem> OrderFiles(IEnumerable<SevenZipFileItem> files, IReadOnlyList<SevenZipFileItem> streamFiles)
    {
        var result = new List<SevenZipFileItem>();
        var next = 0;
        foreach (var file in files)
        {
            result.Add(file.HasStream ? streamFiles[next++] : file);
        }

        return result;
    }

    public static DateTimeOffset? ToDateTimeOffset(long? fileTime)
    {
        if (fileTime is not { } value || value < 0 || value > MaxFileTime)
            return null;

        return new DateTimeOffset(DateTime.FromFileTimeUtc(value));
    }

    public static long? ToFileTime(DateTimeOffset? value)
    {
        if (value is not { } time)
            return null;

        var utc = time.UtcDateTime;
        if (utc.Year < 1601)
            return 0;

        return utc.ToFileTimeUtc();
    }
}
