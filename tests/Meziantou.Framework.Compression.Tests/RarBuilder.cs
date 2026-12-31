using System.Buffers.Binary;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Compression.Internals.Rar;

namespace Meziantou.Framework.Compression.Tests;

/// <summary>
/// Builds the blocks of RAR archives, for the cases that the files of RAR do not cover. An archive is a signature, then the
/// blocks. unrar and 7-Zip read the archives that are valid.
/// </summary>
internal static class RarBuilder
{
    public const byte Rar4MainType = 0x73;
    public const byte Rar4FileType = 0x74;
    public const byte Rar4ServiceType = 0x7A;
    public const byte Rar4EndType = 0x7B;

    public static ReadOnlySpan<byte> Rar4Signature => "Rar!\u001A\u0007\u0000"u8;

    public static ReadOnlySpan<byte> Rar5Signature => "Rar!\u001A\u0007\u0001\u0000"u8;

    public static byte[] CreateRar4(params IEnumerable<byte[]> blocks) => [.. Rar4Signature, .. blocks.SelectMany(block => block)];

    public static byte[] CreateRar5(params IEnumerable<byte[]> blocks) => [.. Rar5Signature, .. blocks.SelectMany(block => block)];

    /// <summary>Creates a block of RAR 1.5-4.x: a header with its CRC, then its data. The CRC of a comment (0x75) does not cover its text.</summary>
    public static byte[] Rar4Block(byte type, ushort flags, byte[] body, byte[]? data = null, bool validCrc = true)
    {
        var header = new byte[7 + body.Length];
        header[2] = type;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(3), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(5), (ushort)header.Length);
        body.CopyTo(header, 7);
        BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)(Crc32.HashToUInt32(header.AsSpan(2..(type is 0x75 ? 13 : header.Length))) ^ (validCrc ? 0u : 0x5555)));
        return [.. header, .. data ?? []];
    }

    public static byte[] Rar4Main(ushort flags = 0) => Rar4Block(Rar4MainType, flags, new byte[6]);

    /// <param name="hasNext">Whether another volume follows.</param>
    /// <param name="volumeNumber">The number of the volume, 0 for the first one.</param>
    public static byte[] Rar4End(bool hasNext = false, ushort? volumeNumber = null)
    {
        return Rar4Block(Rar4EndType, (ushort)(0x4000 | (hasNext ? 1 : 0) | (volumeNumber is null ? 0 : 8)), volumeNumber is null ? [] : [(byte)volumeNumber, (byte)(volumeNumber >> 8)]);
    }

    /// <summary>Creates a stored file of RAR 2.9-4.x (or a file whose <paramref name="data"/> are compressed).</summary>
    public static byte[] Rar4File(string name, byte[] data, ushort flags = 0, byte version = 29, byte method = 0x30, byte hostOs = 3, uint attributes = 0x81A4, uint? unpackedSize = null, uint? crc = null)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((uint)data.Length);
            writer.Write(unpackedSize ?? (uint)data.Length);
            writer.Write(hostOs);
            writer.Write(crc ?? Crc32.HashToUInt32(data));
            writer.Write(0x58E40000u);
            writer.Write(version);
            writer.Write(method);
            writer.Write((ushort)nameBytes.Length);
            writer.Write(attributes);
            if ((flags & 0x0100) != 0)
            {
                writer.Write(0u);
                writer.Write(unpackedSize is uint.MaxValue ? uint.MaxValue : 0u);
            }

            writer.Write(nameBytes);
        }

        return Rar4Block(Rar4FileType, (ushort)(0x8000 | flags), stream.ToArray(), data);
    }

    /// <summary>Encrypts the header of a block, for an archive whose main header has the flag 0x0080. The data of the block, which are <paramref name="dataLength"/> long, are not encrypted.</summary>
    public static byte[] Rar4EncryptHeader(byte[] block, string password, byte[] salt, int dataLength = 0)
    {
        var (key, iv) = RarKeyStore.DeriveRar3Key(password, salt);
        return Rar4EncryptHeader(block, key, iv, salt, dataLength);
    }

    /// <summary>Encrypts the header of a block with the key of <paramref name="salt"/>, which takes time to derive.</summary>
    public static byte[] Rar4EncryptHeader(byte[] block, byte[] key, byte[] iv, byte[] salt, int dataLength = 0)
    {
        var headerLength = block.Length - dataLength;
        return [.. salt, .. Encrypt(block.AsSpan(0, headerLength).ToArray(), key, iv), .. block.AsSpan(headerLength)];
    }

    /// <summary>Creates a block of RAR5: a header with its CRC, then its data.</summary>
    /// <param name="type">The type: 1 main, 2 file, 3 service, 4 encryption, 5 end.</param>
    /// <param name="body">The fields of the header after its sizes.</param>
    /// <param name="flags">The other flags than the ones of the extra area and of the data.</param>
    /// <param name="extra">The extra area.</param>
    /// <param name="data">The data.</param>
    public static byte[] Rar5Block(byte type, byte[] body, int flags = 0, byte[]? extra = null, byte[]? data = null)
    {
        byte[] fields =
        [
            type,
            .. VInt((ulong)(flags | (extra is null ? 0 : 1) | (data is null ? 0 : 2))),
            .. extra is null ? [] : VInt((ulong)extra.Length),
            .. data is null ? [] : VInt((ulong)data.Length),
            .. body,
            .. extra ?? [],
        ];
        byte[] header = [.. VInt((ulong)fields.Length), .. fields];
        return [.. UInt32(Crc32.HashToUInt32(header)), .. header, .. data ?? []];
    }

    /// <param name="solid">Whether the archive is solid.</param>
    /// <param name="volumeNumber">The number of the volume (0 for the first one), or <see langword="null"/> for an archive in one file.</param>
    public static byte[] Rar5Main(bool solid = false, int? volumeNumber = null)
    {
        var flags = (solid ? 4 : 0) | (volumeNumber is null ? 0 : 1) | (volumeNumber > 0 ? 2 : 0);
        return Rar5Block(1, [(byte)flags, .. volumeNumber > 0 ? VInt((ulong)volumeNumber.Value) : []]);
    }

    public static byte[] Rar5End(bool hasNext = false) => Rar5Block(5, [(byte)(hasNext ? 1 : 0)]);

    /// <summary>Creates a stored file of RAR5 (or a file whose <paramref name="data"/> are compressed).</summary>
    public static byte[] Rar5File(string name, byte[] data, int flags = 0, byte[]? extra = null, bool solid = false, int method = 0, long? unpackedSize = null, uint? crc = null, byte type = 2)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        return Rar5Block(
            type,
            [
                4,
                .. VInt((ulong)(unpackedSize ?? data.Length)),
                .. VInt(0x81A4),
                .. UInt32(crc ?? Crc32.HashToUInt32(data)),
                .. VInt((ulong)((solid ? 0x40 : 0) | (method << 7))),
                1,
                .. VInt((ulong)nameBytes.Length),
                .. nameBytes,
            ],
            flags,
            extra,
            data);
    }

    /// <summary>Creates a file of RAR5 compressed as one block of literals: the first file of a solid stream has the tables.</summary>
    public static byte[] Rar5CompressedFile(string name, byte[] content, bool solid)
    {
        return Rar5File(name, Rar5Compress(content, withTables: !solid), solid: solid, method: 3, unpackedSize: content.Length, crc: Crc32.HashToUInt32(content));
    }

    /// <summary>
    /// Compresses data as one block of literals. The 256 literals have codes of 8 bits, which are the literals themselves,
    /// and there are no other symbols.
    /// </summary>
    public static byte[] Rar5Compress(byte[] content, bool withTables)
    {
        var bits = new StringBuilder();
        if (withTables)
        {
            // The lengths of the codes of the 20 symbols of the precode: 8 (a length of 8), 1 bit; 18 and 19 (runs of zeros), 2 bits
            for (var i = 0; i < 20; i++)
            {
                AppendBits(i switch { 8 => 1, 18 or 19 => 2, _ => 0 }, 4);
            }

            // 256 literals, then 174 unused symbols: 138 + 36
            bits.Append('0', 256);
            AppendBits(0b11, 2);
            AppendBits(138 - 11, 7);
            AppendBits(0b11, 2);
            AppendBits(36 - 11, 7);
        }

        foreach (var value in content)
        {
            AppendBits(value, 8);
        }

        var length = (bits.Length + 7) / 8;
        var block = new byte[length];
        for (var i = 0; i < bits.Length; i++)
        {
            if (bits[i] is '1')
            {
                block[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        var flags = (byte)(((bits.Length + 7) % 8) | (2 << 3) | 0x40 | (withTables ? 0x80 : 0));
        byte[] size = [(byte)length, (byte)(length >> 8), (byte)(length >> 16)];
        return [flags, (byte)(0x5A ^ flags ^ size[0] ^ size[1] ^ size[2]), .. size, .. block];

        void AppendBits(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                bits.Append((value & (1 << i)) != 0 ? '1' : '0');
            }
        }
    }

    /// <summary>Creates a record of an extra area.</summary>
    public static byte[] Rar5Record(byte type, params byte[] data) => [.. VInt((ulong)data.Length + 1), type, .. data];

    /// <summary>Creates the header after which the headers are encrypted: encrypt the next blocks with <see cref="Rar5EncryptHeader"/>.</summary>
    public static byte[] Rar5Encryption(string password, byte[] salt, int kdfCount, bool withCheck = true)
    {
        return Rar5Block(4, [0, (byte)(withCheck ? 1 : 0), (byte)kdfCount, .. salt, .. withCheck ? GetPasswordCheck(password, salt, kdfCount) : []]);
    }

    /// <summary>Encrypts the header of a block. The data of the block, which are <paramref name="dataLength"/> long, are not encrypted.</summary>
    public static byte[] Rar5EncryptHeader(byte[] block, string password, byte[] salt, int kdfCount, byte[] iv, int dataLength = 0)
    {
        var header = block.AsSpan(0, block.Length - dataLength).ToArray();
        return [.. iv, .. Encrypt(header, RarKeyStore.DeriveRar5Key(password, salt, kdfCount).Key, iv), .. block.AsSpan(header.Length)];
    }

    /// <summary>Creates a stored and encrypted file of RAR5.</summary>
    public static byte[] Rar5EncryptedFile(string name, byte[] content, string password, byte[] salt, int kdfCount, bool withCheck = true)
    {
        var iv = new byte[16];
        var record = Rar5Record(1, [0, (byte)(withCheck ? 1 : 0), (byte)kdfCount, .. salt, .. iv, .. withCheck ? GetPasswordCheck(password, salt, kdfCount) : []]);
        return Rar5File(name, Encrypt(content, RarKeyStore.DeriveRar5Key(password, salt, kdfCount).Key, iv), extra: record, unpackedSize: content.Length, crc: Crc32.HashToUInt32(content));
    }

    /// <summary>Creates a part of a stored and encrypted file of RAR5 that is split between volumes. The limits of the parts are multiples of 16.</summary>
    /// <param name="useMac">Whether the header tells that <paramref name="crc"/> is converted with the key.</param>
    public static byte[] Rar5EncryptedPart(string name, byte[] content, System.Range part, string password, byte[] salt, int kdfCount, bool useMac, uint crc)
    {
        // The parts are encrypted as one stream, and their headers have the same IV
        var iv = new byte[16];
        var record = Rar5Record(1, [0, (byte)(1 | (useMac ? 2 : 0)), (byte)kdfCount, .. salt, .. iv, .. GetPasswordCheck(password, salt, kdfCount)]);
        var data = Encrypt(content, RarKeyStore.DeriveRar5Key(password, salt, kdfCount).Key, iv);
        var flags = (part.Start.Value > 0 ? 0x08 : 0) | (part.End.Value < content.Length ? 0x10 : 0);
        return Rar5File(name, data[part], flags, extra: record, unpackedSize: content.Length, crc: crc);
    }

    public static byte[] CreateSalt(int value, int length)
    {
        var salt = new byte[length];
        BinaryPrimitives.WriteInt32LittleEndian(salt, value);
        return salt;
    }

    private static byte[] GetPasswordCheck(string password, byte[] salt, int kdfCount)
    {
        var check = RarKeyStore.DeriveRar5Key(password, salt, kdfCount).PasswordCheck;
        return [.. check, .. SHA256.HashData(check).AsSpan(0, 4)];
    }

    private static byte[] Encrypt(byte[] data, byte[] key, byte[] iv)
    {
        var padded = new byte[(data.Length + 15) & ~15];
        data.CopyTo(padded, 0);
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(padded, iv, PaddingMode.None);
    }

    private static byte[] UInt32(uint value)
    {
        var result = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(result, value);
        return result;
    }

    private static byte[] VInt(ulong value)
    {
        var result = new List<byte>();
        while (value >= 0x80)
        {
            result.Add((byte)(value | 0x80));
            value >>= 7;
        }

        result.Add((byte)value);
        return [.. result];
    }
}
