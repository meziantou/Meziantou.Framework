---
title: QR code content
description: "Build the text of QR codes that phones act on: Wi-Fi networks, contacts, email, phone calls, SMS, places, events, authenticators and payments."
---

A phone that scans a QR code acts on its text when it recognizes a format: it joins a Wi-Fi network, adds a contact, opens a mail. [QRCodePayload](cref:Meziantou.Framework.Barcodes.QRCodePayload) builds these texts; pass the result to [QRCode.Create](cref:Meziantou.Framework.Barcodes.QRCode.Create):

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/QRCodePayloadTests.cs;region=QRCodePayload_WifiQRCode;format=md-fenced-code-block;dedent=true -->
```csharp
var payload = QRCodePayload.Wifi("Guests", "correct horse battery staple", WifiAuthentication.WPA);
var qrCode = QRCode.Create(payload, ErrorCorrectionLevel.Q);

// A phone that scans it offers to join the network
using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 4 });
```
<!-- endref -->

![A QR code that holds the settings of a Wi-Fi network](images/WifiQRCode.png)

## Formats

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/QRCodePayloadTests.cs;region=QRCodePayload_Create;format=md-fenced-code-block;dedent=true -->
```csharp
// WiFi
var wifi = QRCodePayload.Wifi("MyNetwork", "password123", WifiAuthentication.WPA);
Assert.Equal("WIFI:T:WPA;S:MyNetwork;P:password123;;", wifi);

// vCard
var vcard = QRCodePayload.VCard("Doe", "John", phone: "+1234567890", email: "john@example.com");
Assert.StartsWith("BEGIN:VCARD\r\nVERSION:3.0\r\nN:Doe;John;;;\r\nFN:John Doe\r\n", vcard);

// MeCard (compact contact format)
var mecard = QRCodePayload.MeCard("Doe", "John", phone: "+1234567890");
Assert.Equal("MECARD:N:Doe,John;TEL:+1234567890;;", mecard);

// Email
var email = QRCodePayload.Email("test@example.com", subject: "Hello");
Assert.Equal("mailto:test@example.com?subject=Hello", email);

// Phone
var phone = QRCodePayload.Phone("+1234567890");
Assert.Equal("tel:+1234567890", phone);

// SMS
var sms = QRCodePayload.Sms("+1234567890", "Hello!");
Assert.Equal("smsto:+1234567890:Hello!", sms);

// Geolocation
var geo = QRCodePayload.Geolocation(48.8566, 2.3522);
Assert.Equal("geo:48.8566,2.3522", geo);

// Calendar event
var evt = QRCodePayload.CalendarEvent("Meeting",
    new DateTime(2025, 6, 15, 14, 0, 0, DateTimeKind.Utc),
    new DateTime(2025, 6, 15, 15, 0, 0, DateTimeKind.Utc),
    location: "Room 42");
Assert.Contains("DTSTART:20250615T140000Z\r\n", evt);

// OTP Auth (2FA setup)
var otp = QRCodePayload.OneTimePassword(OneTimePasswordType.Totp,
    "JBSWY3DPEHPK3PXP", "user@example.com", issuer: "MyApp");
Assert.Equal("otpauth://totp/MyApp:user%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=MyApp", otp);

// Bitcoin payment
var btc = QRCodePayload.Bitcoin("1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa", amount: 0.05m);
Assert.Equal("bitcoin:1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa?amount=0.05", btc);

// SEPA payment (EPC QR)
var sepa = QRCodePayload.SepaPayment("Example", "DE00000000000000000000", 12.50m,
    remittanceText: "Donation");
Assert.StartsWith("BCD\n002\n1\nSCT\n", sepa);
```
<!-- endref -->

| Method | Gives | Notes |
| --- | --- | --- |
| [Wifi](cref:Meziantou.Framework.Barcodes.QRCodePayload.Wifi) | `WIFI:` | [WifiAuthentication.None](cref:Meziantou.Framework.Barcodes.WifiAuthentication.None), [WEP](cref:Meziantou.Framework.Barcodes.WifiAuthentication.WEP) or [WPA](cref:Meziantou.Framework.Barcodes.WifiAuthentication.WPA); `hidden` for a network that does not broadcast its name |
| [VCard](cref:Meziantou.Framework.Barcodes.QRCodePayload.VCard) | A vCard 3.0 | Lines end with CRLF on every platform; the URL is written as a URI, without text escapes |
| [MeCard](cref:Meziantou.Framework.Barcodes.QRCodePayload.MeCard) | `MECARD:` | A compact contact format |
| [Email](cref:Meziantou.Framework.Barcodes.QRCodePayload.Email) | `mailto:` | The subject and the body are escaped, and the lines of the body end with CRLF |
| [Phone](cref:Meziantou.Framework.Barcodes.QRCodePayload.Phone) | `tel:` | The spaces of the number are removed |
| [Sms](cref:Meziantou.Framework.Barcodes.QRCodePayload.Sms) | `smsto:` | The spaces and the separators of the number (`-`, `.`, `(` and `)`) are removed |
| [Geolocation](cref:Meziantou.Framework.Barcodes.QRCodePayload.Geolocation) | `geo:` | Latitude (-90 to 90) and longitude (-180 to 180) in decimal degrees |
| [CalendarEvent](cref:Meziantou.Framework.Barcodes.QRCodePayload.CalendarEvent) | A `VEVENT` | The start and the end are written in UTC |
| [OneTimePassword](cref:Meziantou.Framework.Barcodes.QRCodePayload.OneTimePassword) | `otpauth://` | The setup of an authenticator app: TOTP or HOTP, the secret in base 32, the algorithm ([SHA1](cref:Meziantou.Framework.Barcodes.OneTimePasswordAlgorithm.SHA1) by default), the digits (6) and the period (30 seconds). A HOTP URI requires a counter |
| [Bitcoin](cref:Meziantou.Framework.Barcodes.QRCodePayload.Bitcoin) | `bitcoin:` | A payment request of BIP 21 |
| [SepaPayment](cref:Meziantou.Framework.Barcodes.QRCodePayload.SepaPayment) | An EPC QR code | A SEPA credit transfer, in euros |

- The values are escaped for their format: a `;` or a line feed in a name cannot change the fields of a vCard, and a `?` in an email address cannot add parameters to the `mailto:` link.
- In a vCard or an event, every line ending of a text (CRLF, CR or LF) becomes one escaped new line. The URL of a vCard keeps its `;` and `,`, and its control characters and backslashes are percent-encoded.
- [CalendarEvent](cref:Meziantou.Framework.Barcodes.QRCodePayload.CalendarEvent) converts a `DateTime` of the kind `Local` to UTC, and takes one of the kind `Unspecified` for UTC. An end before the start throws an `ArgumentException`, and an event that ends when it starts is written without an end.
- [Geolocation](cref:Meziantou.Framework.Barcodes.QRCodePayload.Geolocation) follows RFC 5870: the coordinates are decimal numbers without an exponent, with at most 28 decimal places. A coordinate that is out of range, NaN or infinite throws an `ArgumentOutOfRangeException`.
- [SepaPayment](cref:Meziantou.Framework.Barcodes.QRCodePayload.SepaPayment) follows the limits of the format (EPC069-12):
  - The amount is from 0.01 to 999,999,999.99, in whole cents. An amount such as `0.015m` throws an `ArgumentOutOfRangeException` instead of being rounded; `10.000m` is accepted.
  - The beneficiary name is required and has 70 characters at most, and the remittance is either a structured reference or a text.
  - The IBAN and the BIC are written without spaces and in upper case. A value that does not have the shape of an IBAN (2 letters, 2 digits, then letters and digits), or a BIC that does not have 8 or 11 letters and digits, throws an `ArgumentException`. The check digits of the IBAN are not verified.
  - The whole payload is 331 bytes at most in UTF-8, or the method throws an `ArgumentException`. The field limits count characters, but a character outside ASCII, such as `é`, takes several bytes.
  - A value that contains a control character, which the format cannot escape, throws an `ArgumentException` instead of shifting the fields.
  - The payload ends with the last value you set: the empty fields after it are left out.

  The guidelines also limit the symbol to version 13 with error correction level M: keep the default level of [QRCode.Create](cref:Meziantou.Framework.Barcodes.QRCode.Create). A payload of 331 bytes fits in version 13 at level M.
- [OneTimePassword](cref:Meziantou.Framework.Barcodes.QRCodePayload.OneTimePassword) rejects a URI that an authenticator app cannot use, following the [Key URI format](https://github.com/google/google-authenticator/wiki/Key-Uri-Format):
  - The secret is in base 32. Its spaces and its padding (`=`) are removed; another character, or an empty secret, throws an `ArgumentException`.
  - The issuer and the account name cannot contain a colon, which separates them in the URI: it throws an `ArgumentException`.
  - The digits are 6, 7 or 8. Google Authenticator documents only 6 and 8.
  - A TOTP period is greater than 0. The period is ignored for HOTP.
  - A HOTP counter is required and is 0 or more: a missing counter throws an `ArgumentException`, and a negative one an `ArgumentOutOfRangeException`. The counter is ignored for TOTP.
- [Bitcoin](cref:Meziantou.Framework.Barcodes.QRCodePayload.Bitcoin) takes an amount of zero or more, in whole satoshis (0.00000001 BTC): another amount throws an `ArgumentOutOfRangeException` instead of being rounded.
- A payload is plain text: you can also write your own, such as a URL.

## Wi-Fi names and passwords that look hexadecimal

Some readers take a name or a password made only of hexadecimal digits, such as `CAFE` or `12345678`, for the bytes the digits represent, and fail to join the network. Pass `quoteHexadecimalText: true` to [Wifi](cref:Meziantou.Framework.Barcodes.QRCodePayload.Wifi) to write such a value between double quotes, which tell these readers that it is a text:

<!-- ref:../../tests/Meziantou.Framework.Barcodes.Tests/QRCodePayloadTests.cs;region=QRCodePayload_WifiHexadecimal;format=md-fenced-code-block;dedent=true -->
```csharp
// "CAFE" is also the hexadecimal form of two bytes: the quotes tell the readers that it is a text
var payload = QRCodePayload.Wifi("CAFE", "correct horse", WifiAuthentication.WPA, hidden: false, quoteHexadecimalText: true);
Assert.Equal("""WIFI:T:WPA;S:"CAFE";P:correct horse;;""", payload);
```
<!-- endref -->

- The quotes are opt-in because other readers may take them for a part of the name or of the password. Test the code with the phones that will scan it.
- Only a value made of hexadecimal digits is quoted. A password that has the length of a hexadecimal key (64 digits for WPA; 10, 26 or 58 digits for WEP) is such a key: it stays without quotes.
