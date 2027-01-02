namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The header of a segment of a block.</summary>
/// <param name="Name">The name of the file, which is empty when the segment continues the previous one.</param>
/// <param name="Comment">The comment: usually the length of the decoded data.</param>
internal sealed record ZpaqSegmentHeader(byte[] Name, byte[] Comment);
