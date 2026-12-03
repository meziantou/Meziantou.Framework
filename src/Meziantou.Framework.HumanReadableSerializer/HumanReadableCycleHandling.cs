namespace Meziantou.Framework.HumanReadable;

/// <summary>Specifies how the serializer handles an object that refers to one of the objects containing it.</summary>
public enum HumanReadableCycleHandling
{
    /// <summary>Throws a <see cref="HumanReadableSerializerException"/> that gives the path of the cycle.</summary>
    Throw,

    /// <summary>Writes <c>&lt;cycle: path&gt;</c> instead of the value, where path is the location of the object the value refers to (e.g. <c>$</c> for the root).</summary>
    WriteMarker,
}
