using System.Runtime.InteropServices;

namespace Meziantou.Framework.Http.Caching;

/// <summary>What changed in an entry updated from a <c>304</c> response.</summary>
/// <param name="IsStorable">Whether the updated response can still be stored.</param>
/// <param name="HasNewVariant">Whether the updated <c>Vary</c> header changed the secondary key of the entry.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct CacheEntryUpdate(bool IsStorable, bool HasNewVariant);
