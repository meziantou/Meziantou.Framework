namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>
/// Computes the times of the tasks of a Gantt chart as Mermaid: a task starts at its date, after the tasks it names
/// (the latest of their ends), or after the previous task; it ends at its date, at the earliest start of the tasks it
/// names, or after its duration; the excluded days make it longer. A task after a task that does not exist, or in a
/// cycle, starts at the earliest date of the chart, where Mermaid uses the current date.
/// </summary>
internal static class GanttSchedule
{
    private static readonly DateTime DefaultOrigin = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

    public static List<GanttScheduledTask> Compute(GanttDiagram diagram)
    {
        var tasks = new List<GanttScheduledTask>();
        var groupIndex = 0;
        if (diagram.Tasks.Count > 0)
        {
            foreach (var task in diagram.Tasks)
            {
                tasks.Add(new GanttScheduledTask(task, groupIndex));
            }

            groupIndex++;
        }

        foreach (var section in diagram.Sections)
        {
            foreach (var task in section.Tasks)
            {
                tasks.Add(new GanttScheduledTask(task, groupIndex));
            }

            groupIndex++;
        }

        // The identifiers, explicit or automatic (task1, task2... for the tasks without one); the last one wins
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var automatic = 0;
        for (var i = 0; i < tasks.Count; i++)
        {
            var id = tasks[i].Task.Id;
            if (id is null)
            {
                automatic++;
                id = "task" + automatic.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            ids[id] = i;
        }

        var origin = DateTime.MaxValue;
        foreach (var scheduled in tasks)
        {
            if (scheduled.Task.Start is { } start && start < origin)
            {
                origin = start;
            }

            if (scheduled.Task.End is { } end && end < origin)
            {
                origin = end;
            }
        }

        if (origin == DateTime.MaxValue)
        {
            origin = DefaultOrigin;
        }

        var exclusions = new GanttExclusions(diagram);

        // The start of a task is known before its end: an "until" reference needs only the start of the task it names
        var startKnown = new bool[tasks.Count];
        var remaining = tasks.Count;
        while (remaining > 0)
        {
            var progress = false;
            for (var i = 0; i < tasks.Count; i++)
            {
                if (tasks[i].IsResolved)
                    continue;

                if (!startKnown[i] && TryResolveStart(i))
                {
                    startKnown[i] = true;
                    progress = true;
                }

                if (startKnown[i] && TryResolveEnd(i))
                {
                    remaining--;
                    progress = true;
                }
            }

            // The tasks left are in a cycle, or after one
            if (!progress)
            {
                BreakCycle();
            }
        }

        return tasks;

        // Follows the first unknown time that each time needs, from the first task left, until a start repeats: the starts
        // from there are a cycle, and they are at the origin. The tasks before it on the path only follow the cycle.
        void BreakCycle()
        {
            var path = new List<int>();
            var positions = new Dictionary<int, int>();
            var index = GetUnknownStart(tasks.FindIndex(task => !task.IsResolved));
            while (positions.TryAdd(index, path.Count))
            {
                path.Add(index);
                var task = tasks[index].Task;
                index = GetUnknownStart(task.After.Count > 0 ? FindReference(task.After, reference => !tasks[reference].IsResolved) : index - 1);
            }

            foreach (var member in path.Skip(positions[index]))
            {
                tasks[member].Start = origin;
                startKnown[member] = true;
            }
        }

        // The end of a task needs its start, then the starts of the tasks of its "until" references
        int GetUnknownStart(int index) => startKnown[index] ? FindReference(tasks[index].Task.Until, reference => !startKnown[reference]) : index;

        int FindReference(IList<string> references, Func<int, bool> predicate)
        {
            foreach (var id in references)
            {
                if (ids.TryGetValue(id, out var reference) && predicate(reference))
                    return reference;
            }

            throw new InvalidOperationException("The time of the task is known.");
        }

        bool TryResolveStart(int index)
        {
            var scheduled = tasks[index];
            var task = scheduled.Task;
            DateTime start;
            if (task.Start is { } date)
            {
                start = date;
            }
            else if (task.After.Count > 0)
            {
                DateTime? latest = null;
                foreach (var id in task.After)
                {
                    if (!ids.TryGetValue(id, out var reference))
                        continue;

                    if (!tasks[reference].IsResolved)
                        return false;

                    if (latest is null || tasks[reference].End > latest)
                    {
                        latest = tasks[reference].End;
                    }
                }

                start = latest ?? origin;
            }
            else if (index > 0)
            {
                if (!tasks[index - 1].IsResolved)
                    return false;

                start = tasks[index - 1].End;
            }
            else
            {
                start = origin;
            }

            scheduled.Start = start;
            return true;
        }

        bool TryResolveEnd(int index)
        {
            var task = tasks[index].Task;
            if (task.End is null && task.Until.Count > 0)
            {
                foreach (var id in task.Until)
                {
                    if (ids.TryGetValue(id, out var reference) && !startKnown[reference])
                        return false;
                }
            }

            Finish(tasks[index]);
            return true;
        }

        void Finish(GanttScheduledTask scheduled)
        {
            var task = scheduled.Task;
            var start = scheduled.Start;
            DateTime end;
            var manual = false;
            if (task.End is { } date)
            {
                end = date;
                if (diagram.InclusiveEndDates)
                {
                    end = end.AddDays(end <= DateTime.MaxValue.AddDays(-1) ? 1 : 0);
                }

                // Mermaid does not move the end dates written YYYY-MM-DD
                manual = GanttDiagramRenderer.IsIsoDay(diagram.FormatDate(date));
            }
            else if (task.Until.Count > 0)
            {
                DateTime? earliest = null;
                foreach (var id in task.Until)
                {
                    if (ids.TryGetValue(id, out var reference) && (earliest is null || tasks[reference].Start < earliest))
                    {
                        earliest = tasks[reference].Start;
                    }
                }

                end = earliest ?? origin;
            }
            else if (task.Duration is { } duration)
            {
                end = duration.AddTo(start);
            }
            else
            {
                end = start;
            }

            scheduled.End = end;
            if (exclusions.HasExclusions && !manual)
            {
                (scheduled.End, scheduled.RenderEnd) = exclusions.ExtendOverExcludedDays(start, end);
            }

            scheduled.IsResolved = true;
        }
    }
}
