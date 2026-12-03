using System.Buffers.Binary;

namespace Meziantou.Framework.Tds.Protocol;

internal static class TdsLoginParser
{
    // The fixed part of LOGIN7 ends with ibChangePassword, cchChangePassword and cbSSPILong since TDS 7.2
    private const int FixedLength = 94;
    private const int Tds71FixedLength = 86;
    private const int TdsVersionOffset = 4;
    private const int PacketSizeOffset = 8;
    private const int OptionFlags2Offset = 25;
    private const byte IntegratedSecurityFlag = 0x80;
    private const int OptionFlags3Offset = 27;
    private const byte ExtensionFlag = 0x10; // fExtension
    private const int ExtensionOffset = 56; // ibExtension, cbExtension

    // FEATUREEXT (MS-TDS 2.2.6.4)
    private const byte FeatureJsonSupport = 0x0D;
    private const byte FeatureTerminator = 0xFF;

    public static TdsLoginRequest Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < Tds71FixedLength)
        {
            throw new InvalidDataException("Invalid LOGIN7 payload.");
        }

        var tdsVersion = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(TdsVersionOffset, 4));
        if (tdsVersion >= TdsClientProtocol.Tds72 && payload.Length < FixedLength)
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
            TdsVersion = tdsVersion,
            PacketSize = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(PacketSizeOffset, 4)),
            IsIntegratedSecurity = (payload[OptionFlags2Offset] & IntegratedSecurityFlag) != 0,
            JsonSupportVersion = ReadJsonSupportVersion(payload),
        };
    }

    /// <summary>
    /// Reads the version of JSONSUPPORT in the FEATUREEXT block, or 0 when the client does not ask for it. With fExtension,
    /// ibExtension points to a DWORD that holds the offset of the block: a list of FeatureId (BYTE), FeatureDataLen (DWORD)
    /// and FeatureData, ended by 0xFF. A malformed block is ignored from the first feature that does not fit.
    /// </summary>
    private static byte ReadJsonSupportVersion(ReadOnlySpan<byte> payload)
    {
        if ((payload[OptionFlags3Offset] & ExtensionFlag) == 0)
        {
            return 0;
        }

        var extensionOffset = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(ExtensionOffset, 2));
        var extensionLength = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(ExtensionOffset + 2, 2));
        if (extensionLength < 4 || extensionOffset > payload.Length - 4)
        {
            return 0;
        }

        var featureOffset = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(extensionOffset, 4));
        if (featureOffset >= (uint)payload.Length)
        {
            return 0;
        }

        var features = payload[(int)featureOffset..];
        while (features.Length >= 5 && features[0] is not FeatureTerminator)
        {
            var featureId = features[0];
            var dataLength = BinaryPrimitives.ReadUInt32LittleEndian(features.Slice(1, 4));
            features = features[5..];
            if (dataLength > (uint)features.Length)
            {
                return 0;
            }

            var data = features[..(int)dataLength];
            if (featureId is FeatureJsonSupport)
            {
                return data.IsEmpty ? (byte)0 : data[0];
            }

            features = features[(int)dataLength..];
        }

        return 0;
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
        if (length == ushort.MaxValue && payload.Length >= FixedLength)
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
