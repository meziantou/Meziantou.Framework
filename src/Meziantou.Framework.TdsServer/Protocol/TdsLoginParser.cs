using System.Buffers.Binary;

namespace Meziantou.Framework.Tds.Protocol;

internal static class TdsLoginParser
{
    private const int FixedLength = 94;
    private const int PacketSizeOffset = 8;
    private const int OptionFlags2Offset = 25;
    private const byte IntegratedSecurityFlag = 0x80;

    public static TdsLoginRequest Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < FixedLength)
        {
            throw new InvalidDataException("Invalid LOGIN7 payload.");
        }

        var userName = ReadUnicodeString(payload, 40);
        var password = ReadPassword(payload, 44);
        var applicationName = ReadUnicodeString(payload, 48);
        var database = ReadUnicodeString(payload, 68);
        var sspi = ReadSspi(payload);

        return new TdsLoginRequest
        {
            UserName = userName,
            Password = password,
            ApplicationName = applicationName,
            Database = database,
            Sspi = sspi,
            PacketSize = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(PacketSizeOffset, 4)),
            IsIntegratedSecurity = (payload[OptionFlags2Offset] & IntegratedSecurityFlag) != 0,
        };
    }

    private static string? ReadUnicodeString(ReadOnlySpan<byte> payload, int offsetIndex)
    {
        if (offsetIndex + 4 > payload.Length)
        {
            return null;
        }

        var offset = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offsetIndex, 2));
        var charLength = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offsetIndex + 2, 2));
        var byteLength = checked(charLength * 2);
        if (offset + byteLength > payload.Length || byteLength == 0)
        {
            return null;
        }

        return Encoding.Unicode.GetString(payload.Slice(offset, byteLength));
    }

    private static string? ReadPassword(ReadOnlySpan<byte> payload, int offsetIndex)
    {
        if (offsetIndex + 4 > payload.Length)
        {
            return null;
        }

        var offset = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offsetIndex, 2));
        var charLength = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offsetIndex + 2, 2));
        var byteLength = checked(charLength * 2);
        if (offset + byteLength > payload.Length || byteLength == 0)
        {
            return null;
        }

        // LOGIN7 obfuscates the password by swapping the nibbles of every byte and then XOR-ing with 0xA5, so
        // decoding has to undo those steps in the opposite order.
        var encoded = payload.Slice(offset, byteLength);
        var decoded = new byte[byteLength];
        for (var i = 0; i < encoded.Length; i++)
        {
            var value = (byte)(encoded[i] ^ 0xA5);
            decoded[i] = (byte)(((value & 0x0F) << 4) | ((value & 0xF0) >> 4));
        }

        return Encoding.Unicode.GetString(decoded);
    }

    private static byte[] ReadSspi(ReadOnlySpan<byte> payload)
    {
        if (78 + 4 > payload.Length)
        {
            return [];
        }

        var offset = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(78, 2));
        int length = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(80, 2));
        if (length == ushort.MaxValue)
        {
            // A token of 64 KiB or more stores its length in cbSSPILong, at the end of the fixed part.
            var longLength = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(90, 4));
            if (longLength > int.MaxValue)
            {
                return [];
            }

            length = (int)longLength;
        }

        if (length == 0)
        {
            return [];
        }

        // cbSSPILong can be close to int.MaxValue, so compare without adding to the offset to avoid an overflow
        if (offset > payload.Length || length > payload.Length - offset)
        {
            return [];
        }

        return payload.Slice(offset, length).ToArray();
    }
}
