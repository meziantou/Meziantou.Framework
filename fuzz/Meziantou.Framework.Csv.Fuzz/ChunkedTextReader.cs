namespace Meziantou.Framework.Csv.Fuzz;

/// <summary>
/// A reader over a text whose reads return the number of characters a <see cref="ChunkSizer"/> gives. The synchronous reads complete
/// synchronously, and the asynchronous reads complete asynchronously when the <see cref="ChunkSizer"/> says so.
/// </summary>
internal sealed class ChunkedTextReader(string text, ChunkSizer sizer) : TextReader
{
    private int _position;

    public override int Peek() => _position < text.Length ? text[_position] : -1;

    public override int Read() => _position < text.Length ? text[_position++] : -1;

    public override int Read(char[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));

    public override int Read(Span<char> buffer)
    {
        var count = (int)Math.Min(Math.Min(buffer.Length, text.Length - _position), (long)sizer.Next());
        text.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    public override Task<int> ReadAsync(char[] buffer, int index, int count) => ReadAsync(buffer.AsMemory(index, count)).AsTask();

    public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
    {
        var count = Read(buffer.Span);
        return sizer.CompletesAsynchronously ? Yield(count) : ValueTask.FromResult(count);
    }

    // The caller awaits the read: its continuation runs on another thread, after the data is copied
    private static async ValueTask<int> Yield(int count)
    {
        await Task.Yield();
        return count;
    }
}
