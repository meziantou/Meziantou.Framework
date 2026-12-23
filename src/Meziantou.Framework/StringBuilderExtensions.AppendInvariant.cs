namespace Meziantou.Framework;

public static partial class StringBuilderExtensions
{
    // Formats the number without allocating a string
    private static StringBuilder AppendNumber<T>(StringBuilder sb, T value)
        where T : struct, ISpanFormattable
    {
        // Large enough for all the types that use this method: the longest text is the one of decimal.MinValue with a scale of 28 (31 characters)
        Span<char> buffer = stackalloc char[32];
        return value.TryFormat(buffer, out var charsWritten, format: default, CultureInfo.InvariantCulture)
            ? sb.Append(buffer[..charsWritten])
            : sb.Append(value.ToString(format: null, CultureInfo.InvariantCulture));
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, byte value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, byte? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, sbyte value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, sbyte? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, short value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, short? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, ushort value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, ushort? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, int value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, int? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, uint value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, uint? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, long value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, long? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, ulong value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, ulong? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, Half value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, Half? value)
    {
        if (value != null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, float value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, float? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, double value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, double? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, decimal value)
    {
        return AppendNumber(sb, value);
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, decimal? value)
    {
        if (value is not null)
            return AppendNumber(sb, value.GetValueOrDefault());

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, FormattableString? value)
    {
        if (value is not null)
            return sb.Append(value.ToString(CultureInfo.InvariantCulture));

        return sb;
    }

    [SuppressMessage("Performance", "MA0028:Optimize StringBuilder usage", Justification = "Performance")]
    public static StringBuilder AppendInvariant<T>(this StringBuilder sb, T? value)
        where T : IFormattable
    {
        if (value is not null)
            return sb.Append(value.ToString(format: null, CultureInfo.InvariantCulture));

        return sb;
    }

    public static StringBuilder AppendInvariant(this StringBuilder sb, object? value)
    {
        if (value is not null)
            return sb.AppendFormat(CultureInfo.InvariantCulture, "{0}", value);

        return sb;
    }

    public static StringBuilder AppendFormatInvariant(this StringBuilder sb, string format, object? args0)
    {
        return sb.AppendFormat(CultureInfo.InvariantCulture, format, args0);
    }

    public static StringBuilder AppendFormatInvariant(this StringBuilder sb, string format, object? args0, object? args1)
    {
        return sb.AppendFormat(CultureInfo.InvariantCulture, format, args0, args1);
    }

    public static StringBuilder AppendFormatInvariant(this StringBuilder sb, string format, object? args0, object? args1, object? args2)
    {
        return sb.AppendFormat(CultureInfo.InvariantCulture, format, args0, args1, args2);
    }

    public static StringBuilder AppendFormatInvariant(this StringBuilder sb, string format, params object?[] args)
    {
        return sb.AppendFormat(CultureInfo.InvariantCulture, format, args);
    }
}
