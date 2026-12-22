namespace Meziantou.Framework.Email.Internals.Ndb;

/// <summary>The sizes of the structures of the node database, which depend on the format ([MS-PST] 2.2.2).</summary>
internal sealed class NdbLayout
{
    public static NdbLayout Ansi { get; } = new()
    {
        Format = PstFormat.Ansi,
        IdSize = 4,
        PageSize = 512,
        PageTrailerSize = 12,
        BTreeEntriesSize = 496,
        BlockTrailerSize = 12,
        BlockAlignment = 64,
        MaxBlockSize = 8192,
        BTreeEntrySize = 12,
        BlockBTreeEntrySize = 12,
        NodeBTreeEntrySize = 16,
        SubnodeLeafEntrySize = 12,
        SubnodeIntermediateEntrySize = 8,
        HeaderSize = 512,
        HidIndexBits = 11,
    };

    public static NdbLayout Unicode { get; } = new()
    {
        Format = PstFormat.Unicode,
        IdSize = 8,
        PageSize = 512,
        PageTrailerSize = 16,
        BTreeEntriesSize = 488,
        BlockTrailerSize = 16,
        BlockAlignment = 64,
        MaxBlockSize = 8192,
        BTreeEntrySize = 24,
        BlockBTreeEntrySize = 24,
        NodeBTreeEntrySize = 32,
        SubnodeLeafEntrySize = 24,
        SubnodeIntermediateEntrySize = 16,
        HeaderSize = 564,
        HidIndexBits = 11,
    };

    public static NdbLayout Unicode4K { get; } = new()
    {
        Format = PstFormat.Unicode4K,
        IdSize = 8,
        PageSize = 4096,
        PageTrailerSize = 24,
        BTreeEntriesSize = 4056,
        BlockTrailerSize = 24,
        BlockAlignment = 512,
        MaxBlockSize = 65536,
        BTreeEntrySize = 24,
        BlockBTreeEntrySize = 24,
        NodeBTreeEntrySize = 32,
        SubnodeLeafEntrySize = 24,
        SubnodeIntermediateEntrySize = 16,
        HeaderSize = 564,
        HidIndexBits = 14,
    };

    public PstFormat Format { get; private init; }

    public bool IsAnsi => Format == PstFormat.Ansi;

    public bool Is4K => Format == PstFormat.Unicode4K;

    /// <summary>The size of a BID or of a file offset (IB).</summary>
    public int IdSize { get; private init; }

    public int PageSize { get; private init; }

    /// <summary>The size of the trailer of a page: 16 bytes for a Unicode page, 12 for ANSI, 24 for a 4K page (16 bytes, then 8 bytes that are not described).</summary>
    public int PageTrailerSize { get; private init; }

    /// <summary>The size of the data of a page, covered by its CRC. The trailer follows it (in a 4K page, 8 more bytes follow the trailer).</summary>
    public int PageDataSize => PageSize - PageTrailerSize;

    /// <summary>The size of the entries of a B-tree page (rgentries).</summary>
    public int BTreeEntriesSize { get; private init; }

    public int BlockTrailerSize { get; private init; }

    public int BlockAlignment { get; private init; }

    /// <summary>The maximum size of a block, trailer included.</summary>
    public int MaxBlockSize { get; private init; }

    /// <summary>The maximum size of the data of a block: what a data tree puts in each block, except the last.</summary>
    public int MaxBlockDataSize => MaxBlockSize - BlockTrailerSize;

    /// <summary>The size of the data the writer puts in each block of a data tree, of a heap or of a row matrix: 8176 bytes (8180 in an ANSI file), as Outlook does, in a 4K file too.</summary>
    public int MaxLeafDataSize => IsAnsi ? 8180 : 8176;

    public int BTreeEntrySize { get; private init; }

    public int BlockBTreeEntrySize { get; private init; }

    public int NodeBTreeEntrySize { get; private init; }

    public int SubnodeLeafEntrySize { get; private init; }

    public int SubnodeIntermediateEntrySize { get; private init; }

    public int HeaderSize { get; private init; }

    public int BrefSize => IdSize * 2;

    /// <summary>
    /// The number of bits of the index of the allocation in a heap identifier (HID), between the 5 bits of its type and the bits of the index of its block.
    /// [MS-PST] 2.3.1.1 gives 11 bits, and 16 bits for the block. The files with 4K pages, which it does not describe, have 14 bits, and 13 bits for the block.
    /// </summary>
    public int HidIndexBits { get; private init; }

    /// <summary>The maximum index of an allocation in a block of a heap. The indexes start at 1.</summary>
    public int MaxHidIndex => (1 << HidIndexBits) - 1;

    /// <summary>The maximum number of blocks of a heap that a heap identifier can refer to.</summary>
    public int MaxHeapBlockCount => 1 << (32 - 5 - HidIndexBits);

    /// <summary>Returns the heap identifier of an allocation.</summary>
    /// <param name="blockIndex">The index of the block, from 0.</param>
    /// <param name="index">The index of the allocation in the block, from 1.</param>
    public uint CreateHid(int blockIndex, int index) => ((uint)blockIndex << (5 + HidIndexBits)) | ((uint)index << 5);

    /// <summary>Returns the index of the block, from 0, and the index of the allocation in the block, from 1, of a heap identifier.</summary>
    public (int BlockIndex, int Index) SplitHid(uint hid) => ((int)(hid >> (5 + HidIndexBits)), (int)(hid >> 5) & MaxHidIndex);

    public static NdbLayout Get(PstFormat format) => format switch
    {
        PstFormat.Ansi => Ansi,
        PstFormat.Unicode => Unicode,
        _ => Unicode4K,
    };

    public int GetAlignedBlockSize(int dataSize)
    {
        var size = dataSize + BlockTrailerSize;
        return (size + BlockAlignment - 1) / BlockAlignment * BlockAlignment;
    }
}
