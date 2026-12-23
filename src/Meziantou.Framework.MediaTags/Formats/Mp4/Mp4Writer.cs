using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Formats.VorbisComment;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Mp4;

internal sealed class Mp4Writer : IMediaTagWriter
{
    private const string ItunesMean = "com.apple.iTunes";
    private const string MovieFragment = "moof";
    private const string MovieFragmentRandomAccess = "mfra";
    private const string SegmentIndex = "sidx";
    private const string Metadata = "meta";

    public MediaTagResult WriteTags(Stream inputStream, Stream outputStream, MediaTagInfo tags, MediaTagWriteOptions options)
    {
        try
        {
            inputStream.Position = 0;

            var atoms = Mp4Atom.ReadAtoms(inputStream, inputStream.Length, out var complete);

            // Rebuilding the file from a partial parse silently drops every atom after the bad one, mdat
            // included, and this output is about to replace the caller's file.
            if (!complete)
                return MediaTagResult.Failure(MediaTagError.CorruptFile, "The MP4 atoms do not cover the whole file.");

            var moovAtom = atoms.Find(a => a.Type == "moov");
            if (moovAtom is null)
                return MediaTagResult.Failure(MediaTagError.CorruptFile, "No moov atom found.");

            if (moovAtom.Size > Mp4Atom.MaxMoovSize)
                return MediaTagResult.Failure(MediaTagError.CorruptFile, "The moov atom is too large to rewrite.");

            inputStream.Position = moovAtom.Position;
            var moovData = new byte[moovAtom.Size];
            if (inputStream.ReadAtLeast(moovData, moovData.Length, throwOnEndOfStream: false) < moovData.Length)
                return MediaTagResult.Failure(MediaTagError.UnexpectedEndOfStream, "The file ended inside the moov atom.");

            if (!TryBuildIlstData(inputStream, tags, options, moovAtom, moovData, out var ilstData, out var buildError))
                return MediaTagResult.Failure(MediaTagError.InvalidTagData, buildError);

            var newMoov = RebuildMoov(moovAtom, moovData, ilstData);

            // Resizing moov moves every atom after it. Sample chunk offsets are absolute file offsets, so
            // leaving them alone makes the audio of any file whose moov precedes its mdat — everything
            // produced with faststart — decode from the wrong place.
            var delta = newMoov.Length - moovAtom.Size;
            if (delta != 0 && !TryAdjustOffsetTables(newMoov, moovAtom.Position + moovAtom.Size, delta, out var offsetError))
                return MediaTagResult.Failure(MediaTagError.CorruptFile, offsetError);

            var movedFrom = moovAtom.Position + moovAtom.Size;
            if (delta != 0 && !CanShiftFragments(atoms, moovAtom, out var fragmentError))
                return MediaTagResult.Failure(MediaTagError.UnsupportedFormat, fragmentError);

            foreach (var atom in atoms)
            {
                if (ReferenceEquals(atom, moovAtom))
                {
                    outputStream.Write(newMoov);
                }
                else if (delta != 0 && atom.Type is MovieFragment or MovieFragmentRandomAccess)
                {
                    // A fragmented file stores absolute file offsets outside moov too: the base data offset of a
                    // track fragment, and the position of each fragment in the random access index.
                    inputStream.Position = atom.Position;
                    if (!StreamHelpers.TryReadExact(inputStream, atom.Size, Mp4Atom.MaxMoovSize, out var atomData))
                        return MediaTagResult.Failure(MediaTagError.UnsupportedFormat, "A movie fragment atom is too large to rewrite.");

                    var adjusted = atom.Type == MovieFragment
                        ? TryAdjustMovieFragment(atomData, (int)atom.HeaderSize, movedFrom, delta, out var adjustError)
                        : TryAdjustFragmentRandomAccess(atomData, (int)atom.HeaderSize, movedFrom, delta, out adjustError);
                    if (!adjusted)
                        return MediaTagResult.Failure(MediaTagError.CorruptFile, adjustError);

                    outputStream.Write(atomData);
                }
                else if (delta != 0 && atom.Type is Metadata)
                {
                    // The metadata of a HEIF file locates the images of the file.
                    inputStream.Position = atom.Position;
                    if (!StreamHelpers.TryReadExact(inputStream, atom.Size, Mp4Atom.MaxMoovSize, out var atomData))
                        return MediaTagResult.Failure(MediaTagError.UnsupportedFormat, "A metadata atom is too large to rewrite.");

                    if (!TryAdjustOffsetTables(atomData, movedFrom, delta, out var adjustError))
                        return MediaTagResult.Failure(MediaTagError.CorruptFile, adjustError);

                    outputStream.Write(atomData);
                }
                else if (!StreamHelpers.CopyExactlyFrom(inputStream, outputStream, atom.Position, atom.Size))
                {
                    return MediaTagResult.Failure(MediaTagError.UnexpectedEndOfStream, "The file ended inside an MP4 atom.");
                }
            }

            return MediaTagResult.Success();
        }
        catch (Exception ex) when (MediaTagErrors.TryMap(ex, out var error))
        {
            return MediaTagResult.Failure(error, ex.Message);
        }
    }

    /// <summary>
    /// Gets whether the offsets of a fragmented file still describe it once moov is resized.
    /// </summary>
    /// <remarks>
    /// The references of a segment index are relative to the end of the index. An index after moov moves with the
    /// fragments it references, but one before moov would span the resized moov.
    /// </remarks>
    private static bool CanShiftFragments(List<Mp4Atom> atoms, Mp4Atom moovAtom, out string? error)
    {
        foreach (var atom in atoms)
        {
            if (ReferenceEquals(atom, moovAtom))
                break;

            if (atom.Type == SegmentIndex)
            {
                error = "A segment index precedes the moov atom, so resizing moov would invalidate its references.";
                return false;
            }
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Shifts the base data offsets of the track fragments of a moof atom that point at data which moved.
    /// </summary>
    /// <remarks>
    /// The data offsets of the track runs are relative to the base data offset, or to the moof atom when no base data
    /// offset is present, so they stay valid.
    /// </remarks>
    private static bool TryAdjustMovieFragment(byte[] moofData, int headerSize, long movedFrom, long delta, out string? error)
    {
        foreach (var (trafStart, trafHeaderSize, trafSize, trafType) in EnumerateBoxes(moofData, headerSize, moofData.Length))
        {
            if (trafSize < 0)
            {
                error = "A box of a movie fragment is truncated.";
                return false;
            }

            if (trafType != "traf")
                continue;

            foreach (var (start, boxHeaderSize, size, type) in EnumerateBoxes(moofData, trafStart + trafHeaderSize, trafStart + trafSize))
            {
                if (size < 0)
                {
                    error = "A box of a track fragment is truncated.";
                    return false;
                }

                if (type != "tfhd")
                    continue;

                // version/flags(4) + track_ID(4) + base_data_offset(8) when flags & 0x000001
                var payload = moofData.AsSpan(start + boxHeaderSize, size - boxHeaderSize);
                if (payload.Length < 8)
                {
                    error = "A track fragment header is truncated.";
                    return false;
                }

                if ((BinaryPrimitives.ReadUInt32BigEndian(payload) & 0x000001) == 0)
                    continue;

                if (payload.Length < 16)
                {
                    error = "A track fragment header is truncated.";
                    return false;
                }

                if (!TryAdjustOffset(payload.Slice(8, 8), movedFrom, delta, out error))
                    return false;
            }
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Shifts the moof offsets of the track fragment random access boxes of a mfra atom that point at data which moved.
    /// </summary>
    private static bool TryAdjustFragmentRandomAccess(byte[] mfraData, int headerSize, long movedFrom, long delta, out string? error)
    {
        foreach (var (start, boxHeaderSize, size, type) in EnumerateBoxes(mfraData, headerSize, mfraData.Length))
        {
            if (size < 0)
            {
                error = "A box of a movie fragment random access atom is truncated.";
                return false;
            }

            if (type != "tfra")
                continue;

            // version/flags(4) + track_ID(4) + reserved and field lengths(4) + number_of_entry(4)
            var payload = mfraData.AsSpan(start + boxHeaderSize, size - boxHeaderSize);
            if (payload.Length < 16)
            {
                error = "A track fragment random access box is truncated.";
                return false;
            }

            var lengths = BinaryPrimitives.ReadUInt32BigEndian(payload[8..]);
            var entryCount = BinaryPrimitives.ReadUInt32BigEndian(payload[12..]);
            var offsetSize = payload[0] == 1 ? 8 : 4;
            var entrySize = (2 * offsetSize) + (int)((lengths >> 4) & 3) + (int)((lengths >> 2) & 3) + (int)(lengths & 3) + 3;
            var entries = payload[16..];
            if ((long)entryCount * entrySize > entries.Length)
            {
                error = "A track fragment random access box declares more entries than it contains.";
                return false;
            }

            for (var i = 0; i < entryCount; i++)
            {
                var moofOffset = entries.Slice((i * entrySize) + offsetSize, offsetSize);
                if (!TryAdjustOffset(moofOffset, movedFrom, delta, out error))
                    return false;
            }
        }

        error = null;
        return true;
    }

    /// <summary>Shifts a 32-bit or 64-bit big-endian absolute file offset when it points at data which moved.</summary>
    private static bool TryAdjustOffset(Span<byte> slot, long movedFrom, long delta, out string? error)
    {
        error = null;

        var value = slot.Length == 4 ? BinaryPrimitives.ReadUInt32BigEndian(slot) : BinaryPrimitives.ReadUInt64BigEndian(slot);
        if (value > long.MaxValue)
        {
            error = "A file offset is out of range.";
            return false;
        }

        // Data before the old end of moov did not move.
        if ((long)value < movedFrom)
            return true;

        var adjusted = (long)value + delta;
        if (adjusted < 0)
        {
            error = "A file offset would become negative.";
            return false;
        }

        if (slot.Length == 4)
        {
            if (adjusted > uint.MaxValue)
            {
                error = "A file offset no longer fits in 32 bits.";
                return false;
            }

            BinaryPrimitives.WriteUInt32BigEndian(slot, (uint)adjusted);
        }
        else
        {
            BinaryPrimitives.WriteUInt64BigEndian(slot, (ulong)adjusted);
        }

        return true;
    }

    /// <summary>
    /// Enumerates the boxes of a byte range: their start, header size, size and type. A box that does not fit in the
    /// range is returned with a negative size, and ends the enumeration.
    /// </summary>
    private static IEnumerable<(int Start, int HeaderSize, int Size, string Type)> EnumerateBoxes(byte[] data, int start, int end)
    {
        var position = start;
        while (position < end)
        {
            if (end - position < 8)
            {
                yield return (position, 0, -1, "");
                yield break;
            }

            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));
            var type = Encoding.Latin1.GetString(data, position + 4, 4);
            var headerSize = 8;
            if (size == 1)
            {
                if (end - position < 16)
                {
                    yield return (position, 0, -1, type);
                    yield break;
                }

                size = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(position + 8));
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            if (size < headerSize || size > end - position)
            {
                yield return (position, headerSize, -1, type);
                yield break;
            }

            yield return (position, headerSize, (int)size, type);
            position += (int)size;
        }
    }

    /// <summary>
    /// Shifts every absolute file offset of a moov or meta atom that points at data which moved when moov was resized.
    /// </summary>
    private static bool TryAdjustOffsetTables(byte[] moovData, long movedFrom, long delta, out string? error)
    {
        error = null;

        using var stream = new MemoryStream(moovData, writable: false);
        var atoms = Mp4Atom.ReadAtoms(stream, moovData.Length, out var complete);
        if (!complete)
        {
            error = "The atom that holds the file offsets could not be parsed.";
            return false;
        }

        foreach (var root in atoms)
        {
            foreach (var atom in root.DescendantsAndSelf())
            {
                var payload = moovData.AsSpan((int)(atom.Position + atom.HeaderSize), (int)(atom.Size - atom.HeaderSize));
                if (atom.Type == Mp4Atom.AuxiliaryInformationOffsets && !TryAdjustAuxiliaryInformationOffsets(payload, movedFrom, delta, out error))
                    return false;

                if (atom.Type == Mp4Atom.ItemLocations && !TryAdjustItemLocations(payload, movedFrom, delta, out error))
                    return false;

                var entrySize = atom.Type switch
                {
                    Mp4Atom.ChunkOffsetTable => 4,
                    Mp4Atom.ChunkOffsetTable64 => 8,
                    _ => 0,
                };

                if (entrySize != 0 && !TryAdjustChunkOffsetTable(atom, moovData, movedFrom, delta, entrySize, out error))
                    return false;
            }
        }

        return true;
    }

    /// <summary>Shifts the offsets of a <c>saio</c> atom. The ones of a movie fragment are relative to it, and are not adjusted.</summary>
    private static bool TryAdjustAuxiliaryInformationOffsets(Span<byte> payload, long movedFrom, long delta, out string? error)
    {
        // version/flags(4) + type and parameter(8) when flags & 0x000001 + entry count(4)
        error = "A sample auxiliary information offsets atom is truncated.";
        if (payload.Length < 4)
            return false;

        var entrySize = payload[0] == 0 ? 4 : 8;
        var entriesStart = (payload[3] & 1) != 0 ? 12 : 4;
        if (payload.Length < entriesStart + 4)
            return false;

        payload = payload[entriesStart..];

        var entryCount = BinaryPrimitives.ReadUInt32BigEndian(payload);
        payload = payload[4..];
        if ((long)entryCount * entrySize > payload.Length)
            return false;

        for (var i = 0; i < entryCount; i++)
        {
            if (!TryAdjustOffset(payload.Slice(i * entrySize, entrySize), movedFrom, delta, out error))
                return false;
        }

        error = null;
        return true;
    }

    /// <summary>Shifts the offsets of an <c>iloc</c> atom that are offsets in this file.</summary>
    private static bool TryAdjustItemLocations(Span<byte> payload, long movedFrom, long delta, out string? error)
    {
        // version/flags(4) + sizes of the offsets, lengths, base offsets and indexes(2) + item count(2, or 4 in version 2)
        error = "An item location atom is truncated.";
        if (payload.Length < 8)
            return false;

        var version = payload[0];
        if (version > 2)
        {
            error = "The version of an item location atom is not supported.";
            return false;
        }

        var offsetSize = payload[4] >> 4;
        var lengthSize = payload[4] & 0xF;
        var baseOffsetSize = payload[5] >> 4;
        var indexSize = version == 0 ? 0 : payload[5] & 0xF;
        if (offsetSize is not (0 or 4 or 8) || lengthSize is not (0 or 4 or 8) || baseOffsetSize is not (0 or 4 or 8) || indexSize is not (0 or 4 or 8))
        {
            error = "The size of a field of an item location atom is invalid.";
            return false;
        }

        payload = payload[6..];
        var idSize = version == 2 ? 4 : 2;
        if (payload.Length < idSize)
            return false;

        var itemCount = idSize == 4 ? BinaryPrimitives.ReadUInt32BigEndian(payload) : BinaryPrimitives.ReadUInt16BigEndian(payload);
        payload = payload[idSize..];

        // item_ID + construction method(2) after version 0 + data reference index(2) + base offset + extent count(2)
        var itemHeaderSize = idSize + (version == 0 ? 0 : 2) + 2 + baseOffsetSize + 2;
        var extentSize = indexSize + offsetSize + lengthSize;
        for (var i = 0u; i < itemCount; i++)
        {
            if (payload.Length < itemHeaderSize)
                return false;

            var constructionMethod = version == 0 ? 0 : payload[idSize + 1] & 0xF;
            var dataReferenceIndex = BinaryPrimitives.ReadUInt16BigEndian(payload[(itemHeaderSize - baseOffsetSize - 4)..]);
            var baseOffset = payload.Slice(itemHeaderSize - baseOffsetSize - 2, baseOffsetSize);
            var extentCount = BinaryPrimitives.ReadUInt16BigEndian(payload[(itemHeaderSize - 2)..]);
            payload = payload[itemHeaderSize..];
            if (extentCount * extentSize > payload.Length)
                return false;

            var extents = payload[..(extentCount * extentSize)];
            payload = payload[extents.Length..];

            // The other methods are offsets in this atom or in another item, and another reference is another file.
            if (constructionMethod == 0 && dataReferenceIndex == 0 && !TryAdjustExtents(baseOffset, extents, extentSize, indexSize, offsetSize, movedFrom, delta, out error))
                return false;
        }

        error = null;
        return true;
    }

    /// <summary>Shifts the offsets of the extents of an item: the base offset when it moved too, or else the extents that moved.</summary>
    private static bool TryAdjustExtents(Span<byte> baseOffset, Span<byte> extents, int extentSize, int extentOffsetStart, int offsetSize, long movedFrom, long delta, out string? error)
    {
        var baseValue = ReadOffset(baseOffset);
        if (baseValue >= (ulong)movedFrom)
            return TryAdjustOffset(baseOffset, movedFrom, delta, out error);

        for (var start = extentOffsetStart; offsetSize > 0 && start < extents.Length; start += extentSize)
        {
            // The base offset is before the data that moved, so the offsets that moved are not negative.
            if (!TryAdjustOffset(extents.Slice(start, offsetSize), movedFrom - (long)baseValue, delta, out error))
                return false;
        }

        error = null;
        return true;

        static ulong ReadOffset(ReadOnlySpan<byte> data) => data.Length switch
        {
            0 => 0,
            4 => BinaryPrimitives.ReadUInt32BigEndian(data),
            _ => BinaryPrimitives.ReadUInt64BigEndian(data),
        };
    }

    private static bool TryAdjustChunkOffsetTable(Mp4Atom atom, byte[] moovData, long movedFrom, long delta, int entrySize, out string? error)
    {
        error = null;

        var payloadStart = (int)(atom.Position + atom.HeaderSize);
        var payloadLength = (int)(atom.Size - atom.HeaderSize);

        // version/flags(4) + entry count(4)
        if (payloadLength < 8)
        {
            error = "A chunk offset table is truncated.";
            return false;
        }

        var payload = moovData.AsSpan(payloadStart, payloadLength);
        var entryCount = BinaryPrimitives.ReadUInt32BigEndian(payload[4..]);
        if ((long)entryCount * entrySize > payloadLength - 8)
        {
            error = "A chunk offset table declares more entries than it contains.";
            return false;
        }

        var entries = payload[8..];
        for (var i = 0; i < entryCount; i++)
        {
            var slot = entries.Slice(i * entrySize, entrySize);
            var value = entrySize == 4
                ? BinaryPrimitives.ReadUInt32BigEndian(slot)
                : (long)BinaryPrimitives.ReadUInt64BigEndian(slot);

            // Data before the old end of moov did not move.
            if (value < movedFrom)
                continue;

            var adjusted = value + delta;
            if (adjusted < 0)
            {
                error = "A chunk offset would become negative.";
                return false;
            }

            if (entrySize == 4)
            {
                if (adjusted > uint.MaxValue)
                {
                    error = "A chunk offset no longer fits in a 32-bit chunk offset table.";
                    return false;
                }

                BinaryPrimitives.WriteUInt32BigEndian(slot, (uint)adjusted);
            }
            else
            {
                BinaryPrimitives.WriteUInt64BigEndian(slot, (ulong)adjusted);
            }
        }

        return true;
    }

    private static byte[] RebuildMoov(Mp4Atom moovAtom, byte[] moovData, byte[] ilstData)
    {
        using var ms = new MemoryStream();
        var udtaWritten = false;

        foreach (var child in moovAtom.Children)
        {
            if (child.Type == "udta" && !udtaWritten)
            {
                ms.Write(BuildUdta(child, moovAtom, moovData, ilstData));
                udtaWritten = true;
            }
            else
            {
                ms.Write(GetAtomBytes(child, moovAtom, moovData));
            }
        }

        if (!udtaWritten)
            ms.Write(BuildUdta(existingUdta: null, moovAtom, moovData, ilstData));

        return BuildAtom("moov", ms.ToArray());
    }

    private static byte[] BuildUdta(Mp4Atom? existingUdta, Mp4Atom moovAtom, byte[] moovData, byte[] ilstData)
    {
        using var ms = new MemoryStream();
        var metaWritten = false;

        if (existingUdta is not null)
        {
            foreach (var child in existingUdta.Children)
            {
                if (child.Type == "meta" && !metaWritten)
                {
                    ms.Write(BuildMeta(child, moovAtom, moovData, ilstData));
                    metaWritten = true;
                }
                else if (!QuickTimeUserData.IsReadIntoProperty(child))
                {
                    // Anything else under udta — an m4b chapter list, Windows metadata — belongs to the user
                    // and is copied through rather than dropped. The QuickTime text records are not: the reader
                    // reads them into the fields the metadata list does not set, so a stale one would bring back
                    // a value the caller removed. Their values are in the metadata list now.
                    ms.Write(GetAtomBytes(child, moovAtom, moovData));
                }
            }
        }

        if (!metaWritten)
            ms.Write(BuildMeta(existingMeta: null, moovAtom, moovData, ilstData));

        return BuildAtom("udta", ms.ToArray());
    }

    private static byte[] BuildMeta(Mp4Atom? existingMeta, Mp4Atom moovAtom, byte[] moovData, byte[] ilstData)
    {
        using var ms = new MemoryStream();

        // meta atom has 4 bytes version/flags, then a handler box, then the children. The handler box
        // declares the metadata as iTunes-style: readers such as iTunes and ffmpeg use it to recognise
        // the ilst box, and without it they report the file as having no tags at all.
        Span<byte> versionAndFlags = stackalloc byte[4];
        ms.Write(versionAndFlags);
        ms.Write(BuildHandlerAtom());

        var ilstWritten = false;
        if (existingMeta is not null)
        {
            foreach (var child in existingMeta.Children)
            {
                if (child.Type == "ilst" && !ilstWritten)
                {
                    ms.Write(BuildAtom("ilst", ilstData));
                    ilstWritten = true;
                }
                else if (child.Type != "hdlr" && !Mp4KeyedMetadata.IsKeysAtom(child))
                {
                    // The items named after a key are converted, so the keys have no meaning anymore.
                    ms.Write(GetAtomBytes(child, moovAtom, moovData));
                }
            }
        }

        if (!ilstWritten)
            ms.Write(BuildAtom("ilst", ilstData));

        return BuildAtom("meta", ms.ToArray());
    }

    /// <summary>
    /// Gets the bytes of an atom of moov, to copy them to the rebuilt moov.
    /// </summary>
    /// <remarks>
    /// A size of 0 declares an atom that runs to the end of its parent. Copied as is, it would take in the atoms
    /// this writer appends after it, the new udta included, and the written tags would not read back. Its size is
    /// written out instead; it fits, as moov is at most <see cref="Mp4Atom.MaxMoovSize"/> bytes.
    /// </remarks>
    private static ReadOnlySpan<byte> GetAtomBytes(Mp4Atom atom, Mp4Atom moovAtom, byte[] moovData)
    {
        var bytes = moovData.AsSpan((int)(atom.Position - moovAtom.Position), (int)atom.Size);
        if (BinaryPrimitives.ReadUInt32BigEndian(bytes) != 0)
            return bytes;

        var result = bytes.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(result, (uint)atom.Size);
        return result;
    }

    private static byte[] BuildHandlerAtom()
    {
        // hdlr payload: version/flags(4) + predefined(4) + handler type(4) + reserved(12) + empty name(1)
        var data = new byte[25];
        Encoding.Latin1.GetBytes("mdir", data.AsSpan(8, 4));
        Encoding.Latin1.GetBytes("appl", data.AsSpan(12, 4));
        return BuildAtom("hdlr", data);
    }

    private static bool TryBuildIlstData(Stream inputStream, MediaTagInfo tags, MediaTagWriteOptions options, Mp4Atom moovAtom, byte[] moovData, out byte[] ilstData, out string? error)
    {
        ilstData = [];

        if (!TryValidateRanges(tags, out error))
            return false;

        using var ms = new MemoryStream();

        WriteField(ItunesAtomNames.Title, () => WriteTextAtom(ms, ItunesAtomNames.Title, tags.Title));
        WriteField(ItunesAtomNames.Artist, () => WriteTextAtom(ms, ItunesAtomNames.Artist, tags.Artist));
        WriteField(ItunesAtomNames.Album, () => WriteTextAtom(ms, ItunesAtomNames.Album, tags.Album));
        WriteField(ItunesAtomNames.AlbumArtist, () => WriteTextAtom(ms, ItunesAtomNames.AlbumArtist, tags.AlbumArtist));
        WriteField(ItunesAtomNames.Genre, () => WriteTextAtom(ms, ItunesAtomNames.Genre, tags.Genre));

        WriteField(ItunesAtomNames.Year, () => WriteTextAtom(ms, ItunesAtomNames.Year, RecordingDate.Format(tags, RecordingDateSource.Mp4)));

        // The number and the total share one atom, so writing it only when the number is set would discard a
        // total that was supplied on its own.
        if (tags.TrackNumber is not null || tags.TrackTotal is not null)
            WriteField(ItunesAtomNames.TrackNumber, () => WriteTrackDiskAtom(ms, ItunesAtomNames.TrackNumber, tags.TrackNumber ?? 0, tags.TrackTotal ?? 0));

        if (tags.DiscNumber is not null || tags.DiscTotal is not null)
            WriteField(ItunesAtomNames.DiscNumber, () => WriteTrackDiskAtom(ms, ItunesAtomNames.DiscNumber, tags.DiscNumber ?? 0, tags.DiscTotal ?? 0));

        WriteField(ItunesAtomNames.Composer, () => WriteTextAtom(ms, ItunesAtomNames.Composer, tags.Composer));
        WriteField(ItunesAtomNames.Conductor, () => WriteTextAtom(ms, ItunesAtomNames.Conductor, tags.Conductor));
        WriteField(ItunesAtomNames.Comment, () => WriteTextAtom(ms, ItunesAtomNames.Comment, tags.Comment));
        WriteField(ItunesAtomNames.Lyrics, () => WriteTextAtom(ms, ItunesAtomNames.Lyrics, tags.Lyrics));
        WriteField(ItunesAtomNames.Copyright, () => WriteTextAtom(ms, ItunesAtomNames.Copyright, tags.Copyright));
        WriteField(VorbisCommentFieldNames.Isrc, () => WriteFreeformTextAtom(ms, ItunesMean, "ISRC", tags.Isrc));

        foreach (var (key, value) in TagFieldMapping.EnumerateReplayGainFields(tags))
        {
            WriteField(VorbisCommentFields.GetCanonicalName(key), () => WriteFreeformTextAtom(ms, ItunesMean, key, value));
        }

        // Mp4Reader fills these from freeform atoms, so not writing them back drops them on a
        // read-modify-write, which is the ordinary way this library is used.
        foreach (var (key, value) in TagFieldMapping.EnumerateMusicBrainzFields(tags, useVorbisNames: false))
        {
            WriteField(VorbisCommentFields.GetCanonicalName(key), () => WriteFreeformTextAtom(ms, ItunesMean, key, value));
        }

        foreach (var (key, value) in tags.CustomFields)
        {
            var (mean, name) = tags.Mp4FreeformNames is { } names && names.TryGetValue(key, out var storedName) ? storedName : SplitCustomFieldName(key);
            WriteSlot(new Mp4Slot(key, IsCustom: true), () => WriteFreeformTextAtom(ms, mean, name, value));
        }

        if (tags.Bpm is not null)
            WriteField(ItunesAtomNames.Bpm, () => WriteUInt16Atom(ms, ItunesAtomNames.Bpm, (ushort)tags.Bpm.Value));

        if (tags.IsCompilation is not null)
            WriteField(ItunesAtomNames.Compilation, () => WriteByteAtom(ms, ItunesAtomNames.Compilation, (byte)(tags.IsCompilation.Value ? 1 : 0)));

        WriteCoverArtAtom(ms, tags.Pictures);

        if (tags.MediaKind is { } mediaKind)
            WriteField(ItunesAtomNames.MediaKind, () => WriteByteAtom(ms, ItunesAtomNames.MediaKind, (byte)mediaKind));

        WriteField(ItunesAtomNames.Description, () => WriteTextAtom(ms, ItunesAtomNames.Description, tags.Description));
        WriteField(ItunesAtomNames.LongDescription, () => WriteTextAtom(ms, ItunesAtomNames.LongDescription, tags.LongDescription));
        WriteField(ItunesAtomNames.TvShow, () => WriteTextAtom(ms, ItunesAtomNames.TvShow, tags.TvShow));
        WriteField(ItunesAtomNames.TvNetwork, () => WriteTextAtom(ms, ItunesAtomNames.TvNetwork, tags.TvNetwork));
        WriteField(ItunesAtomNames.TvEpisodeId, () => WriteTextAtom(ms, ItunesAtomNames.TvEpisodeId, tags.TvEpisodeId));
        if (tags.TvSeason is { } season)
            WriteField(ItunesAtomNames.TvSeason, () => WriteUInt32Atom(ms, ItunesAtomNames.TvSeason, (uint)season));

        if (tags.TvEpisode is { } episode)
            WriteField(ItunesAtomNames.TvEpisode, () => WriteUInt32Atom(ms, ItunesAtomNames.TvEpisode, (uint)episode));

        if (!options.PreserveUnrecognizedFrames)
        {
            ilstData = ms.ToArray();
            return true;
        }

        if (NativeFieldSelector.GetFieldsToWrite(tags, MediaTagType.Mp4) is { } nativeFields)
        {
            var hasDate = tags.Year is not null;
            foreach (var field in nativeFields)
            {
                var isValid = field.Id switch
                {
                    ItunesAtomNames.Freeform => Mp4Freeform.IsNative(field.Data),
                    ItunesAtomNames.Year => Mp4Reader.IsUnparsedDate(field.Data),
                    _ => IsValidNativeItemType(field.Id),
                };
                if (!isValid)
                {
                    error = $"'{field.Id}' cannot be written as a native MP4 item: an item type has four Latin-1 characters, and is not one a property of MediaTagInfo represents or that has a meaning in the movie structure. A freeform item must be well-formed, and not be a text.";
                    return false;
                }

                if (field.Flags != 0)
                {
                    error = $"The native MP4 item '{field.Id}' has the flags {field.Flags}: MP4 items have no flags.";
                    return false;
                }

                // The date that could not be parsed is replaced by the property.
                if (field.Id == ItunesAtomNames.Year && hasDate)
                    continue;

                ms.Write(BuildAtom(field.Id, field.Data));
            }
        }
        else
        {
            // Items this writer does not produce — sort names, the encoder tool, the gapless flag — are the
            // user's data and are carried through instead of being dropped.
            var (existingIlst, itemStream) = Mp4KeyedMetadata.GetItemList(inputStream, moovAtom.FindChild("udta")?.FindChild("meta"));
            if (existingIlst is not null)
            {
                foreach (var item in existingIlst.Children)
                {
                    itemStream.Position = item.Position + item.HeaderSize;
                    if (!StreamHelpers.TryReadExact(itemStream, item.Size - item.HeaderSize, Mp4Atom.MaxMoovSize, out var content))
                        throw new InvalidDataException("An item of the metadata list is too large.");

                    var isKept = item.Type switch
                    {
                        ItunesAtomNames.Freeform => Mp4Freeform.IsNative(content),
                        ItunesAtomNames.Year => tags.Year is null && Mp4Reader.IsUnparsedDate(content),
                        _ => !ItunesAtomNames.IsRegenerated(item.Type),
                    };
                    if (isKept)
                        ms.Write(ReferenceEquals(itemStream, inputStream) ? GetAtomBytes(item, moovAtom, moovData) : BuildAtom(item.Type, content));
                }
            }
        }

        ilstData = ms.ToArray();
        return true;

        void WriteField(string slotName, Action write) => WriteSlot(new Mp4Slot(slotName, IsCustom: false), write);

        void WriteSlot(Mp4Slot slot, Action write)
        {
            // A field the caller changed or removed replaces all of its items.
            var retainedItem = tags.Mp4RetainedItems?.Find(item => item.Slot.IsSameField(slot));
            if (retainedItem is null || string.IsNullOrEmpty(retainedItem.Value) || retainedItem.Value != slot.GetValue(tags))
            {
                write();
                return;
            }

            if (retainedItem.Item is { } storedItem)
                ms.Write(storedItem);
            else
                write();

            foreach (var otherItem in retainedItem.OtherItems)
            {
                ms.Write(otherItem);
            }
        }
    }

    /// <summary>
    /// Gets whether a native field can be written as an item that reads back as a native field. The reader parses the
    /// content of the other types, and the writer adjusts the content of the atoms that store file offsets.
    /// </summary>
    internal static bool IsValidNativeItemType(string type)
    {
        if (type.Length != 4 || type.Any(c => c > 0xFF))
            return false;

        return !Mp4Atom.IsContainerAtom(type, parentType: "ilst")
            && type is not (Mp4Atom.ChunkOffsetTable or Mp4Atom.ChunkOffsetTable64 or Mp4Atom.AuxiliaryInformationOffsets or Mp4Atom.ItemLocations);
    }

    /// <summary>
    /// Checks the values that the MP4 atoms store in a narrower type than <see cref="MediaTagInfo"/> does.
    /// </summary>
    private static bool TryValidateRanges(MediaTagInfo tags, out string? error)
    {
        foreach (var (name, value) in new[]
        {
            (nameof(MediaTagInfo.TrackNumber), tags.TrackNumber),
            (nameof(MediaTagInfo.TrackTotal), tags.TrackTotal),
            (nameof(MediaTagInfo.DiscNumber), tags.DiscNumber),
            (nameof(MediaTagInfo.DiscTotal), tags.DiscTotal),
            (nameof(MediaTagInfo.Bpm), tags.Bpm),
        })
        {
            if (value > ushort.MaxValue)
            {
                error = $"{name} is {value}, which does not fit in an MP4 tag (the maximum is {ushort.MaxValue}).";
                return false;
            }
        }

        foreach (var picture in tags.Pictures)
        {
            if (GetCoverArtTypeIndicator(picture) == 0)
            {
                error = $"A picture of type '{picture.MimeType}' cannot be stored in an MP4 tag: it must be a JPEG, PNG, GIF or BMP image.";
                return false;
            }
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Gets the namespace and the name of the freeform atom a custom field is stored in.
    /// </summary>
    /// <remarks>
    /// Mp4Reader names a freeform atom outside the iTunes namespace "mean:name", as in
    /// "org.example.tool:Name". Writing it back under the iTunes namespace would move it where the tool that
    /// wrote it no longer finds it. A namespace is a reverse domain name, so it contains a dot and no space.
    /// </remarks>
    internal static (string Mean, string Name) SplitCustomFieldName(string key)
    {
        var separator = key.IndexOf(':', StringComparison.Ordinal);
        if (separator > 0 && separator < key.Length - 1)
        {
            var mean = key.AsSpan(0, separator);
            if (mean.Contains('.') && !mean.Contains(' '))
                return (key[..separator], key[(separator + 1)..]);
        }

        return (ItunesMean, key);
    }

    private static void WriteTextAtom(MemoryStream ms, string atomType, string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;

        var valueBytes = Encoding.UTF8.GetBytes(value);
        WriteDataAtom(ms, atomType, 1, valueBytes); // type indicator 1 = UTF-8
    }

    private static void WriteTrackDiskAtom(MemoryStream ms, string atomType, int number, int total)
    {
        var data = new byte[8]; // 2 padding + 2 number + 2 total + 2 padding
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)number);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), (ushort)total);
        WriteDataAtom(ms, atomType, 0, data); // type indicator 0 = implicit
    }

    private static void WriteUInt16Atom(MemoryStream ms, string atomType, ushort value)
    {
        var data = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(data, value);
        WriteDataAtom(ms, atomType, 21, data); // type indicator 21 = signed integer
    }

    private static void WriteUInt32Atom(MemoryStream ms, string atomType, uint value)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(data, value);
        WriteDataAtom(ms, atomType, 21, data); // type indicator 21 = signed integer
    }

    private static void WriteByteAtom(MemoryStream ms, string atomType, byte value)
    {
        WriteDataAtom(ms, atomType, 21, [value]); // type indicator 21 = signed integer
    }

    private static void WriteCoverArtAtom(MemoryStream ms, IList<MediaPicture> pictures)
    {
        if (pictures.Count == 0)
            return;

        // One covr item holds a data atom per image, which is where iTunes and every other reader look for
        // the second and later images.
        using var content = new MemoryStream();
        foreach (var picture in pictures)
        {
            var payload = new byte[8 + picture.Data.Length]; // type + locale + image
            BinaryPrimitives.WriteUInt32BigEndian(payload, GetCoverArtTypeIndicator(picture));
            picture.Data.CopyTo(payload, 8);
            content.Write(BuildAtom("data", payload));
        }

        ms.Write(BuildAtom(ItunesAtomNames.CoverArt, content.ToArray()));
    }

    /// <summary>Gets the type indicator of a picture, or 0 when it cannot be stored.</summary>
    private static uint GetCoverArtTypeIndicator(MediaPicture picture)
    {
        var mimeType = picture.MimeType;
        if (string.IsNullOrEmpty(mimeType))
        {
            // Detect assumes JPEG for an image it does not know.
            mimeType = ImageMimeType.Detect(picture.Data);
            if (mimeType is "image/jpeg" && !picture.Data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
                return 0;
        }

        if (string.Equals(mimeType, "image/png", StringComparison.OrdinalIgnoreCase))
            return 14;

        if (string.Equals(mimeType, "image/gif", StringComparison.OrdinalIgnoreCase))
            return 12;

        if (string.Equals(mimeType, "image/bmp", StringComparison.OrdinalIgnoreCase))
            return 27;

        if (string.Equals(mimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase) || string.Equals(mimeType, "image/jpg", StringComparison.OrdinalIgnoreCase))
            return 13;

        return 0;
    }

    private static void WriteDataAtom(MemoryStream ms, string atomType, uint typeIndicator, byte[] value)
    {
        // data atom: size(4) + "data"(4) + type(4) + locale(4) + value
        var dataAtomSize = 8 + 4 + 4 + value.Length;
        var dataAtom = new byte[dataAtomSize];
        BinaryPrimitives.WriteUInt32BigEndian(dataAtom, (uint)dataAtomSize);
        Encoding.Latin1.GetBytes("data", dataAtom.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(dataAtom.AsSpan(8), typeIndicator);
        // locale at 12-15 is 0
        value.CopyTo(dataAtom, 16);

        // Wrapping ilst item atom: size(4) + type(4) + data atom
        var itemSize = 8 + dataAtomSize;
        Span<byte> itemHeader = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(itemHeader, (uint)itemSize);
        Encoding.Latin1.GetBytes(atomType, itemHeader[4..]);
        ms.Write(itemHeader);
        ms.Write(dataAtom);
    }

    private static void WriteFreeformTextAtom(MemoryStream ms, string mean, string name, string? value)
    {
        // The trailing null characters are not a part of a text, so these would read back as an item without a name or a value.
        if (value is null || value.AsSpan().TrimEnd('\0').IsEmpty || name.AsSpan().TrimEnd('\0').IsEmpty)
            return;

        var meanBytes = Encoding.UTF8.GetBytes(mean);
        var meanData = new byte[4 + meanBytes.Length]; // version/flags + value
        meanBytes.CopyTo(meanData, 4);
        var meanAtom = BuildAtom("mean", meanData);

        var nameBytes = Encoding.UTF8.GetBytes(name);
        var nameData = new byte[4 + nameBytes.Length]; // version/flags + value
        nameBytes.CopyTo(nameData, 4);
        var nameAtom = BuildAtom("name", nameData);

        var valueBytes = Encoding.UTF8.GetBytes(value);
        var dataPayload = new byte[8 + valueBytes.Length]; // type + locale + value
        BinaryPrimitives.WriteUInt32BigEndian(dataPayload, 1); // UTF-8 text
        valueBytes.CopyTo(dataPayload, 8);
        var dataAtom = BuildAtom("data", dataPayload);

        var freeformData = new byte[meanAtom.Length + nameAtom.Length + dataAtom.Length];
        meanAtom.CopyTo(freeformData, 0);
        nameAtom.CopyTo(freeformData, meanAtom.Length);
        dataAtom.CopyTo(freeformData, meanAtom.Length + nameAtom.Length);

        ms.Write(BuildAtom(ItunesAtomNames.Freeform, freeformData));
    }

    internal static byte[] BuildAtom(string type, byte[] data)
    {
        var result = new byte[8 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(result, (uint)result.Length);
        Encoding.Latin1.GetBytes(type, result.AsSpan(4));
        data.CopyTo(result, 8);
        return result;
    }
}
