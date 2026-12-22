// The lzip format (https://www.nongnu.org/lzip/manual/lzip_manual.html#File-format).
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Hashing;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>Encodes lzip data: members of at most <c>memberSize</c> bytes of data (0 for a single member).</summary>
internal sealed class LZipWriter : CodecEncoderStream
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The stream does not own it")]
    private readonly Stream _output;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Abort disposes it")]
    private readonly LzmaEncoderStream _encoder;
    private readonly long _memberSize;
    private readonly byte _dictionaryByte;
    private readonly Crc32 _crc = new();
    private long _dataSize;
    private bool _isMemberStarted;
    private bool _wroteMember;
    private bool _disposed;

    public LZipWriter(Stream output, LzmaEncoderSettings settings, long memberSize)
    {
        _output = output;
        _encoder = new LzmaEncoderStream(output, settings, writeEndMarker: true, leaveOpen: true);
        _memberSize = memberSize;
        _dictionaryByte = LZipReader.EncodeDictionarySize(settings.DictionarySize);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (!buffer.IsEmpty)
        {
            if (!_isMemberStarted)
            {
                StartMember();
            }

            var count = buffer.Length;
            if (_memberSize > 0)
            {
                count = (int)Math.Min(count, _memberSize - _dataSize);
            }

            _encoder.Write(buffer[..count]);
            _crc.Append(buffer[..count]);
            _dataSize += count;
            buffer = buffer[count..];
            if (_memberSize > 0 && _dataSize == _memberSize)
            {
                EndMember();
            }
        }
    }

    private void StartMember()
    {
        Span<byte> header = stackalloc byte[LZipReader.HeaderSize];
        LZipReader.Magic.CopyTo(header);
        header[4] = 1;
        header[5] = _dictionaryByte;
        _output.Write(header);
        if (_wroteMember)
        {
            _encoder.Reset();
        }

        _crc.Reset();
        _dataSize = 0;
        _isMemberStarted = true;
        _wroteMember = true;
    }

    private void EndMember()
    {
        _encoder.EndStream();
        _isMemberStarted = false;
        Span<byte> trailer = stackalloc byte[LZipReader.TrailerSize];
        BinaryPrimitives.WriteUInt32LittleEndian(trailer, _crc.GetCurrentHashAsUInt32());
        BinaryPrimitives.WriteUInt64LittleEndian(trailer[4..], (ulong)_dataSize);
        BinaryPrimitives.WriteUInt64LittleEndian(trailer[12..], (ulong)(LZipReader.HeaderSize + _encoder.CompressedLength + LZipReader.TrailerSize));
        _output.Write(trailer);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                if (!IsAborted)
                {
                    if (!_wroteMember)
                    {
                        StartMember();
                    }

                    if (_isMemberStarted)
                    {
                        EndMember();
                    }

                    _output.Flush();
                }
            }
            finally
            {
                _encoder.Abort();
            }
        }

        base.Dispose(disposing);
    }
}
