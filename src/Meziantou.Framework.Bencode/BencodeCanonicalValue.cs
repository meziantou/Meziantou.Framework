namespace Meziantou.Framework.Bencode;

/// <summary>A value written canonically, whatever the order of the keys requested to the writer.</summary>
internal sealed class BencodeCanonicalValue : BencodeValue
{
    public BencodeCanonicalValue(BencodeValue value)
    {
        Value = value;
    }

    public override BencodeValueKind Kind => Value.Kind;

    public BencodeValue Value { get; }

    public override void WriteTo(BencodeWriter writer, bool canonical)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Value.WriteTo(writer, canonical: true);
    }
}
