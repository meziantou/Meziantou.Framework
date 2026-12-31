using System.Runtime.InteropServices;

namespace Meziantou.Framework.Json.Internals;

/// <summary>A node a query selects, and its location in a <see cref="NodeLocations"/>.</summary>
/// <remarks>It also avoids the check of the type of each node that an array of references makes when it is written.</remarks>
[StructLayout(LayoutKind.Auto)]
internal struct SelectedNode<TValue>(TValue? value, int location)
{
    public TValue? Value { get; } = value;

    public int Location { get; set; } = location;
}
