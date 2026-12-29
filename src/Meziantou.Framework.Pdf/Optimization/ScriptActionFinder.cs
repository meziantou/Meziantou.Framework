using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Optimization;

/// <summary>
/// Finds the actions that run JavaScript, themselves or in the actions that follow them (<c>/Next</c>, 12.6.2), whatever the
/// length of the chain. An answer is kept, and each object is read once for all the actions: they can share the ones that
/// follow them, which form a graph, with loops in a broken file.
/// </summary>
internal sealed class ScriptActionFinder
{
    private static readonly PdfName NextName = PdfName.Create("Next");
    private static readonly PdfName ScriptName = PdfName.Create("JS");

    private readonly Dictionary<PdfObject, bool> _runsScript = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets a value indicating whether an action itself runs JavaScript: a JavaScript action (12.6.4.17), or an action that has a script, such as a rendition action (12.6.4.14).</summary>
    public static bool IsScript(PdfDictionary action) => action.GetName(PdfNames.S)?.Value == "JavaScript" || action.ContainsKey(ScriptName);

    /// <summary>Gets a value indicating whether an action, or an array of actions, runs JavaScript.</summary>
    /// <param name="value">The action, not a reference.</param>
    public bool RunsScript(PdfObject? value)
    {
        if (value is not (PdfDictionary or PdfArray))
            return false;

        if (!_runsScript.TryGetValue(value, out var result))
        {
            Search(value);
            result = _runsScript[value];
        }

        return result;
    }

    /// <summary>Reads all the actions that follow an action, then goes back from the scripts to the actions that run them.</summary>
    private void Search(PdfObject start)
    {
        var previous = new Dictionary<PdfObject, List<PdfObject>>(ReferenceEqualityComparer.Instance);
        var scripts = new Stack<PdfObject>();
        var pending = new Stack<PdfObject>();
        _runsScript.Add(start, value: false);
        pending.Push(start);
        while (pending.TryPop(out var item))
        {
            if (item is PdfArray array)
            {
                for (var i = 0; i < array.Count; i++)
                {
                    Follow(item, array.GetResolved(i));
                }
            }
            else if (item is PdfDictionary action)
            {
                if (IsScript(action))
                {
                    scripts.Push(action);
                }

                Follow(item, action.GetResolved(NextName));
            }
        }

        while (scripts.TryPop(out var item))
        {
            // The actions that lead to a known one have their answer
            if (_runsScript[item] && !previous.ContainsKey(item))
                continue;

            _runsScript[item] = true;
            if (previous.Remove(item, out var owners))
            {
                foreach (var owner in owners)
                {
                    scripts.Push(owner);
                }
            }
        }

        void Follow(PdfObject owner, PdfObject? next)
        {
            if (next is not (PdfDictionary or PdfArray))
                return;

            if (_runsScript.TryAdd(next, value: false))
            {
                pending.Push(next);
            }
            else if (_runsScript[next])
            {
                // Found by a previous search
                scripts.Push(owner);
                return;
            }

            if (!previous.TryGetValue(next, out var owners))
            {
                previous.Add(next, owners = []);
            }

            owners.Add(owner);
        }
    }
}
