namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The x86 filter alone, which writes a byte once the 4 next ones are known.</summary>
internal sealed class ZpaqX86Transform : ZpaqTransform
{
    private const int WindowLength = 4;

    // The last bytes, the newest one being the high byte
    private uint _window;
    private uint _position;
    private int _remaining;

    public override bool IsSuspended => _remaining > 0;

    public override int Process(ReadOnlySpan<byte> input, Span<byte> output, ref int written)
    {
        var position = 0;
        while (position < input.Length && written < output.Length)
        {
            var oldest = (byte)_window;
            _window = (_window >> 8) | ((uint)input[position++] << 24);
            _position++;
            if (_position <= WindowLength)
                continue;

            output[written++] = oldest;
            if (oldest is 0xE8 or 0xE9 && _window >> 24 is 0 or 255)
            {
                _window = (_window & 0xFF000000) | ((_window - _position + WindowLength + 1) & 0xFFFFFF);
            }
        }

        return position;
    }

    public override void Complete(Span<byte> output, ref int written)
    {
        _remaining = (int)Math.Min(_position, WindowLength);
        _window = _remaining is 0 ? 0 : _window >> (8 * (WindowLength - _remaining));
        _position = 0;
        Resume(output, ref written);
    }

    public override void Resume(Span<byte> output, ref int written)
    {
        while (_remaining > 0 && written < output.Length)
        {
            output[written++] = (byte)_window;
            _window >>= 8;
            _remaining--;
        }
    }
}
