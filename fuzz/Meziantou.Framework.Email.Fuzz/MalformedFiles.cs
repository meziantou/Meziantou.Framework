using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Email.Internals.Cfb;
using Meziantou.Framework.Email.Internals.Ltp;
using Meziantou.Framework.Email.Internals.Ndb;

namespace Meziantou.Framework.Email.Fuzz;

/// <summary>Creates files whose structures are valid one by one, but refer to each other in a way no application writes: cycles, and content shared by several objects. They are the seeds of the fuzz targets, and the inputs of the unit tests.</summary>
internal static class MalformedFiles
{
    private const int PageSize = 512;
    private const int PageDataSize = 496;
    private const int NodeEntrySize = 32;
    private const int SubnodeEntrySize = 24;
    private const int SubnodeBlockHeaderSize = 8;
    private const int DirectoryEntrySize = 128;

    private static readonly PstWriterOptions Options = new() { StoreId = Guid.Empty, Now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };

    /// <summary>A file whose message has a subnode block that is the subnode block of each of its entries.</summary>
    public static byte[] PstWithCyclicSubnodes()
    {
        var message = new MapiMessageBuilder { Subject = "a" };
        message.Attachments.Add(MapiAttachmentBuilder.FromContent("a.txt", [1]));
        message.Attachments.Add(MapiAttachmentBuilder.FromContent("b.txt", [1]));
        return UpdateSubnodeBlocks(WritePst(writer => writer.RootFolder.AddItem(message)), (entries, bid) =>
        {
            for (var offset = 0; offset < entries.Length; offset += SubnodeEntrySize)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(entries[(offset + 16)..], bid);
            }
        });
    }

    /// <summary>A file with a chain of embedded messages, where the two attachments of each message have the same content: it has 2^levels messages.</summary>
    public static byte[] PstWithSharedAttachments(int levels)
    {
        return UpdateSubnodeBlocks(WritePst(writer => writer.RootFolder.AddItem(CreateMessageChain(levels))), (entries, _) =>
        {
            var first = -1;
            for (var offset = 0; offset < entries.Length; offset += SubnodeEntrySize)
            {
                if ((entries[offset] & 0x1F) != (int)NidType.Attachment)
                {
                    continue;
                }

                if (first < 0)
                {
                    first = offset;
                }
                else
                {
                    entries.Slice(first + 8, 16).CopyTo(entries[(offset + 8)..]);
                }
            }
        });
    }

    /// <summary>A file whose message has attachments that refer to the same data.</summary>
    public static byte[] PstWithSharedContent(int count, int size)
    {
        return UpdateSubnodeBlocks(WritePst(writer => writer.RootFolder.AddItem(CreateMessageWithAttachments(count, size))), (entries, _) =>
        {
            var first = -1;
            for (var offset = 0; offset < entries.Length; offset += SubnodeEntrySize)
            {
                if ((entries[offset] & 0x1F) != (int)NidType.Attachment)
                {
                    continue;
                }

                if (first < 0)
                {
                    first = offset;
                }
                else
                {
                    entries.Slice(first + 8, 16).CopyTo(entries[(offset + 8)..]);
                }
            }
        });
    }

    /// <summary>An .msg file whose attachments have the content of the first one: the entries of their streams have its first sector and its size.</summary>
    public static byte[] MsgWithSharedContent(int count, int size)
    {
        const int StreamStartOffset = 116;
        const int StreamStartAndSizeLength = 12;
        var file = MsgFile.ToByteArray(CreateMessageWithAttachments(count, size));
        var name = Encoding.Unicode.GetBytes("__substg1.0_37010102\0");
        var entries = Enumerable.Range(4, (file.Length / DirectoryEntrySize) - 4).Select(i => i * DirectoryEntrySize).Where(offset => file.AsSpan(offset).StartsWith(name)).ToList();
        var first = entries.Find(offset => BitConverter.ToInt32(file, offset + 120) == size);
        foreach (var entry in entries)
        {
            file.AsSpan(first + StreamStartOffset, StreamStartAndSizeLength).CopyTo(file.AsSpan(entry + StreamStartOffset));
        }

        return file;
    }

    private static MapiMessageBuilder CreateMessageWithAttachments(int count, int size)
    {
        var message = new MapiMessageBuilder { Subject = "a" };
        for (var i = 0; i < count; i++)
        {
            message.Attachments.Add(MapiAttachmentBuilder.FromContent("a", new byte[i == 0 ? size : 1]));
        }

        return message;
    }

    /// <summary>A file with the folders A and A/B, where B has the subfolders of the parent of A.</summary>
    public static byte[] PstWithCyclicFolders()
    {
        var pst = WritePst(writer => writer.RootFolder.CreateFolder("A").CreateFolder("B").AddItem(new MapiMessageBuilder { Subject = "a" }));
        using var file = PstFile.Open(pst);
        return CopyHierarchyTable(pst, file.Store.IpmSubtree!.NodeId, file.GetFolder("A/B")!.NodeId);
    }

    /// <summary>A file with the folders A, A/B and C, where C has the subfolders of A.</summary>
    public static byte[] PstWithSharedFolder()
    {
        var pst = WritePst(writer =>
        {
            writer.RootFolder.CreateFolder("A").CreateFolder("B").AddItem(new MapiMessageBuilder { Subject = "a" });
            writer.RootFolder.CreateFolder("C");
        });
        using var file = PstFile.Open(pst);
        return CopyHierarchyTable(pst, file.GetFolder("A")!.NodeId, file.GetFolder("C")!.NodeId);
    }

    /// <summary>An .msg file with a chain of embedded messages, where the storages of the two attachments of each message have the same entries: it has 2^levels messages.</summary>
    public static byte[] MsgWithSharedStorages(int levels)
    {
        var file = MsgFile.ToByteArray(CreateMessageChain(levels));
        var entries = GetDirectoryOffsets(file);
        var storage = 0;
        while (GetChildren(storage).TryGetValue("__attach_version1.0_#00000000", out var first))
        {
            var second = GetChildren(storage)["__attach_version1.0_#00000001"];
            file.AsSpan(entries[first] + 76, 4).CopyTo(file.AsSpan(entries[second] + 76));
            storage = GetChildren(first).GetValueOrDefault("__substg1.0_3701000D", -1);
            if (storage < 0)
            {
                break;
            }
        }

        return file;

        Dictionary<string, int> GetChildren(int id)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            var pending = new Stack<int>([BitConverter.ToInt32(file, entries[id] + 76)]);
            while (pending.TryPop(out var entry))
            {
                if (entry >= 0)
                {
                    var offset = entries[entry];
                    result[Encoding.Unicode.GetString(file, offset, BitConverter.ToUInt16(file, offset + 64) - 2)] = entry;
                    pending.Push(BitConverter.ToInt32(file, offset + 68));
                    pending.Push(BitConverter.ToInt32(file, offset + 72));
                }
            }

            return result;
        }
    }

    /// <summary>An .msg file whose named properties have the same long name, or names that overlap in the string stream.</summary>
    public static byte[] MsgWithSharedNames(int count, int nameLength, bool overlap)
    {
        // Read as the length of a name, two characters give a name of 3,840 bytes
        var name = string.Create(nameLength, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = i % 2 == 0 ? '\u0F00' : '\0';
            }
        });
        var strings = new byte[4 + (nameLength * 2)];
        BinaryPrimitives.WriteInt32LittleEndian(strings, nameLength * 2);
        PropertyValueCodec.EncodeUnicode(name).CopyTo(strings, 4);

        var entries = new byte[count * 8];
        for (var i = 0; i < count; i++)
        {
            // The offset of the name, the property set (PS_PUBLIC_STRINGS) with the kind of the name, then the index
            BinaryPrimitives.WriteInt32LittleEndian(entries.AsSpan(i * 8), overlap ? i % (nameLength / 4) * 4 : 0);
            BinaryPrimitives.WriteUInt16LittleEndian(entries.AsSpan((i * 8) + 4), (2 << 1) | 1);
            BinaryPrimitives.WriteUInt16LittleEndian(entries.AsSpan((i * 8) + 6), (ushort)i);
        }

        var source = CompoundFile.Read(MsgFile.ToByteArray(new MapiMessageBuilder { Subject = "a" }), long.MaxValue).Root;
        var root = new CfbWriterStorage("Root Entry") { Clsid = source.Clsid };
        Copy(source, root, isNameMap: false);
        using var stream = new MemoryStream();
        CompoundFileWriter.Write(root, stream);
        return stream.ToArray();

        void Copy(CfbEntry from, CfbWriterStorage to, bool isNameMap)
        {
            foreach (var entry in from.Children.Values)
            {
                if (entry.IsStorage)
                {
                    Copy(entry, to.AddStorage(entry.Name), entry.Name == "__nameid_version1.0");
                }
                else
                {
                    to.AddStream(entry.Name, entry.Name switch
                    {
                        "__substg1.0_00030102" when isNameMap => entries,
                        "__substg1.0_00040102" when isNameMap => strings,
                        _ => entry.ReadStream(),
                    });
                }
            }
        }
    }

    /// <summary>Creates a chain of embedded messages; each message also has a second, small attachment.</summary>
    private static MapiMessageBuilder CreateMessageChain(int levels)
    {
        var message = new MapiMessageBuilder { Subject = "a" };
        for (var i = 0; i < levels; i++)
        {
            var parent = new MapiMessageBuilder { Subject = "a" };
            parent.Attachments.Add(MapiAttachmentBuilder.FromMessage(message));
            parent.Attachments.Add(MapiAttachmentBuilder.FromContent("a", [1]));
            message = parent;
        }

        return message;
    }

    private static byte[] WritePst(Action<PstWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = PstWriter.Create(stream, Options, leaveOpen: true))
        {
            write(writer);
        }

        return stream.ToArray();
    }

    /// <summary>Changes the entries of the subnode blocks (SLBLOCK, [MS-PST] 2.2.2.8.3.3.1) that have several entries, and updates their CRC.</summary>
    private static byte[] UpdateSubnodeBlocks(byte[] pst, UpdateEntries update)
    {
        List<(int Offset, int Size, ulong Bid)> blocks = [];
        using (var file = PstFile.Open(pst))
        {
            foreach (var entry in file.Reader.EnumerateBlockEntries())
            {
                // The block identifiers of the internal blocks have the bit 1
                if ((entry.Bid & 2) != 0 && pst[(int)entry.Ib] == 2 && pst[(int)entry.Ib + 1] == 0)
                {
                    blocks.Add(((int)entry.Ib, entry.Size, entry.Bid));
                }
            }
        }

        foreach (var (offset, size, bid) in blocks)
        {
            if (size <= SubnodeBlockHeaderSize + SubnodeEntrySize)
            {
                continue;
            }

            update(pst.AsSpan(offset + SubnodeBlockHeaderSize, size - SubnodeBlockHeaderSize), bid);

            // The trailer of the block: its size, its signature, its CRC and its identifier
            var trailer = offset + ((size + 16 + 63) / 64 * 64) - 16;
            BinaryPrimitives.WriteUInt32LittleEndian(pst.AsSpan(trailer + 4), PstCrc.Compute(pst.AsSpan(offset, size)));
        }

        return pst;
    }

    private delegate void UpdateEntries(Span<byte> entries, ulong bid);

    /// <summary>Gives the hierarchy table of a folder to another folder.</summary>
    private static byte[] CopyHierarchyTable(byte[] pst, uint sourceFolder, uint destinationFolder)
    {
        var source = FindNodeEntry(pst, Nids.WithType(sourceFolder, NidType.HierarchyTable));
        var destination = FindNodeEntry(pst, Nids.WithType(destinationFolder, NidType.HierarchyTable));
        pst.AsSpan(source + 8, 16).CopyTo(pst.AsSpan(destination + 8));
        var page = destination / PageSize * PageSize;
        BinaryPrimitives.WriteUInt32LittleEndian(pst.AsSpan(page + 500), PstCrc.Compute(pst.AsSpan(page, PageDataSize)));
        return pst;
    }

    /// <summary>Returns the offset of the entry of a node in a leaf page of the node B-tree: its identifier, its data block, its subnode block and its parent, 8 bytes each.</summary>
    private static int FindNodeEntry(byte[] pst, uint nid)
    {
        for (var page = 0; page < pst.Length; page += PageSize)
        {
            if (pst[page + 496] != 0x81 || pst[page + 497] != 0x81 || pst[page + 491] != 0)
            {
                continue;
            }

            for (var i = 0; i < pst[page + 488]; i++)
            {
                if (BitConverter.ToUInt32(pst, page + (i * NodeEntrySize)) == nid)
                {
                    return page + (i * NodeEntrySize);
                }
            }
        }

        throw new InvalidOperationException($"The node 0x{nid:X} does not exist.");
    }

    /// <summary>Returns the offsets of the directory entries of a compound file that has sectors of 512 bytes.</summary>
    private static List<int> GetDirectoryOffsets(byte[] file)
    {
        var result = new List<int>();
        for (var sector = BitConverter.ToInt32(file, 48); sector >= 0;)
        {
            for (var i = 0; i < 4; i++)
            {
                result.Add(((sector + 1) * 512) + (i * DirectoryEntrySize));
            }

            var fatSector = BitConverter.ToInt32(file, 76 + (sector / 128 * 4));
            sector = BitConverter.ToInt32(file, ((fatSector + 1) * 512) + (sector % 128 * 4));
        }

        return result;
    }
}
