namespace Meziantou.Framework.Pdf.Parsing;

/// <summary>The objects of an object stream parsed together, each kept until it is loaded: the data of the stream is not kept.</summary>
/// <param name="header">The numbers of the objects of the stream.</param>
internal sealed class ParsedObjectStream(ObjectStreamData header)
{
    private readonly ParsedObject?[] _objects = new ParsedObject?[header.Objects.Length];

    /// <summary>Gets the numbers of the objects of the stream, without its data.</summary>
    public ObjectStreamData Header { get; } = header;

    public void Set(int index, ParsedObject value) => _objects[index] = value;

    /// <summary>Gets an object, which is not kept: an object that changes belongs to the document only.</summary>
    /// <returns><see langword="null"/> when the object was not parsed, or was already taken. The error of an object that exceeds a limit is always kept.</returns>
    public ParsedObject? Take(int index)
    {
        var value = _objects[index];
        if (value is { Error: null })
        {
            _objects[index] = null;
        }

        return value;
    }
}
