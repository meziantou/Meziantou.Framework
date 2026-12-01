namespace Meziantou.Framework.Csv.Internals;

/// <summary>Reads the data from a <see cref="TextReader"/>.</summary>
/// <param name="reader">The reader.</param>
/// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="reader"/> open.</param>
/// <param name="stream">The stream to dispose after the reader, for a reader that leaves its stream open, or <see langword="null"/>. A <see cref="StreamReader"/> cannot dispose its stream asynchronously.</param>
internal sealed class TextReaderCsvSource(TextReader reader, bool leaveOpen, Stream? stream = null) : CsvSource<char>
{
    public override int Read(Span<char> buffer) => reader.Read(buffer);

    public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken) => reader.ReadAsync(buffer, cancellationToken);

    public override void Dispose()
    {
        try
        {
            if (!leaveOpen)
            {
                reader.Dispose();
            }
        }
        finally
        {
            stream?.Dispose();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            if (!leaveOpen)
            {
                // TextReader has no asynchronous disposal, but a derived type can have one
                if (reader is IAsyncDisposable asyncDisposable)
                {
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    reader.Dispose();
                }
            }
        }
        finally
        {
            if (stream is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
