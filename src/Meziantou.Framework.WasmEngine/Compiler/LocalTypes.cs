using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine;

/// <summary>A run of locals of the same type, which ends before the local <paramref name="End"/>.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct LocalRun(ValType Type, int End);

/// <summary>
/// The types of the locals of a function: the parameters, then the other locals as runs of the same type. A few bytes of a
/// binary can declare 50,000 locals, so the size of this list depends on the number of its declarations.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct LocalTypes
{
    public static readonly LocalTypes Empty = new([], []);

    private readonly ValType[] _parameters;
    private readonly LocalRun[] _runs;

    /// <param name="parameters">The types of the parameters: the array is not copied.</param>
    /// <param name="runs">The runs of the other locals, in order: the index of the first local is the number of parameters.</param>
    public LocalTypes(ValType[] parameters, LocalRun[] runs)
    {
        _parameters = parameters;
        _runs = runs;
        Length = runs.Length == 0 ? parameters.Length : runs[^1].End;
    }

    /// <summary>The number of locals, including the parameters.</summary>
    public int Length { get; }

    public ReadOnlySpan<ValType> Parameters => _parameters;

    /// <summary>The runs of the locals that are not parameters.</summary>
    public ReadOnlySpan<LocalRun> Runs => _runs;

    public ValType this[int index]
    {
        get
        {
            if ((uint)index < (uint)_parameters.Length)
                return _parameters[index];

            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Length);

            // The first run that ends after the local
            var low = 0;
            var high = _runs.Length - 1;
            while (low < high)
            {
                var middle = (low + high) >>> 1;
                if (_runs[middle].End > index)
                {
                    high = middle;
                }
                else
                {
                    low = middle + 1;
                }
            }

            return _runs[low].Type;
        }
    }

    /// <summary>The types of the locals: the type of each parameter, and the type of each run (once).</summary>
    public IEnumerable<ValType> GetTypes()
    {
        foreach (var parameter in _parameters)
        {
            yield return parameter;
        }

        foreach (var run in _runs)
        {
            yield return run.Type;
        }
    }

    /// <summary>Writes the types of the first locals, as many as <paramref name="destination"/> can have.</summary>
    public void CopyTo(Span<ValType> destination)
    {
        var position = Math.Min(_parameters.Length, destination.Length);
        _parameters.AsSpan(0, position).CopyTo(destination);
        foreach (ref readonly var run in _runs.AsSpan())
        {
            if (position >= destination.Length)
                return;

            var end = Math.Min(run.End, destination.Length);
            destination[position..end].Fill(run.Type);
            position = end;
        }
    }

    /// <summary>Returns these locals followed by <paramref name="count"/> locals of a type.</summary>
    public LocalTypes Append(ValType type, int count)
    {
        if (count == 0)
            return this;

        // The runs are the ones that AddRun makes when the locals are read from a code cache
        var runs = new List<LocalRun>(_runs);
        var length = Length;
        AddRun(runs, ref length, type, count);
        return new(_parameters, [.. runs]);
    }

    /// <summary>Adds a run of <paramref name="count"/> locals to a list of runs, whose last one ends at <paramref name="length"/>.</summary>
    public static void AddRun(List<LocalRun> runs, ref int length, ValType type, int count)
    {
        if (count == 0)
            return;

        length += count;
        var span = CollectionsMarshal.AsSpan(runs);
        if (span is [.., var last] && last.Type == type)
        {
            span[^1] = new LocalRun(type, length);
        }
        else
        {
            runs.Add(new LocalRun(type, length));
        }
    }

    /// <summary>The size of the runs, in bytes (the parameters are the ones of the type of the function).</summary>
    public long EstimateSize() => _runs.Length == 0 ? 0 : 24 + ((long)_runs.Length * Unsafe.SizeOf<LocalRun>());
}
