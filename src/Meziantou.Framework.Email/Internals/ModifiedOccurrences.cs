using Meziantou.Framework.Email.Calendar;

namespace Meziantou.Framework.Email.Internals;

/// <summary>The events that replace an occurrence of a series (the ones with its <c>UID</c> and a <c>RECURRENCE-ID</c>), by the start of the occurrence. The series of a calendar that have the same <c>UID</c>, and whose starts are in the same time zone, share it.</summary>
internal sealed class ModifiedOccurrences
{
    public static ModifiedOccurrences Empty { get; } = new();

    private readonly Dictionary<DateTime, Item> _byStart = [];

    /// <summary>The occurrences identified by a date: they start at the time of the day of the series.</summary>
    private readonly Dictionary<DateTime, Item> _byDate = [];
    private readonly Dictionary<VTimeZone, TimeZoneOnsets> _timeZones = [];
    private DateTime _lastStart;
    private DateTime _lastDate;

    /// <summary>Gets the number of occurrences.</summary>
    public int Count => _byStart.Count + _byDate.Count;

    /// <summary>Gets whether the time zones the starts were computed with have not changed.</summary>
    public bool IsCurrent => _timeZones.All(item => ReferenceEquals(item.Key.GetOnsets(), item.Value));

    public static ModifiedOccurrences Create(IReadOnlyList<VEvent> occurrences, VEvent series, CalendarDateTime start, VTimeZone? timeZone)
    {
        var result = new ModifiedOccurrences();
        result.AddTimeZone(timeZone);
        for (var i = 0; i < occurrences.Count; i++)
        {
            // An occurrence that is cancelled does not need its times
            var occurrence = occurrences[i];
            if (occurrence.RecurrenceId is not { } id || (occurrence.Start is null && !CalendarConverter.IsCancelled(occurrence)))
            {
                continue;
            }

            var item = new Item(occurrence, occurrence.Sequence ?? 0, i);
            if (start.IsDate || id.IsDate)
            {
                Add(result._byDate, id.Value.Date, item, ref result._lastDate);
                continue;
            }

            result.AddTimeZone(series.FindTimeZone(id));
            foreach (var original in series.GetOccurrenceStarts(id, start, timeZone))
            {
                Add(result._byStart, original, item, ref result._lastStart);
            }
        }

        return result;
    }

    /// <summary>Returns the event that replaces an occurrence, or <see langword="null"/>.</summary>
    /// <param name="occurrence">The start of the occurrence.</param>
    /// <param name="start">The start of the series.</param>
    public VEvent? Find(DateTime occurrence, CalendarDateTime start)
    {
        Item? result = _byStart.TryGetValue(occurrence, out var item) ? item : null;
        if (_byDate.Count > 0 && occurrence.TimeOfDay == GetTimeOfDay(start) && _byDate.TryGetValue(occurrence.Date, out item) && (result is null || item.IsAfter(result.Value)))
        {
            result = item;
        }

        return result?.Event;
    }

    /// <summary>Returns the start of the last occurrence that is replaced, or <see cref="DateTime.MinValue"/>.</summary>
    /// <param name="start">The start of the series.</param>
    public DateTime GetLast(CalendarDateTime start)
    {
        if (_byDate.Count == 0)
        {
            return _lastStart;
        }

        var last = _lastDate + GetTimeOfDay(start);
        return last > _lastStart ? last : _lastStart;
    }

    private static TimeSpan GetTimeOfDay(CalendarDateTime start) => start.IsDate ? TimeSpan.Zero : start.Value.TimeOfDay;

    private static void Add(Dictionary<DateTime, Item> items, DateTime key, Item item, ref DateTime last)
    {
        if (!items.TryGetValue(key, out var other) || item.IsAfter(other))
        {
            items[key] = item;
        }

        last = key > last ? key : last;
    }

    private void AddTimeZone(VTimeZone? timeZone)
    {
        if (timeZone is not null && !_timeZones.ContainsKey(timeZone))
        {
            _timeZones.Add(timeZone, timeZone.GetOnsets());
        }
    }

    private readonly record struct Item(VEvent Event, int Sequence, int Index)
    {
        /// <summary>Gets whether this event is a later revision of the occurrence.</summary>
        public bool IsAfter(Item other) => Sequence > other.Sequence || (Sequence == other.Sequence && Index > other.Index);
    }
}
