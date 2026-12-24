using System.Runtime.InteropServices;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// Collects the bytes, the FNC1 characters and the ECI designators read from a symbol, and decodes the bytes with the
/// character set of the ECI designator that precedes them.
/// </summary>
internal sealed class DecodedDataBuilder
{
    private const byte GroupSeparator = 0x1D;

    // The events that are not an ECI assignment number
    private const int TextStart = -1;
    private const int TextEnd = -2;

    private readonly List<byte> _bytes = [];
    private readonly List<byte> _pending = [];
    private readonly StringBuilder _text = new();
    private int? _eci;

    // What happened between the bytes, at the position of the next one: the ECI designators, and the ends of the texts
    private readonly List<(int Position, int Value)> _events = [];

    /// <summary>Gets the assignment number of the first ECI designator, or <see langword="null"/>.</summary>
    public int? FirstEci { get; private set; }

    public int ByteCount => _bytes.Count;

    /// <summary>Gets or sets the control block of a Macro PDF417 symbol, or <see langword="null"/>.</summary>
    public MacroPdf417Info? MacroPdf417 { get; set; }

    public void AppendByte(int value)
    {
        _bytes.Add((byte)value);
        _pending.Add((byte)value);
    }

    /// <summary>Appends a FNC1 character, which separates the elements of GS1 data: it reads as a GS character.</summary>
    public void AppendFnc1()
    {
        Flush();
        _bytes.Add(GroupSeparator);
        _text.Append('\u001D');
    }

    public void AppendText(string value)
    {
        Flush();
        _events.Add((_bytes.Count, TextStart));
        foreach (var c in value)
        {
            _bytes.Add((byte)c);
        }

        _events.Add((_bytes.Count, TextEnd));
        _text.Append(value);
    }

    public void SetEci(int assignmentNumber)
    {
        _events.Add((_bytes.Count, assignmentNumber));

        // A repeated ECI designator does not split the bytes of a character
        if (_eci != assignmentNumber)
        {
            Flush();
            _eci = assignmentNumber;
        }

        FirstEci ??= assignmentNumber;
    }

    /// <summary>
    /// Appends the data to the one of the symbols that precede this one in a sequence: a character set declared in a symbol
    /// goes on in the next ones, and a character can be split between two symbols.
    /// </summary>
    public void AppendTo(DecodedDataBuilder target)
    {
        var bytes = CollectionsMarshal.AsSpan(_bytes);
        var position = 0;
        foreach (var (end, value) in _events)
        {
            if (value is TextEnd)
            {
                target.AppendText(Encoding.Latin1.GetString(bytes[position..end]));
                position = end;
                continue;
            }

            for (; position < end; position++)
            {
                target.AppendByte(bytes[position]);
            }

            if (value is not TextStart)
            {
                target.SetEci(value);
            }
        }

        for (; position < bytes.Length; position++)
        {
            target.AppendByte(bytes[position]);
        }
    }

    public byte[] GetBytes() => [.. _bytes];

    /// <summary>Gets the text, or its human-readable interpretation for GS1 data when its element strings can be read.</summary>
    public string GetText(bool isGs1)
    {
        Flush();
        var text = _text.ToString();
        return isGs1 ? Gs1ElementStrings.FormatHumanReadable(text) ?? text : text;
    }

    private void Flush()
    {
        if (_pending.Count is 0)
            return;

        _text.Append(EciCharacterSets.GetString(_pending.ToArray(), _eci));
        _pending.Clear();
    }
}
