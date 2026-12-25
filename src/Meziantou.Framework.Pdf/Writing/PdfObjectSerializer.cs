using System.Buffers;
using System.Text;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Security;

namespace Meziantou.Framework.Pdf.Writing;

/// <summary>Writes objects in the PDF syntax (ISO 32000-2, 7.3).</summary>
internal static class PdfObjectSerializer
{
    private const int MaxDepth = 1000;

    // The bytes of a literal string that are escaped: the parentheses, the backslash, and the bytes that are not printable
    private static readonly SearchValues<byte> EscapedStringBytes = SearchValues.Create([.. Enumerable.Range(0, 256).Where(b => b is < 0x20 or > 0x7E or '(' or ')' or '\\').Select(b => (byte)b)]);

    /// <summary>Gets the text of an object for <see cref="object.ToString"/>: a stream is its dictionary followed by <c>stream</c>.</summary>
    public static string ToDisplayString(PdfObject value)
    {
        var writer = new PdfByteWriter(64);
        try
        {
            Write(writer, value, ReferenceWriter.Identity);
        }
        catch (InvalidOperationException)
        {
            return "<object too deep>";
        }

        return Encoding.Latin1.GetString(writer.WrittenSpan);
    }

    /// <summary>Writes an object. A stream is written as its dictionary followed by the <c>stream</c> keyword, without its data (the file writer writes the data).</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The object.</param>
    /// <param name="references">The writer of the references.</param>
    /// <param name="encryptString">The encryption of the strings of the object, or <see langword="null"/>.</param>
    public static void Write(PdfByteWriter writer, PdfObject value, ReferenceWriter references, PdfStringTransform? encryptString = null) => Write(writer, value, references, encryptString, depth: 0);

    /// <summary>Writes a name (7.3.5). A name cannot contain the null character: <see cref="PdfName.Create(string)"/> rejects it, and a name read from a file with <c>#00</c> is written as it was read.</summary>
    public static void WriteName(PdfByteWriter writer, PdfName name)
    {
        writer.WriteByte((byte)'/');
        foreach (var c in name.Key)
        {
            var b = (byte)c;
            if (b is < 0x21 or > 0x7E or (byte)'#' || IsDelimiter(b))
            {
                writer.WriteByte((byte)'#');
                writer.WriteByte(HexDigit(b >> 4));
                writer.WriteByte(HexDigit(b & 0xF));
            }
            else
            {
                writer.WriteByte(b);
            }
        }
    }

    public static void WriteString(PdfByteWriter writer, ReadOnlySpan<byte> bytes, bool hexadecimal)
    {
        // Most strings are printable ASCII: they are checked as a whole before the bytes that are not printable are counted
        if (!hexadecimal && bytes.ContainsAnyExceptInRange((byte)0x20, (byte)0x7E))
        {
            var nonPrintable = 0;
            foreach (var b in bytes)
            {
                if (b is (< 0x20 and not ((byte)'\n' or (byte)'\r' or (byte)'\t')) or > 0x7E)
                {
                    nonPrintable++;
                }
            }

            // Text strings in UTF-16 are mostly bytes that are not printable: the hexadecimal form is shorter
            hexadecimal = nonPrintable * 4 > bytes.Length;
        }

        if (hexadecimal)
        {
            writer.WriteByte((byte)'<');
            foreach (var b in bytes)
            {
                writer.WriteByte(HexDigit(b >> 4));
                writer.WriteByte(HexDigit(b & 0xF));
            }

            writer.WriteByte((byte)'>');
            return;
        }

        writer.WriteByte((byte)'(');

        // The bytes between those that are escaped are written as they are, as a block
        var remaining = bytes;
        while (!remaining.IsEmpty)
        {
            var index = remaining.IndexOfAny(EscapedStringBytes);
            if (index < 0)
            {
                writer.Write(remaining);
                break;
            }

            writer.Write(remaining[..index]);
            var b = remaining[index];
            remaining = remaining[(index + 1)..];
            switch (b)
            {
                case (byte)'(':
                case (byte)')':
                case (byte)'\\':
                    writer.WriteByte((byte)'\\');
                    writer.WriteByte(b);
                    break;
                case (byte)'\n':
                    writer.WriteByte((byte)'\\');
                    writer.WriteByte((byte)'n');
                    break;
                case (byte)'\r':
                    writer.WriteByte((byte)'\\');
                    writer.WriteByte((byte)'r');
                    break;
                case (byte)'\t':
                    writer.WriteByte((byte)'\\');
                    writer.WriteByte((byte)'t');
                    break;
                case < 0x20 or > 0x7E:
                    writer.WriteByte((byte)'\\');
                    writer.WriteByte((byte)('0' + ((b >> 6) & 7)));
                    writer.WriteByte((byte)('0' + ((b >> 3) & 7)));
                    writer.WriteByte((byte)('0' + (b & 7)));
                    break;
                default:
                    writer.WriteByte(b);
                    break;
            }
        }

        writer.WriteByte((byte)')');
    }

    private static void Write(PdfByteWriter writer, PdfObject value, ReferenceWriter references, PdfStringTransform? encryptString, int depth)
    {
        if (depth > MaxDepth)
            throw new InvalidOperationException("The object is nested too deeply to be written");

        switch (value)
        {
            case PdfNull:
                writer.WriteAscii("null");
                break;
            case PdfBoolean boolean:
                writer.WriteAscii(boolean.Value ? "true" : "false");
                break;
            case PdfInteger integer:
                writer.WriteInteger(integer.Value);
                break;
            case PdfReal { IsExact: true } real:
                writer.WriteExactNumber(real.Value);
                break;
            case PdfReal real:
                writer.WriteNumber(real.Value);
                break;
            case PdfName name:
                WriteName(writer, name);
                break;
            case PdfString text when encryptString is not null:
                WriteString(writer, encryptString(text.Span), hexadecimal: true);
                break;
            case PdfString text:
                WriteString(writer, text.Span, text.IsHexadecimal);
                break;
            case PdfReference reference:
                references.Write(writer, reference);
                break;
            case PdfArray array:
                writer.WriteByte((byte)'[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.WriteSpace();
                    }

                    Write(writer, array[i], references, encryptString, depth + 1);
                }

                writer.WriteByte((byte)']');
                break;
            case PdfDictionary dictionary:
                WriteDictionary(writer, dictionary, references, encryptString, depth);
                break;
            case PdfStream stream:
                WriteDictionary(writer, stream.Dictionary, references, encryptString, depth);
                writer.WriteAscii(" stream");
                break;
            default:
                throw new InvalidOperationException("Unknown object type " + value.GetType());
        }
    }

    private static void WriteDictionary(PdfByteWriter writer, PdfDictionary dictionary, ReferenceWriter references, PdfStringTransform? encryptString, int depth)
    {
        writer.WriteAscii("<<");
        var first = true;
        foreach (var entry in dictionary)
        {
            if (!first)
            {
                writer.WriteSpace();
            }

            first = false;
            WriteName(writer, entry.Key);
            writer.WriteSpace();

            // The signature of a signature dictionary is not encrypted (7.6.2)
            var encrypt = encryptString is not null && !SecurityHandler.IsSignatureContents(dictionary, entry.Key) ? encryptString : null;
            Write(writer, entry.Value, references, encrypt, depth + 1);
        }

        writer.WriteAscii(">>");
    }

    private static bool IsDelimiter(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    private static byte HexDigit(int value) => (byte)(value < 10 ? '0' + value : 'A' + value - 10);
}
