using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.Html.Tool;

/// <summary>
/// Writes the standard HTML form, without the losses that change how a browser reads the file: the identifiers of the
/// doctype, the first empty line of the preformatted elements, and the characters that the encoding cannot represent.
/// </summary>
/// <param name="encoding">The encoding of the file.</param>
/// <param name="xmlDeclaration">The comment that the parser created from the XML declaration of the file, if any.</param>
/// <param name="hasEmptySystemId">Whether the doctype has a system identifier that is empty.</param>
internal sealed class HtmlFileFormatter(HtmlFileEncoding encoding, Comment? xmlDeclaration, bool hasEmptySystemId) : HtmlFormatter
{
    protected override HtmlMarkupWriter CreateWriter(TextWriter output) => new Writer(output, encoding, xmlDeclaration, hasEmptySystemId);

    private sealed class Writer(TextWriter output, HtmlFileEncoding encoding, Comment? xmlDeclaration, bool hasEmptySystemId) : HtmlMarkupWriter(output)
    {
        protected override void WriteDocumentType(DocumentType documentType)
        {
            // Without its system identifier, even empty, a page in HTML 4.01 Transitional is in quirks mode
            var hasSystemId = documentType.SystemId is not "" || hasEmptySystemId;
            Output.Write("<!DOCTYPE ");
            Output.Write(documentType.Name);
            if (documentType.PublicId is not "")
            {
                Output.Write(" PUBLIC ");
                WriteIdentifier(documentType.PublicId);
            }
            else if (hasSystemId)
            {
                Output.Write(" SYSTEM");
            }

            if (hasSystemId)
            {
                Output.Write(' ');
                WriteIdentifier(documentType.SystemId);
            }

            Output.Write('>');
        }

        private void WriteIdentifier(string value)
        {
            // The parser ends an identifier at its quote, so it never contains both
            var quote = value.Contains('"', StringComparison.Ordinal) ? '\'' : '"';
            Output.Write(quote);
            Output.Write(value);
            Output.Write(quote);
        }

        protected override void WriteComment(Comment comment)
        {
            // The declaration gives the encoding of the file
            if (ReferenceEquals(comment, xmlDeclaration) && comment.Data.StartsWith("?xml", StringComparison.Ordinal) && !comment.Data.Contains('>', StringComparison.Ordinal))
            {
                Output.Write('<');
                Output.Write(comment.Data);
                Output.Write('>');
                return;
            }

            base.WriteComment(comment);
        }

        protected override void WriteStartTag(Element element)
        {
            base.WriteStartTag(element);

            // The parser ignores a line break just after these start tags
            if (element.NamespaceUri is Namespaces.Html && element.LocalName is "pre" or "textarea" or "listing" && element.FirstChild is Text { Data: ['\n' or '\r', ..] })
            {
                Output.Write('\n');
            }
        }

        protected override void WriteAttribute(Element element, string serializedName, string value)
        {
            Output.Write(' ');
            Output.Write(serializedName);
            Output.Write("=\"");
            WriteEscapedValue(value, attributeMode: true);
            Output.Write('"');
        }

        protected override void WriteText(Text text)
        {
            if (text.ParentNode is Element parent && HasRawTextContent(parent))
            {
                base.WriteText(text);
            }
            else
            {
                WriteEscapedValue(text.Data, attributeMode: false);
            }
        }

        /// <summary>Writes the characters that the encoding cannot represent as character references.</summary>
        private void WriteEscapedValue(string value, bool attributeMode)
        {
            var remaining = value.AsSpan();
            if (!encoding.CanEncode(value))
            {
                var index = 0;
                foreach (var rune in value.EnumerateRunes())
                {
                    if (!encoding.CanEncode(rune))
                    {
                        WriteEscaped(Output, remaining[..index], attributeMode);
                        Output.Write(string.Create(CultureInfo.InvariantCulture, $"&#{rune.Value};"));
                        remaining = remaining[(index + rune.Utf16SequenceLength)..];
                        index = 0;
                    }
                    else
                    {
                        index += rune.Utf16SequenceLength;
                    }
                }
            }

            WriteEscaped(Output, remaining, attributeMode);
        }
    }
}
