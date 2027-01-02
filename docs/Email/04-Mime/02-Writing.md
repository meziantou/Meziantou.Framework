---
title: Writing messages
description: Create a MIME message with its headers, its bodies and its attachments, and write a message without changing it.
---

Create a [MimeMessage](cref:Meziantou.Framework.Email.MimeMessage), set its headers and its [Body](cref:Meziantou.Framework.Email.MimeMessage.Body), then write it with [WriteTo](cref:Meziantou.Framework.Email.MimeMessage.WriteTo) or [ToByteArray](cref:Meziantou.Framework.Email.MimeMessage.ToByteArray):

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/MimeMessageTests.cs;region=MimeMessage_Create;format=md-fenced-code-block;dedent=true -->
```csharp
var message = new MimeMessage
{
    From = [new MailboxAddress("Alice", "alice@example.com")],
    To = [new MailboxAddress("Bob", "bob@example.com")],
    Subject = "Réunion à 10 h",
    Date = new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.FromHours(1)),
    MessageId = "meeting-1@example.com",
};

var body = new MimeMultipart("mixed");
var text = new MimePart();
text.SetText("Bonjour Bob,\nÀ demain.");
body.Parts.Add(text);

var attachment = new MimePart
{
    ContentType = new MimeContentType("application", "pdf"),
    ContentDisposition = new MimeContentDisposition(MimeContentDisposition.Attachment) { FileName = "ordre du jour.pdf" },
};
attachment.SetContent("%PDF-1.4"u8.ToArray());
body.Parts.Add(attachment);
message.Body = body;

var bytes = message.ToByteArray();
```
<!-- endref -->

- The headers that are not ASCII are encoded ([RFC 2047]), and so are the display names of the addresses and the parameters ([RFC 2231]). The long headers are folded at 78 characters.
- The name of a header must contain only printable ASCII characters other than the colon ([RFC 5322] 2.2): [MimeHeader.Create](cref:Meziantou.Framework.Email.MimeHeader.Create), [MimeHeader.CreateRaw](cref:Meziantou.Framework.Email.MimeHeader.CreateRaw) and the methods of [Headers](cref:Meziantou.Framework.Email.MimeMessage.Headers) that take a name throw an `ArgumentException` for another name. The line breaks of a value are replaced by spaces.
- The type of a [MimeContentType](cref:Meziantou.Framework.Email.MimeContentType), the disposition of a [MimeContentDisposition](cref:Meziantou.Framework.Email.MimeContentDisposition) and the names of their parameters must be read back as they are written: a value that is empty, or that contains whitespace, a line break or a delimiter such as `;`, throws an `ArgumentException`. The values of the parameters can contain any text. The angle brackets and the control characters of a [ContentId](cref:Meziantou.Framework.Email.MimeEntity.ContentId) are removed.
- A word that does not fit on a line of 998 characters, the limit of [RFC 5322], is written as encoded words in a text or a display name, and in sections in a parameter such as a file name.
- The writer removes the whitespace at the ends of an address, and the characters a header cannot contain in it (`<`, `>` and the line breaks). It quotes a local part that needs it: `john doe@example.com` is written `"john doe"@example.com`. An address without a display name is written in angle brackets when it still contains whitespace (Unicode whitespace such as U+00A0 included) or a special character: the reader removes the whitespace of an address written without angle brackets, and keeps it between them.
- [SetText](cref:Meziantou.Framework.Email.MimePart.SetText) and [SetContent](cref:Meziantou.Framework.Email.MimePart.SetContent) set the content of a part. The writer encodes it with the transfer encoding of the part, or chooses one when the part has none: none for an ASCII text with short lines, quoted-printable for the other texts, base64 for the other contents.
- [SetText](cref:Meziantou.Framework.Email.MimePart.SetText) sets a text: its line breaks are written as CRLF, their form in a message. [SetContent](cref:Meziantou.Framework.Email.MimePart.SetContent) sets bytes: the reader gets the same bytes, so a text with LF line breaks, such as a CSV file, is written in base64. A part whose encoding is `8bit` or `7bit` gets another one when its content cannot be written with it.
- A multipart gets a random boundary when it has none. It gets a new one when a line of its preamble or of one of its parts starts with its delimiter: a text cannot add a part to the message. And a message gets `MIME-Version: 1.0`.

[EmailMessage.ToMime](cref:Meziantou.Framework.Email.EmailMessage.ToMime) creates the usual structure from the model: the text and HTML bodies in a `multipart/alternative`, the inline images in a `multipart/related` with the HTML body, and the attachments in a `multipart/mixed`. An inline image without a usable [ContentId](cref:Meziantou.Framework.Email.EmailAttachment.ContentId) (empty, or with only angle brackets and control characters) is with the attachments, as the HTML body cannot reference it. It throws an `InvalidOperationException` when the embedded messages of the model are nested deeper than 32 levels. Each embedded message is written in up to four nested entities: to read back a message with many levels, increase [MimeReadOptions.MaxDepth](cref:Meziantou.Framework.Email.MimeReadOptions.MaxDepth).

## Writing a message that was read

A message read and written without changes has the same bytes, whatever its line breaks are. Only what a file has before the message, a byte order mark or the `From ` line of an mbox file, is not written.

When a message is modified, what was not modified keeps its bytes:

- a header keeps its folding and its encoding;
- a part keeps its bytes, and so does a multipart or an embedded message with all its descendants: adding a header to a message or an attachment to it does not break the signature of a signed part;
- a multipart with a modified part, or with a part added or removed, is written again: its delimiters are written with CRLF line breaks and without the white space that followed them;
- a part whose content is set is encoded again. Its transfer encoding is kept, and an invalid header such as `base64;` is replaced by a valid one.

A modified embedded message (`message/rfc822`) keeps the transfer encoding `7bit`, `8bit` or `binary`, and gets `8bit` when it is not ASCII any more: [RFC 2046] does not allow another one. One that was read in base64 or in quoted-printable is written in base64: its decoded lines could be the delimiters of an enclosing multipart.

[RFC 2046]: https://www.rfc-editor.org/rfc/rfc2046
[RFC 2047]: https://www.rfc-editor.org/rfc/rfc2047
[RFC 2231]: https://www.rfc-editor.org/rfc/rfc2231
[RFC 5322]: https://www.rfc-editor.org/rfc/rfc5322
