---
title: vCard
description: Read and write vCards (.vcf) in the versions 2.1, 3.0 and 4.0, and convert them to and from the contacts of Outlook.
---

A vCard (`.vcf`) is a contact: [VCard](cref:Meziantou.Framework.Email.Contacts.VCard) reads and writes the versions 2.1, 3.0 ([RFC 2426]) and 4.0 ([RFC 6350]). A file can contain several cards:

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/CalendarTests.cs;region=VCard_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var card = VCard.Load(path).Single();
Assert.Equal("Mary Ann O'Brien", card.FormattedName);
Assert.Equal("Example, Ltd.", card.Organization);
Assert.Equal("mary@example.com", card.Emails.First(email => email.HasType("pref")).Value);
Assert.Equal("Springfield", card.Addresses.Single().Locality);

// The card in another version of the format
var text = card.ToString(VCardVersion.V40);
Assert.Contains("EMAIL;PREF=1;TYPE=internet,work:mary@example.com", text, StringComparison.Ordinal);
```
<!-- endref -->

- The common properties have members: the names (`FN`, `N`), the nicknames, the email addresses, the telephone numbers, the postal addresses and the URLs with their [types](cref:Meziantou.Framework.Email.Contacts.VCardValue.Types) (`work`, `home`, `cell`, `pref`...), the organization, the title, the role, the birthday when it is a complete date (not a text, such as `VALUE=text`), the note, the categories and the photo when it is in the card. The other properties are in [OtherProperties](cref:Meziantou.Framework.Email.Contacts.VCard.OtherProperties), with their groups and their parameters, and are written back.
- A telephone number, an email address, a URL and a postal address keep their [group](cref:Meziantou.Framework.Email.Contacts.VCardValue.Group) (`item1` in `item1.TEL`) and their other [parameters](cref:Meziantou.Framework.Email.Contacts.VCardValue.Parameters), such as `VALUE=uri`, `LABEL` or the order of preference `PREF=2`. A value with a `PREF` parameter has the type `pref`; the preferred one is the one with the smallest `PREF`, which is 1 when there is no parameter.
- The members with a single value, such as the organization, have the first property of a card that repeats it: the next ones are in [OtherProperties](cref:Meziantou.Framework.Email.Contacts.VCard.OtherProperties). The nicknames and the categories of all the properties are together. The groups and the parameters of these properties, the lists in a part of a name or of an address (`Philip,Paul`), and the time of a birthday have no member: they are written back while the value of the member does not change.
- The reader decodes the texts (`\n`, `\,`, `\;`), the quoted-printable values of vCard 2.1 in their charset, the folded lines, the photos in base64 (`ENCODING=b`, `ENCODING=BASE64`, `data:` URIs) and the escapes of the parameters ([RFC 6868]). A `=` at the end of a line continues the value on the next line only when its encoding is quoted-printable (`ENCODING=QUOTED-PRINTABLE` or `QUOTED-PRINTABLE`); in the other values, it is a character. A file is read in UTF-8, or in Latin-1 when its bytes are not UTF-8.
- [ToString](cref:Meziantou.Framework.Email.Contacts.VCard.ToString) writes a card in any version: the types as `TEL;WORK;VOICE` in 2.1, `TYPE=work,voice` in 3.0 and 4.0 (with `PREF=1` in 4.0), the values that are not ASCII in quoted-printable in 2.1, and the lines folded at 75 bytes. In 2.1 and 3.0, which have no order of preference, only the values with the smallest `PREF` have the type `pref`, and the others keep their `PREF` parameter. The URIs (the URLs, and the values with `VALUE=uri`) are written without the escapes of a text: `https://example.com/a,b` has no backslash. The birthday and the identifier have the types of the version: a birthday with a time is `VALUE=date-time` in 2.1 and 3.0 and has no `VALUE` in 4.0, and an identifier that is not a URI is `VALUE=text` in 4.0, whose default type is a URI. A telephone number that is a `tel:` URI (`VALUE=uri`) is written as a number in 2.1 and 3.0: `tel:+1-201-555-0123;ext=42` is `+1-201-555-0123 ext. 42`. The other URIs, such as `sip:`, do not change. A card written in the version it was read in keeps its types and its URIs. The parameters without a member, such as the language, are written as they were read. A line break (CRLF, LF or a lone CR) cannot end a line early: it is written as `\n` in a value (or in quoted-printable in 2.1), and as `^n` in a parameter ([RFC 6868]). A card without a formatted name gets one from its other names, since vCard 3.0 and 4.0 require it.
- vCard 2.1 folds a line before a white space of its text, and this white space is part of the value: the reader keeps it, while it removes it in the versions 3.0 and 4.0. The writer does not fold the texts of 2.1: a text with a line break or a line longer than 75 bytes is in quoted-printable, with its line breaks as `=0D=0A` and soft line breaks. Only the values in base64 are folded.

## Contacts of Outlook

[VCard.FromMapi](cref:Meziantou.Framework.Email.Contacts.VCard.FromMapi) creates the card of a [MapiContact](cref:Meziantou.Framework.Email.Mapi.MapiContact), of an Outlook data file or of an `.msg` file, and [ToMapiContactBuilder](cref:Meziantou.Framework.Email.Contacts.VCard.ToMapiContactBuilder) creates the builder of a contact to write in one. A contact of Outlook has three email addresses, a business and a home postal address, and a business, home, mobile and fax telephone number: the first value of each kind is converted, and the email addresses are in the order of their `PREF`. A `tel:` URI is converted to its number. The fax number is the first one that is not a home fax, or the first home fax. The pagers and the other values of a card are not converted.

[RFC 2426]: https://www.rfc-editor.org/rfc/rfc2426
[RFC 6350]: https://www.rfc-editor.org/rfc/rfc6350
[RFC 6868]: https://www.rfc-editor.org/rfc/rfc6868
