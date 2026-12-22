namespace Meziantou.FileReferencer;

internal sealed class LocalFile(byte[] content)
{
    private readonly Lazy<string> _text = new(() => FileUtilities.Decode(content, out _));

    public byte[] Content { get; } = content;
    public string Text => _text.Value;
}
