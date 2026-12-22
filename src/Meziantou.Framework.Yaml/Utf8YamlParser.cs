using Meziantou.Framework.Yaml.Events;

namespace Meziantou.Framework.Yaml;

/// <summary>Produces the events of <see cref="IParser"/> with a <see cref="Utf8YamlReader"/>.</summary>
internal sealed class Utf8YamlParser : IParser
{
    private readonly Utf8YamlTokenSource _source;
    private bool _streamStarted;
    private bool _streamEnded;

    public Utf8YamlParser(string yaml, Utf8YamlReaderOptions options, string? sourceName)
    {
        // The events hold their locations, so the copy of the text is pooled and given back at the end of the stream
        _source = new Utf8YamlTokenSource(yaml, options, sourceName, poolsBuffer: true) { ComputesMarksByBatch = true };
    }

    public Utf8YamlParser(TextReader reader, Utf8YamlReaderOptions options, string? sourceName)
    {
        _source = new Utf8YamlTokenSource(reader, options, sourceName, poolsBuffers: true) { ComputesMarksByBatch = true };
    }

    // A seekable stream that fits in a pooled buffer is read whole, and the buffer is given back at the end of the stream
    public Utf8YamlParser(Stream stream, Utf8YamlReaderOptions options, string? sourceName)
    {
        _source = new Utf8YamlTokenSource(stream, options, sourceName, poolsBuffers: true) { ComputesMarksByBatch = true };
    }

    public ParsingEvent? Current { get; private set; }

    public bool MoveNext()
    {
        if (!_streamStarted)
        {
            _streamStarted = true;
            Current = new StreamStart(default, default);
            return true;
        }

        if (_streamEnded)
        {
            Current = null;
            return false;
        }

        if (_source.Read())
        {
            Current = _source.CreateEvent();
            return true;
        }

        var end = _source.Start;
        Current = new StreamEnd(end, end);
        _streamEnded = true;

        // The events hold their locations: the pooled copy of the text is no longer needed
        _source.ReturnPooledBuffers();
        return true;
    }
}
