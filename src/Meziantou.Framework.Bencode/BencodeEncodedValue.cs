namespace Meziantou.Framework.Bencode;

/// <summary>A value written as the bytes it is already encoded to, whatever the order of the keys requested to the writer.</summary>
internal sealed class BencodeEncodedValue : BencodeValue
{
    public BencodeEncodedValue(ReadOnlyMemory<byte> encodedValue, BencodeValueKind kind)
    {
        EncodedValue = encodedValue;
        Kind = kind;
    }

    public override BencodeValueKind Kind { get; }

    public ReadOnlyMemory<byte> EncodedValue { get; }

    public override void WriteTo(BencodeWriter writer, bool canonical)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteEncodedValue(EncodedValue.Span);
    }
}
