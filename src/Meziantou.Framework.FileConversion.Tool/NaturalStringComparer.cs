namespace Meziantou.Framework.FileConversionTool;

/// <summary>
/// Compares paths with their runs of ASCII digits compared by numeric value (<c>page2</c> before <c>page10</c>), and the
/// rest ordinally without regard to ASCII case. A separator (<c>/</c> or <c>\</c>) sorts before every other character, so that the
/// files of a folder come before the ones of a folder whose name is longer (<c>Chapter 1/2.jpg</c> before
/// <c>Chapter 1.5/1.jpg</c>), and the extension is compared last (<c>01.jpg</c> before <c>01-2.jpg</c>). It does not depend on
/// the culture.
/// </summary>
internal sealed class NaturalStringComparer : IComparer<string>
{
    public static NaturalStringComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
            return 0;

        if (x is null)
            return -1;

        if (y is null)
            return 1;

        var extensionX = GetExtensionIndex(x);
        var extensionY = GetExtensionIndex(y);
        var result = CompareCore(x.AsSpan(0, extensionX), y.AsSpan(0, extensionY));
        if (result is not 0)
            return result;

        result = CompareCore(x.AsSpan(extensionX), y.AsSpan(extensionY));
        if (result is not 0)
            return result;

        // Equal without regard to case: an ordinal comparison keeps the order total
        return string.CompareOrdinal(x, y);
    }

    /// <summary>Gets where the extension of the last segment of a path starts, or the length of the path. The dot that starts the name of a hidden file does not start an extension.</summary>
    private static int GetExtensionIndex(string path)
    {
        var nameStart = path.AsSpan().LastIndexOfAny('/', '\\') + 1;
        var dot = path.AsSpan(nameStart).LastIndexOf('.');
        return dot > 0 ? nameStart + dot : path.Length;
    }

    private static int CompareCore(ReadOnlySpan<char> x, ReadOnlySpan<char> y)
    {
        var i = 0;
        var j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                var startX = i;
                var startY = j;
                while (i < x.Length && char.IsAsciiDigit(x[i]))
                {
                    i++;
                }

                while (j < y.Length && char.IsAsciiDigit(y[j]))
                {
                    j++;
                }

                var digitsX = x[startX..i].TrimStart('0');
                var digitsY = y[startY..j].TrimStart('0');
                if (digitsX.Length != digitsY.Length)
                    return digitsX.Length.CompareTo(digitsY.Length);

                var result = digitsX.SequenceCompareTo(digitsY);
                if (result is not 0)
                    return result;

                // 01 and 1 have the same value: the shortest one first
                var lengthResult = (i - startX).CompareTo(j - startY);
                if (lengthResult is not 0)
                    return lengthResult;

                continue;
            }

            var cx = GetSortKey(x[i]);
            var cy = GetSortKey(y[j]);
            if (cx != cy)
                return cx.CompareTo(cy);

            i++;
            j++;
        }

        return (x.Length - i).CompareTo(y.Length - j);
    }

    private static int GetSortKey(char c) => c switch
    {
        '/' or '\\' => -1,
        _ when char.IsAsciiLetterUpper(c) => c | 0x20,
        _ => c,
    };
}
