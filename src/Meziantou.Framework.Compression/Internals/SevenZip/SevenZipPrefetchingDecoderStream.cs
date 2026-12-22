using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// Gives asynchronous reads to a decoder that reads its inputs synchronously. An asynchronous read first buffers, from each
/// input, as many bytes as the decoder can take (see <see cref="SevenZipInputProfile"/>), then decodes from the buffers.
/// </summary>
internal sealed class SevenZipPrefetchingDecoderStream : ReadOnlyStreamBase
{
    private readonly Stream _decoder;
    private readonly Stream[] _inputs;
    private readonly PrefetchingReadStream[] _buffers;
    private readonly long[] _lengths;
    private readonly SevenZipInputProfile _profile;

    /// <param name="decoder">The decoder, which reads <paramref name="buffers"/> and owns them.</param>
    /// <param name="inputs">The inputs of the decoder. The stream owns them.</param>
    /// <param name="buffers">The buffers over each input.</param>
    /// <param name="lengths">The length of each input.</param>
    /// <param name="profile">The bytes that the decoder takes.</param>
    public SevenZipPrefetchingDecoderStream(Stream decoder, Stream[] inputs, PrefetchingReadStream[] buffers, long[] lengths, SevenZipInputProfile profile)
    {
        _decoder = decoder;
        _inputs = inputs;
        _buffers = buffers;
        _lengths = lengths;
        _profile = profile;
    }

    protected override int ReadCore(Span<byte> buffer) => _decoder.Read(buffer);

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.IsEmpty)
            return 0;

        var count = Math.Min(buffer.Length, _profile.MaxOutput);
        for (var i = 0; i < _buffers.Length; i++)
        {
            // One more byte than the input has finds its end. The buffer stays small for a small input.
            var input = _buffers[i];
            var minimum = (int)Math.Min(_profile.MinimumInput, _lengths[i] + 1);
            await input.FillAsync(minimum, cancellationToken).ConfigureAwait(false);
            if (_profile.InputPerOutputByte > 0 && !input.IsEndOfStream)
            {
                count = Math.Min(count, (input.Available - SevenZipInputProfile.FixedInput) / _profile.InputPerOutputByte);
            }
        }

        return await _decoder.ReadAsync(buffer[..count], cancellationToken).ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _decoder.Dispose();
            foreach (var input in _inputs)
            {
                input.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
