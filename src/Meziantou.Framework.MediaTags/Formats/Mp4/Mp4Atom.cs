using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Mp4;

internal sealed class Mp4Atom
{
    /// <summary>The maximum number of nested container atoms a file may contain.</summary>
    /// <remarks>
    /// Reading is recursive, so an unbounded nesting depth would overflow the stack, which cannot be caught.
    /// Real files nest a handful of levels (moov/trak/mdia/minf/stbl/stsd); this limit is far above any legitimate use.
    /// </remarks>
    public const int MaxDepth = 32;

    /// <summary>The maximum number of atoms read from one file.</summary>
    /// <remarks>
    /// An empty atom costs 8 bytes in the file but a retained object here, so an unbounded count lets a small
    /// file force a disproportionate allocation.
    /// </remarks>
    public const int MaxCount = 65536;

    /// <summary>The largest moov atom a writer reads into memory.</summary>
    /// <remarks>Only moov is materialized; the audio is streamed, so a file of any size can be tagged.</remarks>
    public const long MaxMoovSize = 64L * 1024 * 1024;

    /// <summary>The chunk offset table of a track, in 32-bit and 64-bit form.</summary>
    public const string ChunkOffsetTable = "stco";
    public const string ChunkOffsetTable64 = "co64";

    /// <summary>The offsets of the auxiliary information of the samples of a track, such as the initialization vectors of an encrypted one.</summary>
    public const string AuxiliaryInformationOffsets = "saio";

    /// <summary>The offsets of the images of a HEIF file.</summary>
    public const string ItemLocations = "iloc";

    public long Position { get; set; }
    public long Size { get; set; }

    /// <summary>Gets the size of this atom's header, which is 16 bytes for an atom using a 64-bit size.</summary>
    public long HeaderSize { get; set; }

    public string Type { get; set; } = "";
    public byte[]? Data { get; set; }
    public List<Mp4Atom> Children { get; } = [];

    /// <summary>
    /// Reads the atom tree from a stream.
    /// </summary>
    /// <param name="complete">
    /// <see langword="true"/> when every byte of the container was accounted for. A writer must not rebuild a
    /// file from an incomplete parse: the atoms that were not reached, <c>mdat</c> included, would be dropped.
    /// </param>
    public static List<Mp4Atom> ReadAtoms(Stream stream, long endPosition, out bool complete)
    {
        var atoms = new List<Mp4Atom>();
        var remainingCount = MaxCount;
        complete = ReadAtoms(stream, endPosition, parentType: "", depth: 0, movieOnly: false, ref remainingCount, atoms);
        return atoms;
    }

    /// <summary>
    /// Reads the tree of the first <c>moov</c> atom of a file, as far as it is valid.
    /// </summary>
    /// <remarks>The other atoms of the file are neither kept nor counted: a long fragmented file has thousands of them.</remarks>
    public static List<Mp4Atom> ReadMovie(Stream stream, long endPosition)
    {
        var atoms = new List<Mp4Atom>();
        var remainingCount = MaxCount;
        _ = ReadAtoms(stream, endPosition, parentType: "", depth: 0, movieOnly: true, ref remainingCount, atoms);
        return atoms;
    }

    /// <summary>Gets whether a file has a <c>moov</c> atom, without reading it.</summary>
    public static bool HasMovie(Stream stream, long startPosition)
    {
        Span<byte> header = stackalloc byte[16];
        var position = startPosition;
        for (var i = 0; i < MaxCount && stream.Length - position >= 8; i++)
        {
            stream.Position = position;
            var length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (length < 8)
                return false;

            if (header[4..8].SequenceEqual("moov"u8))
                return true;

            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size == 1 && length == header.Length)
                size = BinaryPrimitives.ReadInt64BigEndian(header[8..]);

            if (size < 8 || size > stream.Length - position)
                return false;

            position += size;
        }

        return false;
    }

    private static bool ReadAtoms(Stream stream, long endPosition, string parentType, int depth, bool movieOnly, ref int remainingCount, List<Mp4Atom> atoms)
    {
        if (depth >= MaxDepth)
            throw new InvalidDataException($"MP4 atoms are nested too deeply. The maximum supported depth is {MaxDepth}.");

        Span<byte> headerBuf = stackalloc byte[16]; // Reuse for both header and extended size
        var complete = true;

        while (stream.Position < endPosition)
        {
            if (remainingCount <= 0)
                throw new InvalidDataException($"The file declares more than {MaxCount} MP4 atoms.");

            var atomPosition = stream.Position;
            if (endPosition - atomPosition < 8)
                return complete && parentType == "udta" && IsListTerminator(stream, endPosition - atomPosition);

            if (stream.ReadAtLeast(headerBuf[..8], 8, throwOnEndOfStream: false) < 8)
                return false;

            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(headerBuf);
            var type = Encoding.Latin1.GetString(headerBuf[4..8]);

            long headerSize = 8;
            if (size == 1)
            {
                // Extended size (64-bit)
                if (stream.ReadAtLeast(headerBuf[8..16], 8, throwOnEndOfStream: false) < 8)
                    return false;

                size = BinaryPrimitives.ReadInt64BigEndian(headerBuf[8..16]);
                headerSize = 16;
            }
            else if (size == 0)
            {
                // Atom extends to end of file
                size = endPosition - atomPosition;
            }

            if (size < headerSize || atomPosition > endPosition - size)
                return false;

            if (movieOnly && type != "moov")
            {
                stream.Position = atomPosition + size;
                continue;
            }

            remainingCount--;
            var atom = new Mp4Atom
            {
                Position = atomPosition,
                Size = size,
                HeaderSize = headerSize,
                Type = type,
            };

            var dataSize = size - headerSize;
            var atomEnd = atomPosition + size;

            if (IsContainerAtom(type, parentType))
            {
                // The 'meta' atom of MP4 starts with a 4-byte version/flags, but the one of QuickTime does not: it starts
                // with its handler atom.
                if (type == "meta" && !StartsWithHandlerAtom(stream, dataSize))
                    stream.Seek(Math.Min(4, dataSize), SeekOrigin.Current);

                // The size of a malformed atom is known, so the ones after it can still be read.
                complete &= (type != "meta" || dataSize >= 4) && ReadAtoms(stream, atomEnd, type, depth + 1, movieOnly: false, ref remainingCount, atom.Children);
            }
            else if (dataSize > 0 && dataSize <= GetBufferLimit(type))
            {
                atom.Data = new byte[dataSize];
                if (stream.ReadAtLeast(atom.Data, (int)dataSize, throwOnEndOfStream: false) < dataSize)
                    return false;
            }

            stream.Position = atomEnd;
            atoms.Add(atom);
            if (movieOnly)
                break;
        }

        return complete;
    }

    /// <summary>
    /// Gets whether the last bytes of a QuickTime <c>udta</c> atom are the 32-bit 0 that optionally ends its list. It is not an atom,
    /// so the writer does not keep it.
    /// </summary>
    private static bool IsListTerminator(Stream stream, long length)
    {
        if (length != 4)
            return false;

        Span<byte> data = stackalloc byte[4];
        return stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: false) == data.Length && !data.ContainsAnyExcept((byte)0);
    }

    /// <summary>
    /// Gets the size up to which the content of an atom is read into memory, or 0 when it is not needed.
    /// </summary>
    /// <remarks>
    /// <c>mdat</c> holds the audio and is not a container, so buffering every non-container atom costs a full
    /// read and a large object heap allocation per file for bytes nothing looks at.
    /// </remarks>
    private static long GetBufferLimit(string type)
    {
        return type switch
        {
            // Cover art is legitimately larger than any other record. Leaving it unread would not just hide it:
            // the writer regenerates covr from the pictures it read, so it would delete it. Any data atom of a
            // moov the writer accepts fits, and the size was already checked against the bytes in the file.
            "data" => MaxMoovSize,
            "keys" or "edts" or "mvex" or "mean" or "name" or "mvhd" or "mdhd" or "hdlr" or "tkhd" or ChunkOffsetTable or ChunkOffsetTable64 => StreamHelpers.MaxRecordDataSize,
            _ when QuickTimeUserData.IsTextRecord(type) => StreamHelpers.MaxRecordDataSize,
            _ => 0,
        };
    }

    public Mp4Atom? FindChild(string type)
    {
        foreach (var child in Children)
        {
            if (child.Type == type)
                return child;
        }

        return null;
    }

    public static Mp4Atom? FindPath(List<Mp4Atom> atoms, params string[] path)
    {
        var current = atoms;
        Mp4Atom? result = null;

        foreach (var segment in path)
        {
            result = null;
            foreach (var atom in current)
            {
                if (atom.Type == segment)
                {
                    result = atom;
                    break;
                }
            }

            if (result is null)
                return null;

            current = result.Children;
        }

        return result;
    }

    /// <summary>Enumerates this atom and all of its descendants.</summary>
    public IEnumerable<Mp4Atom> DescendantsAndSelf()
    {
        yield return this;

        foreach (var child in Children)
        {
            foreach (var descendant in child.DescendantsAndSelf())
            {
                yield return descendant;
            }
        }
    }

    /// <summary>
    /// Gets whether the content of an atom is parsed as atoms: the boxes of the movie structure, and the items of the
    /// metadata list the reader reads. In QuickTime files, <c>udta</c> also holds text records named like those items.
    /// </summary>
    internal static bool IsContainerAtom(string type, string parentType)
    {
        return type is "moov" or "trak" or "mdia" or "minf" or "stbl" or "udta" or "meta" or "ilst" || (parentType == "ilst" && ItunesAtomNames.IsRegenerated(type));
    }

    private static bool StartsWithHandlerAtom(Stream stream, long dataSize)
    {
        if (dataSize < 8)
            return false;

        Span<byte> header = stackalloc byte[8];
        var position = stream.Position;
        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        stream.Position = position;
        return read == header.Length && header[4..].SequenceEqual("hdlr"u8);
    }
}
