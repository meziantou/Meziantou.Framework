namespace Meziantou.Framework.Compression.Tests;

/// <summary>An entry of a crafted RAR archive. The CRC is not written when it is <see langword="null"/>.</summary>
internal sealed record RarCraftedEntry(string Name, byte[] Packed, long Size, long DictionarySize)
{
    public byte[]? Content { get; init; }

    public bool IsSolid { get; init; }
}
