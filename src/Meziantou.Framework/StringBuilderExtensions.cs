namespace Meziantou.Framework;

public static partial class StringBuilderExtensions
{
    public static bool StartsWith(this StringBuilder stringBuilder, char prefix)
    {
        ArgumentNullException.ThrowIfNull(stringBuilder);

        if (stringBuilder.Length is 0)
            return false;

        return stringBuilder[0] == prefix;
    }

    public static bool StartsWith(this StringBuilder stringBuilder, string prefix)
    {
        ArgumentNullException.ThrowIfNull(stringBuilder);
        ArgumentNullException.ThrowIfNull(prefix);

        if (stringBuilder.Length < prefix.Length)
            return false;

        // The indexer of StringBuilder searches the chunk that contains the index each time
        var remaining = prefix.AsSpan();
        foreach (var chunk in stringBuilder.GetChunks())
        {
            var length = Math.Min(chunk.Length, remaining.Length);
            if (!chunk.Span[..length].SequenceEqual(remaining[..length]))
                return false;

            remaining = remaining[length..];
            if (remaining.IsEmpty)
                break;
        }

        return true;
    }

    public static bool EndsWith(this StringBuilder stringBuilder, char suffix)
    {
        ArgumentNullException.ThrowIfNull(stringBuilder);

        if (stringBuilder.Length is 0)
            return false;

        return stringBuilder[^1] == suffix;
    }

    public static bool EndsWith(this StringBuilder stringBuilder, string suffix)
    {
        ArgumentNullException.ThrowIfNull(stringBuilder);
        ArgumentNullException.ThrowIfNull(suffix);

        if (stringBuilder.Length < suffix.Length)
            return false;

        for (var index = 0; index < suffix.Length; index++)
        {
            if (stringBuilder[stringBuilder.Length - 1 - index] != suffix[suffix.Length - 1 - index])
                return false;
        }

        return true;
    }

    public static void TrimStart(this StringBuilder stringBuilder, char trimChar)
    {
        ArgumentNullException.ThrowIfNull(stringBuilder);

        var count = 0;
        foreach (var chunk in stringBuilder.GetChunks())
        {
            var index = chunk.Span.IndexOfAnyExcept(trimChar);
            if (index >= 0)
            {
                count += index;
                break;
            }

            count += chunk.Length;
        }

        if (count > 0)
        {
            stringBuilder.Remove(0, count);
        }
    }

    public static void TrimEnd(this StringBuilder stringBuilder, char trimChar)
    {
        ArgumentNullException.ThrowIfNull(stringBuilder);

        if (!stringBuilder.EndsWith(trimChar))
            return;

        // The chunks can only be enumerated from the first one. A chunk that does not end with the character is not searched.
        var length = 0;
        var chunkStart = 0;
        foreach (var chunk in stringBuilder.GetChunks())
        {
            var index = chunk.Span.LastIndexOfAnyExcept(trimChar);
            if (index >= 0)
            {
                length = chunkStart + index + 1;
            }

            chunkStart += chunk.Length;
        }

        stringBuilder.Length = length;
    }

    public static void Trim(this StringBuilder stringBuilder, char trimChar)
    {
        ArgumentNullException.ThrowIfNull(stringBuilder);

        TrimEnd(stringBuilder, trimChar);
        TrimStart(stringBuilder, trimChar);
    }
}
