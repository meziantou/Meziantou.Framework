using System;
using System.Collections.Generic;
using System.Globalization;

namespace Meziantou.Framework.WasmEngine.SourceGeneration;

/// <summary>The identifiers of a scope.</summary>
internal sealed class UniqueNames
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    /// <summary>The next number of the names that were already used.</summary>
    private readonly Dictionary<string, int> _nextNumbers = new(StringComparer.Ordinal);

    /// <summary>Reserves a name.</summary>
    public void Reserve(string name) => _names.Add(name);

    /// <summary>Adds a name, with the first number from 2 that makes it unique when it is already used, and returns it.</summary>
    public string Add(string name)
    {
        if (_names.Add(name))
            return name;

        if (!_nextNumbers.TryGetValue(name, out var number))
        {
            number = 2;
        }

        string result;
        do
        {
            result = name + number.ToString(CultureInfo.InvariantCulture);
            number++;
        }
        while (!_names.Add(result));

        _nextNumbers[name] = number;
        return result;
    }
}
