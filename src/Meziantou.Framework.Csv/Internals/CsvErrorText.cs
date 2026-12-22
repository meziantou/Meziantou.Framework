namespace Meziantou.Framework.Csv.Internals;

/// <summary>Shortens the values in the messages of the exceptions: invalid data must not fill the logs.</summary>
internal static class CsvErrorText
{
    public const int MaxValueLength = 100;
    private const int MaxMessageLength = 500;

    public static string Truncate(ReadOnlySpan<char> value) => Truncate(value, MaxValueLength);

    public static string Truncate(ReadOnlySpan<byte> utf8Value)
    {
        // A character has at most 3 bytes for each UTF-16 code unit: the rest of the value is not decoded
        const int MaxBytes = (MaxValueLength + 1) * 3;
        return Truncate(Encoding.UTF8.GetString(utf8Value.Length > MaxBytes ? utf8Value[..MaxBytes] : utf8Value));
    }

    /// <summary>Shortens the message of another exception, which can contain the whole value.</summary>
    public static string TruncateMessage(string message, string value)
    {
        if (value.Length > MaxValueLength)
        {
            message = message.Replace(value, Truncate(value), StringComparison.Ordinal);
        }

        return Truncate(message, MaxMessageLength);
    }

    private static string Truncate(ReadOnlySpan<char> value, int maxLength)
    {
        if (value.Length <= maxLength)
            return value.ToString();

        // A surrogate pair is not split
        var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return string.Concat(value[..length], "…");
    }
}
