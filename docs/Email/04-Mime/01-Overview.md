---
title: Overview
description: "Read an email message (.eml) and its MIME parts: headers, addresses, bodies, attachments and embedded messages."
---

[MimeMessage](cref:Meziantou.Framework.Email.MimeMessage) is a message in the Internet Message Format ([RFC 5322]) with its MIME structure ([RFC 2045] to [RFC 2049]): the content of an `.eml` file, of a file of a Maildir folder, or of a message of an mbox file. [MimeMessage.Load](cref:Meziantou.Framework.Email.MimeMessage.Load) reads one from a path, a stream or bytes:

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/MimeMessageTests.cs;region=MimeMessage_Load;format=md-fenced-code-block;dedent=true -->
```csharp
var message = MimeMessage.Load(path);
Assert.Equal("Attachments", message.Subject);
Assert.Equal("alice@example.com", message.From[0].Address);
Assert.Equal("See the attachments.", message.TextBody?.TrimEnd());

foreach (var attachment in message.Attachments.OfType<MimePart>())
{
    // The file name is decoded (RFC 2047 and RFC 2231), and the content is decoded from base64 or quoted-printable
    var fileName = attachment.FileName;
    var content = attachment.GetContent();
    Assert.NotNull(content);
    _ = fileName;
}
```
<!-- endref -->

## Headers and addresses

[Headers](cref:Meziantou.Framework.Email.MimeMessage.Headers) are the headers of the message in their order, and the members of the message read the common ones: [From](cref:Meziantou.Framework.Email.MimeMessage.From), [To](cref:Meziantou.Framework.Email.MimeMessage.To), [Subject](cref:Meziantou.Framework.Email.MimeMessage.Subject), [Date](cref:Meziantou.Framework.Email.MimeMessage.Date), [MessageId](cref:Meziantou.Framework.Email.MimeMessage.MessageId)... The values are decoded: the encoded words of [RFC 2047] (`=?utf-8?B?...?=`), the headers in UTF-8 ([RFC 6532]), the dates of [RFC 5322] and their obsolete forms, the groups and the comments of the address lists. The bytes of a character that a sender split between two encoded words are joined. A UTF-8 byte order mark before the first header is skipped.

A [MailboxAddress](cref:Meziantou.Framework.Email.MailboxAddress) keeps the quotes of an address whose local part is a quoted string: the [Address](cref:Meziantou.Framework.Email.MailboxAddress.Address) of `"john doe"@example.com` is `"john doe"@example.com`, with or without angle brackets in the header. An address that does not follow the syntax of [RFC 5322] is read as email clients do, without its whitespace. In angle brackets, it ends at the first `>` that is not in a quoted string or in a comment. An entry without angle brackets that has other text after its address (`alice@example.com bob`) is not read: the text is not added to the domain. The [Name](cref:Meziantou.Framework.Email.MailboxAddress.Name) is free text that the sender chooses, and can look like another address: show the address with it.

## Parts

[Body](cref:Meziantou.Framework.Email.MimeMessage.Body) is the root of the MIME tree:

- a [MimePart](cref:Meziantou.Framework.Email.MimePart) is a leaf: a text or a file. [GetContent](cref:Meziantou.Framework.Email.MimePart.GetContent) decodes it from base64, quoted-printable or uuencode, and [GetText](cref:Meziantou.Framework.Email.MimePart.GetText) decodes a text with its charset;
- a [MimeMultipart](cref:Meziantou.Framework.Email.MimeMultipart) contains parts (`multipart/mixed`, `alternative`, `related`, `digest`...);
- a [MimeMessagePart](cref:Meziantou.Framework.Email.MimeMessagePart) contains a message (`message/rfc822`), such as a forwarded message.

[TextBody](cref:Meziantou.Framework.Email.MimeMessage.TextBody) and [HtmlBody](cref:Meziantou.Framework.Email.MimeMessage.HtmlBody) are the first text and HTML parts that are not attachments, and [Attachments](cref:Meziantou.Framework.Email.MimeMessage.Attachments) are the other leaves, including the inline images of an HTML body. A multipart marked as an attachment (`Content-Disposition: attachment`) is not searched for the bodies: its parts are attachments. In a `multipart/related` with a `start` parameter, the bodies are searched first in the part whose `Content-ID` it gives ([RFC 2387]), wherever this part is. The parameters of [MimeContentType](cref:Meziantou.Framework.Email.MimeContentType) and [MimeContentDisposition](cref:Meziantou.Framework.Email.MimeContentDisposition), such as the file names, are decoded from [RFC 2231] (`filename*=utf-8''...`) and from the encoded words some clients use. The boundary and the Content-Transfer-Encoding are read as they are written: encoded words are not allowed there ([RFC 2047], section 5), and decoding them would hide parts that other clients show.

The [ContentTransferEncoding](cref:Meziantou.Framework.Email.MimePart.ContentTransferEncoding) of a part is the token of its header, in lowercase: `Base64 (comment)` is `base64`. The reader also accepts the invalid values that email clients accept: the quotes around the token are removed, and what follows it is ignored, so `"base64"`, `base64;` and `base64; x=y` are `base64`. The content of a part with an unknown encoding is read as it is.

> The [FileName](cref:Meziantou.Framework.Email.MimePart.FileName) of a part is the one the sender wrote. It can contain directory separators, `..` or a drive: do not combine it with a path to save the attachment. Choose the name of the file yourself, or keep only valid characters and check that the full path is in the folder you expect.

## Malformed messages

The reader does not reject a malformed message: it reads what it can, as email clients do. A line that is not a header ends the headers, a multipart without its close delimiter ends at the end of the message, a multipart without a boundary has its content in its [Preamble](cref:Meziantou.Framework.Email.MimeMultipart.Preamble), and an unknown charset is read as UTF-8, or Latin-1 when the bytes are not UTF-8. A text declared as UTF-8 with a few invalid bytes, such as a text cut in the middle of a character, is read as UTF-8 with replacement characters (U+FFFD); it is read as Latin-1 when most of its characters that are not ASCII are invalid.

## Limits

[MimeReadOptions](cref:Meziantou.Framework.Email.MimeReadOptions) limits what the reader accepts. A message over a limit throws an [EmailResourceLimitException](cref:Meziantou.Framework.Email.EmailResourceLimitException), except for the depth: a deeper entity is read as a leaf part, with its bytes.

| Option | Limit |
| --- | --- |
| [MaxDepth](cref:Meziantou.Framework.Email.MimeReadOptions.MaxDepth) | The depth of the tree of parts, embedded messages included |
| [MaxParts](cref:Meziantou.Framework.Email.MimeReadOptions.MaxParts) | The number of parts of each multipart |
| [MaxTotalParts](cref:Meziantou.Framework.Email.MimeReadOptions.MaxTotalParts) | The number of entities of the whole message: its parts and the ones of its embedded messages |
| [MaxHeaders](cref:Meziantou.Framework.Email.MimeReadOptions.MaxHeaders) | The number of headers of the message, of each part and of each embedded message |
| [MaxSize](cref:Meziantou.Framework.Email.MimeReadOptions.MaxSize) | The size of a message read from a stream or a file |

[EmailMessage.FromMime](cref:Meziantou.Framework.Email.EmailMessage.FromMime) reads the embedded messages up to 32 levels, as the Outlook formats. A deeper one is an attachment of type `message/rfc822` without [EmbeddedMessage](cref:Meziantou.Framework.Email.EmailAttachment.EmbeddedMessage): its [Content](cref:Meziantou.Framework.Email.EmailAttachment.Content) has the bytes of the message, which [MimeMessage.Load](cref:Meziantou.Framework.Email.MimeMessage.Load) reads.

The default values accept any usual message. Lower them for a service that reads the messages of unknown senders.

[RFC 2045]: https://www.rfc-editor.org/rfc/rfc2045
[RFC 2047]: https://www.rfc-editor.org/rfc/rfc2047
[RFC 2049]: https://www.rfc-editor.org/rfc/rfc2049
[RFC 2231]: https://www.rfc-editor.org/rfc/rfc2231
[RFC 2387]: https://www.rfc-editor.org/rfc/rfc2387
[RFC 5322]: https://www.rfc-editor.org/rfc/rfc5322
[RFC 6532]: https://www.rfc-editor.org/rfc/rfc6532
