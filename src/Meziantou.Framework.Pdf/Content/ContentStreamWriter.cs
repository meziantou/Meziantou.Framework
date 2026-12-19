using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf.Content;

/// <summary>Writes the operations <see cref="ContentStreamReader"/> reads: operands followed by an operator, and the inline images.</summary>
internal static class ContentStreamWriter
{
    /// <summary>Writes an operation. An inline image is the operator <c>BI</c> with its dictionary as operand and its data.</summary>
    public static void Write(PdfByteWriter writer, string name, ReadOnlySpan<PdfObject> operands, ReadOnlySpan<byte> inlineData = default)
    {
        if (name == "BI")
        {
            writer.WriteAscii("BI ");
            if (operands.Length > 0 && operands[0] is PdfDictionary dictionary)
            {
                foreach (var (key, value) in dictionary)
                {
                    if (key == PdfNames.L || key == PdfNames.Length)
                        continue;

                    PdfObjectSerializer.WriteName(writer, key);
                    writer.WriteSpace();
                    PdfObjectSerializer.Write(writer, value, ReferenceWriter.Identity);
                    writer.WriteSpace();
                }
            }

            // The length of the data (8.9.7): the end of the image does not depend on the bytes that follow it
            writer.WriteAscii("/L ");
            writer.WriteInteger(inlineData.Length);
            writer.WriteAscii(" ID ");
            writer.Write(inlineData);
            writer.WriteAscii("\nEI\n");
            return;
        }

        foreach (var operand in operands)
        {
            PdfObjectSerializer.Write(writer, operand, ReferenceWriter.Identity);
            writer.WriteSpace();
        }

        // The reader reads the name of an operator byte by byte (Latin-1): it is written back unchanged
        writer.WriteLatin1(name);
        writer.WriteNewLine();
    }
}
