using System.Buffers;

namespace Meziantou.Framework.MediaTags.Formats.Ogg;

internal static class OggPacketUtilities
{
    /// <summary>The number of leading packets searched for a header packet.</summary>
    /// <remarks>
    /// The identification, comment and setup packets are the first packets of a logical stream, so reading the
    /// tags never needs more than the first few packets. Reading the whole file instead would cost a full read
    /// and several copies of the audio for an answer that is always at the front. The limit counts packets, not
    /// pages: a comment packet carrying artwork spans hundreds of pages, and must still be found.
    /// </remarks>
    private const int HeaderSearchPacketLimit = 8;

    /// <summary>The number of pages of other logical streams skipped while searching for a header packet.</summary>
    private const int HeaderSearchForeignPageLimit = 1024;

    /// <summary>The maximum number of packets without data read from one file.</summary>
    private const int MaxEmptyPacketCount = 65536;

    /// <summary>The size of the window searched backwards for the last page of the file.</summary>
    private const int LastPageSearchWindow = 128 * 1024;

    /// <summary>
    /// Finds the first packet of the first logical stream that starts with <paramref name="prefix"/>.
    /// </summary>
    /// <param name="stream">The stream, positioned at the first page to read.</param>
    /// <param name="prefix">The prefix of the packet.</param>
    /// <param name="packet">
    /// A buffer whose first <paramref name="packetLength"/> bytes are the packet. It is rented from <see cref="ArrayPool{T}.Shared"/>:
    /// the caller must return it.
    /// </param>
    /// <param name="packetLength">The length of the packet.</param>
    public static bool TryFindHeaderPacket(Stream stream, ReadOnlySpan<byte> prefix, [NotNullWhen(true)] out byte[]? packet, out int packetLength)
    {
        packet = null;
        packetLength = 0;

        uint? serialNumber = null;
        byte[] buffer = [];
        try
        {
            // The buffer starts with the data of the current packet read from the previous pages.
            var pendingLength = 0;
            var completedPackets = 0;
            var foreignPages = 0;
            while (completedPackets < HeaderSearchPacketLimit)
            {
                var page = OggPage.Read(stream, static _ => false);
                if (page is null)
                    return false;

                serialNumber ??= page.SerialNumber;
                if (page.SerialNumber != serialNumber)
                {
                    if (++foreignPages > HeaderSearchForeignPageLimit)
                        return false;

                    continue;
                }

                var dataLength = 0;
                foreach (var segmentLength in page.SegmentTable)
                {
                    dataLength += segmentLength;
                }

                // The data was skipped, so that it can be read next to the start of the packet rather than into its own array.
                stream.Seek(-dataLength, SeekOrigin.Current);
                EnsureCapacity(ref buffer, pendingLength, dataLength);
                if (stream.ReadAtLeast(buffer.AsSpan(pendingLength, dataLength), dataLength, throwOnEndOfStream: false) < dataLength)
                    return false;

                var packetStart = 0;
                var offset = pendingLength;
                foreach (var segmentLength in page.SegmentTable)
                {
                    offset += segmentLength;
                    if (segmentLength == 255)
                        continue;

                    var completed = buffer.AsSpan(packetStart..offset);
                    if (completed.StartsWith(prefix))
                    {
                        completed.CopyTo(buffer);
                        packet = buffer;
                        packetLength = completed.Length;
                        return true;
                    }

                    packetStart = offset;
                    if (++completedPackets >= HeaderSearchPacketLimit)
                        return false;
                }

                pendingLength = offset - packetStart;
                if (packetStart > 0)
                {
                    buffer.AsSpan(packetStart, pendingLength).CopyTo(buffer);
                }
            }

            return false;
        }
        finally
        {
            if (packet is null)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    /// <summary>Replaces a rented buffer with a larger one when it has no room for <paramref name="additionalLength"/> more bytes.</summary>
    private static void EnsureCapacity(ref byte[] buffer, int usedLength, int additionalLength)
    {
        var requiredLength = (long)usedLength + additionalLength;
        if (requiredLength <= buffer.Length)
            return;

        if (requiredLength > Array.MaxLength)
            throw new IOException("The OGG packet is too large.");

        var newBuffer = ArrayPool<byte>.Shared.Rent((int)Math.Clamp(buffer.Length * 2L, requiredLength, Array.MaxLength));
        buffer.AsSpan(0, usedLength).CopyTo(newBuffer);
        ArrayPool<byte>.Shared.Return(buffer);
        buffer = newBuffer;
    }

    /// <summary>
    /// Finds the last page of the file that matches a condition, by searching backwards from the end of the file rather than
    /// reading every page.
    /// </summary>
    public static bool TryFindLastPage(Stream stream, Func<OggPage, bool> predicate, [NotNullWhen(true)] out OggPage? lastPage)
    {
        lastPage = null;

        var length = stream.Length;
        var windowStart = Math.Max(0, length - LastPageSearchWindow);
        var windowLength = (int)(length - windowStart);
        if (windowLength < OggPage.FixedHeaderSize)
            return false;

        var window = ArrayPool<byte>.Shared.Rent(windowLength);
        try
        {
            stream.Position = windowStart;
            if (stream.ReadAtLeast(window.AsSpan(0, windowLength), windowLength, throwOnEndOfStream: false) < windowLength)
                return false;

            // A page starts early enough in the window for its fixed header to fit.
            var capturePattern = "OggS"u8;
            var searchEnd = windowLength - OggPage.FixedHeaderSize + capturePattern.Length;
            while (window.AsSpan(0, searchEnd).LastIndexOf(capturePattern) is >= 0 and var index)
            {
                stream.Position = windowStart + index;
                var page = OggPage.Read(stream);

                // The audio can contain the capture pattern by chance, so a candidate is only accepted once its
                // checksum confirms it really is a page.
                if (page is not null && page.VerifyChecksum() && predicate(page))
                {
                    lastPage = page;
                    return true;
                }

                // Two occurrences of the capture pattern cannot overlap.
                searchEnd = index;
            }

            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(window);
        }
    }

    /// <summary>
    /// Reads every page of the stream.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// <para>
    /// The pages do not run to the end of the stream. The writer rebuilds the file from these pages, so stopping
    /// at a damaged page and reporting success would silently cut off all the audio after it.
    /// </para>
    /// <para>
    /// A page does not have the checksum it declares. The writer computes the checksum of every page it writes,
    /// so the damaged page would come out looking valid, and a player that skips it today would decode it.
    /// </para>
    /// </exception>
    public static List<OggPage> ReadAllPages(Stream stream)
    {
        // A page header is at least 27 bytes, so this can never reject a file that is actually made of pages.
        var maxPageCount = (stream.CanSeek ? stream.Length / OggPage.FixedHeaderSize : int.MaxValue) + 16;

        var pages = new List<OggPage>();
        while (true)
        {
            if (pages.Count > maxPageCount)
                throw new InvalidDataException("The file declares more OGG pages than it has room for.");

            var pagePosition = stream.Position;
            var page = OggPage.Read(stream);
            if (page is null)
            {
                if (stream.CanSeek && pagePosition != stream.Length)
                    throw new InvalidDataException($"The OGG data at offset {pagePosition} is not a complete page.");

                break;
            }

            if (!page.VerifyChecksum())
                throw new InvalidDataException($"The OGG page at offset {pagePosition} does not have the checksum it declares.");

            pages.Add(page);
        }

        return pages;
    }

    /// <summary>
    /// Returns the serial number shared by every page, or <see langword="null"/> when the file carries more
    /// than one logical stream.
    /// </summary>
    /// <remarks>
    /// Rewriting one stream of a multiplexed or chained file requires renumbering only that stream's pages and
    /// leaving the others interleaved where they are. That is not implemented, and doing it wrong leaves a
    /// sequence hole in a stream this library never meant to touch, so those files are refused instead.
    /// </remarks>
    public static uint? GetSingleStreamSerialNumber(IReadOnlyList<OggPage> pages)
    {
        if (pages.Count == 0)
            return null;

        var serialNumber = pages[0].SerialNumber;
        foreach (var page in pages)
        {
            if (page.SerialNumber != serialNumber)
                return null;
        }

        return serialNumber;
    }

    /// <summary>
    /// Splits the pages into packets.
    /// </summary>
    /// <param name="pages">The pages of the stream.</param>
    /// <param name="packetPrefix">
    /// The prefix of the packet to replace. The data of a packet is only needed up to the first packet that starts
    /// a page after the first packet with this prefix, where <see cref="ReplacePacket"/> stops rewriting. The
    /// packets after it get no data rather than a copy of the audio they carry, but they are still read so that a
    /// malformed stream is reported the same way.
    /// </param>
    private static List<OggPacketInfo> ReadPackets(IReadOnlyList<OggPage> pages, ReadOnlySpan<byte> packetPrefix)
    {
        var emptyPacketCount = 0;
        var packets = new List<OggPacketInfo>();
        using var currentPacket = new MemoryStream();

        var hasCurrentPacket = false;
        var currentPacketIsEmpty = true;
        var packetStartPageIndex = 0;
        var packetStartsAtPageStart = false;
        var prefixFound = false;
        var copyData = true;

        for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            var page = pages[pageIndex];
            var dataOffset = 0;

            for (var segmentIndex = 0; segmentIndex < page.SegmentTable.Length; segmentIndex++)
            {
                var segmentLength = page.SegmentTable[segmentIndex];
                if (!hasCurrentPacket)
                {
                    hasCurrentPacket = true;
                    packetStartPageIndex = pageIndex;
                    packetStartsAtPageStart = segmentIndex == 0 && (page.HeaderType & OggPage.HeaderTypeContinued) == 0;
                    if (prefixFound && packetStartsAtPageStart)
                    {
                        copyData = false;
                    }
                }

                if (segmentLength > 0)
                {
                    currentPacketIsEmpty = false;
                    if (copyData)
                    {
                        currentPacket.Write(page.Data, dataOffset, segmentLength);
                    }
                }

                dataOffset += segmentLength;

                if (segmentLength < 255)
                {
                    // A page can declare 255 zero-length segments for 282 bytes of input, so without a bound
                    // a small file can force an arbitrarily large object graph. The number of other packets is bounded by
                    // their content: audio packets can be a few bytes long.
                    if (currentPacketIsEmpty && ++emptyPacketCount > MaxEmptyPacketCount)
                        throw new InvalidDataException("The file declares more OGG packets than it has room for.");

                    byte[] data = copyData ? currentPacket.ToArray() : [];
                    if (data.AsSpan().StartsWith(packetPrefix))
                    {
                        prefixFound = true;
                    }

                    packets.Add(new OggPacketInfo
                    {
                        Data = data,
                        StartPageIndex = packetStartPageIndex,
                        EndPageIndex = pageIndex,
                        StartsAtPageStart = packetStartsAtPageStart,
                        EndsAtPageEnd = segmentIndex == page.SegmentTable.Length - 1,
                        FinalPageGranulePosition = page.GranulePosition,
                    });

                    currentPacket.SetLength(0);
                    hasCurrentPacket = false;
                    currentPacketIsEmpty = true;
                }
            }
        }

        if (hasCurrentPacket)
            throw new InvalidDataException("Invalid OGG stream: unterminated packet.");

        return packets;
    }

    public static List<OggPage> ReplacePacket(
        IReadOnlyList<OggPage> pages,
        ReadOnlySpan<byte> packetPrefix,
        Func<byte[], byte[]> replace)
    {
        var packets = ReadPackets(pages, packetPrefix);
        var packetIndexToReplace = FindPacketIndex(packets, packetPrefix);
        if (packetIndexToReplace < 0)
            throw new InvalidDataException("Target OGG packet not found.");

        var replacementPacketData = replace(packets[packetIndexToReplace].Data);
        var rewriteStartPacketIndex = packetIndexToReplace;
        while (rewriteStartPacketIndex > 0 && !packets[rewriteStartPacketIndex].StartsAtPageStart)
        {
            rewriteStartPacketIndex--;
        }

        var rewriteEndPacketIndex = packets.Count;
        for (var i = packetIndexToReplace + 1; i < packets.Count; i++)
        {
            if (packets[i].StartsAtPageStart)
            {
                rewriteEndPacketIndex = i;
                break;
            }
        }

        var rewriteStartPageIndex = packets[rewriteStartPacketIndex].StartPageIndex;
        var appendStartPageIndex = rewriteEndPacketIndex < packets.Count ? packets[rewriteEndPacketIndex].StartPageIndex : pages.Count;

        var packetsToRewrite = new List<(byte[] Data, long GranulePosition)>(rewriteEndPacketIndex - rewriteStartPacketIndex);
        for (var i = rewriteStartPacketIndex; i < rewriteEndPacketIndex; i++)
        {
            var packet = packets[i];
            var data = i == packetIndexToReplace ? replacementPacketData : packet.Data;

            // Every packet starts a new page here, so a packet that shared its last page now ends one, and that
            // page needs a granule position. -1 would declare that no packet ends on it. The original page
            // position applies to the last packet that ended on it; a header packet shares it, since header
            // pages all carry 0, but an earlier audio packet does not, so it gets -1 rather than a wrong time.
            var granulePosition = packet.EndsAtPageEnd || packet.FinalPageGranulePosition == 0 ? packet.FinalPageGranulePosition : -1;
            packetsToRewrite.Add((data, granulePosition));
        }

        var templatePage = pages[rewriteStartPageIndex];
        var includeBeginOfStream = rewriteStartPageIndex == 0 && (pages[0].HeaderType & OggPage.HeaderTypeBeginOfStream) != 0;
        var includeEndOfStream = appendStartPageIndex == pages.Count && (pages[^1].HeaderType & OggPage.HeaderTypeEndOfStream) != 0;
        var rebuiltPages = BuildPagesFromPackets(
            packetsToRewrite,
            templatePage.Version,
            templatePage.SerialNumber,
            templatePage.PageSequenceNumber,
            includeBeginOfStream,
            includeEndOfStream);

        var outputPages = new List<OggPage>(rewriteStartPageIndex + rebuiltPages.Count + pages.Count - appendStartPageIndex);

        // The pages outside the rewrite window are reused rather than copied: this list is built to be written
        // out immediately and nothing else observes them.
        for (var i = 0; i < rewriteStartPageIndex; i++)
        {
            outputPages.Add(pages[i]);
        }

        outputPages.AddRange(rebuiltPages);

        var replacedPageCount = appendStartPageIndex - rewriteStartPageIndex;
        var sequenceDelta = rebuiltPages.Count - replacedPageCount;
        for (var i = appendStartPageIndex; i < pages.Count; i++)
        {
            var page = pages[i];
            var newSequence = (long)page.PageSequenceNumber + sequenceDelta;
            if (newSequence is < 0 or > uint.MaxValue)
                throw new InvalidDataException("Invalid OGG sequence number after packet rewrite.");

            page.PageSequenceNumber = (uint)newSequence;
            outputPages.Add(page);
        }

        return outputPages;
    }

    private static List<OggPage> BuildPagesFromPackets(
        IReadOnlyList<(byte[] Data, long GranulePosition)> packets,
        byte version,
        uint serialNumber,
        uint firstSequenceNumber,
        bool includeBeginOfStreamOnFirstPage,
        bool includeEndOfStreamOnLastPage)
    {
        var outputPages = new List<OggPage>();
        var sequenceNumber = firstSequenceNumber;
        var isFirstOutputPage = true;

        foreach (var packet in packets)
        {
            var lacingValues = BuildLacingValues(packet.Data.Length);
            var lacingOffset = 0;
            var dataOffset = 0;
            var isFirstChunkOfPacket = true;

            while (lacingOffset < lacingValues.Count)
            {
                var lacingCount = Math.Min(255, lacingValues.Count - lacingOffset);
                var segmentTable = new byte[lacingCount];
                lacingValues.CopyTo(lacingOffset, segmentTable, 0, lacingCount);

                var pageDataLength = 0;
                for (var i = 0; i < segmentTable.Length; i++)
                {
                    pageDataLength += segmentTable[i];
                }

                var pageData = new byte[pageDataLength];
                if (pageDataLength > 0)
                {
                    Array.Copy(packet.Data, dataOffset, pageData, 0, pageDataLength);
                }

                dataOffset += pageDataLength;
                lacingOffset += lacingCount;

                var isLastChunkOfPacket = lacingOffset >= lacingValues.Count;

                var headerType = 0;
                if (isFirstOutputPage && includeBeginOfStreamOnFirstPage)
                {
                    headerType |= OggPage.HeaderTypeBeginOfStream;
                }

                if (!isFirstChunkOfPacket)
                {
                    headerType |= OggPage.HeaderTypeContinued;
                }

                outputPages.Add(new OggPage
                {
                    Version = version,
                    HeaderType = (byte)headerType,
                    GranulePosition = isLastChunkOfPacket ? packet.GranulePosition : -1,
                    SerialNumber = serialNumber,
                    PageSequenceNumber = sequenceNumber++,
                    SegmentTable = segmentTable,
                    Data = pageData,
                });

                isFirstOutputPage = false;
                isFirstChunkOfPacket = false;
            }
        }

        if (includeEndOfStreamOnLastPage && outputPages.Count > 0)
        {
            outputPages[^1].HeaderType |= OggPage.HeaderTypeEndOfStream;
        }

        return outputPages;
    }

    private static List<byte> BuildLacingValues(int dataLength)
    {
        var lacingValues = new List<byte>();
        if (dataLength == 0)
        {
            lacingValues.Add(0);
            return lacingValues;
        }

        var remaining = dataLength;
        while (remaining >= 255)
        {
            lacingValues.Add(255);
            remaining -= 255;
        }

        lacingValues.Add((byte)remaining);
        return lacingValues;
    }

    private static int FindPacketIndex(List<OggPacketInfo> packets, ReadOnlySpan<byte> prefix)
    {
        for (var i = 0; i < packets.Count; i++)
        {
            if (packets[i].Data.AsSpan().StartsWith(prefix))
                return i;
        }

        return -1;
    }
}
