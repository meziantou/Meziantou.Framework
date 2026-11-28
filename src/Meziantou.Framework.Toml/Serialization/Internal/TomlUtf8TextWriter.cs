using System.Text;
using Meziantou.Framework.Toml.Helpers;

namespace Meziantou.Framework.Toml.Serialization.Internal;

// A text writer whose text is UTF-8 bytes: the serializer writes the document to its buffer directly, without UTF-16
internal sealed class TomlUtf8TextWriter : TextWriter
{
    [ThreadStatic]
    private static TomlUtf8TextWriter? s_cached;

    private TomlOutputBuffer _output = new();

    public override Encoding Encoding => Encoding.UTF8;

    public TomlOutputBuffer Output => _output;

    // A writer of the current thread, cleared, to call Return when done
    public static TomlUtf8TextWriter Rent()
    {
        var writer = s_cached;
        if (writer is null)
        {
            return new TomlUtf8TextWriter();
        }

        s_cached = null;
        writer._output.Clear();
        return writer;
    }

    public static void Return(TomlUtf8TextWriter writer)
    {
        // A large buffer is not kept by the thread
        if (writer._output.Length > 1024 * 1024)
        {
            writer._output.Dispose();
            writer._output = new TomlOutputBuffer();
        }

        writer._output.Clear();
        s_cached = writer;
    }

    public override void Write(char value)
    {
        Span<char> chars = [value];
        Write(chars);
    }

    public override void Write(ReadOnlySpan<char> buffer)
    {
        TomlTextFormatter.WriteUtf8(_output, buffer, "text");
    }

    public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));

    public override void Write(string? value) => Write(value.AsSpan());

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _output.Dispose();
        }

        base.Dispose(disposing);
    }
}
