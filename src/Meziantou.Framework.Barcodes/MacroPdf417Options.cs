using System.Runtime.CompilerServices;
using Meziantou.Framework.Barcodes.Internal.Pdf417;

namespace Meziantou.Framework.Barcodes;

/// <summary>
/// Options for the sequences of <see cref="Barcode2D.CreateMacroPdf417(string, Pdf417Options?, MacroPdf417Options?)"/>: their
/// identifier, and the description of the file they hold.
/// </summary>
/// <remarks>The first symbol of the sequence holds the description of the file. Every symbol holds the identifier.</remarks>
public sealed class MacroPdf417Options
{
    private const long MaximumTimestamp = 99_999_999_999;

    /// <summary>
    /// Gets or sets the identifier of the sequence, which tells its symbols from the ones of another sequence: groups of
    /// 3 digits from 000 to 899. By default (<see langword="null"/>), it is computed from the data.
    /// </summary>
    /// <exception cref="ArgumentException">The value is empty, or is not made of groups of 3 digits from 000 to 899.</exception>
    public string? FileId
    {
        get;
        set
        {
            if (value is not null && !IsFileId(value))
                throw new ArgumentException("The file identifier must be groups of 3 digits, from 000 to 899.", nameof(value));

            field = value;
        }
    }

    /// <summary>Gets or sets the name of the file, or <see langword="null"/>.</summary>
    /// <exception cref="ArgumentException">The value is empty, or has a character that is not printable ASCII, a tab or a line break.</exception>
    public string? FileName
    {
        get;
        set
        {
            ValidateText(value);
            field = value;
        }
    }

    /// <summary>
    /// Gets or sets the time stamp of the file, or <see langword="null"/>. The symbol holds it in whole seconds, without the offset.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is before 1970, or has more than 11 digits as a number of seconds since 1970 (after the year 5138).</exception>
    public DateTimeOffset? Timestamp
    {
        get;
        set
        {
            if (value is { } timestamp && (timestamp < DateTimeOffset.UnixEpoch || timestamp.ToUnixTimeSeconds() > MaximumTimestamp))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The time stamp must be from the year 1970 to the year 5138.");

            field = value;
        }
    }

    /// <summary>Gets or sets the sender of the file, or <see langword="null"/>.</summary>
    /// <exception cref="ArgumentException">The value is empty, or has a character that is not printable ASCII, a tab or a line break.</exception>
    public string? Sender
    {
        get;
        set
        {
            ValidateText(value);
            field = value;
        }
    }

    /// <summary>Gets or sets the addressee of the file, or <see langword="null"/>.</summary>
    /// <exception cref="ArgumentException">The value is empty, or has a character that is not printable ASCII, a tab or a line break.</exception>
    public string? Addressee
    {
        get;
        set
        {
            ValidateText(value);
            field = value;
        }
    }

    private static bool IsFileId(string value)
    {
        if (value.Length is 0 || value.Length % 3 is not 0)
            return false;

        for (var i = 0; i < value.Length; i++)
        {
            if (!char.IsAsciiDigit(value[i]) || (i % 3 is 0 && value[i] is '9'))
                return false;
        }

        return true;
    }

    private static void ValidateText(string? value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if (value is null)
            return;

        if (value.Length is 0)
            throw new ArgumentException("The value cannot be empty.", paramName);

        foreach (var c in value)
        {
            if (!char.IsAscii(c) || !Pdf417HighLevelEncoder.IsText((byte)c))
                throw new ArgumentException("The value can only have printable ASCII characters, tabs and line breaks.", paramName);
        }
    }
}
