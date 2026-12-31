using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>
/// Reads the headers of a volume of a RAR archive: the signature (after an SFX module), the main header, then the file,
/// service and end headers, decrypting them when the archive encrypts its headers. The data that follow a header are
/// skipped when the next header is read, unless they are read first.
/// </summary>
internal sealed class RarHeaderReader
{
    /// <summary>The largest SFX module before the signature that is searched.</summary>
    public const int MaxSfxSize = 1024 * 1024;

    private const int MaxRar5HeaderSize = 2 * 1024 * 1024;

    private const string MissingMainHeader = "The RAR archive has no main header.";

    private readonly RarInput _input;
    private readonly ArchiveReaderOptions _options;
    private readonly RarKeyStore _keys;
    private long _nextHeaderPosition;
    private byte[]? _rar5HeaderKey;
    private bool _rar4HeadersEncrypted;

    // Whether the password of the encrypted headers is known to be right: an invalid header is then a corrupted one
    private bool _passwordVerified;
    private bool _signatureRead;
    private bool _ended;
    private Exception? _error;

    public RarHeaderReader(RarInput input, ArchiveReaderOptions options, RarKeyStore keys)
    {
        _input = input;
        _options = options;
        _keys = keys;
    }

    public RarFormatVersion Format { get; private set; }

    public RarMainHeader MainHeader { get; private set; } = null!;

    public RarInput Input => _input;

    private bool HeadersEncrypted => _rar5HeaderKey is not null || _rar4HeadersEncrypted;

    /// <summary>Reads the signature and the main header of the volume.</summary>
    /// <exception cref="InvalidDataException">The stream is not a RAR archive.</exception>
    public void ReadSignatureAndMainHeader()
    {
        if (!_signatureRead)
        {
            _input.Fill(OldSignature.Length);
            CheckOldSignature();
            SetFormat(_input.FindSignature(MaxSfxSize));
        }

        while (!TrySetMainHeader(ReadNext()))
        {
        }
    }

    /// <summary>Reads the signature and the main header of the volume.</summary>
    /// <exception cref="InvalidDataException">The stream is not a RAR archive.</exception>
    public async ValueTask ReadSignatureAndMainHeaderAsync(CancellationToken cancellationToken)
    {
        if (!_signatureRead)
        {
            await _input.FillAsync(OldSignature.Length, cancellationToken).ConfigureAwait(false);
            CheckOldSignature();
            SetFormat(await _input.FindSignatureAsync(MaxSfxSize, cancellationToken).ConfigureAwait(false));
        }

        while (!TrySetMainHeader(await ReadNextAsync(cancellationToken).ConfigureAwait(false)))
        {
        }
    }

    /// <summary>Reads the next header, skipping the data of the previous one. Returns <see langword="null"/> at the end of the volume.</summary>
    public RarHeader? ReadNext()
    {
        if (_ended)
            return null;

        ThrowIfFailed();
        try
        {
            if (!_input.Skip(GetLengthToSkip()))
                return End();

            var required = 0;
            while (!TryGetHeaderLength(_input.Buffered, ref required))
            {
                if (!_input.Fill(required))
                    return EndOfInput();
            }

            return _input.Fill(required) ? ReadBufferedHeader(required) : EndOfInput();
        }
        catch (Exception ex) when (RarDecoding.IsFormatException(ex))
        {
            _error = ex;
            throw;
        }
    }

    /// <summary>Reads the next header, skipping the data of the previous one. Returns <see langword="null"/> at the end of the volume.</summary>
    public async ValueTask<RarHeader?> ReadNextAsync(CancellationToken cancellationToken)
    {
        if (_ended)
            return null;

        ThrowIfFailed();
        try
        {
            if (!await _input.SkipAsync(GetLengthToSkip(), cancellationToken).ConfigureAwait(false))
                return End();

            var required = 0;
            while (!TryGetHeaderLength(_input.Buffered, ref required))
            {
                if (!await _input.FillAsync(required, cancellationToken).ConfigureAwait(false))
                    return EndOfInput();
            }

            return await _input.FillAsync(required, cancellationToken).ConfigureAwait(false) ? ReadBufferedHeader(required) : EndOfInput();
        }
        catch (Exception ex) when (RarDecoding.IsFormatException(ex))
        {
            _error = ex;
            throw;
        }
    }

    /// <summary>Checks that the volume, whose main header is read, is the one that follows another volume.</summary>
    /// <param name="format">The format of the archive.</param>
    /// <param name="previous">The main header of the previous volume.</param>
    public void CheckIsNextVolume(RarFormatVersion format, RarMainHeader previous)
    {
        if (Format != format)
            throw new InvalidDataException("The volumes of the RAR archive have different formats.");

        if (!MainHeader.IsVolume || MainHeader.IsFirstVolume || (previous.VolumeNumber is { } number && MainHeader.VolumeNumber != number + 1))
            throw new InvalidDataException("A volume of the RAR archive is not the one that follows the previous volume.");
    }

    private static ReadOnlySpan<byte> OldSignature => "RE~^"u8;

    private void CheckOldSignature()
    {
        if (_input.Buffered.StartsWith(OldSignature))
            throw new NotSupportedException("The archives of RAR 1.4 and older are not supported.");
    }

    private void SetFormat(RarFormatVersion? format)
    {
        Format = format ?? throw new InvalidDataException("The data are not a RAR archive.");
        _nextHeaderPosition = _input.Position;
        _signatureRead = true;
    }

    private bool TrySetMainHeader(RarHeader? header)
    {
        if (header is RarMainHeader main)
        {
            MainHeader = main;
            return true;
        }

        if (header is not { Kind: RarHeaderKind.Other })
            throw new InvalidDataException(MissingMainHeader);

        return false;
    }

    private void ThrowIfFailed()
    {
        // A header that could not be read may have been read in part: the position of the next one is unknown
        if (_error is null)
            return;

        var message = "A previous header of the RAR archive could not be read. " + _error.Message;
        throw _error switch
        {
            NotSupportedException => new NotSupportedException(message, _error),
            ArchivePasswordException => new ArchivePasswordException(message, _error),
            _ => new InvalidDataException(message, _error),
        };
    }

    private long GetLengthToSkip()
    {
        var length = _nextHeaderPosition - _input.Position;
        if (length < 0)
            throw new InvalidOperationException("The data of the previous header were read too far.");

        return length;
    }

    private RarHeader? End()
    {
        _ended = true;
        return null;
    }

    private RarHeader? EndOfInput()
    {
        if (_input.Buffered.IsEmpty)
            return End();

        throw HeaderError("The RAR archive is truncated.");
    }

    private Exception HeaderError(string message)
    {
        return HeadersEncrypted && !_passwordVerified
            ? new ArchivePasswordException(message + " The password may be wrong.")
            : new InvalidDataException(message);
    }

    /// <summary>
    /// Gets the length of a header, with its encryption and its padding, from its first bytes. Returns <see langword="false"/>
    /// when more bytes are needed to know it: <paramref name="required"/> is then the number of bytes to buffer.
    /// </summary>
    private bool TryGetHeaderLength(ReadOnlySpan<byte> data, ref int required)
    {
        return (Format, HeadersEncrypted) switch
        {
            (RarFormatVersion.Rar5, false) => TryGetRar5HeaderLength(data, ref required),
            (RarFormatVersion.Rar5, true) => TryGetEncryptedRar5HeaderLength(data, ref required),
            (_, false) => TryGetRar4HeaderLength(data, ref required),
            (_, true) => TryGetEncryptedRar4HeaderLength(data, ref required),
        };
    }

    private RarHeader ReadBufferedHeader(int length)
    {
        var data = _input.Buffered[..length];
        var header = (Format, HeadersEncrypted) switch
        {
            (RarFormatVersion.Rar5, false) => ReadRar5Header(data),
            (RarFormatVersion.Rar5, true) => ReadEncryptedRar5Header(data),
            (_, false) => ReadRar4Header(data),
            (_, true) => ReadEncryptedRar4Header(data),
        };

        _input.Advance(length);
        header.DataOffset = _input.Position;
        if (header.DataSize < 0 || header.DataSize > long.MaxValue - header.DataOffset)
            throw new InvalidDataException("A header of the RAR archive has an invalid data size.");

        _nextHeaderPosition = header.DataOffset + header.DataSize;
        if (header is RarEndHeader)
        {
            _ended = true;
        }

        return header;
    }

    private static bool TryGetRar5HeaderLength(ReadOnlySpan<byte> data, ref int required)
    {
        // The CRC-32, then the size of the rest of the header, a variable-length integer
        ulong size = 0;
        for (var i = 0; i < 10; i++)
        {
            if (data.Length <= 4 + i)
            {
                required = 4 + i + 1;
                return false;
            }

            var value = data[4 + i];
            size |= (ulong)(value & 0x7F) << (7 * i);
            if ((value & 0x80) == 0)
            {
                if (size is 0 or > MaxRar5HeaderSize)
                    break;

                required = 4 + i + 1 + (int)size;
                return true;
            }
        }

        throw new InvalidDataException("A header of the RAR archive has an invalid size.");
    }

    private bool TryGetEncryptedRar5HeaderLength(ReadOnlySpan<byte> data, ref int required)
    {
        // The IV, then the encrypted header, padded to a multiple of the size of a block
        if (data.Length < 32)
        {
            required = 32;
            return false;
        }

        try
        {
            TryGetRar5HeaderLength(DecryptHeader(_rar5HeaderKey!, data[..16], data.Slice(16, 16)), ref required);
        }
        catch (InvalidDataException ex)
        {
            throw HeaderError(ex.Message);
        }

        required = 16 + AlignToBlock(required);
        return true;
    }

    private RarHeader ReadRar5Header(ReadOnlySpan<byte> data)
    {
        if (System.IO.Hashing.Crc32.HashToUInt32(data[4..]) != BinaryPrimitives.ReadUInt32LittleEndian(data))
            throw HeaderError("The CRC of a header of the RAR archive does not match.");

        var reader = new RarSpanReader(data[4..]);
        reader.ReadVInt();
        return ParseRar5Header(data[(4 + reader.Position)..]);
    }

    private RarHeader ReadEncryptedRar5Header(ReadOnlySpan<byte> data)
    {
        var header = DecryptHeader(_rar5HeaderKey!, data[..16], data[16..]);
        var length = 0;
        TryGetRar5HeaderLength(header, ref length);
        var result = ReadRar5Header(header.AsSpan(0, length));
        _passwordVerified = true;
        return result;
    }

    private static byte[] DecryptHeader(byte[] key, ReadOnlySpan<byte> iv, ReadOnlySpan<byte> data)
    {
        // AES is not available on the browser (WebAssembly)
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("The encrypted headers of RAR archives are not supported on the browser.");

        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(data, iv, PaddingMode.None);
    }

    private static int AlignToBlock(int length) => (length + 15) & ~15;

    private RarHeader ParseRar5Header(ReadOnlySpan<byte> header)
    {
        var reader = new RarSpanReader(header);
        var type = reader.ReadVInt();
        var flags = reader.ReadVInt();
        ulong extraSize = 0;
        ulong dataSize = 0;
        if ((flags & 0x1) != 0)
        {
            extraSize = reader.ReadVInt();
        }

        if ((flags & 0x2) != 0)
        {
            dataSize = reader.ReadVInt();
        }

        if (extraSize > (ulong)header.Length || dataSize > long.MaxValue)
            throw new InvalidDataException("A header of the RAR archive is invalid.");

        var extra = header[(header.Length - (int)extraSize)..];
        switch (type)
        {
            case 1:
                {
                    // The first volume has no number
                    var archiveFlags = reader.ReadVInt();
                    var volumeNumber = (archiveFlags & 0x2) != 0 ? reader.ReadVInt() : 0;
                    return new RarMainHeader
                    {
                        Kind = RarHeaderKind.Main,
                        IsVolume = (archiveFlags & 0x1) != 0,
                        IsSolid = (archiveFlags & 0x4) != 0,
                        IsFirstVolume = volumeNumber is 0,
                        VolumeNumber = volumeNumber,
                        NewVolumeNaming = true,
                        DataSize = (long)dataSize,
                    };
                }

            case 2:
            case 3:
                return ParseRar5File(ref reader, extra, flags, (long)dataSize, isService: type is 3);

            case 4:
                ParseRar5Encryption(ref reader);
                return new RarHeader { Kind = RarHeaderKind.Other, DataSize = (long)dataSize };

            case 5:
                {
                    var endFlags = reader.ReadVInt();
                    return new RarEndHeader { Kind = RarHeaderKind.End, HasNextVolume = (endFlags & 0x1) != 0 };
                }

            default:
                return new RarHeader { Kind = RarHeaderKind.Other, DataSize = (long)dataSize };
        }
    }

    private void ParseRar5Encryption(ref RarSpanReader reader)
    {
        var version = reader.ReadVInt();
        if (version is not 0)
            throw new NotSupportedException($"The encryption version {version} of the RAR archive is not supported.");

        var flags = reader.ReadVInt();
        var kdfCount = reader.ReadByte();
        var salt = reader.ReadBytes(16).ToArray();
        byte[]? check = null;
        if ((flags & 0x1) != 0)
        {
            check = reader.ReadBytes(12).ToArray();
        }

        if (_keys.Password is null)
            throw new ArchivePasswordException("The headers of the RAR archive are encrypted and no password is provided.");

        var key = _keys.GetRar5Key(salt, kdfCount);
        if (check is not null && RarKeyStore.IsPasswordCheckValid(check))
        {
            if (!check.AsSpan(0, 8).SequenceEqual(key.PasswordCheck))
                throw new ArchivePasswordException("The password of the RAR archive is wrong.");

            _passwordVerified = true;
        }

        _rar5HeaderKey = key.Key;
    }

    private static RarFileHeader ParseRar5File(ref RarSpanReader reader, ReadOnlySpan<byte> extra, ulong headerFlags, long dataSize, bool isService)
    {
        var fileFlags = reader.ReadVInt();
        var unpackedSize = reader.ReadVInt();
        var attributes = reader.ReadVInt();
        DateTimeOffset? lastWriteTime = null;
        if ((fileFlags & 0x2) != 0)
        {
            lastWriteTime = DateTimeOffset.FromUnixTimeSeconds(reader.ReadUInt32());
        }

        uint? crc = null;
        if ((fileFlags & 0x4) != 0)
        {
            crc = reader.ReadUInt32();
        }

        var compression = reader.ReadVInt();
        var hostOs = reader.ReadVInt();
        var nameLength = reader.ReadVInt();
        if (nameLength > (ulong)reader.Remaining)
            throw new InvalidDataException("A header of the RAR archive is invalid.");

        var name = DecodeUtf8(reader.ReadBytes((int)nameLength));
        var algorithm = (int)(compression & 0x3F);
        var dictionaryBits = (int)((compression >> 10) & 0x1F);
        var dictionarySize = 0x20000L << Math.Min(dictionaryBits, 31);
        if (algorithm is 1)
        {
            dictionarySize += dictionarySize / 32 * (long)((compression >> 15) & 0x1F);
        }

        var file = new RarFileHeader
        {
            Kind = isService ? RarHeaderKind.Service : RarHeaderKind.File,
            Format = RarFormatVersion.Rar5,
            DataSize = dataSize,
            SplitBefore = (headerFlags & 0x8) != 0,
            SplitAfter = (headerFlags & 0x10) != 0,
            IsDirectory = (fileFlags & 0x1) != 0,
            UnpackedSize = (fileFlags & 0x8) != 0 || unpackedSize > long.MaxValue ? -1 : (long)unpackedSize,
            Attributes = (uint)attributes,
            LastWriteTime = lastWriteTime,
            Crc32 = crc,
            IsSolid = (compression & 0x40) != 0,
            Method = (int)((compression >> 7) & 0x7),
            UnpackVersion = algorithm switch
            {
                0 => 50,
                1 when (compression & 0x100000) != 0 => 50,
                1 => 70,
                _ => 50 + (algorithm * 20),
            },
            DictionarySize = dictionarySize,
            HostOperatingSystem = hostOs switch
            {
                0 => RarHostOperatingSystem.Windows,
                1 => RarHostOperatingSystem.Unix,
                _ => RarHostOperatingSystem.Unknown,
            },
        };

        // The service headers are ignored, but the one of the comment
        if (!isService || name is "CMT")
        {
            ParseRar5Extra(extra, file);
        }

        if (file.HostOperatingSystem is RarHostOperatingSystem.Windows)
        {
            name = name.Replace('\\', '/');
        }

        if (file.FileVersion > 0)
        {
            name += ";" + file.FileVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        file.Name = name;
        return file;
    }

    /// <summary>
    /// Reads the extra records of a file header. As in unrar, a record whose size is invalid ends the extra area: RAR 5.21
    /// and earlier write a size that is 1 byte too small for the data of the service headers. A record that cannot be read
    /// is ignored, except the encryption record, without which the content cannot be decrypted.
    /// </summary>
    private static void ParseRar5Extra(ReadOnlySpan<byte> extra, RarFileHeader file)
    {
        var reader = new RarSpanReader(extra);
        while (reader.Remaining >= 2)
        {
            if (!reader.TryReadVInt(out var size) || size is 0 || size > (ulong)reader.Remaining)
                return;

            var record = new RarSpanReader(reader.ReadBytes((int)size));
            if (!record.TryReadVInt(out var type))
                return;

            if (type is 1)
            {
                ParseRar5EncryptionRecord(ref record, file);
                continue;
            }

            try
            {
                ParseRar5OptionalRecord(type, ref record, file);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    private static void ParseRar5EncryptionRecord(ref RarSpanReader record, RarFileHeader file)
    {
        file.IsEncrypted = true;
        var version = record.ReadVInt();
        if (version is not 0)
            return;

        var flags = record.ReadVInt();
        var kdfCount = record.ReadByte();
        var salt = record.ReadBytes(16).ToArray();
        var iv = record.ReadBytes(16).ToArray();
        byte[]? check = null;
        if ((flags & 0x1) != 0)
        {
            var value = record.ReadBytes(12);
            if (RarKeyStore.IsPasswordCheckValid(value))
            {
                check = value[..8].ToArray();
            }
        }

        file.Encryption = new RarEncryption { IsRar5 = true, Salt = salt, Iv = iv, KdfCount = kdfCount, PasswordCheck = check, UseMac = (flags & 0x2) != 0 };
    }

    private static void ParseRar5OptionalRecord(ulong type, ref RarSpanReader record, RarFileHeader file)
    {
        switch (type)
        {
            case 2:
                {
                    var hashType = record.ReadVInt();
                    if (hashType is 0)
                    {
                        file.Blake2 = record.ReadBytes(32).ToArray();
                    }

                    break;
                }

            case 3:
                ParseRar5Times(ref record, file);
                break;

            case 4:
                {
                    record.ReadVInt();
                    var version = record.ReadVInt();
                    file.FileVersion = version > long.MaxValue ? long.MaxValue : (long)version;
                    break;
                }

            case 5:
                {
                    var redirectionType = record.ReadVInt();
                    record.ReadVInt();
                    var nameLength = record.ReadVInt();
                    if (nameLength > (ulong)record.Remaining)
                        throw new InvalidDataException("A redirection record of the RAR archive is invalid.");

                    var target = DecodeUtf8(record.ReadBytes((int)nameLength));
                    if (redirectionType is >= 1 and <= 5)
                    {
                        file.RedirectionType = (RarRedirectionType)redirectionType;
                        file.RedirectionTarget = redirectionType is 1 ? target : target.Replace('\\', '/');
                    }

                    break;
                }
        }
    }

    private static void ParseRar5Times(ref RarSpanReader record, RarFileHeader file)
    {
        // The modification, creation and last access times, then the nanoseconds of the Unix times
        var flags = record.ReadVInt();
        var unix = (flags & 0x1) != 0;
        Span<long> times = stackalloc long[3];
        for (var i = 0; i < 3; i++)
        {
            if ((flags & (0x2u << i)) != 0)
            {
                times[i] = unix ? record.ReadUInt32() : (long)record.ReadUInt64();
            }
        }

        Span<uint> nanoseconds = stackalloc uint[3];
        nanoseconds.Clear();
        if (unix && (flags & 0x10) != 0)
        {
            for (var i = 0; i < 3; i++)
            {
                if ((flags & (0x2u << i)) != 0)
                {
                    nanoseconds[i] = record.ReadUInt32();
                }
            }
        }

        for (var i = 0; i < 3; i++)
        {
            if ((flags & (0x2u << i)) == 0)
                continue;

            var time = unix ? FromUnixTime(times[i], nanoseconds[i]) : FromFileTime(times[i]);
            switch (i)
            {
                case 0: file.LastWriteTime = time; break;
                case 1: file.CreationTime = time; break;
                default: file.LastAccessTime = time; break;
            }
        }
    }

    private static DateTimeOffset? FromUnixTime(long seconds, uint nanoseconds)
    {
        if (nanoseconds >= 1_000_000_000)
            return null;

        return DateTimeOffset.FromUnixTimeSeconds(seconds).AddTicks(nanoseconds / 100);
    }

    private static DateTimeOffset? FromFileTime(long fileTime)
    {
        if (fileTime < 0 || fileTime > DateTime.MaxValue.ToFileTimeUtc())
            return null;

        return new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime));
    }

    private static string DecodeUtf8(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);

    private static bool TryGetRar4HeaderLength(ReadOnlySpan<byte> data, ref int required)
    {
        if (data.Length < 7)
        {
            required = 7;
            return false;
        }

        required = BinaryPrimitives.ReadUInt16LittleEndian(data[5..]);
        if (required < 7)
            throw new InvalidDataException("A header of the RAR archive has an invalid size.");

        return true;
    }

    private bool TryGetEncryptedRar4HeaderLength(ReadOnlySpan<byte> data, ref int required)
    {
        // The salt, then the encrypted header, padded to a multiple of the size of a block
        if (data.Length < 24)
        {
            required = 24;
            return false;
        }

        var (key, iv) = _keys.GetRar3Key(data[..8]);
        try
        {
            TryGetRar4HeaderLength(DecryptHeader(key, iv, data.Slice(8, 16)), ref required);
        }
        catch (InvalidDataException ex)
        {
            throw HeaderError(ex.Message);
        }

        required = 8 + AlignToBlock(required);
        return true;
    }

    private RarHeader ReadEncryptedRar4Header(ReadOnlySpan<byte> data)
    {
        var (key, iv) = _keys.GetRar3Key(data[..8]);
        var header = DecryptHeader(key, iv, data[8..]);
        return ReadRar4Header(header.AsSpan(0, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(5))));
    }

    /// <summary>Checks the CRC of a header, and throws when it does not match.</summary>
    private void CheckRar4Crc(ReadOnlySpan<byte> header, byte type, ushort flags)
    {
        var expected = BinaryPrimitives.ReadUInt16LittleEndian(header);
        if (ComputeCrc(header[2..GetRar4CrcLength(header, type, flags)]) == expected)
        {
            _passwordVerified = HeadersEncrypted;
            return;
        }

        // The main header of the old archives may have a CRC of its fixed part only
        if (type is 0x73 && header.Length >= 13 && ComputeCrc(header[2..13]) == expected)
            return;

        // RAR does not write the CRC of the old authenticity and signature headers, and the CRC of the old header of the
        // Unix owner covers bytes that follow the header. The CRC of the old headers of the files of Mac OS is wrong in many
        // archives. These headers have nothing to extract, and unrar extracts the files of these archives. With a password that
        // is not verified yet, such a type is more likely the result of a wrong password.
        if (!HeadersEncrypted || _passwordVerified)
        {
            if (type is 0x76 or 0x79)
                return;

            if (type is 0x77 && header.Length >= 13 && BinaryPrimitives.ReadUInt16LittleEndian(header[11..]) is >= 0x100 and <= 0x105)
                return;
        }

        throw HeaderError("The CRC of a header of the RAR archive does not match.");

        static ushort ComputeCrc(ReadOnlySpan<byte> data) => (ushort)System.IO.Hashing.Crc32.HashToUInt32(data);
    }

    private RarHeader ReadRar4Header(ReadOnlySpan<byte> header)
    {
        var type = header[2];
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(header[3..]);
        CheckRar4Crc(header, type, flags);

        var reader = new RarSpanReader(header[7..]);
        switch (type)
        {
            case 0x73:
                {
                    var main = new RarMainHeader
                    {
                        Kind = RarHeaderKind.Main,
                        IsVolume = (flags & 0x0001) != 0,
                        IsSolid = (flags & 0x0008) != 0,
                        NewVolumeNaming = (flags & 0x0010) != 0,
                        IsFirstVolume = (flags & 0x0100) != 0 || (flags & 0x0001) == 0,
                        HeadersEncrypted = (flags & 0x0080) != 0,
                    };

                    if ((flags & 0x0002) != 0 && header.Length > 13)
                    {
                        main.OldComment = ReadOldComment(header[13..]);
                    }

                    if (main.HeadersEncrypted)
                    {
                        if (_keys.Password is null)
                            throw new ArchivePasswordException("The headers of the RAR archive are encrypted and no password is provided.");

                        _rar4HeadersEncrypted = true;
                    }

                    return main;
                }

            case 0x74:
            case 0x7A:
                return ParseRar4File(header, flags, isService: type is 0x7A);

            case 0x7B:
                {
                    // The CRC of the archive, then the number of the volume, are optional
                    int? volumeNumber = null;
                    if ((flags & 0x0008) != 0)
                    {
                        if ((flags & 0x0002) != 0 && reader.Remaining >= 6)
                        {
                            reader.ReadUInt32();
                        }

                        if (reader.Remaining >= 2)
                        {
                            volumeNumber = reader.ReadUInt16();
                        }
                    }

                    return new RarEndHeader { Kind = RarHeaderKind.End, HasNextVolume = (flags & 0x0001) != 0, VolumeNumber = volumeNumber };
                }

            default:
                {
                    long dataSize = 0;
                    if ((flags & 0x8000) != 0)
                    {
                        dataSize = reader.ReadUInt32();
                    }

                    return new RarHeader { Kind = RarHeaderKind.Other, DataSize = dataSize };
                }
        }
    }

    /// <summary>Gets the length of the part of a header its CRC covers: the file headers of RAR 1.5-2.x exclude the comment they contain, and the comment headers exclude their text.</summary>
    private static int GetRar4CrcLength(ReadOnlySpan<byte> header, byte type, ushort flags)
    {
        if (type is 0x74 && (flags & 0x0008) != 0 && header.Length >= 32)
        {
            var length = 32 + BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) + ((flags & 0x0100) != 0 ? 8 : 0);
            return Math.Min(length, header.Length);
        }

        if (type is 0x75)
            return Math.Min(13, header.Length);

        return header.Length;
    }

    private RarFileHeader ParseRar4File(ReadOnlySpan<byte> header, ushort flags, bool isService)
    {
        var reader = new RarSpanReader(header[7..]);
        long packedSize = reader.ReadUInt32();
        long unpackedSize = reader.ReadUInt32();
        var hostOs = reader.ReadByte();
        var crc = reader.ReadUInt32();
        var dosTime = reader.ReadUInt32();
        var unpackVersion = reader.ReadByte();
        var method = reader.ReadByte();
        var nameSize = reader.ReadUInt16();
        var attributes = reader.ReadUInt32();
        var unknownSize = unpackedSize == 0xFFFFFFFF;
        if ((flags & 0x0100) != 0)
        {
            var highPacked = reader.ReadUInt32();
            var highUnpacked = reader.ReadUInt32();
            packedSize |= (long)highPacked << 32;
            unknownSize &= highUnpacked == 0xFFFFFFFF;
            unpackedSize |= (long)highUnpacked << 32;
        }

        if (unpackedSize < 0 && !unknownSize)
            throw new InvalidDataException("A header of the RAR archive has an invalid size.");

        var nameBytes = reader.ReadBytes(nameSize);
        byte[]? salt = null;
        if ((flags & 0x0400) != 0)
        {
            salt = reader.ReadBytes(8).ToArray();
        }

        var lastWriteTime = FromDosTime(dosTime);
        DateTimeOffset? creationTime = null;
        DateTimeOffset? lastAccessTime = null;
        if ((flags & 0x1000) != 0 && reader.Remaining >= 2)
        {
            var timeFlags = reader.ReadUInt16();
            for (var i = 0; i < 4; i++)
            {
                var mode = (timeFlags >> ((3 - i) * 4)) & 0xF;
                if ((mode & 8) == 0)
                    continue;

                var time = i is 0 ? lastWriteTime : FromDosTime(reader.ReadUInt32());
                var count = mode & 3;
                var remainder = 0;
                for (var j = 0; j < count; j++)
                {
                    remainder |= reader.ReadByte() << ((j + 3 - count) * 8);
                }

                if (time is { } value)
                {
                    value = value.AddTicks(remainder);
                    if ((mode & 4) != 0)
                    {
                        value = value.AddSeconds(1);
                    }

                    time = value;
                }

                switch (i)
                {
                    case 0: lastWriteTime = time; break;
                    case 1: creationTime = time; break;
                    case 2: lastAccessTime = time; break;
                }
            }
        }

        var hostOperatingSystem = hostOs switch
        {
            0 => RarHostOperatingSystem.MSDos,
            1 => RarHostOperatingSystem.OS2,
            2 => RarHostOperatingSystem.Windows,
            3 => RarHostOperatingSystem.Unix,
            4 => RarHostOperatingSystem.MacOS,
            5 => RarHostOperatingSystem.BeOS,
            _ => RarHostOperatingSystem.Unknown,
        };

        var isDirectory = (flags & 0x00E0) == 0x00E0;
        var file = new RarFileHeader
        {
            Kind = isService ? RarHeaderKind.Service : RarHeaderKind.File,
            Format = RarFormatVersion.Rar4,
            Name = DecodeRar4Name(nameBytes, (flags & 0x0200) != 0, isService),
            DataSize = packedSize,
            UnpackedSize = unknownSize ? -1 : unpackedSize,
            SplitBefore = (flags & 0x0001) != 0,
            SplitAfter = (flags & 0x0002) != 0,
            IsEncrypted = (flags & 0x0004) != 0,
            IsSolid = (flags & 0x0010) != 0,
            IsDirectory = isDirectory || (hostOperatingSystem is RarHostOperatingSystem.Unix ? (attributes & 0xF000) == 0x4000 : (attributes & 0x10) != 0),
            DictionarySize = isDirectory ? 0 : 0x10000L << ((flags >> 5) & 7),
            HostOperatingSystem = hostOperatingSystem,
            Attributes = attributes,
            Crc32 = crc,
            LastWriteTime = lastWriteTime,
            CreationTime = creationTime,
            LastAccessTime = lastAccessTime,
            UnpackVersion = unpackVersion,
            Method = method is >= 0x30 and <= 0x35 ? method - 0x30 : method,
        };

        if (file.IsEncrypted)
        {
            file.Encryption = new RarEncryption { IsRar5 = false, Salt = salt ?? [] };
        }

        return file;
    }

    private string DecodeRar4Name(ReadOnlySpan<byte> bytes, bool unicode, bool isService)
    {
        string name;
        if (unicode)
        {
            var zero = bytes.IndexOf((byte)0);
            name = zero < 0 ? Encoding.UTF8.GetString(bytes) : RarUnicodeName.Decode(bytes[..zero], bytes[(zero + 1)..]) ?? DecodeOem(bytes[..zero]);
        }
        else
        {
            name = isService ? Encoding.Latin1.GetString(bytes) : DecodeOem(bytes);
        }

        return name.Replace('\\', '/');
    }

    private string DecodeOem(ReadOnlySpan<byte> bytes)
    {
        if (_options.EntryNameEncoding is { } encoding)
            return encoding.GetString(bytes);

        return System.Text.Unicode.Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : Encoding.Latin1.GetString(bytes);
    }

    private static DateTimeOffset? FromDosTime(uint value)
    {
        var second = (int)(value & 0x1F) * 2;
        var minute = (int)(value >> 5) & 0x3F;
        var hour = (int)(value >> 11) & 0x1F;
        var day = (int)(value >> 16) & 0x1F;
        var month = (int)(value >> 21) & 0xF;
        var year = (int)(value >> 25) + 1980;
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59)
            return null;

        // The times of RAR 1.5-4.x are local times
        var time = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        return new DateTimeOffset(time, TimeZoneInfo.Local.GetUtcOffset(time));
    }

    /// <summary>Decodes the comment of RAR 2.x stored in the main header (a comment block), or returns <see langword="null"/>.</summary>
    private string? ReadOldComment(ReadOnlySpan<byte> block)
    {
        // HEAD_CRC, HEAD_TYPE (0x75), HEAD_FLAGS, HEAD_SIZE, UNP_SIZE, UNP_VER, METHOD, COMM_CRC
        if (block.Length < 13 || block[2] is not 0x75)
            return null;

        var headSize = BinaryPrimitives.ReadUInt16LittleEndian(block[5..]);
        if (headSize < 13 || headSize > block.Length)
            return null;

        var unpackedSize = BinaryPrimitives.ReadUInt16LittleEndian(block[7..]);
        var version = block[9];
        var method = block[10];
        var crc = BinaryPrimitives.ReadUInt16LittleEndian(block[11..]);
        var data = block[13..headSize].ToArray();
        try
        {
            byte[] content;
            if (method is 0x30)
            {
                content = data.AsSpan(0, Math.Min(data.Length, (int)unpackedSize)).ToArray();
            }
            else
            {
                content = RarDecoding.Unpack(data, version, unpackedSize, 0x10000, maxMemoryUsage: 16 * 1024 * 1024);
            }

            if ((ushort)System.IO.Hashing.Crc32.HashToUInt32(content) != crc)
                return null;

            return DecodeOem(content);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}
