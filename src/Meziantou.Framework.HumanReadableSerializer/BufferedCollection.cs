using System.Collections;
using Meziantou.Framework.HumanReadable.Converters;

namespace Meziantou.Framework.HumanReadable;

/// <summary>A collection whose items were read to know whether it is empty. Some collections can be enumerated only once, so these items are the ones to write.</summary>
internal sealed class BufferedCollection(object value, IEnumerableConverter converter)
{
    /// <summary>The collection, which identifies the value in the cycle detection.</summary>
    public object Value { get; } = value;

    public IEnumerableConverter Converter { get; } = converter;

    public ICollection Items { get; } = converter.ReadItems(value);
}
