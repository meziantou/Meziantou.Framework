using System.Buffers.Binary;
using System.IO.Hashing;
using System.Security.Cryptography;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>The constants and the helpers of the XZ format (https://tukaani.org/xz/xz-file-format.txt).</summary>
internal static class XzFormat
{
    public const int StreamHeaderSize = 12;
    public const int StreamFooterSize = 12;

    /// <summary>The maximum number of filters of a block, including LZMA2.</summary>
    public const int MaxFilterCount = 4;
    public const ulong FilterDelta = 0x03;
    public const ulong FilterX86 = 0x04;
    public const ulong FilterPowerPC = 0x05;
    public const ulong FilterIA64 = 0x06;
    public const ulong FilterArm = 0x07;
    public const ulong FilterArmThumb = 0x08;
    public const ulong FilterSparc = 0x09;
    public const ulong FilterArm64 = 0x0A;
    public const ulong FilterRiscV = 0x0B;
    public const ulong FilterLzma2 = 0x21;

    /// <summary>Gets the magic bytes of the stream header.</summary>
    public static ReadOnlySpan<byte> HeaderMagic => [0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0x00];

    /// <summary>Gets the magic bytes of the stream footer.</summary>
    public static ReadOnlySpan<byte> FooterMagic => [(byte)'Y', (byte)'Z'];

    /// <summary>Gets the size of the check of a check type (0 to 15).</summary>
    public static int GetCheckSize(int checkType) => checkType switch
    {
        0 => 0,
        <= 3 => 4,
        <= 6 => 8,
        <= 9 => 16,
        <= 12 => 32,
        _ => 64,
    };

    /// <summary>Writes a variable-length integer (7 bits per byte, little-endian).</summary>
    public static int WriteVarInt(Span<byte> destination, ulong value)
    {
        var i = 0;
        while (value >= 0x80)
        {
            destination[i++] = (byte)(value | 0x80);
            value >>= 7;
        }

        destination[i++] = (byte)value;
        return i;
    }

    /// <summary>Reads a variable-length integer of at most 9 bytes, or throws an <see cref="InvalidDataException"/>.</summary>
    public static ulong ReadVarInt(ReadOnlySpan<byte> source, ref int position)
    {
        ulong value = 0;
        for (var i = 0; i < 9; i++)
        {
            if (position >= source.Length)
                throw new InvalidDataException("The XZ data is corrupt: a number is truncated.");

            var b = source[position++];
            value |= (ulong)(b & 0x7F) << (7 * i);
            if ((b & 0x80) == 0)
            {
                if (b == 0 && i > 0)
                    throw new InvalidDataException("The XZ data is corrupt: a number is not in its shortest form.");

                return value;
            }
        }

        throw new InvalidDataException("The XZ data is corrupt: a number is too large.");
    }

    /// <summary>Verifies a stream header, and returns its check type.</summary>
    /// <exception cref="InvalidDataException">The header is corrupt.</exception>
    /// <exception cref="NotSupportedException">The header uses unsupported options.</exception>
    public static int ParseStreamHeader(ReadOnlySpan<byte> header)
    {
        if (!header.StartsWith(HeaderMagic))
            throw new InvalidDataException("The data is not in the XZ format.");

        if (Crc32.HashToUInt32(header.Slice(6, 2)) != BinaryPrimitives.ReadUInt32LittleEndian(header[8..]))
            throw new InvalidDataException("The XZ data is corrupt: the CRC32 of the stream header does not match.");

        if (header[6] != 0 || (header[7] & 0xF0) != 0)
            throw new NotSupportedException("The XZ stream uses unsupported options.");

        return header[7];
    }

    /// <summary>Verifies a stream footer, and returns the size of the index before it.</summary>
    /// <exception cref="InvalidDataException">The footer is corrupt.</exception>
    public static long ParseStreamFooter(ReadOnlySpan<byte> footer, out int checkType)
    {
        if (!footer.EndsWith(FooterMagic))
            throw new InvalidDataException("The XZ data is corrupt: the stream footer is invalid.");

        if (Crc32.HashToUInt32(footer.Slice(4, 6)) != BinaryPrimitives.ReadUInt32LittleEndian(footer))
            throw new InvalidDataException("The XZ data is corrupt: the CRC32 of the stream footer does not match.");

        // The flags are the ones of the stream header, whose unsupported values are rejected
        checkType = footer[8] != 0 ? -1 : footer[9];
        return ((long)BinaryPrimitives.ReadUInt32LittleEndian(footer[4..]) + 1) * 4;
    }

    /// <summary>Creates the exception to throw when the check of a stream must be verified and is not supported.</summary>
    public static NotSupportedException UnsupportedCheck(int checkType) => new($"The integrity check of the XZ data (type {checkType}) is not supported.");

    /// <summary>Computes the check of the data of a block.</summary>
    internal sealed class Check : IDisposable
    {
        private readonly int _type;
        private readonly Crc32? _crc32;
        private readonly Crc64? _crc64;
        private readonly IncrementalHash? _sha256;

        public Check(int type)
        {
            _type = type;
            switch (type)
            {
                case 1:
                    _crc32 = new Crc32();
                    break;
                case 4:
                    _crc64 = Crc64Xz.Create();
                    break;
                case 10:
                    _sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    break;
            }
        }

        /// <summary>Gets a value indicating whether the check type is supported (otherwise, the check is skipped).</summary>
        public bool IsSupported => IsTypeSupported(_type);

        public int Size => GetCheckSize(_type);

        /// <summary>Gets a value indicating whether the checks of a type can be verified.</summary>
        public static bool IsTypeSupported(int type) => type is 0 or 1 or 4 or 10;

        public void Append(ReadOnlySpan<byte> data)
        {
            _crc32?.Append(data);
            _crc64?.Append(data);
            _sha256?.AppendData(data);
        }

        /// <summary>Writes the check of the data, and resets it for the next block.</summary>
        public void GetValueAndReset(Span<byte> destination)
        {
            if (_crc32 is not null)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(destination, _crc32.GetCurrentHashAsUInt32());
                _crc32.Reset();
            }
            else if (_crc64 is not null)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(destination, _crc64.GetCurrentHashAsUInt64());
                _crc64.Reset();
            }
            else if (_sha256 is not null)
            {
                _sha256.GetHashAndReset(destination);
            }
        }

        public void Dispose() => _sha256?.Dispose();
    }
}
