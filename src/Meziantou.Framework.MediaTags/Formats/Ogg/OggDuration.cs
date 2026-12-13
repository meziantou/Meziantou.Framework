using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Ogg;

/// <summary>Computes the duration of an OGG file from the granule positions of its pages.</summary>
internal static class OggDuration
{
    /// <returns>The duration, or <see langword="null"/> when it cannot be determined for a part of the file.</returns>
    public static TimeSpan? Read(Stream stream, bool isOpus)
    {
        stream.Position = 0;
        var firstPage = OggPage.Read(stream);
        if (firstPage is null)
            return null;

        // The serial number of a stream is unique in the file, so a file that ends with a page of the first stream is not a
        // chain of streams. Its pages do not have to be all read.
        var seconds = OggPacketUtilities.TryFindLastPage(stream, _ => true, out var lastPage) && lastPage.SerialNumber == firstPage.SerialNumber
            ? ReadSingleStream(stream, firstPage, lastPage, isOpus)
            : ReadAllStreams(stream, isOpus);

        return seconds is { } value ? DurationHelpers.FromSeconds(value) : null;
    }

    private static double? ReadSingleStream(Stream stream, OggPage firstPage, OggPage lastPageOfFile, bool isOpus)
    {
        var lastPageEnd = stream.Position;
        var audio = OggAudioStream.TryCreate(firstPage, isOpus);
        if (audio is null)
            return null;

        stream.Position = 0;
        while (!audio.IsStartKnown && OggPage.Read(stream) is { } page)
        {
            if (page.SerialNumber == audio.SerialNumber)
                audio.AddPage(page);
        }

        // No packet ends on a page without a granule position, so the position of the end is the one of an earlier page.
        if (lastPageOfFile.GranulePosition >= 0)
        {
            audio.LastGranule = lastPageOfFile.GranulePosition;
            stream.Position = lastPageEnd;
        }
        else if (OggPacketUtilities.TryFindLastPage(stream, page => page.SerialNumber == audio.SerialNumber && page.GranulePosition >= 0, out var lastPage))
        {
            audio.LastGranule = lastPage.GranulePosition;
        }

        return audio.GetSeconds();
    }

    /// <summary>Adds the durations of the links of a chain. The streams multiplexed in a link start together, before any of their data.</summary>
    private static double? ReadAllStreams(Stream stream, bool isOpus)
    {
        stream.Position = 0;
        var total = 0d;
        OggAudioStream? audio = null;
        var isInFirstPages = false;
        var hasLink = false;
        while (stream.Position < stream.Length)
        {
            var page = OggPage.Read(stream, readData: header => (header.HeaderType & OggPage.HeaderTypeBeginOfStream) != 0 || (audio is { IsStartKnown: false } && header.SerialNumber == audio.SerialNumber));
            if (page is null)
                return null;

            if ((page.HeaderType & OggPage.HeaderTypeBeginOfStream) != 0)
            {
                if (!isInFirstPages && hasLink)
                {
                    if (!TryAdd(audio, ref total))
                        return null;

                    audio = null;
                }

                isInFirstPages = true;
                hasLink = true;
                audio ??= OggAudioStream.TryCreate(page, isOpus);
            }
            else
            {
                isInFirstPages = false;
            }

            if (audio is not null && page.SerialNumber == audio.SerialNumber)
                audio.AddPage(page);
        }

        return TryAdd(audio, ref total) ? total : null;

        static bool TryAdd(OggAudioStream? audio, ref double total)
        {
            if (audio?.GetSeconds() is not { } seconds)
                return false;

            total += seconds;
            return true;
        }
    }
}
