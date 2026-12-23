using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Meziantou.Framework.WebPlatform.Scripting;

/// <summary>
/// An object of a common value: a value made of primitives, ordinary objects, arrays and dates only, which the realms serialize
/// and deserialize without the script of the structured clone. The primitives are held as .NET values: <see cref="UndefinedValue"/>,
/// null (a JavaScript null), <see cref="bool"/>, <see cref="double"/>, <see cref="string"/> and <see cref="BigInteger"/>.
/// </summary>
/// <remarks>The nodes do not change once the value is serialized: several agents can deserialize the same value.</remarks>
internal abstract class SerializedCommonObject
{
    /// <summary>Gets or sets whether the value refers to the object more than once (a shared or a cyclic reference).</summary>
    public bool IsShared { get; set; }

    /// <summary>Returns whether the root of an <see cref="AgentSerializedValue"/> is a common value.</summary>
    public static bool IsCommonValue(object? root) => root is SerializedCommonObject || IsPrimitive(root);

    public static bool IsPrimitive([NotNullWhen(false)] object? value) => value is null or UndefinedValue or bool or double or string or BigInteger;
}

/// <summary>A serialized date.</summary>
internal sealed class SerializedDate(double timeValue) : SerializedCommonObject
{
    public double TimeValue { get; } = timeValue;
}

/// <summary>A serialized ordinary object or array.</summary>
internal sealed class SerializedProperties(bool isArray) : SerializedCommonObject
{
    public bool IsArray { get; } = isArray;

    /// <summary>Gets or sets the length of the array.</summary>
    public uint Length { get; set; }

    /// <summary>
    /// Gets or sets the names of the properties, in order, or null for an array whose properties are its elements: the array has
    /// no hole and no other property.
    /// </summary>
    public string[]? Names { get; set; }

    /// <summary>Gets or sets the values of the properties: primitives and <see cref="SerializedCommonObject"/>.</summary>
    public object?[] Values { get; set; } = [];
}
