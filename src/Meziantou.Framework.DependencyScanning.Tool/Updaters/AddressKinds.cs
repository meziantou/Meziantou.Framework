namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>Kinds of IP addresses.</summary>
[Flags]
internal enum AddressKinds
{
    None = 0,
    Public = 1,

    /// <summary>The addresses of a local network.</summary>
    Private = 2,

    /// <summary>The addresses that are only valid on the link, such as the metadata services of the cloud providers.</summary>
    LinkLocal = 4,

    Loopback = 8,

    All = Public | Private | LinkLocal | Loopback,
}
