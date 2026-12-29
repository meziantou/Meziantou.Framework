using System.Buffers.Binary;
using System.IO.Hashing;
using Meziantou.Framework.Compression.Internals.Deflate64;

namespace Meziantou.Framework.Compression.Internals.GZip;

/// <summary>
/// Decodes gzip data (RFC 1952): one or more members, whose headers, CRC-32 and lengths are checked. Unlike
/// <see cref="System.IO.Compression.GZipStream"/>, which returns the end of the stream when its input ends too early, data that
/// are truncated anywhere throw an <see cref="InvalidDataException"/>. As with gzip, the data after the last member are ignored
/// when they do not start with the signature of a member.
/// </summary>
internal sealed class GZipDecoderStream : Deflate64DecoderStream
{
    private const byte Signature1 = 0x1F;
    private const byte Signature2 = 0x8B;
    private const byte DeflateMethod = 8;
    private const int FixedHeaderLength = 10;
    private const int FooterLength = 8;

    private readonly Crc32 _headerCrc = new();
    private readonly Crc32 _contentCrc = new();

    // The length of the content, modulo 2^32
    private uint _contentLength;
    private HeaderFlags _flags;
    private int _extraRemaining;
    private bool _isFirstMember = true;
    private MemberState _memberState;

    public GZipDecoderStream(Stream input, bool leaveOpen)
        : base(input, deflate64: false, leaveOpen)
    {
    }

    // The parts of a member, in their order. The optional fields of the header are skipped when their flag is not set
    private enum MemberState
    {
        FixedHeader,
        ExtraLength,
        Extra,
        Name,
        Comment,
        HeaderCrc,
        Content,
        Footer,
        Ended,
    }

    [Flags]
    private enum HeaderFlags : byte
    {
        None = 0,
        Text = 1,
        HeaderCrc = 2,
        Extra = 4,
        Name = 8,
        Comment = 16,
        Reserved = 0xE0,
    }

    private ReadOnlySpan<byte> AvailableInput => Input.Buffer.AsSpan(Input.Position, Input.End - Input.Position);

    protected override bool TryDecode(Span<byte> buffer, out int written)
    {
        written = 0;
        while (_memberState is not MemberState.Ended)
        {
            if (_memberState is MemberState.Content)
            {
                if (!base.TryDecode(buffer, out written))
                    return false;

                if (written > 0)
                {
                    _contentCrc.Append(buffer[..written]);
                    _contentLength += (uint)written;
                    return true;
                }

                _memberState = MemberState.Footer;
            }

            var completed = _memberState switch
            {
                MemberState.FixedHeader => TryReadFixedHeader(),
                MemberState.ExtraLength => TryReadExtraLength(),
                MemberState.Extra => TrySkipExtra(),
                MemberState.Name => TrySkipText(HeaderFlags.Name, MemberState.Comment),
                MemberState.Comment => TrySkipText(HeaderFlags.Comment, MemberState.HeaderCrc),
                MemberState.HeaderCrc => TryReadHeaderCrc(),
                _ => TryReadFooter(),
            };

            if (!completed)
                return Input.IsEndOfStream ? throw new InvalidDataException("The gzip data are truncated.") : false;
        }

        return true;
    }

    /// <summary>Reads the start of a member, or finds that the data have no other member.</summary>
    private bool TryReadFixedHeader()
    {
        var data = AvailableInput;
        if (!IsSignature(data))
        {
            if (_isFirstMember)
                throw new InvalidDataException("The data do not start with the header of a gzip member.");

            _memberState = MemberState.Ended;
            return true;
        }

        if (data.IsEmpty && Input.IsEndOfStream && !_isFirstMember)
        {
            _memberState = MemberState.Ended;
            return true;
        }

        if (data.Length < FixedHeaderLength)
            return false;

        if (data[2] is not DeflateMethod)
            throw new InvalidDataException("The gzip data use an unknown compression method.");

        _flags = (HeaderFlags)data[3];
        if ((_flags & HeaderFlags.Reserved) is not HeaderFlags.None)
            throw new InvalidDataException("The header of a gzip member has unknown flags.");

        _isFirstMember = false;
        ConsumeHeader(FixedHeaderLength);
        _memberState = MemberState.ExtraLength;
        return true;
    }

    /// <summary>Gets a value indicating whether the data are the signature of a member, or its start when they are shorter.</summary>
    private static bool IsSignature(ReadOnlySpan<byte> data)
    {
        return (data.Length < 1 || data[0] is Signature1) && (data.Length < 2 || data[1] is Signature2);
    }

    private bool TryReadExtraLength()
    {
        _extraRemaining = 0;
        if ((_flags & HeaderFlags.Extra) is not HeaderFlags.None)
        {
            if (AvailableInput.Length < sizeof(ushort))
                return false;

            _extraRemaining = BinaryPrimitives.ReadUInt16LittleEndian(AvailableInput);
            ConsumeHeader(sizeof(ushort));
        }

        _memberState = MemberState.Extra;
        return true;
    }

    private bool TrySkipExtra()
    {
        var length = Math.Min(_extraRemaining, AvailableInput.Length);
        ConsumeHeader(length);
        _extraRemaining -= length;
        if (_extraRemaining > 0)
            return false;

        _memberState = MemberState.Name;
        return true;
    }

    /// <summary>Skips a text that ends with a zero, whose length is not limited.</summary>
    private bool TrySkipText(HeaderFlags flag, MemberState nextState)
    {
        if ((_flags & flag) is not HeaderFlags.None)
        {
            var data = AvailableInput;
            var end = data.IndexOf((byte)0);
            ConsumeHeader(end < 0 ? data.Length : end + 1);
            if (end < 0)
                return false;
        }

        _memberState = nextState;
        return true;
    }

    private bool TryReadHeaderCrc()
    {
        if ((_flags & HeaderFlags.HeaderCrc) is not HeaderFlags.None)
        {
            if (AvailableInput.Length < sizeof(ushort))
                return false;

            if (BinaryPrimitives.ReadUInt16LittleEndian(AvailableInput) != (ushort)_headerCrc.GetCurrentHashAsUInt32())
                throw new InvalidDataException("The CRC of the header of a gzip member is incorrect.");

            Input.Position += sizeof(ushort);
        }

        _headerCrc.Reset();
        _memberState = MemberState.Content;
        return true;
    }

    private bool TryReadFooter()
    {
        var data = AvailableInput;
        if (data.Length < FooterLength)
            return false;

        if (BinaryPrimitives.ReadUInt32LittleEndian(data) != _contentCrc.GetCurrentHashAsUInt32())
            throw new InvalidDataException("The CRC of the content of a gzip member is incorrect.");

        if (BinaryPrimitives.ReadUInt32LittleEndian(data[sizeof(uint)..]) != _contentLength)
            throw new InvalidDataException("The length of the content of a gzip member is incorrect.");

        Input.Position += FooterLength;
        _contentCrc.Reset();
        _contentLength = 0;
        RestartDecoder();
        _memberState = MemberState.FixedHeader;
        return true;
    }

    private void ConsumeHeader(int length)
    {
        // Only a header that has a CRC needs the one of its bytes
        if ((_flags & HeaderFlags.HeaderCrc) is not HeaderFlags.None)
        {
            _headerCrc.Append(AvailableInput[..length]);
        }

        Input.Position += length;
    }
}
