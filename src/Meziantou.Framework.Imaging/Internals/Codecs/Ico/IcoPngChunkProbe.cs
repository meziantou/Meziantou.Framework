namespace Meziantou.Framework.Imaging.Internals;

/// <summary>What the chunks of a PNG payload that precede its image data tell about the representation.</summary>
/// <param name="LastChunkOffset">The offset, from the start of the payload, of the chunk that ends the probe (<c>IDAT</c> or <c>acTL</c>).</param>
/// <param name="HasTransparency">Whether the payload has a <c>tRNS</c> chunk.</param>
/// <param name="IsAnimated">Whether the payload is an animated PNG.</param>
internal readonly record struct IcoPngChunkProbe(long LastChunkOffset, bool HasTransparency, bool IsAnimated);
