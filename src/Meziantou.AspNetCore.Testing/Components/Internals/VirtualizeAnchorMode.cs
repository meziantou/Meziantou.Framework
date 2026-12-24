namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>The edges of the list that <c>Virtualize</c> stays at when the items change (its <c>AnchorMode</c> parameter).</summary>
[Flags]
internal enum VirtualizeAnchorMode
{
    None = 0,
    Start = 1,
    End = 2,
}
