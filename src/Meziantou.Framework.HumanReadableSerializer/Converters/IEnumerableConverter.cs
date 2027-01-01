using System.Collections;

namespace Meziantou.Framework.HumanReadable.Converters;

/// <summary>A converter that only needs the items of a collection, so they can be read before the collection is written.</summary>
internal interface IEnumerableConverter
{
    /// <summary>Enumerates the collection.</summary>
    ICollection ReadItems(object value);

    /// <summary>Writes the items returned by <see cref="ReadItems"/>, the same way as the collection.</summary>
    void WriteItems(HumanReadableTextWriter writer, ICollection items, HumanReadableSerializerOptions options);
}
