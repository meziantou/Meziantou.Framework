using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>
/// The time zone of a recurring appointment of Outlook: the offsets of the standard and daylight saving times, and the yearly rules of
/// the two transitions. Outlook stores it in PidLidTimeZoneStruct ([MS-OXOCAL] 2.2.1.39) and in the effective rule of
/// PidLidAppointmentTimeZoneDefinitionRecur ([MS-OXOCAL] 2.2.1.41), and iCalendar in a <c>VTIMEZONE</c>.
/// </summary>
/// <param name="StandardOffset">The offset from UTC of the standard time.</param>
/// <param name="DaylightOffset">The offset from UTC of the daylight saving time.</param>
/// <param name="ToStandard">The start of the standard time, or <see langword="null"/> when the time zone has no daylight saving time.</param>
/// <param name="ToDaylight">The start of the daylight saving time, or <see langword="null"/> when the time zone has no daylight saving time.</param>
/// <param name="Name">The name of the time zone, or <see langword="null"/>.</param>
internal sealed record OutlookTimeZone(TimeSpan StandardOffset, TimeSpan DaylightOffset, OutlookTimeZone.Transition? ToStandard, OutlookTimeZone.Transition? ToDaylight, string? Name)
{
    private const int StructSize = 48;
    private const int RuleSize = 66;
    private const int EffectiveRule = 0x2;

    // The rules of Outlook are the same in all the years: the onsets start at the origin of its dates, as Outlook writes them
    private const int FirstYear = 1601;

    /// <summary>Gets whether the time zone is UTC.</summary>
    public bool IsUtc => StandardOffset == TimeSpan.Zero && ToStandard is null;

    public static OutlookTimeZone Fixed(TimeSpan offset, string? name) => new(offset, offset, ToStandard: null, ToDaylight: null, name);

    /// <summary>Reads the time zone of an appointment, or returns <see langword="null"/> when it has none or it is malformed.</summary>
    public static OutlookTimeZone? Read(MapiAppointment appointment)
    {
        // [MS-OXOCAL] 2.2.1.41: PidLidTimeZoneStruct is used when the two are inconsistent
        var definition = appointment.Properties.GetBinary(NamedProperties.TimeZoneDefinitionRecur.Name) is { } data ? ReadDefinition(data) : null;
        var result = appointment.Properties.GetBinary(NamedProperties.TimeZoneStruct.Name) is { } value ? ReadStruct(value) : null;
        result ??= definition;
        return result is null ? null : result with { Name = CleanName(appointment.TimeZoneDescription) ?? definition?.Name };
    }

    private static OutlookTimeZone? ReadStruct(ReadOnlySpan<byte> data) =>
        data.Length < StructSize ? null : Create(data, Transition.Read(data[14..]), Transition.Read(data[32..]));

    private static OutlookTimeZone? ReadDefinition(ReadOnlySpan<byte> data)
    {
        // The versions, the size of the header, a reserved field, the length of the name, the name, and the number of rules
        if (data.Length < 8)
        {
            return null;
        }

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) * 2;
        if (data.Length < 10 + nameLength)
        {
            return null;
        }

        var name = CleanName(Encoding.Unicode.GetString(data.Slice(8, nameLength)));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[(8 + nameLength)..]);
        data = data[(10 + nameLength)..];
        for (var i = 0; i < count && data.Length >= RuleSize; i++)
        {
            if ((BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) & EffectiveRule) != 0)
            {
                var rule = data[22..];
                return Create(rule, Transition.Read(rule[12..]), Transition.Read(rule[28..])) is { } result ? result with { Name = name } : null;
            }

            data = data[RuleSize..];
        }

        return null;
    }

    /// <summary>Creates a time zone from the biases: UTC is the local time plus the bias, and the biases of the standard and daylight saving times are relative to the first one.</summary>
    private static OutlookTimeZone? Create(ReadOnlySpan<byte> biases, Transition toStandard, Transition toDaylight)
    {
        long bias = BinaryPrimitives.ReadInt32LittleEndian(biases);
        var standard = -(bias + BinaryPrimitives.ReadInt32LittleEndian(biases[4..]));
        var daylight = -(bias + BinaryPrimitives.ReadInt32LittleEndian(biases[8..]));
        if (Math.Abs(standard) >= 24 * 60)
        {
            return null;
        }

        // A month of 0 is a time zone without daylight saving time
        if (toStandard.Month == 0 || toDaylight.Month == 0)
        {
            return Fixed(TimeSpan.FromMinutes(standard), name: null);
        }

        if (Math.Abs(daylight) >= 24 * 60 || !toStandard.IsValid || !toDaylight.IsValid)
        {
            return null;
        }

        return new OutlookTimeZone(TimeSpan.FromMinutes(standard), TimeSpan.FromMinutes(daylight), toStandard, toDaylight, Name: null);
    }

    /// <summary>Returns the value of PidLidTimeZoneStruct.</summary>
    public byte[] ToStruct()
    {
        var data = new byte[StructSize];
        BinaryPrimitives.WriteInt32LittleEndian(data, -(int)StandardOffset.TotalMinutes);
        if (ToStandard is { } toStandard && ToDaylight is { } toDaylight)
        {
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), (int)(StandardOffset - DaylightOffset).TotalMinutes);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), (ushort)toStandard.Year);
            toStandard.Write(data.AsSpan(14));
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(30), (ushort)toDaylight.Year);
            toDaylight.Write(data.AsSpan(32));
        }

        return data;
    }

    /// <summary>Returns the time zone of the calendar that has the definition of this one, which is added when the calendar does not have it.</summary>
    public VTimeZone GetOrAdd(VCalendar calendar)
    {
        var timeZone = ToVTimeZone(Name ?? "UTC" + FormatOffset(StandardOffset, ":"));
        if (calendar.FindTimeZone(timeZone.Id!) is { } existing)
        {
            if (HasSameContent(existing, timeZone))
            {
                return existing;
            }

            // Another definition of the same name, such as the one of another application or of another year: the identifier has the hash of this one
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(timeZone.ToString())))[..8];
            var id = timeZone.Id + " (" + hash + ")";
            for (var i = 2; calendar.FindTimeZone(id) is { } other; i++)
            {
                timeZone.Id = id;
                if (HasSameContent(other, timeZone))
                {
                    return other;
                }

                id = timeZone.Id + " (" + i.ToString(CultureInfo.InvariantCulture) + ")";
            }

            timeZone.Id = id;
        }

        return calendar.Add(timeZone);
    }

    private static bool HasSameContent(VTimeZone first, VTimeZone second) => string.Equals(first.ToString(), second.ToString(), StringComparison.Ordinal);

    /// <summary>Returns the definition of the time zone in iCalendar.</summary>
    public VTimeZone ToVTimeZone(string id)
    {
        var timeZone = new VTimeZone { Id = id };
        if (ToStandard is { } toStandard && ToDaylight is { } toDaylight)
        {
            timeZone.Components.Add(CreateObservance("STANDARD", toStandard, DaylightOffset, StandardOffset));
            timeZone.Components.Add(CreateObservance("DAYLIGHT", toDaylight, StandardOffset, DaylightOffset));
        }
        else
        {
            timeZone.Components.Add(CreateObservance("STANDARD", transition: null, StandardOffset, StandardOffset));
        }

        return timeZone;
    }

    private static CalendarComponent CreateObservance(string name, Transition? transition, TimeSpan offsetFrom, TimeSpan offsetTo)
    {
        var observance = new CalendarComponent(name);
        observance.SetDateTime("DTSTART", new CalendarDateTime(transition?.GetDate(FirstYear) ?? new DateTime(FirstYear, 1, 1)));
        observance.SetValue("TZOFFSETFROM", FormatOffset(offsetFrom, ""));
        observance.SetValue("TZOFFSETTO", FormatOffset(offsetTo, ""));
        if (transition is { Year: 0 } yearly)
        {
            var rule = new RecurrenceRule { Frequency = RecurrenceFrequency.Yearly };
            rule.ByMonth.Add(yearly.Month);
            rule.ByDay.Add(new RecurrenceDay((DayOfWeek)yearly.DayOfWeek, yearly.Day == Transition.LastWeek ? -1 : yearly.Day));
            observance.SetValue("RRULE", rule.ToString());
        }

        return observance;
    }

    private static string FormatOffset(TimeSpan offset, string separator) => (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString("hh", CultureInfo.InvariantCulture) + separator + offset.ToString("mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// Creates the time zone of a recurring event from its definition in iCalendar: its offsets and its transitions after the start of the
    /// event. Outlook can store only two transitions a year, each one on the nth or the last day of the week of a month. The offset of the
    /// start is used for the other time zones: the occurrences keep their days, but not their offsets after the next transition.
    /// </summary>
    /// <param name="timeZone">The time zone.</param>
    /// <param name="start">The start of the event, in the time zone.</param>
    /// <returns>The time zone, or <see langword="null"/> when it has no offset.</returns>
    /// <exception cref="NotSupportedException">The time zone has a recurrence rule that is not supported.</exception>
    public static OutlookTimeZone? FromVTimeZone(VTimeZone timeZone, DateTime start)
    {
        // The day of the week of a month is the same in at most a few years: more years tell a last week from a fourth one, and find the changes of the rules
        const int Years = 8;
        const int MaxDaysToSecondTransition = 380;
        if (timeZone.GetUtcOffset(start) is not { } offset)
        {
            return null;
        }

        var name = CleanName(timeZone.Id);
        var startUtc = AddClamped(DateTime.SpecifyKind(start, DateTimeKind.Unspecified), -offset);
        var onsets = new List<TimeZoneOnsets.Onset>();
        var current = offset;
        foreach (var onset in timeZone.GetOnsets().GetOnsets(startUtc, AddClamped(startUtc, TimeSpan.FromDays(366 * Years))))
        {
            // An observance can start again without a change of the offset, such as when its rule changes
            if (onset.OffsetTo != current)
            {
                onsets.Add(onset with { OffsetFrom = current });
                current = onset.OffsetTo;
            }
        }

        var result = Fixed(offset, name);
        if (onsets is not [var first, var second, ..] || second.OffsetTo != offset || second.UtcTicks - startUtc.Ticks > MaxDaysToSecondTransition * TimeSpan.TicksPerDay)
        {
            return result;
        }

        if (GetTransition(onsets, first) is not { } toOther || GetTransition(onsets, second) is not { } toCurrent)
        {
            return result;
        }

        // The names of the observances tell which one is the standard time, or else the smallest offset
        var isOtherDaylight = first.IsDaylight != second.IsDaylight ? first.IsDaylight : first.OffsetTo > offset;
        return isOtherDaylight ?
            new OutlookTimeZone(offset, first.OffsetTo, toCurrent, toOther, name) :
            new OutlookTimeZone(first.OffsetTo, offset, toOther, toCurrent, name);
    }

    /// <summary>Returns the yearly rule of the transitions to an offset, or <see langword="null"/> when there is none.</summary>
    private static Transition? GetTransition(List<TimeZoneOnsets.Onset> onsets, TimeZoneOnsets.Onset onset)
    {
        var dates = onsets.Where(value => value.OffsetTo == onset.OffsetTo && value.OffsetFrom == onset.OffsetFrom)
            .Select(value => value.UtcTicks + value.OffsetFrom.Ticks)
            .Where(ticks => ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks)
            .Select(ticks => new DateTime(ticks, DateTimeKind.Unspecified))
            .ToList();

        // A transition on a date (March 21) is not on the same day of the week the next year
        if (dates.Count == 0 || (dates.Count > 1 && dates[0].DayOfWeek != dates[1].DayOfWeek))
        {
            return null;
        }

        // The rule of as many years as possible, as the rules of the time zone can change
        for (var count = dates.Count; count > 1; count--)
        {
            if (GetTransition(dates[..count]) is { } transition)
            {
                return transition;
            }
        }

        return GetTransition(dates[..1]);
    }

    private static Transition? GetTransition(List<DateTime> dates)
    {
        var first = dates[0];
        if (dates.Any(date => date.Month != first.Month || date.DayOfWeek != first.DayOfWeek || date.TimeOfDay != first.TimeOfDay))
        {
            return null;
        }

        int week;
        if (dates.All(date => date.Day + 7 > DateTime.DaysInMonth(date.Year, date.Month)))
        {
            week = Transition.LastWeek;
        }
        else
        {
            week = GetWeek(first);
            if (week == Transition.LastWeek || dates.Any(date => GetWeek(date) != week))
            {
                return null;
            }
        }

        return new Transition(Year: 0, first.Month, (int)first.DayOfWeek, week, first.Hour, first.Minute, first.Second);
    }

    private static int GetWeek(DateTime date) => ((date.Day - 1) / 7) + 1;

    private static DateTime AddClamped(DateTime value, TimeSpan duration) => new(Math.Clamp(value.Ticks + duration.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), value.Kind);

    /// <summary>Returns a name without the control characters: it is a value of a parameter and of a property, which do not escape them in the same way.</summary>
    private static string? CleanName(string? name)
    {
        name = name is null ? null : string.Concat(name.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>The time of a transition (a SYSTEMTIME), in local time with the offset before it: a day of the week in a month each year, or a date when it has a year.</summary>
    /// <param name="Year">The year, or 0 for each year.</param>
    /// <param name="Month">The month.</param>
    /// <param name="DayOfWeek">The day of the week.</param>
    /// <param name="Day">The week of the day in the month (5 for the last one), or the day of the month when the transition has a year.</param>
    /// <param name="Hour">The hour.</param>
    /// <param name="Minute">The minute.</param>
    /// <param name="Second">The second.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Transition(int Year, int Month, int DayOfWeek, int Day, int Hour, int Minute, int Second)
    {
        public const int LastWeek = 5;

        public bool IsValid => Month is >= 1 and <= 12 && DayOfWeek is >= 0 and <= 6 && Hour <= 23 && Minute <= 59 && Second <= 59
            && Day >= 1 && (Year == 0 ? Day <= LastWeek : Year <= 9999 && Day <= DateTime.DaysInMonth(Year, Month));

        public static Transition Read(ReadOnlySpan<byte> data) => new(
            BinaryPrimitives.ReadUInt16LittleEndian(data),
            BinaryPrimitives.ReadUInt16LittleEndian(data[2..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[4..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[6..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[8..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[10..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[12..]));

        public void Write(Span<byte> data)
        {
            foreach (var value in (ReadOnlySpan<int>)[Year, Month, DayOfWeek, Day, Hour, Minute, Second])
            {
                BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)value);
                data = data[2..];
            }
        }

        /// <summary>Returns the time of the transition in a year (its own year when it has one).</summary>
        public DateTime GetDate(int year)
        {
            if (Year != 0)
            {
                return new DateTime(Year, Month, Day, Hour, Minute, Second);
            }

            var first = new DateTime(year, Month, 1, Hour, Minute, Second);
            var date = first.AddDays((DayOfWeek - (int)first.DayOfWeek + 7) % 7);
            var count = (DateTime.DaysInMonth(year, Month) - date.Day) / 7;
            return date.AddDays(7 * Math.Min(Day - 1, count));
        }
    }
}
