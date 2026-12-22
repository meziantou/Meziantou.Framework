using System.Text;

namespace Meziantou.Framework.Email.Internals;

/// <summary>
/// The output of the multiparts and of the embedded messages that are written. An entity is written twice: first to an output
/// that only checks that no line of a part starts with the delimiter of a multipart that contains it, then to the stream, so that
/// the message is not kept in memory.
/// </summary>
internal sealed class MimeOutput : Stream
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The caller owns the stream")]
    private readonly Stream? _stream;
    private readonly HashSet<MimeMultipart> _conflicts;
    private readonly List<(MimeMultipart Multipart, byte[] Delimiter)> _delimiters = [];

    // The start of the current line, while it can be the one of a delimiter
    private readonly List<byte> _lineStart = [];
    private bool _isLineChecked;

    private MimeOutput(Stream? stream, HashSet<MimeMultipart> conflicts)
    {
        _stream = stream;
        _conflicts = conflicts;
    }

    /// <summary>Gets whether the output only checks the content.</summary>
    public bool IsChecking => _stream is null;

    /// <summary>Gets the number of writes that had a byte that is not ASCII.</summary>
    public long NonAsciiWriteCount { get; private set; }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <summary>Writes an entity to a stream, once the boundaries of its multiparts are not in their parts.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="write">Writes the entity.</param>
    public static void Write(Stream stream, Action<MimeOutput> write)
    {
        var conflicts = new HashSet<MimeMultipart>();
        while (true)
        {
            using (var check = new MimeOutput(stream: null, conflicts))
            {
                write(check);
            }

            if (conflicts.Count == 0)
            {
                break;
            }

            // All of them at once: a crafted message can have many
            foreach (var multipart in conflicts)
            {
                multipart.SetNewBoundary();
            }

            conflicts.Clear();
        }

        using var output = new MimeOutput(stream, conflicts);
        write(output);
    }

    /// <summary>Returns the output of a content that is encoded before it is written: the delimiters of the multiparts that contain it cannot be in it.</summary>
    /// <param name="stream">The stream to write the content to, which is not used when the output only checks the content.</param>
    public MimeOutput CreateNested(Stream stream) => new(IsChecking ? null : stream, _conflicts);

    /// <summary>Starts a part or the preamble of a multipart, at the start of a line.</summary>
    public void StartPart(MimeMultipart multipart, byte[] delimiter)
    {
        if (IsChecking)
        {
            _delimiters.Add((multipart, delimiter));
            StartLine();
        }
    }

    /// <summary>Ends the last part that was started.</summary>
    public void EndPart()
    {
        if (IsChecking)
        {
            _delimiters.RemoveAt(_delimiters.Count - 1);
        }
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (_stream is not null)
        {
            _stream.Write(buffer);
            return;
        }

        if (!Ascii.IsValid(buffer))
        {
            NonAsciiWriteCount++;
        }

        while (_delimiters.Count > 0 && !buffer.IsEmpty)
        {
            var lineEnd = buffer.IndexOf((byte)'\n');
            if (!_isLineChecked)
            {
                CheckLineStart(lineEnd < 0 ? buffer : buffer[..lineEnd]);
            }

            if (lineEnd < 0)
            {
                return;
            }

            buffer = buffer[(lineEnd + 1)..];
            StartLine();
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void WriteByte(byte value) => Write([value]);

    public override void Flush() => _stream?.Flush();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    private void StartLine()
    {
        _lineStart.Clear();
        _isLineChecked = false;
    }

    private void CheckLineStart(ReadOnlySpan<byte> line)
    {
        // Most lines do not start as a delimiter
        if (_lineStart.Count == 0 && line.Length >= 2 && !line.StartsWith("--"u8))
        {
            _isLineChecked = true;
            return;
        }

        var maxLength = _delimiters.Max(item => item.Delimiter.Length);
        _lineStart.AddRange(line[..Math.Min(line.Length, Math.Max(0, maxLength - _lineStart.Count))]);
        var start = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_lineStart);
        foreach (var (multipart, delimiter) in _delimiters)
        {
            if (start.StartsWith(delimiter))
            {
                _conflicts.Add(multipart);
            }
        }

        _isLineChecked = _lineStart.Count >= maxLength;
    }
}
