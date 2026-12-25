using System.Text;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Removes the timestamps the runtimes write in the middle of a long log line. The daemon records such a line in several parts, and writes a timestamp before each of them.</summary>
internal static class LogParts
{
    /// <summary>The size of the parts of a line, in bytes.</summary>
    internal const int PartLength = 16 * 1024;

    /// <summary>The size from which a part of a line that podman recorded is told from a line that contains a time, in bytes. The parts have at least 8 KB in the journal; in a file, they are what one read returned, and the programs write a long line by blocks of 4 KB or more.</summary>
    internal const int MinVariablePartLength = 4 * 1024;

    // 2026-12-22T12:18:40.175710838+00:00
    private const int MaxTimestampLength = 35;

    /// <summary>Gets the length of the timestamp at the start of a text, including the space after it. Returns 0 when the text does not start with a timestamp.</summary>
    public static int GetTimestampLength(ReadOnlySpan<char> text)
    {
        const string DateFormat = "0000-00-00T00:00:00";
        if (text.Length <= DateFormat.Length)
            return 0;

        for (var i = 0; i < DateFormat.Length; i++)
        {
            if (DateFormat[i] is '0' ? !char.IsAsciiDigit(text[i]) : text[i] != DateFormat[i])
                return 0;
        }

        var separator = text[..Math.Min(text.Length, MaxTimestampLength + 1)].IndexOf(' ');
        return separator > 0 && DateTimeOffset.TryParse(text[..separator], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _) ? separator + 1 : 0;
    }

    /// <inheritdoc cref="GetTimestampLength(ReadOnlySpan{char})"/>
    public static int GetTimestampLength(ReadOnlySpan<byte> text)
    {
        Span<char> characters = stackalloc char[MaxTimestampLength + 1];
        var count = Encoding.Latin1.GetChars(text[..Math.Min(text.Length, characters.Length)], characters);
        return GetTimestampLength(characters[..count]);
    }

    /// <summary>Removes the timestamps inside a line whose parts are not separated otherwise. A timestamp is only removed where a part starts, so a text that looks like a timestamp elsewhere is kept.</summary>
    /// <param name="line">The line, without the timestamp at its start.</param>
    public static string RemoveTimestamps(ReadOnlySpan<char> line)
    {
        // A character has at least one byte in every part it is counted in
        if (line.Length <= PartLength / 3)
            return line.ToString();

        StringBuilder? result = null;
        while (TryGetPartLength(line, out var partLength))
        {
            result ??= new StringBuilder(line.Length);
            result.Append(line[..partLength]);
            line = line[partLength..];
            line = line[GetTimestampLength(line)..];
        }

        return result is null ? line.ToString() : result.Append(line).ToString();
    }

    /// <summary>Removes the timestamps inside a line that podman recorded. Its parts have any length, so a timestamp is told from the text of the application by its format and its time: a part is never recorded before the previous one.</summary>
    /// <param name="line">The line, without the timestamp at its start.</param>
    /// <param name="timestamp">The timestamp at the start of the line.</param>
    public static string RemoveTimestamps(ReadOnlySpan<char> line, DateTimeOffset timestamp)
    {
        StringBuilder? result = null;
        var partStart = 0;
        var position = 0;
        while (true)
        {
            // The letter between the date and the time is less common in a text than the digits
            const int DateLength = 10;
            var index = line[position..].IndexOf('T');
            if (index < 0)
                break;

            position += index + 1;
            var start = position - 1 - DateLength;
            if (start <= partStart || !TryReadPodmanTimestamp(line[start..], out var length, out var partTimestamp) || partTimestamp < timestamp)
                continue;

            // A short line that contains a later time, such as the one of an expiration, is not made of several parts
            var part = line[partStart..start];
            if (part.Length < MinVariablePartLength && Encoding.UTF8.GetByteCount(part) < MinVariablePartLength)
                continue;

            result ??= new StringBuilder(line.Length);
            result.Append(part);
            partStart = start + length;
            position = partStart;
            timestamp = partTimestamp;
        }

        return result is null ? line.ToString() : result.Append(line[partStart..]).ToString();
    }

    /// <summary>Reads the timestamp at the start of a text, including the space after it, when it is written like podman does: always with 9 decimals.</summary>
    private static bool TryReadPodmanTimestamp(ReadOnlySpan<char> text, out int length, out DateTimeOffset timestamp)
    {
        const int DecimalSeparatorIndex = 19;
        const int DecimalCount = 9;
        timestamp = default;
        length = GetTimestampLength(text);
        return length > DecimalSeparatorIndex + 1 + DecimalCount &&
               text[DecimalSeparatorIndex] is '.' &&
               !text.Slice(DecimalSeparatorIndex + 1, DecimalCount).ContainsAnyExceptInRange('0', '9') &&
               text[DecimalSeparatorIndex + 1 + DecimalCount] is 'Z' or '+' or '-' &&
               DateTimeOffset.TryParse(text[..(length - 1)], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out timestamp);
    }

    /// <summary>Gets the length of the first part of a line, when another part follows it.</summary>
    private static bool TryGetPartLength(ReadOnlySpan<char> line, out int length)
    {
        length = 0;
        var bytes = 0;

        // The daemon cuts the line anywhere, including inside a character. It then records a replacement character, which
        // has 3 bytes, for each byte of the character on both sides of the cut.
        const int ReplacementCharacterLength = 3;
        const int MaxCutBytes = 3;
        var leadingReplacements = CountReplacements(line);
        while (length < line.Length)
        {
            if (bytes >= PartLength)
            {
                if (IsPartEnd(line, length, bytes, leadingReplacements))
                    return true;

                if (bytes > PartLength + (2 * MaxCutBytes * (ReplacementCharacterLength - 1)))
                    return false;
            }

            if (Rune.DecodeFromUtf16(line[length..], out var rune, out var consumed) is not System.Buffers.OperationStatus.Done)
                return false;

            bytes += rune.Utf8SequenceLength;
            length += consumed;
        }

        return false;

        static bool IsPartEnd(ReadOnlySpan<char> line, int length, int bytes, int leadingReplacements)
        {
            var trailingReplacements = 0;
            while (trailingReplacements < MaxCutBytes && line[length - 1 - trailingReplacements] is '\uFFFD')
                trailingReplacements++;

            var addedBytes = bytes - PartLength;
            return addedBytes % (ReplacementCharacterLength - 1) == 0 &&
                   addedBytes / (ReplacementCharacterLength - 1) <= leadingReplacements + trailingReplacements &&
                   GetTimestampLength(line[length..]) > 0;
        }

        static int CountReplacements(ReadOnlySpan<char> line)
        {
            var count = 0;
            while (count < MaxCutBytes && count < line.Length && line[count] is '\uFFFD')
                count++;

            return count;
        }
    }
}
