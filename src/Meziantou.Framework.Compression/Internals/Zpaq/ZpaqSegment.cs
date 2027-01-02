using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>A segment of a streaming archive.</summary>
/// <param name="BlockPosition">The position of the block in the archive.</param>
/// <param name="Index">The index of the segment in the block.</param>
/// <param name="Hash">The SHA-1 of the decoded segment, or <see langword="null"/>.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ZpaqSegment(long BlockPosition, int Index, byte[]? Hash);
