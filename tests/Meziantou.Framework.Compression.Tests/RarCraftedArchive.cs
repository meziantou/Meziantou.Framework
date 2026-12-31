using System.Buffers.Binary;
using System.IO.Hashing;
using System.Numerics;
using System.Text;

namespace Meziantou.Framework.Compression.Tests;

/// <summary>Writes archives whose entries are compressed data written by <see cref="Rar5CraftedData"/> or <see cref="Rar29CraftedData"/>.</summary>
internal static class RarCraftedArchive
{
    /// <summary>Creates a RAR5 archive. The dictionary sizes are powers of two, from 128 KiB to 4 GiB.</summary>
    public static byte[] CreateRar5(params ReadOnlySpan<RarCraftedEntry> entries)
    {
        var output = new MemoryStream();
        output.Write("Rar!\x1A\x07\x01\x00"u8);
        var isSolid = false;
        foreach (var entry in entries)
        {
            isSolid |= entry.IsSolid;
        }

        WriteHeader(output, [1, 0, (byte)(isSolid ? 4 : 0)]);
        foreach (var entry in entries)
        {
            var header = new MemoryStream();
            WriteVint(header, 2);
            WriteVint(header, 2);
            WriteVint(header, (ulong)entry.Packed.Length);
            WriteVint(header, entry.Content is null ? 0u : 4u);
            WriteVint(header, (ulong)entry.Size);
            WriteVint(header, 0x20);
            if (entry.Content is not null)
            {
                header.Write(Crc32.Hash(entry.Content));
            }

            var dictionary = (uint)BitOperations.Log2((ulong)entry.DictionarySize) - 17;
            WriteVint(header, (dictionary << 10) | (3 << 7) | (entry.IsSolid ? 0x40u : 0));
            WriteVint(header, 0);
            WriteVint(header, (ulong)entry.Name.Length);
            header.Write(Encoding.UTF8.GetBytes(entry.Name));
            WriteHeader(output, header.ToArray());
            output.Write(entry.Packed);
        }

        WriteHeader(output, [5, 0, 0]);
        return output.ToArray();

        static void WriteHeader(Stream output, byte[] content)
        {
            var header = new MemoryStream();
            WriteVint(header, (ulong)content.Length);
            header.Write(content);
            output.Write(Crc32.Hash(header.ToArray()));
            output.Write(header.ToArray());
        }

        static void WriteVint(Stream output, ulong value)
        {
            while (value >= 0x80)
            {
                output.WriteByte((byte)(value | 0x80));
                value >>= 7;
            }

            output.WriteByte((byte)value);
        }
    }

    /// <summary>Creates a RAR 2.9 archive. The dictionary sizes are powers of two, from 64 KiB to 4 MiB.</summary>
    public static byte[] CreateRar29(params ReadOnlySpan<RarCraftedEntry> entries)
    {
        var output = new MemoryStream();
        output.Write("Rar!\x1A\x07\x00"u8);
        var isSolid = false;
        foreach (var entry in entries)
        {
            isSolid |= entry.IsSolid;
        }

        WriteHeader(output, 0x73, (ushort)(isSolid ? 8 : 0), new byte[6]);
        foreach (var entry in entries)
        {
            var name = Encoding.ASCII.GetBytes(entry.Name);
            var content = new byte[25 + name.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(content, (uint)entry.Packed.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(4), (uint)entry.Size);
            content[8] = 2;
            BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(9), entry.Content is null ? 0 : Crc32.HashToUInt32(entry.Content));
            BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(13), 0x4A210000);
            content[17] = 29;
            content[18] = 0x33;
            BinaryPrimitives.WriteUInt16LittleEndian(content.AsSpan(19), (ushort)name.Length);
            content[21] = 0x20;
            name.CopyTo(content, 25);
            var dictionary = BitOperations.Log2((ulong)entry.DictionarySize) - 16;
            WriteHeader(output, 0x74, (ushort)(0x8000 | (dictionary << 5) | (entry.IsSolid ? 0x10 : 0)), content);
            output.Write(entry.Packed);
        }

        WriteHeader(output, 0x7B, 0x4000, []);
        return output.ToArray();

        static void WriteHeader(Stream output, byte type, ushort flags, ReadOnlySpan<byte> content)
        {
            var header = new byte[7 + content.Length];
            header[2] = type;
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(3), flags);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(5), (ushort)header.Length);
            content.CopyTo(header.AsSpan(7));
            BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)Crc32.HashToUInt32(header.AsSpan(2)));
            output.Write(header);
        }
    }
}
