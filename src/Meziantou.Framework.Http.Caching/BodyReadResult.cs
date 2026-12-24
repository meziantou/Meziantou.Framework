using System.Runtime.InteropServices;

namespace Meziantou.Framework.Http.Caching;

/// <summary>The outcome of reading a response body, which <paramref name="Body"/> only holds when it is complete.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct BodyReadResult(BodyReadStatus Status, ReadOnlyMemory<byte> Body);
