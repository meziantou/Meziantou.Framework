namespace Meziantou.Framework.Charts;

/// <summary>The type of the values of a channel.</summary>
internal enum ChannelKind
{
    Number,
    Time,

    /// <summary>Durations (<see cref="TimeSpan"/>), in milliseconds.</summary>
    Duration,

    /// <summary>Times of a day (<see cref="TimeOnly"/>), in milliseconds since midnight.</summary>
    TimeOfDay,

    Category,
}
