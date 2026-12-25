using System.Text;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Reads the progress of a BuildKit build: the <c>StatusResponse</c> messages, encoded with protocol buffers, that the daemon sends as <c>moby.buildkit.trace</c>.</summary>
/// <remarks>Only the names of the steps and the output of their commands are read. The progress is informative, so a message that is not valid is ignored from the first invalid byte.</remarks>
internal sealed class BuildKitTraceReader
{
    // StatusResponse
    private const int VertexesField = 1;
    private const int LogsField = 3;

    // Vertex
    private const int VertexDigestField = 1;
    private const int VertexNameField = 3;
    private const int VertexStartedField = 5;

    // VertexLog
    private const int LogVertexField = 1;
    private const int LogMessageField = 4;

    private readonly HashSet<string> _startedVertexes = new(StringComparer.Ordinal);

    // A command can write a character in two messages
    private readonly Dictionary<string, Decoder> _decoders = new(StringComparer.Ordinal);

    /// <summary>Reads a message, and returns the text it adds to the output of the build.</summary>
    public string Read(ReadOnlySpan<byte> message)
    {
        var output = new StringBuilder();
        var reader = new ProtocolBufferReader(message);
        while (reader.TryReadField(out var field, out var value))
        {
            if (field is VertexesField)
                ReadVertex(value, output);
            else if (field is LogsField)
                ReadLog(value, output);
        }

        return output.ToString();
    }

    private void ReadVertex(ReadOnlySpan<byte> message, StringBuilder output)
    {
        var digest = "";
        var name = "";
        var isStarted = false;
        var reader = new ProtocolBufferReader(message);
        while (reader.TryReadField(out var field, out var value))
        {
            switch (field)
            {
                case VertexDigestField:
                    digest = Encoding.UTF8.GetString(value);
                    break;

                case VertexNameField:
                    name = Encoding.UTF8.GetString(value);
                    break;

                case VertexStartedField:
                    isStarted = true;
                    break;
            }
        }

        // The step is sent again each time its state changes. The internal steps, such as the transfer of the context, say
        // nothing about the Dockerfile.
        if (!isStarted || name.Length is 0 || name.StartsWith("[internal]", StringComparison.Ordinal) || !_startedVertexes.Add(digest))
            return;

        AppendLineStart(output);
        output.Append(name).Append('\n');
    }

    private void ReadLog(ReadOnlySpan<byte> message, StringBuilder output)
    {
        var vertex = "";
        ReadOnlySpan<byte> text = default;
        var reader = new ProtocolBufferReader(message);
        while (reader.TryReadField(out var field, out var value))
        {
            if (field is LogVertexField)
                vertex = Encoding.UTF8.GetString(value);
            else if (field is LogMessageField)
                text = value;
        }

        if (!_decoders.TryGetValue(vertex, out var decoder))
        {
            decoder = Encoding.UTF8.GetDecoder();
            _decoders.Add(vertex, decoder);
        }

        var characters = new char[Encoding.UTF8.GetMaxCharCount(text.Length)];
        var count = decoder.GetChars(text, characters, flush: false);
        output.Append(characters, 0, count);
    }

    private static void AppendLineStart(StringBuilder output)
    {
        if (output.Length > 0 && output[^1] is not '\n')
            output.Append('\n');
    }

    /// <summary>Reads the fields of a message. The numbers are skipped: no field this class needs is one.</summary>
    private ref struct ProtocolBufferReader(ReadOnlySpan<byte> message)
    {
        private ReadOnlySpan<byte> _remaining = message;

        /// <summary>Reads the next field that holds bytes. Returns <see langword="false"/> at the end of the message, or when the message is not valid.</summary>
        public bool TryReadField(out int field, out ReadOnlySpan<byte> value)
        {
            value = default;
            field = 0;
            while (TryReadVariableInteger(out var tag))
            {
                field = (int)Math.Min(tag >> 3, int.MaxValue);
                switch (tag & 7)
                {
                    case 0:
                        if (!TryReadVariableInteger(out _))
                            return false;

                        break;

                    case 1:
                        if (!TrySkip(8))
                            return false;

                        break;

                    case 2:
                        if (!TryReadVariableInteger(out var length) || length > (ulong)_remaining.Length)
                            return false;

                        value = _remaining[..(int)length];
                        _remaining = _remaining[(int)length..];
                        return true;

                    case 5:
                        if (!TrySkip(4))
                            return false;

                        break;

                    default:
                        return false;
                }
            }

            return false;
        }

        private bool TrySkip(int length)
        {
            if (_remaining.Length < length)
                return false;

            _remaining = _remaining[length..];
            return true;
        }

        private bool TryReadVariableInteger(out ulong value)
        {
            value = 0;
            for (var i = 0; i < _remaining.Length && i < 10; i++)
            {
                var current = _remaining[i];
                value |= (ulong)(current & 0x7F) << (7 * i);
                if ((current & 0x80) == 0)
                {
                    _remaining = _remaining[(i + 1)..];
                    return true;
                }
            }

            return false;
        }
    }
}
