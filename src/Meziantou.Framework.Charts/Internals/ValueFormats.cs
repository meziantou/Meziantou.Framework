namespace Meziantou.Framework.Charts;

/// <summary>Formats the values of the labels and the tooltips the marks generate, by the kind of their channel.</summary>
internal static class ValueFormats
{
    public static string Format(double value, ChannelKind kind)
    {
        return kind switch
        {
            ChannelKind.Time => TimeFormats.FormatCategory(value) ?? NumberFormats.Label(value),
            ChannelKind.Duration => DurationFormats.Format(value),
            ChannelKind.TimeOfDay => DurationFormats.FormatTimeOfDay(value) ?? NumberFormats.Label(value),
            _ => NumberFormats.Label(value),
        };
    }

    /// <summary>The kind of an amount in the unit of a channel, such as a sum or a difference: the sum of durations is a duration, but the sum of dates is only a number.</summary>
    public static ChannelKind GetAmountKind(ChannelKind kind) => kind is ChannelKind.Duration or ChannelKind.TimeOfDay ? ChannelKind.Duration : ChannelKind.Number;
}
